using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class PowerShellSemanticBinder
{
    // At an unconditional literal overwrite the previous inferred storage is
    // dead. Keep its identity for earlier reads and bind subsequent reads afresh.
    private static void SplitLiteralLocalLifetime(ParsedSourceDocument document, StatementAst statement,
        IDictionary<string, PowerShellSemanticSymbolBinding> symbols, List<PowerShellSemanticSymbolBinding> replaced,
        List<PowerShellBoundLocal> additionalLocals)
    {
        if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst variable } assignment ||
            !variable.VariablePath.IsUnqualified || UnwrapExpression(assignment.Right) is not StringConstantExpressionAst ||
            !symbols.TryGetValue(variable.VariablePath.UserPath, out var previous) ||
            previous.Symbol.Kind != PowerShellSymbolKind.Local || !previous.Type.ClrType.IsArray ||
            previous.Type.Provenance != PowerShellTypeFactProvenance.Inferred ||
            previous.Symbol.Name.Equals("null", StringComparison.OrdinalIgnoreCase)) return;
        var span = PowerShellSourceParser.GetSpan(document, variable.Extent);
        var storage = "__pfLiteral" + variable.Extent.StartOffset;
        while (symbols.Values.Any(binding => PowerShellClrSymbolMapper.MapIdentifier(binding.Symbol.Name)
                   .Equals(storage, StringComparison.OrdinalIgnoreCase))) storage += "_";
        var symbol = new PowerShellSymbolId(PowerShellSymbolKind.Local, document.DocumentId, storage,
            span, previous.Symbol.StableKey + "/literal/" + variable.Extent.StartOffset);
        replaced.Add(previous);
        var type = new PowerShellTypeFact(typeof(string), PowerShellTypeFactProvenance.Inferred, "Unconditional string assignment.");
        symbols[variable.VariablePath.UserPath] = new PowerShellSemanticSymbolBinding(symbol, type);
        additionalLocals.Add(new PowerShellBoundLocal(symbol, type));
    }

    // PowerShell size literals change width at 1TB. Keep each arm's actual
    // boxed value so that subsequent language operators see the original type.
    private static bool HasMixedIntegerCases(string name, AssignmentStatementAst first, AssignmentStatementAst[] assignments)
    {
        if (first.Parent?.Parent is not SwitchStatementAst owner ||
            first.Right is not CommandExpressionAst { Expression: ConstantExpressionAst { Value: int or long } }) return false;
        var narrow = false;
        var wide = false;
        foreach (var write in assignments)
        {
            if (!string.Equals(PowerShellAssignmentTargetPolicy.FindDirectVariable(write.Left)?.VariablePath.UserPath,
                    name, StringComparison.OrdinalIgnoreCase)) continue;
            if (write.Parent?.Parent != owner || write.Operator != TokenKind.Equals ||
                write.Left is not VariableExpressionAst { VariablePath.IsUnqualified: true } ||
                write.Right is not CommandExpressionAst { Expression: ConstantExpressionAst { Value: int or long } literal })
                return false;
            narrow |= literal.Value is int;
            wide |= literal.Value is long;
        }
        return narrow && wide;
    }

    private PowerShellBoundLocal[] DeclareLocals(
        ParsedSourceDocument document,
        FunctionDefinitionAst function,
        IDictionary<string, PowerShellSemanticSymbolBinding> symbols,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        PowerShellCompilationCapability capabilities,
        string? targetFramework,
        PowerShellCommandSemanticResolver commandResolver,
        int? excludedTailOffset = null)
    {
        var locals = new List<PowerShellBoundLocal>();
        var closedAlternatives = PowerShellClosedValueAlternativePolicy.Find(function);
        var includeClean = capabilities == PowerShellCompilationCapabilities.TypedExecutable;
        var assignments = GetFunctionStatements(function.Body, includeClean)
            .SelectMany(static statement => statement.FindAll(static node => node is AssignmentStatementAst, searchNestedScriptBlocks: false))
            .Cast<AssignmentStatementAst>()
            .SelectMany(assignment => includeClean && ExpandStrictAssignments(assignment) is { } parts
                ? parts : new[] { assignment })
            .OrderBy(static assignment => assignment.Extent.StartOffset)
            .ToArray();
        foreach (var assignment in assignments)
        {
            if (excludedTailOffset.HasValue && assignment.Extent.StartOffset >= excludedTailOffset.Value) continue;
            var variable = PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding));
            if (variable is null) continue;
            var name = variable.VariablePath.UserPath;
            if (!capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                (PowerShellRuntimeStateIntrinsicPolicy.TryGetModuleVariableAssignmentName(assignment, capabilities, out _) ||
                name.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(PowerShellBoundParametersPolicy.VariableName, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (symbols.ContainsKey(name)) continue;
            var span = PowerShellSourceParser.GetSpan(document, variable.Extent);
            var type = closedAlternatives.TryGetValue(name, out var closedAlternative)
                ? closedAlternative.CreateTypeFact()
                : ResolveAssignmentType(assignment, functions, capabilities, targetFramework, commandResolver);
            if (capabilities == PowerShellCompilationCapabilities.BinaryModule &&
                HasMixedIntegerCases(name, assignment, assignments))
                type = new PowerShellTypeFact(typeof(object), PowerShellTypeFactProvenance.Widened,
                    "Switch arms assign boxed Int32 and Int64 constants.");
            if (type.Provenance == PowerShellTypeFactProvenance.Unknown &&
                UnwrapExpression(assignment.Right) is VariableExpressionAst copied &&
                symbols.TryGetValue(copied.VariablePath.UserPath, out var copiedSymbol) &&
                copiedSymbol.Type.Provenance != PowerShellTypeFactProvenance.Unknown)
                type = copiedSymbol.Type.Provenance == PowerShellTypeFactProvenance.Int32OrDouble
                    ? PowerShellNumericUnionPolicy.Int32OrDouble
                    : new PowerShellTypeFact(copiedSymbol.Type.ClrType, PowerShellTypeFactProvenance.Inferred,
                        "A copied value preserves its known representation without inheriting the source variable's constraint.",
                        copiedSymbol.Type.KnownProperties, copiedSymbol.Type.DictionaryValueKind);
            if (type.Provenance == PowerShellTypeFactProvenance.Inferred &&
                PowerShellArraySemanticBinder.InferPreservedVectorType(assignment.Right,
                    variableName => symbols.TryGetValue(variableName, out var source) ? source.Type : null,
                    _semanticProfile) is { } preservedArrayType)
                type = new PowerShellTypeFact(preservedArrayType, PowerShellTypeFactProvenance.Inferred,
                    "The selected Windows PowerShell profile preserves this constrained vector through collection syntax.");
            if (type.ClrType == typeof(int) && type.Provenance == PowerShellTypeFactProvenance.Inferred &&
                PowerShellNumericUnionPolicy.RequiresPromotion(function, name, assignments))
                type = PowerShellNumericUnionPolicy.Int32OrDouble;
            if (type.Provenance == PowerShellTypeFactProvenance.Unknown &&
                TryInferNullSeededReferenceType(name, assignment, assignments, functions, capabilities,
                    targetFramework, commandResolver, out var inferred))
                type = inferred;
            var symbol = new PowerShellSymbolId(PowerShellSymbolKind.Local, document.DocumentId, name, span, function.Name + "/local/" + name);
            var local = new PowerShellBoundLocal(symbol, type);
            symbols.Add(name, new PowerShellSemanticSymbolBinding(symbol, type));
            locals.Add(local);
        }
        var loops = GetFunctionStatements(function.Body, includeClean)
            .SelectMany(static statement => statement.FindAll(static node => node is ForEachStatementAst, searchNestedScriptBlocks: false))
            .Cast<ForEachStatementAst>()
            .OrderBy(static loop => loop.Extent.StartOffset);
        foreach (var loop in loops)
        {
            var name = loop.Variable.VariablePath.UserPath;
            if (symbols.ContainsKey(name)) continue;
            var condition = UnwrapExpression(loop.Condition);
            var source = condition is VariableExpressionAst variable &&
                         symbols.TryGetValue(variable.VariablePath.UserPath, out var binding) ? binding.Type : null;
            Type? collectionType = condition switch
            {
                _ when includeClean && PowerShellOperatorSemanticBinder.IsLiteralInt32Range(condition) => typeof(int[]),
                VariableExpressionAst => source?.ClrType,
                ExpressionAst expression when expression.StaticType != typeof(object) => expression.StaticType,
                _ => null
            };
            var elementType = PowerShellForEachCollectionPolicy.GetElementType(collectionType, capabilities, out var enumerationKind);
            if (elementType is null) continue;
            var span = PowerShellSourceParser.GetSpan(document, loop.Variable.Extent);
            var type = new PowerShellTypeFact(
                elementType,
                PowerShellTypeFactProvenance.Inferred,
                enumerationKind is PowerShellForEachEnumerationKind.SystemArray or PowerShellForEachEnumerationKind.PowerShellEnumerable or PowerShellForEachEnumerationKind.NativeInvocation
                    ? "The generated PowerShell host preserves collection elements as object-valued foreach items."
                    : "The foreach collection provides one stable CLR element type.",
                source?.DictionaryValueKind == PowerShellDictionaryValueKind.CsvRow ? source.KnownProperties : null,
                source?.DictionaryValueKind == PowerShellDictionaryValueKind.CsvRow ? PowerShellDictionaryValueKind.CsvRow : PowerShellDictionaryValueKind.None);
            var symbol = new PowerShellSymbolId(PowerShellSymbolKind.Local, document.DocumentId, name, span, function.Name + "/foreach/" + loop.Extent.StartOffset.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + name);
            symbols.Add(name, new PowerShellSemanticSymbolBinding(symbol, type));
            locals.Add(new PowerShellBoundLocal(symbol, type));
        }
        if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
        {
            // A native mutation can read existing session storage or create a variable from
            // a missing value. It does not require an assignment in this function first.
            foreach (var unary in GetFunctionStatements(function.Body)
                         .SelectMany(static statement => statement.FindAll(static node => node is UnaryExpressionAst
                             { TokenKind: TokenKind.PlusPlus or TokenKind.PostfixPlusPlus or TokenKind.MinusMinus or TokenKind.PostfixMinusMinus },
                             searchNestedScriptBlocks: false)).Cast<UnaryExpressionAst>())
            {
                if (excludedTailOffset.HasValue && unary.Extent.StartOffset >= excludedTailOffset.Value) continue;
                var variable = PowerShellAssignmentTargetPolicy.FindDirectVariable(unary.Child) ??
                               NativeAccessMutationReceiver(unary.Child);
                if (variable is null) continue;
                var name = variable.VariablePath.UserPath;
                if (symbols.ContainsKey(name)) continue;
                var span = PowerShellSourceParser.GetSpan(document, variable.Extent);
                var symbol = new PowerShellSymbolId(PowerShellSymbolKind.Local, document.DocumentId, name, span, function.Name + "/local/" + name);
                symbols.Add(name, new PowerShellSemanticSymbolBinding(symbol, PowerShellTypeFact.Unknown));
                locals.Add(new PowerShellBoundLocal(symbol, PowerShellTypeFact.Unknown));
            }
        }
        if (_runtimeFreeModule is not null) locals.AddRange(_runtimeFreeModule.Fields);
        return locals.ToArray();
    }

    private static PowerShellTypeFact ResolveAssignmentType(
        AssignmentStatementAst assignment,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        PowerShellCompilationCapability capabilities,
        string? targetFramework,
        PowerShellCommandSemanticResolver commandResolver)
    {
        var expression = UnwrapExpression(assignment.Right);
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            assignment.Left is VariableExpressionAst && PowerShellOperatorSemanticBinder.IsLiteralInt32Range(expression))
            return new PowerShellTypeFact(typeof(int[]), PowerShellTypeFactProvenance.Inferred, "Closed Int32 range.");
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            PowerShellStrictRecordPolicy.TryDescribe(expression, functions.Keys, out var record))
            return record.Type;
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable && expression is CommandAst hash &&
            PowerShellStrictFileCommandPolicy.TryGetFileHash(hash, functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), out _, out _, out _))
            return PowerShellStrictFileCommandPolicy.HashResult();
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable && expression is CommandAst csv &&
            PowerShellStrictCsvPolicy.TryGetRead(csv, functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), out _, out var headers, out _))
            return PowerShellStrictCsvPolicy.GetCollectionType(headers);
        if (PowerShellCommentHelpSemanticBinder.TryInferType(expression, functions, capabilities, out var helpType))
            return helpType;
        if (assignment.Left is ConvertExpressionAst typedDictionary &&
            expression is HashtableAst typedHashtable &&
            (typedDictionary.StaticType == typeof(System.Collections.Hashtable) ||
             typedDictionary.StaticType == typeof(System.Collections.IDictionary)))
            return PowerShellDictionarySemanticBinder.InferLiteralType(
                typedHashtable,
                ordered: false,
                typedDictionary.StaticType,
                PowerShellTypeFactProvenance.Explicit,
                nativeKeys: capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding));
        if (assignment.Left is ConvertExpressionAst typedLeft)
            return new PowerShellTypeFact(typedLeft.StaticType, PowerShellTypeFactProvenance.Explicit, "The assignment target has an authored type constraint.");
        if (expression is HashtableAst hashtable)
            return PowerShellDictionarySemanticBinder.InferLiteralType(
                hashtable,
                ordered: false,
                contextualType: null,
                PowerShellTypeFactProvenance.Inferred,
                nativeKeys: capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding));
        if (expression is ConvertExpressionAst ordered && PowerShellDictionarySemanticBinder.IsOrderedHashtableConversion(ordered))
            return PowerShellDictionarySemanticBinder.InferLiteralType(
                (HashtableAst)ordered.Child,
                ordered: true,
                typeof(System.Collections.Specialized.OrderedDictionary),
                PowerShellTypeFactProvenance.Inferred,
                nativeKeys: capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding));
        if (expression is ConvertExpressionAst powerShellObject && PowerShellObjectConstructionPolicy.IsLiteral(powerShellObject))
            return PowerShellObjectSemanticBinder.InferLiteralType(powerShellObject);
        if (expression is ConvertExpressionAst conversion && conversion.StaticType != typeof(object))
        {
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                !PowerShellCompilationParameterTypePolicy.CanUseInMethod(conversion.StaticType, targetFramework, capabilities))
                return PowerShellTypeFact.Unknown;
            // A cast constrains this value only. Later writes to the untyped local can change
            // its representation; only a type constraint on the assignment target persists.
            return new PowerShellTypeFact(conversion.StaticType, PowerShellTypeFactProvenance.Inferred, "The assignment value has an authored conversion; the local has no type constraint.");
        }
        if (expression is TypeExpressionAst)
            return new PowerShellTypeFact(typeof(Type), PowerShellTypeFactProvenance.Inferred,
                "A statically resolved type literal produces one System.Type value.");
        if (expression is InvokeMemberExpressionAst
            {
                Static: true,
                Expression: TypeExpressionAst constructedType,
                Member: StringConstantExpressionAst { Value: var memberName }
            } &&
            memberName.Equals("new", StringComparison.OrdinalIgnoreCase) &&
            constructedType.TypeName.GetReflectionType() is { } constructorType)
            return new PowerShellTypeFact(constructorType, PowerShellTypeFactProvenance.Inferred, "The assignment invokes one statically named CLR constructor.");
        if (expression is CommandAst localCall && localCall.GetCommandName() is { } localName &&
            functions.TryGetValue(localName, out var localSignature) &&
            localSignature.ClosedCollectionFactory is not null)
            return new PowerShellTypeFact(
                typeof(System.Collections.ArrayList),
                PowerShellTypeFactProvenance.CommandContract,
                "The closed local collection factory returns one exact fresh ArrayList record.");
        if (expression is CommandAst runtimeStateCommand &&
            PowerShellRuntimeStateCommandSemanticBinder.TryGetResultType(
                runtimeStateCommand,
                commandResolver,
                functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
                capabilities,
                out var runtimeStateType))
            return new PowerShellTypeFact(runtimeStateType, PowerShellTypeFactProvenance.Inferred, "The assignment uses one bounded runtime-state command provider.");
        if (expression is CommandAst command &&
            commandResolver.Resolve(command, functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), capabilities) is
            {
                IsProvider: true,
                Contract.Family: PowerShellCompilationCommandFamily.ClrConstruction
            } &&
            PowerShellNewObjectSemanticBinder.TryGetConstructionShape(command, out var commandType, out _))
            return new PowerShellTypeFact(commandType, PowerShellTypeFactProvenance.Inferred, "The assignment uses one statically named bounded New-Object CLR constructor.");
        if (expression is ExpressionAst typedExpression && typedExpression.StaticType != typeof(object))
            return new PowerShellTypeFact(typedExpression.StaticType, PowerShellTypeFactProvenance.Inferred, "The first assignment provides a static CLR type.");
        return PowerShellTypeFact.Unknown;
    }

    private static bool TryInferNullSeededReferenceType(
        string name,
        AssignmentStatementAst first,
        IReadOnlyList<AssignmentStatementAst> assignments,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        PowerShellCompilationCapability capabilities,
        string? targetFramework,
        PowerShellCommandSemanticResolver commandResolver,
        out PowerShellTypeFact type)
    {
        type = PowerShellTypeFact.Unknown;
        if (!IsNullAssignment(first)) return false;
        Type? inferredType = null;
        foreach (var assignment in assignments)
        {
            if (assignment.Extent.StartOffset <= first.Extent.StartOffset) continue;
            var variable = PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding));
            if (variable is null || !variable.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!assignment.Operator.ToString().Equals("Equals", StringComparison.Ordinal)) return false;
            if (IsNullAssignment(assignment)) continue;
            var candidate = ResolveAssignmentType(assignment, functions, capabilities, targetFramework, commandResolver);
            if (candidate.Provenance == PowerShellTypeFactProvenance.Unknown ||
                candidate.ClrType == typeof(object) ||
                candidate.ClrType.IsValueType ||
                inferredType is not null && inferredType != candidate.ClrType)
                return false;
            inferredType = candidate.ClrType;
        }
        if (inferredType is null) return false;
        type = new PowerShellTypeFact(
            inferredType,
            PowerShellTypeFactProvenance.Inferred,
            "A null-seeded local has one exact reference type across every later concrete assignment.");
        return true;
    }

    private static bool IsNullAssignment(AssignmentStatementAst assignment)
        => assignment.Operator.ToString().Equals("Equals", StringComparison.Ordinal) &&
           UnwrapExpression(assignment.Right) is VariableExpressionAst variable &&
           variable.VariablePath.UserPath.Equals("null", StringComparison.OrdinalIgnoreCase);
}
