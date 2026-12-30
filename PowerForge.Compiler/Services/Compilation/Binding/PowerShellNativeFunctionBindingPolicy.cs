using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Selects native invocation storage for observable binding and pipeline contracts.</summary>
internal static class PowerShellNativeFunctionBindingPolicy
{
    internal static PowerShellBoundNativeVariableExpression BindVariable(ParsedSourceDocument document, VariableExpressionAst variable)
    {
        var span = PowerShellSourceParser.GetSpan(document, variable.Extent);
        return new PowerShellBoundNativeVariableExpression(span, variable.VariablePath.UserPath,
            IsInsideExpandableString(variable), document.Path,
            SourceLines(document, span),
            PowerShellNativeVariableAnalysis.IsDirectLocal(variable));
    }

    internal static string SourceLines(ParsedSourceDocument document, SourceSpan span)
        => PowerShellSourceParser.GetSourceLines(document, span);

    internal static bool IsInsideExpandableString(Ast syntax)
    {
        for (var parent = syntax.Parent; parent is not null; parent = parent.Parent)
            if (parent is ExpandableStringExpressionAst) return true;
        return false;
    }

    internal static HashSet<string> FindInvocationClosure(IEnumerable<FunctionDefinitionAst> functions,
        PowerShellCompilationCapability capabilities,
        string? targetFramework,
        PowerShellNativeDependencyTypes? dependencyTypes = null,
        ISet<string>? availabilitySensitiveFunctions = null)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) return result;
        var declarations = functions.GroupBy(static function => function.Name, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() == 1)
            .ToDictionary(static group => group.Key, static group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var callers = declarations.Values.SelectMany(caller => caller.Body
                .FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true).OfType<CommandAst>()
                .Select(static command => command.GetCommandName()).Where(static name => name is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => (Name: name!, Caller: caller)))
            .ToLookup(static edge => edge.Name, static edge => edge.Caller, StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<FunctionDefinitionAst>(declarations.Values.Where(function =>
            availabilitySensitiveFunctions?.Contains(function.Name) == true ||
            RequiresNativeBinding(function, targetFramework, capabilities) ||
            dependencyTypes?.IsUsedBy(function, capabilities) == true));
        while (pending.Count > 0)
        {
            var function = pending.Dequeue();
            if (!result.Add(function.Name)) continue;
            foreach (var command in function.Body.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true).OfType<CommandAst>())
                if (command.GetCommandName() is { } name && declarations.TryGetValue(name, out var target) && !result.Contains(name))
                    pending.Enqueue(target);
            // A caller must use native command binding when its target owns a native
            // invocation frame; the direct CLR argument ABI cannot call that target.
            foreach (var caller in callers[function.Name])
                if (!result.Contains(caller.Name)) pending.Enqueue(caller);
        }
        return result;
    }

    internal static PowerShellNativeFunctionBinding? Select(FunctionDefinitionAst function, PowerShellCompilationCapability capabilities,
        string? targetFramework,
        bool requiresNativeInvocation = false,
        PowerShellNativeDependencyTypes? dependencyTypes = null,
        bool usesModuleScope = false)
    {
        if (!capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) ||
            function.Body.DynamicParamBlock is not null && !SupportsDynamicParameters(function.Body, capabilities))
            return null;
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body).ToArray();
        if (!requiresNativeInvocation && !RequiresNativeBinding(function, targetFramework, capabilities) &&
            dependencyTypes?.IsUsedBy(function, capabilities) != true) return null;
        var declaration = function.Body.ParamBlock is { } block
            ? string.Join("\n", block.Attributes.Select(static attribute => attribute.Extent.Text).Concat(new[] { block.Extent.Text }))
            : "param(" + string.Join(",", parameters.Select(static parameter => parameter.Extent.Text)) + ")";
        // Startup is dot-sourced into the importing module. Its assignments declare
        // storage at their authored positions, including constraints loaded at runtime.
        var locals = usesModuleScope ? Array.Empty<string>() : PowerShellNativeVariableAnalysis.Analyze(function);
        return new PowerShellNativeFunctionBinding(declaration, locals,
            usesModuleScope ? Array.Empty<string>() : PowerShellNativeVariableAnalysis.FindLocalTypeDeclarations(function, locals),
            function.Body.BeginBlock is not null, function.Body.ProcessBlock is not null,
            function.Body.EndBlock is not null, function.Body.GetType().GetProperty("CleanBlock")?.GetValue(function.Body) is not null,
            PowerShellHostedLocalTypePolicy.FindDeclarations(function).Select(static definition => definition.Extent.Text),
            function.Body.DynamicParamBlock?.Extent.Text,
            !usesModuleScope && dependencyTypes?.RequiresDeferredBinding(function) == true)
        {
            RequiresUnoptimizedStorage = !usesModuleScope &&
                Generated.Runtime.PowerShellNativeFunctionHost.RequiresUnoptimizedStorage(function.Body)
        };
    }

    internal static bool SupportsDynamicParameters(ScriptBlockAst body, PowerShellCompilationCapability capabilities)
        => body.DynamicParamBlock is not null &&
           capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
           capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes) &&
           body.GetType().GetProperty("CleanBlock")?.GetValue(body) is null;

    internal static Ast? FindNativePipelineOperator(FunctionDefinitionAst function, bool includeCommandRedirections = true)
        => function.Body.Find(node =>
            node is PipelineAst pipeline && PowerShellCommandRegionSemanticBinder.IsBackground(pipeline) ||
            node is CommandBaseAst { Redirections.Count: > 0 } command &&
                (includeCommandRedirections || command is CommandExpressionAst), searchNestedScriptBlocks: true);

    // An advanced function takes a null Boolean array by position or from the pipeline, but not by name.
    // A generated cmdlet cannot tell these apart when it converts the value.
    private static bool RequiresBooleanArrayBinding(FunctionDefinitionAst function)
    {
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body).ToArray();
        return parameters.Any(static parameter => parameter.StaticType == typeof(bool[]) || parameter.StaticType == typeof(bool?[])) &&
               (function.Body.ParamBlock?.Attributes.OfType<AttributeAst>().Any(static attribute =>
                    attribute.TypeName.GetReflectionAttributeType() == typeof(System.Management.Automation.CmdletBindingAttribute)) == true ||
                parameters.Any(static parameter => parameter.Attributes.OfType<AttributeAst>().Any(static attribute =>
                    attribute.TypeName.GetReflectionAttributeType() == typeof(System.Management.Automation.ParameterAttribute))));
    }

    private static bool RequiresNativeBinding(FunctionDefinitionAst function, string? targetFramework,
        PowerShellCompilationCapability capabilities)
        => RequiresNativeBasicCommandHost(function, capabilities) ||
           function.Body.Find(static node =>
               node is ExitStatementAst ||
               node is BreakStatementAst && !PowerShellControlFlowBindingPolicy.HasBreakableAncestor(node) ||
               node is ContinueStatementAst && !PowerShellControlFlowBindingPolicy.HasContinuableAncestor(node),
               searchNestedScriptBlocks: false) is not null ||
           SupportsDynamicParameters(function.Body, capabilities) ||
           function.Body.BeginBlock is not null || function.Body.ProcessBlock is not null ||
           PowerShellHostedEnumDeclarationPolicy.RequiresNativeParameterBinding(function) ||
           RequiresBooleanArrayBinding(function) ||
           PowerShellHostedLocalTypePolicy.FindDeclarations(function).Length != 0 ||
           PowerShellHostedValueClassPolicy.RequiresNativeConstruction(function) ||
           function.Body.Find(node => node is TypeExpressionAst hostConstructor &&
               PowerShellCompilationParameterTypePolicy.IsHostProvidedConstructorReceiver(hostConstructor, capabilities),
               searchNestedScriptBlocks: false) is not null ||
           PowerShellParameterSyntax.GetParameters(function.Body).Any(parameter =>
               parameter.Attributes.OfType<TypeConstraintAst>().Any(constraint =>
                   PowerShellCompilationParameterTypePolicy.IsHostProvidedParameterType(constraint.TypeName.FullName) ||
                   constraint.TypeName.GetReflectionType() is { } type &&
                   PowerShellCompilationParameterTypePolicy.IsQualifiedHostDataType(type, targetFramework))) ||
           function.Body.Find(node => node is TypeConstraintAst constraint &&
               PowerShellCompilationParameterTypePolicy.IsHostProvidedParameterType(constraint.TypeName.FullName),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is ThrowStatementAst { Pipeline: null } thrown &&
               !PowerShellControlFlowBindingPolicy.HasAncestor<CatchClauseAst>(thrown), searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is ThrowStatementAst { Pipeline: not null } thrown &&
               !typeof(Exception).IsAssignableFrom((thrown.Pipeline as PipelineAst)?.GetPureExpression()?.StaticType ?? typeof(object)),
               searchNestedScriptBlocks: false) is not null ||
           capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes) &&
           function.Body.Find(node => node is TypeExpressionAst expression &&
               expression.TypeName.GetReflectionType() is { } expressionType &&
               PowerShellCompilationParameterTypePolicy.IsQualifiedHostDataType(expressionType, targetFramework) ||
               node is TypeConstraintAst constraint && constraint.TypeName.GetReflectionType() is { } constraintType &&
               PowerShellCompilationParameterTypePolicy.IsQualifiedHostDataType(constraintType, targetFramework),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(node => node is ScriptBlockExpressionAst block && PowerShellSemanticBinder.IsCompiledValueScriptBlock(block, targetFramework) ||
               node is FunctionDefinitionAst nested && PowerShellSemanticBinder.IsCompiledNestedFunction(nested), searchNestedScriptBlocks: true) is not null ||
           function.Body.GetType().GetProperty("CleanBlock")?.GetValue(function.Body) is not null ||
           FindNativePipelineOperator(function) is not null ||
           function.Body.Find(static node => node is BinaryExpressionAst { Operator: TokenKind.Format } format &&
               (format.Left.StaticType == typeof(object) || format.Right is ArrayLiteralAst),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is ConvertExpressionAst conversion && conversion.StaticType.IsArray &&
               PowerShellSemanticBinder.UnwrapExpression(conversion.Child) is ArrayLiteralAst or ArrayExpressionAst &&
               conversion.Child.Find(static operand => operand is VariableExpressionAst or MemberExpressionAst or CommandAst,
                   searchNestedScriptBlocks: false) is not null,
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node =>
               node is ConvertExpressionAst conversion && conversion.Parent is CommandExpressionAst { Parent: PipelineAst discardPipeline } &&
                   PowerShellCompilationConversionPolicy.IsStatementDiscard(conversion) && IsCapturedPipeline(discardPipeline) ||
               node is SubExpressionAst or BinaryExpressionAst { Operator: TokenKind.Join or TokenKind.Isplit or TokenKind.Csplit or TokenKind.Ireplace or TokenKind.Creplace or
                   TokenKind.Imatch or TokenKind.Cmatch or TokenKind.Inotmatch or TokenKind.Cnotmatch or TokenKind.DotDot or TokenKind.As or
                   TokenKind.Icontains or TokenKind.Ccontains or TokenKind.Inotcontains or TokenKind.Cnotcontains or
                   TokenKind.Iin or TokenKind.Cin or TokenKind.Inotin or TokenKind.Cnotin } or
               UnaryExpressionAst { TokenKind: TokenKind.Join }, searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is MemberExpressionAst { Static: true, Expression: VariableExpressionAst,
               Member: StringConstantExpressionAst } and not InvokeMemberExpressionAst,
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeObjectParameterForEach(function) ||
           function.Body.Find(static node => node switch
           {
               BreakStatementAst { Label: not null } transfer => PowerShellControlFlowBindingPolicy.FindLocalLabeledLoop(transfer, transfer.Label) is not null,
               ContinueStatementAst { Label: not null } transfer => PowerShellControlFlowBindingPolicy.FindLocalLabeledLoop(transfer, transfer.Label) is not null,
               _ => false
           }, searchNestedScriptBlocks: false) is not null ||
           RequiresNativeDictionaryKeyForEach(function) ||
           RequiresNativeRecordArrayForEach(function) ||
           RequiresNativeRootScalarRead(function, capabilities) ||
           RequiresNativeTypeTest(function, targetFramework, capabilities) ||
           function.Body.Find(static node => node is HashtableAst literal && PowerShellDictionarySemanticBinder.HasComputedKeys(literal),
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeStatementValue(function) ||
           RequiresNativeLiteralCommandValue(function, capabilities) ||
           RequiresNativeCommandSwitch(function, capabilities) ||
           function.Body.Find(static node => node is SwitchStatementAst selection &&
               (selection.Flags & SwitchFlags.Regex) != 0 &&
               PowerShellAutomaticVariableObservationPolicy.Observes(selection, "Matches"),
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeCommandCondition(function, capabilities) ||
           RequiresNativeObjectParameterSwitch(function, capabilities) ||
           function.Body.Find(node => node is SwitchStatementAst selection &&
               PowerShellSemanticBinder.CanBindNativeWildcardSwitch(selection, capabilities),
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeAccessOutputCapture(function) ||
           function.Body.Find(node => node is AssignmentStatementAst assignment &&
               (PowerShellSemanticBinder.NativeStaticAssignmentReceiver(assignment.Left, targetFramework,
                    capabilities: capabilities, value: assignment.Right) is not null ||
                assignment.Operator == TokenKind.Equals && assignment.Parent is AssignmentStatementAst &&
                PowerShellSemanticBinder.NativeAccessMutationReceiver(assignment.Left) is not null ||
                capabilities.HasFlag(PowerShellCompilationCapability.PowerShellModuleState) &&
                assignment.Left is IndexExpressionAst { Target: MemberExpressionAst or IndexExpressionAst } &&
                PowerShellSemanticBinder.NativeAccessMutationReceiver(assignment.Left) is not null ||
                assignment.Operator == TokenKind.Equals && PowerShellSemanticBinder.NativeTupleVariables(assignment.Left) is not null),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is UnaryExpressionAst
               { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } increment &&
               PowerShellSemanticBinder.NativeAccessMutationReceiver(increment.Child) is not null,
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeVariableIndex(function) ||
           RequiresNativeModuleStateStringConversion(function) ||
           RequiresNativeScopedStorage(function, capabilities) ||
           RequiresNativeStaticNumericArgumentConversion(function) ||
           RequiresNativeStaticStringArgumentConversion(function) ||
           function.Body.Find(node => node is InvokeMemberExpressionAst { Static: false } invocation &&
               PowerShellSemanticBinder.UnwrapExpression(invocation.Expression) is ConvertExpressionAst cast &&
               PowerShellSemanticBinder.UnwrapExpression(cast.Child) is InvokeMemberExpressionAst { Static: true } &&
               cast.Type.TypeName.GetReflectionType() is { IsClass: true } type && type != typeof(string) && type != typeof(object) &&
               PowerShellCompilationParameterTypePolicy.CanUseInMethod(type, targetFramework, capabilities),
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeObjectParameterValueOperation(function) ||
           PowerShellAutomaticVariableObservationPolicy.ObservesCatchState(function) ||
           function.Body.Find(static node => node is ConvertExpressionAst conversion &&
               PowerShellObjectConstructionPolicy.HasTypeNameMetadata(conversion),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is ArrayExpressionAst array &&
               array.SubExpression.Statements.Any(static statement => statement is AssignmentStatementAst),
               searchNestedScriptBlocks: false) is not null ||
           RequiresNativeStatementArrayCapture(function) ||
           RequiresNativeSwitchOutputCapture(function) ||
           RequiresNativeDirectTryCapture(function) ||
           RequiresNativeDirectForEachCapture(function) ||
           function.Body.Find(node => node is ConvertExpressionAst conversion &&
               (conversion.Type.TypeName.GetReflectionType() is { } targetType &&
                !PowerShellCompilationParameterTypePolicy.CanUseInMethod(targetType, targetFramework, capabilities) ||
                capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes) &&
                PowerShellCompilationConversionPolicy.IsHostProvidedEnumTypeName(conversion.Type.TypeName.FullName)),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is PipelineAst pipeline &&
               PowerShellCommandRegionSemanticBinder.RequiresPipelineSyntax(pipeline) && IsCapturedPipeline(pipeline),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is PipelineAst pipeline &&
               PowerShellCommandRegionSemanticBinder.RequiresNativePipelineBinding(pipeline),
               searchNestedScriptBlocks: false) is not null ||
           function.Body.Find(static node => node is MemberExpressionAst member && node is not InvokeMemberExpressionAst &&
               member.Member is not StringConstantExpressionAst, searchNestedScriptBlocks: false) is not null ||
           PowerShellParameterSyntax.GetParameters(function.Body).Any(parameter => parameter.DefaultValue is not null and not ConstantExpressionAst and not StringConstantExpressionAst ||
            parameter.Attributes.OfType<AttributeAst>().Any(attribute =>
                typeof(System.Management.Automation.ValidateArgumentsAttribute).IsAssignableFrom(attribute.TypeName.GetReflectionType() ?? typeof(object)) ||
                parameter.StaticType == typeof(string) && attribute.TypeName.Name.Equals("Parameter", StringComparison.OrdinalIgnoreCase) &&
                attribute.NamedArguments.Any(argument => argument.ArgumentName.Equals("ValueFromPipeline", StringComparison.OrdinalIgnoreCase) ||
                    argument.ArgumentName.Equals("ValueFromPipelineByPropertyName", StringComparison.OrdinalIgnoreCase))));

    /// <summary>Preserves basic-function binding while an ordinary named command runs in the native invocation.</summary>
    private static bool RequiresNativeBasicCommandHost(FunctionDefinitionAst function, PowerShellCompilationCapability capabilities)
        => !PowerShellAdvancedFunctionPolicy.IsAdvanced(function) &&
           function.Body.Find(node => node is PipelineAst pipeline &&
               PowerShellCommandRegionSemanticBinder.IsNativeLiteralCommandValue(pipeline, capabilities),
               searchNestedScriptBlocks: false) is not null;

    /// <summary>Selects invocation-owned cardinality only when an if is itself consumed as a literal or collection value.</summary>
    private static bool RequiresNativeTypeTest(FunctionDefinitionAst function, string? targetFramework, PowerShellCompilationCapability capabilities)
        => function.Body.Find(node => node is BinaryExpressionAst test && test.Operator is TokenKind.Is or TokenKind.IsNot &&
            (test.Right is not TypeExpressionAst literal || literal.TypeName.GetReflectionType() is not { } type ||
             !PowerShellCompilationParameterTypePolicy.CanUseInMethod(type, targetFramework, capabilities)),
            searchNestedScriptBlocks: false) is not null;

    private static bool RequiresNativeStatementValue(FunctionDefinitionAst function)
        => function.Body.Find(static node => (node is IfStatementAst or TryStatementAst) &&
            (node.Parent is HashtableAst ||
             node.Parent is StatementBlockAst { Parent: ArrayExpressionAst or SubExpressionAst }),
            searchNestedScriptBlocks: false) is not null;

    private static bool RequiresNativeLiteralCommandValue(FunctionDefinitionAst function,
        PowerShellCompilationCapability capabilities)
        => function.Body.Find(node => node is HashtableAst literal &&
            literal.KeyValuePairs.Any(pair =>
                PowerShellCommandRegionSemanticBinder.IsNativeLiteralInvocationValue(pair.Item2, capabilities)),
            searchNestedScriptBlocks: false) is not null;

    private static bool RequiresNativeCommandSwitch(FunctionDefinitionAst function,
        PowerShellCompilationCapability capabilities)
        => PowerShellLoopInterruptContract.IsAvailable(capabilities) &&
           function.Body.Find(node => node is SwitchStatementAst { Condition: PipelineAst pipeline } &&
               PowerShellCommandRegionSemanticBinder.IsNativeLiteralCommandValue(pipeline, capabilities),
               searchNestedScriptBlocks: false) is not null;

    /// <summary>Named branch and loop command values retain active-host resolution and success cardinality.</summary>
    private static bool RequiresNativeCommandCondition(FunctionDefinitionAst function,
        PowerShellCompilationCapability capabilities)
        => function.Body.Find(node =>
            node is IfStatementAst conditional && conditional.Clauses.Any(clause =>
                PowerShellCommandRegionSemanticBinder.IsNativeLiteralCommandValue(clause.Item1, capabilities)) ||
            node is LoopStatementAst loop && loop.Condition is not null &&
                PowerShellCommandRegionSemanticBinder.IsNativeLiteralCommandValue(loop.Condition, capabilities),
            searchNestedScriptBlocks: false) is not null;

    private static bool RequiresNativeObjectParameterSwitch(FunctionDefinitionAst function,
        PowerShellCompilationCapability capabilities)
    {
        if (!PowerShellLoopInterruptContract.IsAvailable(capabilities)) return false;
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Where(parameter => parameter.StaticType == typeof(object))
            .Select(parameter => parameter.Name.VariablePath.UserPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return function.Body.Find(node => node is SwitchStatementAst selection &&
            string.IsNullOrEmpty(selection.Label) &&
            (selection.Flags & (SwitchFlags.Regex | SwitchFlags.Wildcard | SwitchFlags.File | SwitchFlags.Parallel)) == 0 &&
            selection.Clauses.All(clause => clause.Item1 is StringConstantExpressionAst) &&
            selection.Condition is PipelineAst pipeline && pipeline.GetPureExpression() is VariableExpressionAst variable &&
            variable.VariablePath.IsUnqualified && parameters.Contains(variable.VariablePath.UserPath),
            searchNestedScriptBlocks: false) is not null;
    }

    private static bool RequiresNativeAccessOutputCapture(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is AssignmentStatementAst { Operator: TokenKind.Equals } assignment &&
            (assignment.Right is IfStatementAst or ForStatementAst or ForEachStatementAst or WhileStatementAst or DoWhileStatementAst or DoUntilStatementAst ||
             PowerShellSemanticBinder.UnwrapExpression(assignment.Right) is ArrayExpressionAst collection &&
             collection.SubExpression.Statements.Count == 1 && collection.SubExpression.Statements[0] is ForEachStatementAst or TryStatementAst) &&
            PowerShellSemanticBinder.NativeCaptureAccessReceiver(assignment.Left) is not null,
            searchNestedScriptBlocks: false) is not null;

    /// <summary>Selects invocation-owned lookup for a locally constructed map used outside the typed index contract.</summary>
    private static bool RequiresNativeVariableIndex(FunctionDefinitionAst function)
    {
        var maps = function.Body.FindAll(static node => node is AssignmentStatementAst
            {
                Left: VariableExpressionAst
            } assignment && IsDictionaryLiteral(assignment.Right), searchNestedScriptBlocks: false)
            .OfType<AssignmentStatementAst>()
            .Select(static assignment => ((VariableExpressionAst)assignment.Left).VariablePath.ToString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return maps.Count > 0 && function.Body.Find(node => node is IndexExpressionAst
            {
                Target: VariableExpressionAst target
            } index && maps.Contains(target.VariablePath.ToString()) && RequiresInvocationOwnedMapRead(index),
            searchNestedScriptBlocks: false) is not null;
    }

    private static bool IsDictionaryLiteral(Ast syntax)
    {
        var value = PowerShellSemanticBinder.UnwrapExpression(syntax);
        return value is HashtableAst || value is ConvertExpressionAst conversion &&
            PowerShellDictionarySemanticBinder.IsOrderedHashtableConversion(conversion);
    }

    private static bool RequiresNativeScopedStorage(FunctionDefinitionAst function,
        PowerShellCompilationCapability capabilities)
        => capabilities.HasFlag(PowerShellCompilationCapability.PowerShellModuleState) &&
           function.Body.Find(static node =>
               node is ConvertExpressionAst { Child: VariableExpressionAst variable } &&
               variable.VariablePath.IsDriveQualified &&
               variable.VariablePath.DriveName.Equals("env", StringComparison.OrdinalIgnoreCase) ||
               node is AssignmentStatementAst { Left: IndexExpressionAst { Target: IndexExpressionAst } target } assignment &&
               PowerShellMutationSemanticBinder.GetAssignmentOperator(assignment.Operator) is not null &&
               PowerShellSemanticBinder.NativeAssignmentReceiver(target) is { VariablePath.IsScript: true },
               searchNestedScriptBlocks: false) is not null;

    // A direct typed module-state read needs invocation-owned conversion, but
    // derived values that escape into locals, calls, or loops stay guarded.
    private static bool RequiresNativeModuleStateStringConversion(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is ConvertExpressionAst conversion &&
            conversion.Child is VariableExpressionAst variable &&
            variable.VariablePath.IsScript &&
            conversion.Type.TypeName.GetReflectionType() is { } targetType &&
            PowerShellStringificationScopePolicy.HasStringElement(targetType) && IsDirectReturnedModuleStateRead(conversion),
            searchNestedScriptBlocks: false) is not null;

    private static bool IsDirectReturnedModuleStateRead(ConvertExpressionAst conversion)
    {
        if (conversion.Parent is not CommandExpressionAst { Parent: PipelineAst { Parent: ParenExpressionAst parenthesized } } ||
            parenthesized.Parent is not Ast read || read is InvokeMemberExpressionAst)
            return false;
        if (read is MemberExpressionAst member &&
            (member.Member is not StringConstantExpressionAst name ||
             !name.Value.Equals("Length", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (read is IndexExpressionAst index && !IsSimpleIndex(PowerShellSemanticBinder.UnwrapExpression(index.Index)))
            return false;
        if (read is not MemberExpressionAst and not IndexExpressionAst) return false;
        return read.Parent is CommandExpressionAst { Parent: PipelineAst { Parent: ReturnStatementAst } };
    }

    private static bool IsSimpleIndex(Ast index)
        => index is VariableExpressionAst or ConstantExpressionAst or StringConstantExpressionAst ||
           index is UnaryExpressionAst { TokenKind: TokenKind.Plus or TokenKind.Minus, Child: ConstantExpressionAst };

    // PowerShell converts a string parameter at the CLR call boundary. The
    // typed overload binder cannot substitute a C# string-to-number cast.
    // Select the invocation bridge only when the target and arity are closed;
    // the native binder still validates target availability and call effects.
    private static bool RequiresNativeStaticNumericArgumentConversion(FunctionDefinitionAst function)
    {
        var stringParameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Where(static parameter => parameter.StaticType == typeof(string))
            .Select(static parameter => parameter.Name.VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (stringParameters.Count == 0) return false;
        return function.Body.Find(node => node is InvokeMemberExpressionAst
            {
                Static: true,
                Expression: TypeExpressionAst target,
                Member: StringConstantExpressionAst method,
                Arguments: { Count: 1 } arguments
            } &&
            arguments[0] is VariableExpressionAst argument &&
            stringParameters.Contains(argument.VariablePath.UserPath) &&
            target.TypeName.GetReflectionType() is { } type &&
            HasSingleNumericOverload(type, method.Value), searchNestedScriptBlocks: false) is not null;
    }

    // An unconstrained argument may stringify through PowerShell callbacks.
    // Leave that conversion with the native invocation, not a C# cast or an
    // inferred CLR overload. Only a closed string-only arity selects this path.
    private static bool RequiresNativeStaticStringArgumentConversion(FunctionDefinitionAst function)
    {
        var objectParameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Where(static parameter => parameter.StaticType == typeof(object))
            .Select(static parameter => parameter.Name.VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (objectParameters.Count == 0) return false;
        return function.Body.Find(node => node is InvokeMemberExpressionAst
            {
                Static: true, Expression: TypeExpressionAst target,
                Member: StringConstantExpressionAst method, Arguments: { Count: > 0 } arguments
            } && arguments.Any(argument => IsDirectObjectParameterRead(argument, objectParameters)) &&
            arguments.All(argument => argument is StringConstantExpressionAst ||
                IsDirectObjectParameterRead(argument, objectParameters)) &&
            target.TypeName.GetReflectionType() is { } type && HasSingleStringOverload(type, method.Value, arguments.Count),
            searchNestedScriptBlocks: false) is not null;
    }

    private static bool IsDirectObjectParameterRead(Ast argument, ISet<string> names)
        => argument is VariableExpressionAst variable &&
           (variable.VariablePath.IsUnqualified || variable.VariablePath.IsLocal) &&
           names.Contains(variable.VariablePath.UserPath.StartsWith("local:", StringComparison.OrdinalIgnoreCase)
               ? variable.VariablePath.UserPath.Substring(6) : variable.VariablePath.UserPath);

    // Literal comparisons and direct interpolation of object parameters need
    // invocation-owned conversion, collection behavior and callback scope.
    private static bool RequiresNativeObjectParameterValueOperation(FunctionDefinitionAst function)
    {
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Where(static parameter => parameter.StaticType == typeof(object))
            .Select(static parameter => parameter.Name.VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (parameters.Count == 0) return false;
        static bool IsLiteral(Ast value) => value is ConstantExpressionAst or StringConstantExpressionAst ||
            value is VariableExpressionAst variable && variable.VariablePath.UserPath.Equals("null", StringComparison.OrdinalIgnoreCase);
        return function.Body.Find(node =>
            node is ExpandableStringExpressionAst text && text.NestedExpressions.Any(value => IsDirectObjectParameterRead(value, parameters)) ||
            node is BinaryExpressionAst { Operator: TokenKind.Ieq or TokenKind.Ceq or TokenKind.Ine or TokenKind.Cne } comparison &&
            (IsDirectObjectParameterRead(comparison.Left, parameters) && IsLiteral(comparison.Right) ||
             IsLiteral(comparison.Left) && IsDirectObjectParameterRead(comparison.Right, parameters)),
            searchNestedScriptBlocks: false) is not null;
    }

    private static bool HasSingleStringOverload(Type type, string methodName, int argumentCount)
    {
        var overloads = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
                                        System.Reflection.BindingFlags.FlattenHierarchy)
            .Where(candidate => candidate.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase) && !candidate.IsSpecialName)
            .Where(candidate => candidate.GetParameters() is { } parameters &&
                (parameters.Length == argumentCount || parameters.Length > argumentCount &&
                 parameters.Skip(argumentCount).All(static parameter => parameter.IsOptional) ||
                 parameters.Length > 0 && parameters[parameters.Length - 1].GetCustomAttributes(typeof(ParamArrayAttribute), false).Length > 0 &&
                 argumentCount >= parameters.Length - 1)).ToArray();
        return overloads.Length == 1 && !overloads[0].ContainsGenericParameters &&
               overloads[0].GetParameters().Length == argumentCount &&
               overloads[0].GetParameters().All(static parameter => parameter.ParameterType == typeof(string) &&
                   !parameter.IsOptional && !parameter.IsOut);
    }

    private static bool HasSingleNumericOverload(Type type, string methodName)
    {
        var overloads = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
                                        System.Reflection.BindingFlags.FlattenHierarchy)
            .Where(candidate => candidate.Name.Equals(methodName, StringComparison.OrdinalIgnoreCase) &&
                                !candidate.IsSpecialName && candidate.GetParameters().Length == 1)
            .ToArray();
        if (overloads.Length != 1 || overloads[0].ContainsGenericParameters) return false;
        var parameter = overloads[0].GetParameters()[0];
        var target = parameter.ParameterType;
        return !parameter.IsOptional && !parameter.IsOut && !target.IsByRef &&
               (target == typeof(byte) || target == typeof(short) || target == typeof(int) ||
                target == typeof(long) || target == typeof(ushort) || target == typeof(uint) ||
                target == typeof(ulong));
    }

    // Preserve already-qualified typed direct returns, assignments, and
    // indexed mutation. A map read consumed by an if condition or emitted as
    // an ordinary statement instead needs the active PowerShell invocation.
    private static bool RequiresInvocationOwnedMapRead(IndexExpressionAst index)
    {
        for (Ast current = index; current.Parent is { } parent; current = parent)
        {
            if (parent is ReturnStatementAst) return false;
            if (parent is AssignmentStatementAst assignment)
                return assignment.Parent is IfStatementAst &&
                       assignment.Left.Find(node => ReferenceEquals(node, index), searchNestedScriptBlocks: false) is null;
            if (parent is FunctionDefinitionAst) break;
        }
        return true;
    }

    private static bool RequiresNativeStatementArrayCapture(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is AssignmentStatementAst { Operator: TokenKind.Equals } assignment &&
            PowerShellSemanticBinder.UnwrapExpression(assignment.Right) is ArrayExpressionAst collection &&
            collection.SubExpression.FindAll(static nested => nested is ForEachStatementAst or TryStatementAst,
                searchNestedScriptBlocks: false).Any(),
            searchNestedScriptBlocks: false) is not null;

    // Switch matching/state stays with its existing native owner. Assignment
    // collects success records instead of treating the statement as an expression.
    private static bool RequiresNativeSwitchOutputCapture(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is AssignmentStatementAst
            { Operator: TokenKind.Equals, Right: SwitchStatementAst }, searchNestedScriptBlocks: false) is not null;

    // Direct try assignment uses the same native success-record collector as
    // @(try ...). Destination conversion and failed-RHS rollback stay owned by
    // the assignment; catch/finally remain owned by the existing try binder.
    private static bool RequiresNativeDirectTryCapture(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is AssignmentStatementAst
            { Operator: TokenKind.Equals, Right: TryStatementAst }, searchNestedScriptBlocks: false) is not null;

    // A direct foreach assigned to [Array] is statement-output capture, not
    // a CLR array expression. Select native binding so the existing collector
    // can preserve zero/one/many success records and the authored constraint.
    private static bool RequiresNativeDirectForEachCapture(FunctionDefinitionAst function)
        => function.Body.Find(static node => node is AssignmentStatementAst
            {
                Operator: TokenKind.Equals,
                Right: ForEachStatementAst,
                Left: AttributedExpressionAst
                {
                    Attribute: TypeConstraintAst constraint,
                    Child: VariableExpressionAst { VariablePath.IsUnqualified: true }
                }
            } && constraint.TypeName.GetReflectionType() == typeof(Array),
            searchNestedScriptBlocks: false) is not null;

    private static bool RequiresNativeObjectParameterForEach(FunctionDefinitionAst function)
    {
        var untypedParameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Where(static parameter => parameter.StaticType == typeof(object))
            .Select(static parameter => parameter.Name.VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return untypedParameters.Count > 0 && function.Body.Find(node =>
            node is ForEachStatementAst loop &&
            loop.Condition.GetPureExpression() is VariableExpressionAst source &&
            untypedParameters.Contains(source.VariablePath.UserPath), searchNestedScriptBlocks: false) is not null;
    }

    private static bool RequiresNativeRecordArrayForEach(FunctionDefinitionAst function)
    {
        var recordArrays = function.Body.FindAll(static node =>
                node is AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst } assignment &&
                PowerShellSemanticBinder.UnwrapExpression(assignment.Right) is ArrayExpressionAst array &&
                array.SubExpression.Statements.Count > 0 &&
                array.SubExpression.Statements.All(static statement => IsDictionaryLiteral(statement)),
                searchNestedScriptBlocks: false)
            .Cast<AssignmentStatementAst>().Select(static assignment => ((VariableExpressionAst)assignment.Left).VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return recordArrays.Count > 0 && function.Body.Find(node =>
            node is ForEachStatementAst loop && loop.Condition.GetPureExpression() is VariableExpressionAst source &&
            recordArrays.Contains(source.VariablePath.UserPath), searchNestedScriptBlocks: false) is not null;
    }

    private static bool RequiresNativeRootScalarRead(FunctionDefinitionAst function, PowerShellCompilationCapability capabilities)
    {
        if (capabilities != PowerShellCompilationCapabilities.HybridModule ||
            function.Parent is not NamedBlockAst { Parent: ScriptBlockAst { Parent: null } root } rootBlock ||
            !ReferenceEquals(rootBlock, root.EndBlock)) return false;
        var names = rootBlock.Statements.OfType<AssignmentStatementAst>()
            .Where(static assignment => assignment is { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } } &&
                PowerShellSemanticBinder.UnwrapExpression(assignment.Right) is ConvertExpressionAst { Child: ConstantExpressionAst } conversion &&
                conversion.Type.TypeName.GetReflectionType() is { } type && PowerShellStableScalarTypePolicy.IsSupported(type))
            .Select(static assignment => ((VariableExpressionAst)assignment.Left).VariablePath.UserPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return false;
        names.ExceptWith(PowerShellParameterSyntax.GetParameters(function.Body).Select(static parameter => parameter.Name.VariablePath.UserPath));
        foreach (var statement in function.Body.FindAll(static node => node is AssignmentStatementAst or ForEachStatementAst,
                     searchNestedScriptBlocks: false))
        {
            var target = statement is AssignmentStatementAst assignment ? PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, true)
                : ((ForEachStatementAst)statement).Variable;
            if (target is { VariablePath.IsUnqualified: true })
                names.Remove(target.VariablePath.UserPath);
        }
        return names.Count > 0 && function.Body.Find(node => node is VariableExpressionAst { VariablePath.IsUnqualified: true } reference &&
            names.Contains(reference.VariablePath.UserPath), searchNestedScriptBlocks: false) is not null;
    }

    private static bool RequiresNativeDictionaryKeyForEach(FunctionDefinitionAst function)
        => function.Body.Find(static node =>
            node is ForEachStatementAst loop &&
            loop.Condition.GetPureExpression() is MemberExpressionAst
            {
                Expression: VariableExpressionAst,
                Member: StringConstantExpressionAst member
            } &&
            member.Value.Equals("Keys", StringComparison.OrdinalIgnoreCase),
            searchNestedScriptBlocks: false) is not null;

    /// <summary>Identifies command results consumed by an expression or assignment in this invocation.</summary>
    private static bool IsCapturedPipeline(PipelineAst pipeline)
    {
        for (var parent = pipeline.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is AssignmentStatementAst or ParenExpressionAst or ArrayExpressionAst or SubExpressionAst)
                return true;
            if (parent is ScriptBlockAst or FunctionDefinitionAst or NamedBlockAst)
                return false;
        }
        return false;
    }
}
