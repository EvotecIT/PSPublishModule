using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Owns bounded dictionary construction, lookup, and indexed mutation semantics.</summary>
internal static class PowerShellDictionarySemanticBinder
{
    internal static PowerShellBoundExpression? BindLiteral(
        ParsedSourceDocument document,
        HashtableAst syntax,
        bool ordered,
        Type? contextualType,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var nativeKeys = capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) && HasComputedKeys(syntax);
        var objectValues = nativeKeys || UsesObjectRepresentation(syntax, contextualType);
        var entries = new List<PowerShellBoundDictionaryEntry>();
        foreach (var pair in syntax.KeyValuePairs)
        {
            Ast? valueSyntax = GetValueExpression(pair.Item2);
            if (valueSyntax is null && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                pair.Item2 is IfStatementAst or TryStatementAst)
                valueSyntax = pair.Item2;
            if (valueSyntax is null && PowerShellCommandRegionSemanticBinder.IsNativeLiteralInvocationValue(pair.Item2, capabilities))
                valueSyntax = pair.Item2;
            if (valueSyntax is null)
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2701", "Dictionary values require one expression, a native-hosted conditional, or one qualified hosted command or local invocation value.", PowerShellSourceParser.GetSpan(document, pair.Item2.Extent)));
                return null;
            }
            var key = bindExpression(pair.Item1, nativeKeys ? null : typeof(string));
            var value = bindExpression(valueSyntax, objectValues ? null : typeof(string));
            if (key is null || value is null) return null;
            if (!nativeKeys && key.Type.ClrType != typeof(string) || !objectValues && value.Type.ClrType != typeof(string))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2702", "Typed dictionary literals require String keys; the homogeneous String representation also requires String values.", PowerShellSourceParser.GetSpan(document, syntax.Extent)));
                return null;
            }
            entries.Add(new PowerShellBoundDictionaryEntry(key, value));
        }

        var type = ordered
            ? typeof(OrderedDictionary)
            : typeof(Hashtable);
        var kind = nativeKeys ? (ordered ? PowerShellBoundDictionaryKind.NativeOrderedDictionary : PowerShellBoundDictionaryKind.NativeHashtable) : (ordered, objectValues) switch
        {
            (true, true) => PowerShellBoundDictionaryKind.OrderedObjectDictionary,
            (true, false) => PowerShellBoundDictionaryKind.OrderedStringDictionary,
            (false, true) => PowerShellBoundDictionaryKind.ObjectDictionary,
            _ => PowerShellBoundDictionaryKind.StringHashtable
        };
        return new PowerShellBoundDictionaryExpression(
            PowerShellSourceParser.GetSpan(document, syntax.Extent),
            CreateLiteralTypeFact(type, objectValues, entries),
            kind,
            entries.ToArray());
    }

    // Restrict local reads to the next output statement. Control flow and
    // intervening writes can invalidate the split's non-null result.
    private static bool IsFreshSplit(IndexExpressionAst index)
    {
        if (index.Target is not VariableExpressionAst variable || !variable.VariablePath.IsUnqualified ||
            index.Parent is not CommandExpressionAst { Parent: PipelineAst { PipelineElements.Count: 1 } output } ||
            output.Parent is not NamedBlockAst block) return false;
        var position = block.Statements.IndexOf(output);
        return position > 0 && block.Statements[position - 1] is AssignmentStatementAst
        {
            Operator: TokenKind.Equals, Left: VariableExpressionAst target,
            Right: CommandExpressionAst { Expression: InvokeMemberExpressionAst { Static: false,
                Member: StringConstantExpressionAst method, Expression: StringConstantExpressionAst } }
        } && method.Value.Equals("Split", StringComparison.OrdinalIgnoreCase) &&
            target.VariablePath.UserPath.Equals(variable.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase);
    }

    internal static PowerShellBoundExpression? BindIndex(
        ParsedSourceDocument document,
        IndexExpressionAst syntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var target = bindExpression(syntax.Target, null);
        if (target is null) return null;
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            target.Type.ClrType == typeof(string[]) &&
            (target is PowerShellBoundClrInvocationExpression call &&
             call.DeclaringType == typeof(Generated.Runtime.PowerShellStrictString) &&
             call.MemberName == nameof(Generated.Runtime.PowerShellStrictString.Split) || IsFreshSplit(syntax)))
        {
            bool slice = PowerShellOperatorSemanticBinder.IsLiteralInt32Range(syntax.Index);
            var splitIndexType = slice ? typeof(int[]) : typeof(int);
            if ((!slice || syntax.Parent is CommandExpressionAst { Parent: PipelineAst { PipelineElements.Count: 1, Parent: NamedBlockAst } }) &&
                bindExpression(syntax.Index, splitIndexType) is { } position && position.Type.ClrType == splitIndexType)
                return new PowerShellBoundClrInvocationExpression(PowerShellSourceParser.GetSpan(document, syntax.Extent),
                    typeof(Generated.Runtime.PowerShellStrictString), slice ? nameof(Generated.Runtime.PowerShellStrictString.Slice) :
                        nameof(Generated.Runtime.PowerShellStrictString.At),
                    PowerShellClrInvocationKind.StaticMethod, null, PowerShellClrReceiverBehavior.None,
                    new[] { target, position }, new[] { typeof(string[]), splitIndexType },
                    new PowerShellTypeFact(slice ? typeof(string[]) : typeof(string), PowerShellTypeFactProvenance.Inferred,
                        slice ? "Output of a string slice." : "A split element or null."));
        }
        if (!IsDirectReturnValue(syntax))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2703", "Typed indexing is value-producing only as a direct return; indexed mutation has a separate statement contract.", PowerShellSourceParser.GetSpan(document, syntax.Extent)));
            return null;
        }
        var ordinaryTargetSyntax = syntax.Target is VariableExpressionAst or StringConstantExpressionAst or ArrayLiteralAst;
        if (PowerShellModuleStateOriginPolicy.IsDerived(target))
        {
            if (!PowerShellModuleStateOriginPolicy.IsExactAuthoredTypedRead(syntax.Target, target))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2714", "Typed Hybrid module-state indexing requires one authored non-object conversion directly over a safe $script: variable read; derived locals, calls, and nested conversions remain fallback.", PowerShellSourceParser.GetSpan(document, syntax.Target.Extent)));
                return null;
            }
        }
        else if (!ordinaryTargetSyntax)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2709", "Typed indexing requires a side-effect-free local, parameter, string literal, array literal, or an explicit conversion of one Hybrid module-state variable.", PowerShellSourceParser.GetSpan(document, syntax.Target.Extent)));
            return null;
        }
        if (!TryClassify(target.Type, out var kind, out var indexType, out var resultType))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2704", "Typed indexing supports strings, one-dimensional arrays, IList values, homogeneous string dictionaries, and IDictionary values.", PowerShellSourceParser.GetSpan(document, syntax.Target.Extent)));
            return null;
        }
        if (target.Type.ClrType.IsArray && target.Type.ClrType.GetArrayRank() != 1)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2705", "Typed indexing supports one-dimensional CLR arrays only.", target.Span));
            return null;
        }
        if (!IsSideEffectFreeIndex(syntax.Index))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2707", "Typed indexing requires a side-effect-free variable or constant index.", PowerShellSourceParser.GetSpan(document, syntax.Index.Extent)));
            return null;
        }
        var index = bindExpression(syntax.Index, indexType);
        if (index is null) return null;
        if (PowerShellModuleStateOriginPolicy.IsDerived(index))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2715", "Typed indexing cannot consume an index derived from live Hybrid module state.", index.Span));
            return null;
        }
        if (indexType != typeof(object) && index.Type.ClrType != indexType)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2706", $"Typed indexing requires one scalar {indexType.Name} index for this target.", index.Span));
            return null;
        }
        var usePowerShellRuntimeErrors = (kind is PowerShellBoundIndexKind.Array or PowerShellBoundIndexKind.List) && capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects);
        if ((kind is PowerShellBoundIndexKind.Array or PowerShellBoundIndexKind.List) && IsInsideTypeDiscriminatingTry(syntax) && !usePowerShellRuntimeErrors)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2708", "Array indexing inside a typed try/catch cannot preserve PowerShell runtime-error identity without a PowerShell host.", target.Span));
            return null;
        }
        return new PowerShellBoundIndexExpression(
            PowerShellSourceParser.GetSpan(document, syntax.Extent),
            target,
            index,
            kind,
            usePowerShellRuntimeErrors,
            new PowerShellTypeFact(resultType, PowerShellTypeFactProvenance.Inferred, "The indexed target selects one conservative missing-value contract."));
    }

    internal static PowerShellBoundIndexAssignmentStatement? BindAssignment(
        ParsedSourceDocument document,
        AssignmentStatementAst syntax,
        IndexExpressionAst indexSyntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var span = PowerShellSourceParser.GetSpan(document, syntax.Extent);
        if (syntax.Operator.ToString() != "Equals" || indexSyntax.Target is not VariableExpressionAst)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2710", "Typed indexed mutation requires simple '=' assignment to a local or parameter target.", span));
            return null;
        }
        var target = bindExpression(indexSyntax.Target, null);
        if (target is PowerShellBoundRuntimeStateExpression { Kind: PowerShellRuntimeStateIntrinsicKind.ErrorCollection })
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2713", "The bounded $Error collection is a read-only invocation snapshot and cannot be mutated.", target.Span));
            return null;
        }
        if (target is null || !TryClassify(target.Type, out var kind, out var indexType, out _) || kind == PowerShellBoundIndexKind.String)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2711", "Typed indexed mutation requires a one-dimensional array, IList, or dictionary target.", PowerShellSourceParser.GetSpan(document, indexSyntax.Target.Extent)));
            return null;
        }
        if (PowerShellModuleStateOriginPolicy.IsDerived(target))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2716", "Typed indexed mutation cannot target a value derived from live Hybrid module state; only direct module-variable replacement owns that mutation boundary.", target.Span));
            return null;
        }
        if (target.Type.DictionaryValueKind == PowerShellDictionaryValueKind.HelpMetadata)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2934", "The bounded runtime-free Get-Help metadata view is immutable.", span));
            return null;
        }
        if (target.Type.ClrType.IsArray && target.Type.ClrType.GetArrayRank() != 1)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2705", "Typed indexing supports one-dimensional CLR arrays only.", target.Span));
            return null;
        }
        if (!IsSideEffectFreeIndex(indexSyntax.Index))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2707", "Typed indexing requires a side-effect-free variable or constant index.", PowerShellSourceParser.GetSpan(document, indexSyntax.Index.Extent)));
            return null;
        }
        var index = bindExpression(indexSyntax.Index, indexType);
        if (index is null || indexType != typeof(object) && index.Type.ClrType != indexType)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2706", $"Typed indexing requires one scalar {indexType.Name} index for this target.", index?.Span ?? span));
            return null;
        }
        if (PowerShellModuleStateOriginPolicy.IsDerived(index))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2715", "Typed indexed mutation cannot consume an index derived from live Hybrid module state.", index.Span));
            return null;
        }
        var valueType = kind == PowerShellBoundIndexKind.Array
            ? target.Type.ClrType.GetElementType()!
            : kind == PowerShellBoundIndexKind.List ? typeof(object)
            : kind is PowerShellBoundIndexKind.StringDictionary or PowerShellBoundIndexKind.StringHashtable or PowerShellBoundIndexKind.OrderedStringDictionary ? typeof(string) : typeof(object);
        var value = bindExpression(syntax.Right, valueType);
        if (value is null || valueType != typeof(object) && !PowerShellClrTypeSemantics.CanAssign(valueType, value.Type.ClrType))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2712", $"Indexed assignment value must be assignable to '{valueType.FullName}'.", value?.Span ?? span));
            return null;
        }
        var usePowerShellRuntimeErrors = (kind is PowerShellBoundIndexKind.Array or PowerShellBoundIndexKind.List) && capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects);
        if ((kind is PowerShellBoundIndexKind.Array or PowerShellBoundIndexKind.List) && IsInsideTypeDiscriminatingTry(syntax) && !usePowerShellRuntimeErrors)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2708", "Array mutation inside a typed try/catch cannot preserve PowerShell runtime-error identity without a PowerShell host.", target.Span));
            return null;
        }
        return new PowerShellBoundIndexAssignmentStatement(span, target, index, value, kind, usePowerShellRuntimeErrors);
    }

    internal static bool IsOrderedHashtableConversion(ConvertExpressionAst syntax)
        => syntax.StaticType == typeof(OrderedDictionary) && syntax.Child is HashtableAst;

    internal static bool UsesObjectRepresentation(
        HashtableAst syntax,
        Type? contextualType)
    {
        if (contextualType == typeof(Hashtable) || contextualType == typeof(IDictionary)) return true;
        return syntax.KeyValuePairs.Any(static pair => GetValueExpression(pair.Item2) is not StringConstantExpressionAst) ||
            !PowerShellDictionaryShapePolicy.HasClosedStringValues(syntax);
    }

    /// <summary>Identifies literal maps whose key values require invocation-owned binding rather than String coercion.</summary>
    internal static bool HasComputedKeys(HashtableAst syntax)
        => syntax.KeyValuePairs.Any(static pair => pair.Item1 is not StringConstantExpressionAst);

    internal static PowerShellTypeFact InferLiteralType(
        HashtableAst syntax,
        bool ordered,
        Type? contextualType,
        PowerShellTypeFactProvenance provenance,
        bool nativeKeys = false)
    {
        var objectValues = nativeKeys && HasComputedKeys(syntax) || UsesObjectRepresentation(syntax, contextualType);
        var dictionaryType = ordered
            ? typeof(OrderedDictionary)
            : typeof(Hashtable);
        var properties = new Dictionary<string, PowerShellTypeFact>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in syntax.KeyValuePairs)
        {
            if (pair.Item1 is not StringConstantExpressionAst key || GetValueExpression(pair.Item2) is not { } value) continue;
            properties[key.Value] = InferValueType(value);
        }
        return new PowerShellTypeFact(
            dictionaryType,
            provenance,
            objectValues
                ? "A bounded dictionary literal selects a case-insensitive BCL object dictionary representation."
                : "A homogeneous dictionary literal retains Hashtable identity with a bounded String value contract.",
            properties,
            objectValues ? PowerShellDictionaryValueKind.Object : PowerShellDictionaryValueKind.String);
    }

    private static bool TryClassify(
        PowerShellTypeFact typeFact,
        out PowerShellBoundIndexKind kind,
        out Type indexType,
        out Type resultType)
    {
        var type = typeFact.ClrType;
        if (type == typeof(string))
        {
            kind = PowerShellBoundIndexKind.String; indexType = typeof(int); resultType = typeof(object); return true;
        }
        if (type.IsArray)
        {
            kind = PowerShellBoundIndexKind.Array; indexType = typeof(int); resultType = typeof(object); return true;
        }
        if (typeof(IList).IsAssignableFrom(type))
        {
            kind = PowerShellBoundIndexKind.List; indexType = typeof(int); resultType = typeof(object); return true;
        }
        if (type == typeof(Dictionary<string, string>))
        {
            kind = PowerShellBoundIndexKind.StringDictionary; indexType = typeof(string); resultType = typeof(string); return true;
        }
        if (typeof(IDictionary).IsAssignableFrom(type) && type != typeof(OrderedDictionary) &&
            typeFact.DictionaryValueKind == PowerShellDictionaryValueKind.String)
        {
            kind = PowerShellBoundIndexKind.StringHashtable; indexType = typeof(string); resultType = typeof(string); return true;
        }
        if (type == typeof(OrderedDictionary))
        {
            if (typeFact.DictionaryValueKind != PowerShellDictionaryValueKind.String)
            {
                kind = PowerShellBoundIndexKind.ObjectDictionary; indexType = typeof(object); resultType = typeof(object); return true;
            }
            kind = PowerShellBoundIndexKind.OrderedStringDictionary; indexType = typeof(string); resultType = typeof(string); return true;
        }
        if (typeof(IDictionary).IsAssignableFrom(type))
        {
            kind = PowerShellBoundIndexKind.ObjectDictionary; indexType = typeof(object); resultType = typeof(object); return true;
        }
        kind = default; indexType = typeof(object); resultType = typeof(object); return false;
    }

    private static ExpressionAst? GetValueExpression(StatementAst statement)
        => statement is PipelineAst { PipelineElements.Count: 1 } pipeline && pipeline.PipelineElements[0] is CommandExpressionAst expression
            ? expression.Expression
            : null;

    private static PowerShellTypeFact CreateLiteralTypeFact(
        Type dictionaryType,
        bool objectValues,
        IEnumerable<PowerShellBoundDictionaryEntry> entries)
    {
        var properties = new Dictionary<string, PowerShellTypeFact>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Key is PowerShellBoundLiteralExpression { Value: string key }) properties[key] = entry.Value.Type;
        }
        return new PowerShellTypeFact(
            dictionaryType,
            PowerShellTypeFactProvenance.Inferred,
            objectValues
                ? "A bounded dictionary literal selects a case-insensitive BCL object dictionary representation."
                : "A homogeneous dictionary literal retains Hashtable identity with a bounded String value contract.",
            properties,
            objectValues ? PowerShellDictionaryValueKind.Object : PowerShellDictionaryValueKind.String);
    }

    private static PowerShellTypeFact InferValueType(ExpressionAst expression)
    {
        if (expression is StringConstantExpressionAst)
            return new PowerShellTypeFact(typeof(string), PowerShellTypeFactProvenance.Literal, "The dictionary value is a String literal.");
        if (expression is ConstantExpressionAst constant)
            return new PowerShellTypeFact(constant.Value?.GetType() ?? typeof(object), PowerShellTypeFactProvenance.Literal, "The dictionary value is a scalar literal.");
        if (expression is VariableExpressionAst variable &&
            (variable.VariablePath.UserPath.Equals("true", StringComparison.OrdinalIgnoreCase) ||
             variable.VariablePath.UserPath.Equals("false", StringComparison.OrdinalIgnoreCase)))
            return new PowerShellTypeFact(typeof(bool), PowerShellTypeFactProvenance.Literal, "The dictionary value is a Boolean literal.");
        if (expression.StaticType != typeof(object))
            return new PowerShellTypeFact(expression.StaticType, PowerShellTypeFactProvenance.Inferred, "The dictionary value syntax provides one static CLR type.");
        return PowerShellTypeFact.Unknown;
    }

    private static bool IsSideEffectFreeIndex(ExpressionAst index)
        => index is VariableExpressionAst or ConstantExpressionAst or StringConstantExpressionAst ||
           index is UnaryExpressionAst { Child: ConstantExpressionAst } unary && unary.TokenKind.ToString() is "Plus" or "Minus";

    private static bool IsDirectReturnValue(IndexExpressionAst index)
    {
        Ast current = index;
        while (current.Parent is CommandExpressionAst or ParenExpressionAst or PipelineAst or ArrayLiteralAst or ArrayExpressionAst or StatementBlockAst) current = current.Parent;
        return current.Parent is ReturnStatementAst or AssignmentStatementAst;
    }

    private static bool IsInsideTypeDiscriminatingTry(Ast node)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is TryStatementAst tryStatement && tryStatement.CatchClauses.Any(static clause => clause.CatchTypes.Count > 0)) return true;
        }
        return false;
    }
}
