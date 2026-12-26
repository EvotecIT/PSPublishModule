using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;

namespace PowerForge;

/// <summary>
/// Resolves conservative CLR member operations at the AST boundary. Downstream stages receive exact neutral operations.
/// </summary>
internal static partial class PowerShellClrMemberSemanticBinder
{
    internal static PowerShellBoundClrMemberAssignmentStatement? BindAssignment(
        ParsedSourceDocument document,
        AssignmentStatementAst syntax,
        MemberExpressionAst memberSyntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var span = PowerShellSourceParser.GetSpan(document, syntax.Extent);
        if (syntax.Operator.ToString() != "Equals" ||
            memberSyntax.Expression is not (VariableExpressionAst or TypeExpressionAst))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2614", "Typed CLR member mutation requires a direct local-variable or static CLR member assignment with simple '='; other receivers remain on the PowerShell runtime path.", span));
            return null;
        }
        if (!TryResolveTarget(document, memberSyntax.Expression, bindExpression, targetFramework, diagnostics, out var target))
            return null;
        if (!TryGetMemberName(document, memberSyntax, diagnostics, out var name)) return null;
        if (!target.IsStatic && PowerShellModuleStateOriginPolicy.IsDerived(target.Receiver!))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSB2621",
                "CLR member mutation cannot target an object derived from live Hybrid module state; only direct module-variable replacement owns that mutation boundary.",
                target.Receiver!.Span));
            return null;
        }
        if (!target.IsStatic && target.Receiver!.Type.DictionaryValueKind == PowerShellDictionaryValueKind.HelpMetadata)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2934", "The bounded runtime-free Get-Help metadata view is immutable.", span));
            return null;
        }
        if (!target.IsStatic && target.Type == typeof(PSObject) && target.Receiver!.Type.TryGetKnownProperty(name, out var knownProperty))
        {
            var propertyValue = bindExpression(syntax.Right, knownProperty.ClrType == typeof(object) ? null : knownProperty.ClrType);
            if (propertyValue is null ||
                knownProperty.ClrType != typeof(object) && !PowerShellClrTypeSemantics.CanAssign(knownProperty.ClrType, propertyValue.Type.ClrType))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2618", $"Known note-property assignment value is not assignable to '{knownProperty.ClrType.FullName}'.", propertyValue?.Span ?? span));
                return null;
            }
            return new PowerShellBoundClrMemberAssignmentStatement(
                span,
                target.Receiver,
                target.Type,
                name,
                PowerShellClrReceiverBehavior.PowerShellAdapter,
                propertyValue);
        }
        if (!target.IsStatic && target.Type == typeof(PSObject))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2612", "PSCustomObject mutation is compiled only for a statically known note-property shape; other members require preservation of adapted-object identity.", span));
            return null;
        }
        var receiverBehavior = PowerShellClrReceiverBehavior.None;
        if (!target.IsStatic && !target.Type.IsValueType && !target.IsKnownNonNull && capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects))
            receiverBehavior = PowerShellClrReceiverBehavior.PowerShellRuntimeException;
        else if (!target.IsStatic && !target.Type.IsValueType && !target.IsKnownNonNull)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2615", "CLR member mutation on a potentially null receiver requires PowerShell runtime-error identity.", span));
            return null;
        }
        var flags = BindingFlags.Public | BindingFlags.IgnoreCase |
                    (target.IsStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
        var members = target.Type.GetMember(name, MemberTypes.Field | MemberTypes.Property, flags)
            .Where(member => IsWritableSupportedMember(member, targetFramework))
            .Where(static member => member switch
            {
                PropertyInfo property => property.GetMethod is { IsPublic: true } && property.SetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0,
                FieldInfo field => !field.IsInitOnly && !field.IsLiteral,
                _ => false
            })
            .ToArray();
        if (!target.IsStatic && members.Length == 0 &&
            typeof(System.Collections.IDictionary).IsAssignableFrom(target.Type) &&
            capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects))
        {
            var adaptedValue = bindExpression(syntax.Right, typeof(object));
            if (adaptedValue is null) return null;
            return new PowerShellBoundClrMemberAssignmentStatement(
                span,
                target.Receiver!,
                target.Type,
                name,
                PowerShellClrReceiverBehavior.PowerShellAdapter,
                adaptedValue);
        }
        if (members.Length != 1)
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2616", members.Length == 0
                ? $"CLR member '{target.Type.FullName}.{name}' was not found as one target-compatible readable and writable member."
                : $"Writable CLR member '{target.Type.FullName}.{name}' is ambiguous.", span));
            return null;
        }
        if (members[0] is PropertyInfo && PowerShellRuntimeExceptionCatchPolicy.Contains(memberSyntax))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2617", $"CLR property assignment '{target.Type.FullName}.{members[0].Name}' observed by a RuntimeException catch cannot preserve PowerShell error wrapping.", span));
            return null;
        }
        var memberType = members[0] is PropertyInfo property ? property.PropertyType : ((FieldInfo)members[0]).FieldType;
        var value = bindExpression(syntax.Right, memberType);
        var supportedMemberType = PowerShellGeneratedTypePolicy.IsSupported(memberType, targetFramework) ||
                                  PowerShellGeneratedTypePolicy.IsSupportedDelegateSignature(memberType, targetFramework);
        if (value is null || !supportedMemberType || !PowerShellClrTypeSemantics.CanAssign(memberType, value.Type.ClrType))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2618", $"Member assignment value is not assignable to '{memberType.FullName}'.", value?.Span ?? span));
            return null;
        }
        return new PowerShellBoundClrMemberAssignmentStatement(span, target.Receiver, target.Type, members[0].Name, receiverBehavior, value);
    }

    internal static PowerShellBoundExpression? BindMember(
        ParsedSourceDocument document,
        MemberExpressionAst syntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var span = PowerShellSourceParser.GetSpan(document, syntax.Extent);
        if (!TryResolveTarget(document, syntax.Expression, bindExpression, targetFramework, diagnostics, out var target)) return null;
        if (!TryGetMemberName(document, syntax, diagnostics, out var name,
                allowWhiteSpace: target.Receiver?.Type.DictionaryValueKind == PowerShellDictionaryValueKind.CsvRow)) return null;
        if (!target.IsStatic && PowerShellModuleStateOriginPolicy.IsDerived(target.Receiver!) &&
            (!PowerShellModuleStateOriginPolicy.IsExactAuthoredTypedRead(syntax.Expression, target.Receiver!) ||
             PowerShellModuleStateOriginPolicy.UsesDynamicMemberSemantics(target.Type)))
            return Reject(
                diagnostics,
                "PSB2621",
                "CLR member access to live Hybrid module state requires one exact authored non-object conversion directly over the $script: variable and cannot use dynamic adapted-member semantics.",
                target.Receiver!.Span);
        if (!target.IsStatic && target.Receiver!.Type.DictionaryValueKind is
            PowerShellDictionaryValueKind.HelpMetadata or PowerShellDictionaryValueKind.CsvRow)
        {
            if (!target.Receiver.Type.TryGetKnownProperty(name, out var recordProperty))
                return Reject(diagnostics, "PSB2933", $"The bounded runtime-free record does not expose property '{name}'.", span);
            return new PowerShellBoundClrMemberExpression(
                span,
                target.Type,
                name,
                false,
                target.Receiver,
                PowerShellClrReceiverBehavior.DictionaryKeyLookup,
                recordProperty);
        }
        var flags = BindingFlags.Public | BindingFlags.IgnoreCase |
                    (target.IsStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
        var members = GetReadableMembers(target.Type, name, flags, targetFramework);
        if (!target.IsStatic && typeof(System.Collections.IDictionary).IsAssignableFrom(target.Type))
        {
            if (members.Length > 1)
                return Reject(diagnostics, "PSB2602", $"CLR dictionary fallback member '{target.Type.FullName}.{name}' is ambiguous on the conservative typed path.", span);
            var resolvedName = members.Length == 1 ? members[0].Name : name;
            return new PowerShellBoundClrMemberExpression(
                span,
                target.Type,
                resolvedName,
                false,
                target.Receiver,
                members.Length == 1
                    ? PowerShellClrReceiverBehavior.DictionaryKeyLookupWithClrFallback
                    : PowerShellClrReceiverBehavior.DictionaryKeyLookup,
                new PowerShellTypeFact(typeof(object), PowerShellTypeFactProvenance.Inferred, "A statically typed IDictionary member is resolved dynamically as key-first with an optional CLR-member fallback."));
        }
        if (!target.IsStatic && target.Type == typeof(PSObject) && target.Receiver!.Type.TryGetKnownProperty(name, out var knownProperty))
        {
            return new PowerShellBoundClrMemberExpression(
                span,
                target.Type,
                name,
                false,
                target.Receiver,
                PowerShellClrReceiverBehavior.PowerShellAdapter,
                knownProperty);
        }
        if (!target.IsStatic && target.Type == typeof(PSObject))
            return Reject(diagnostics, "PSB2612", "PSCustomObject reads are compiled only for a statically known note-property shape; other members require preservation of adapted-object identity.", span);
        if (!target.IsStatic && target.Type == typeof(string) && name.Equals("Count", StringComparison.OrdinalIgnoreCase) &&
            capabilities == PowerShellCompilationCapabilities.TypedExecutable)
            return new PowerShellBoundClrInvocationExpression(span, typeof(Generated.Runtime.PowerShellStrictString),
                nameof(Generated.Runtime.PowerShellStrictString.Count), PowerShellClrInvocationKind.StaticMethod, null,
                PowerShellClrReceiverBehavior.None, new[] { target.Receiver! }, new[] { typeof(string) },
                new PowerShellTypeFact(typeof(int), PowerShellTypeFactProvenance.Inferred, "Non-null strings count as one scalar."));
        if (!target.IsStatic && IsClrArray(target.Type) && name.Equals("Count", StringComparison.OrdinalIgnoreCase))
        {
            return new PowerShellBoundClrMemberExpression(
                span,
                target.Type,
                nameof(Array.Length),
                false,
                target.Receiver,
                PowerShellClrReceiverBehavior.NormalizeNullCount,
                new PowerShellTypeFact(typeof(int), PowerShellTypeFactProvenance.Inferred, "PowerShell's adapted Count member on a statically typed CLR array is its total CLR Length, normalized to zero for a null receiver."));
        }
        if (!target.IsStatic && target.Type.IsArray && !name.Equals("Length", StringComparison.OrdinalIgnoreCase))
            return Reject(diagnostics, "PSB2601", $"CLR array member '{name}' does not preserve PowerShell null-member semantics; only Length and the adapted Count member are eligible.", span);

        if (members.Length == 0 &&
            !target.IsStatic &&
            name.Equals("Count", StringComparison.OrdinalIgnoreCase) &&
            capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects))
        {
            return new PowerShellBoundClrMemberExpression(
                span,
                target.Type,
                name,
                false,
                target.Receiver,
                PowerShellClrReceiverBehavior.PowerShellAdapter,
                new PowerShellTypeFact(typeof(int), PowerShellTypeFactProvenance.Inferred, "PowerShell's adapted Count member is evaluated by the hosted runtime."));
        }
        if (members.Length != 1)
            return Reject(diagnostics, "PSB2602", members.Length == 0
                ? $"CLR member '{target.Type.FullName}.{name}' was not found as one target-compatible readable field or property."
                : $"CLR member '{target.Type.FullName}.{name}' is ambiguous on the conservative typed path.", span);

        var member = members[0];
        if (member is PropertyInfo && PowerShellRuntimeExceptionCatchPolicy.Contains(syntax) &&
            !(target.Type == typeof(string) || target.Type.IsArray && member.Name.Equals("Length", StringComparison.Ordinal)))
            return Reject(diagnostics, "PSB2603", $"CLR property read '{target.Type.FullName}.{member.Name}' inside a RuntimeException catch cannot preserve PowerShell error wrapping.", span);

        var resultType = member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;
        if (!PowerShellGeneratedTypePolicy.IsSupported(resultType, targetFramework))
            return Reject(diagnostics, "PSB2604", $"CLR member '{target.Type.FullName}.{member.Name}' returns target-incompatible type '{resultType.FullName}'.", span);
        if (!target.IsStatic && !target.IsKnownNonNull &&
            member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase) &&
            !target.Type.IsArray && target.Type != typeof(string) && resultType != typeof(int))
            return Reject(
                diagnostics,
                "PSB2605",
                $"Potentially null CLR member '{target.Type.FullName}.{member.Name}' cannot preserve PowerShell's Int32 zero for null while returning '{resultType.FullName}' for a concrete receiver.",
                span);
        var receiverBehavior = SelectReadBehavior(target, member.Name, resultType);
        var boundResultType = receiverBehavior == PowerShellClrReceiverBehavior.PropagateNull &&
                              resultType.IsValueType && Nullable.GetUnderlyingType(resultType) is null
            ? typeof(Nullable<>).MakeGenericType(resultType)
            : resultType;

        return new PowerShellBoundClrMemberExpression(
            span,
            target.Type,
            member.Name,
            target.IsStatic,
            target.Receiver,
            receiverBehavior,
            new PowerShellTypeFact(boundResultType, PowerShellTypeFactProvenance.Inferred, "The semantic binder resolved one target-compatible CLR field or property, including PowerShell null propagation."));
    }

    /// <summary>
    /// The live PSVersion is Object only because its CLR type differs between hosts. PowerShell
    /// supplies it unwrapped and not null, so its parameterless ToString has one virtual target on every host.
    /// A script that replaces the PSVersion entry with its own extended object is outside this contract.
    /// </summary>
    private static bool IsPowerShellVersionText(PowerShellBoundExpression receiver, string name, InvokeMemberExpressionAst syntax)
        => receiver is PowerShellBoundRuntimeStateExpression { Kind: PowerShellRuntimeStateIntrinsicKind.PSVersion } &&
           name.Equals(nameof(ToString), StringComparison.OrdinalIgnoreCase) && syntax.Arguments is not { Count: > 0 };

    internal static PowerShellBoundExpression? BindInvocation(
        ParsedSourceDocument document,
        InvokeMemberExpressionAst syntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var span = PowerShellSourceParser.GetSpan(document, syntax.Extent);
        if (!TryResolveTarget(document, syntax.Expression, bindExpression, targetFramework, diagnostics, out var target)) return null;
        if (!TryGetMemberName(document, syntax, diagnostics, out var name)) return null;
        if (!target.IsStatic && PowerShellModuleStateOriginPolicy.IsDerived(target.Receiver!))
            return Reject(
                diagnostics,
                "PSB2621",
                "CLR method invocation cannot consume a receiver derived from live Hybrid module state; the current boundary permits direct typed member and index reads only.",
                target.Receiver!.Span);
        if (!target.IsStatic && target.Receiver!.Type.DictionaryValueKind == PowerShellDictionaryValueKind.HelpMetadata)
            return Reject(diagnostics, "PSB2934", "The bounded runtime-free Get-Help metadata view does not expose mutable CLR dictionary methods.", span);
        if (target.Receiver is PowerShellBoundRuntimeStateExpression { Kind: PowerShellRuntimeStateIntrinsicKind.ErrorCollection })
            return Reject(diagnostics, "PSB2620", "The bounded $Error collection is a read-only invocation snapshot; method invocation remains on the PowerShell runtime path.", span);
        if (!target.IsStatic && target.Type == typeof(PSObject))
            return Reject(diagnostics, "PSB2612", "PSCustomObject method invocation requires preservation of adapted-object identity and remains on the PowerShell runtime path.", span);
        if (!target.IsStatic && target.Type == typeof(object) &&
            target.Receiver!.Type.Provenance != PowerShellTypeFactProvenance.Int32OrDouble &&
            !IsPowerShellVersionText(target.Receiver, name, syntax))
            return Reject(diagnostics, "PSB2624", "Method invocation on an open Object receiver requires runtime receiver unwrapping, member lookup, and overload selection; it remains on the PowerShell runtime path.", span);

        var argumentSyntax = syntax.Arguments?.ToArray() ?? Array.Empty<ExpressionAst>();
        if (target.IsStatic && name.Equals("new", StringComparison.OrdinalIgnoreCase))
            return BindConstructor(
                document,
                syntax,
                target.Type,
                argumentSyntax,
                bindExpression,
                targetFramework,
                diagnostics,
                capabilities);

        var arguments = new PowerShellBoundExpression[argumentSyntax.Length];
        for (var index = 0; index < argumentSyntax.Length; index++)
        {
            if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
                target.Type == typeof(DateTime) && !target.IsStatic && argumentSyntax.Length == 1 &&
                name.Equals("AddDays", StringComparison.OrdinalIgnoreCase) &&
                argumentSyntax[index] is UnaryExpressionAst { TokenKind: TokenKind.Minus, Child: VariableExpressionAst days } &&
                bindExpression(days, null) is { } offset)
            {
                var type = new PowerShellTypeFact(typeof(double), PowerShellTypeFactProvenance.Inferred, "DateTime day offset.");
                if (PowerShellStrictCatchObservation.IsDayOffset(syntax) &&
                    PowerShellStrictCatchObservation.HasContainingUntypedCatch(syntax))
                {
                    if (offset.Type.ClrType != typeof(int) && offset.Type.ClrType != typeof(double) &&
                        offset.Type.ClrType != typeof(float))
                        return Reject(diagnostics, "PSB2624", "A caught AddDays offset requires an Int32, Single or Double variable.", span);
                    PowerShellBoundExpression amount = offset.Type.ClrType == typeof(double)
                        ? offset : new PowerShellBoundConversionExpression(offset.Span, type, offset);
                    var line = new PowerShellBoundLiteralExpression(span, PowerShellStrictCatchObservation.GetAuthoredLine(document, syntax.Extent),
                        new PowerShellTypeFact(typeof(int), PowerShellTypeFactProvenance.Literal, "Date call line."), PowerShellValueState.Known);
                    return new PowerShellBoundClrInvocationExpression(span, typeof(Generated.Runtime.PowerShellScriptCommandError),
                        nameof(Generated.Runtime.PowerShellScriptCommandError.SubtractDays), PowerShellClrInvocationKind.StaticMethod,
                        null, PowerShellClrReceiverBehavior.None, new[] { target.Receiver!, amount, line },
                        new[] { typeof(DateTime), typeof(double), typeof(int) },
                        new PowerShellTypeFact(typeof(DateTime), PowerShellTypeFactProvenance.Inferred, "Date cutoff."));
                }
                // AddDays accepts Double. Widen before negation so Int32.MinValue
                // is not wrapped and every Int32 is represented exactly.
                if (offset.Type.ClrType == typeof(int))
                {
                    arguments[index] = new PowerShellBoundBinaryExpression(offset.Span, PowerShellBoundBinaryOperator.Subtract,
                        new PowerShellBoundLiteralExpression(offset.Span, 0d, type, PowerShellValueState.Known),
                        new PowerShellBoundConversionExpression(offset.Span, type, offset), type);
                    continue;
                }
            }
            var argument = bindExpression(argumentSyntax[index], null);
            if (argument is null) return null;
            if (PowerShellModuleStateOriginPolicy.IsDerived(argument))
                return Reject(
                    diagnostics,
                    "PSB2621",
                    "CLR method invocation cannot consume an argument derived from live Hybrid module state.",
                    argument.Span);
            arguments[index] = argument;
        }

        if (!target.IsStatic && target.Type == typeof(string) && name.Equals("Split", StringComparison.OrdinalIgnoreCase) &&
            capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            arguments.Length is 1 or 2 && argumentSyntax[0] is StringConstantExpressionAst { Value.Length: 1 } &&
            (arguments.Length == 1 || argumentSyntax[1] is ConstantExpressionAst { Value: int and >= 0 }))
        {
            if (!TrySelectInvocationBehavior(target, allowPowerShellRuntimeErrors: false, out _))
                return Reject(diagnostics, "PSB2608", "Split on a potentially null receiver requires PowerShell runtime-error identity.", span);
            var values = new[] { target.Receiver! }.Concat(arguments).ToArray();
            return new PowerShellBoundClrInvocationExpression(span, typeof(Generated.Runtime.PowerShellStrictString),
                nameof(Generated.Runtime.PowerShellStrictString.Split), PowerShellClrInvocationKind.StaticMethod, null,
                PowerShellClrReceiverBehavior.None, values, values.Select(value => value.Type.ClrType).ToArray(),
                new PowerShellTypeFact(typeof(string[]), PowerShellTypeFactProvenance.Inferred, "Literal separator split."));
        }
        var flags = BindingFlags.Public | (target.IsStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
        var selected = SelectBest(
            target.Type.GetMethods(flags).Where(candidate =>
                candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                !candidate.IsSpecialName),
            arguments,
            argumentSyntax,
            diagnostics,
            span,
            $"method '{target.Type.FullName}.{name}'", targetFramework, capabilities)!;
        if (selected is null) return null;
        var kind = target.IsStatic ? PowerShellClrInvocationKind.StaticMethod : PowerShellClrInvocationKind.InstanceMethod;
        var resultType = ((MethodInfo)selected).ReturnType;

        if (!PowerShellGeneratedTypePolicy.IsSupported(resultType, targetFramework))
            return Reject(diagnostics, "PSB2607", $"CLR invocation returns target-incompatible type '{resultType.FullName}'.", span);
        if (PowerShellRuntimeExceptionCatchPolicy.Contains(syntax) && !capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors))
            return Reject(diagnostics, "PSB2619", $"CLR method invocation '{target.Type.FullName}.{selected.Name}' inside a RuntimeException catch cannot preserve PowerShell runtime-error wrapping.", span);
        if (!TrySelectInvocationBehavior(target, capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects), out var receiverBehavior))
            return Reject(diagnostics, "PSB2608", $"CLR method invocation '{target.Type.FullName}.{selected.Name}' on a potentially null receiver requires PowerShell runtime-error identity.", span);

        var parameters = selected.GetParameters();
        for (var index = 0; index < arguments.Length; index++)
            arguments[index] = NormalizeLiteralArgument(arguments[index], argumentSyntax[index], parameters[index].ParameterType);
        var argumentConversions = CreateArgumentConversions(arguments, parameters, argumentSyntax, capabilities);

        var receiverByReference = false;
        // Enum receivers are immutable values; their methods do not require writable storage.
        if (capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors) &&
            !target.IsStatic && target.Type.IsValueType && !target.Type.IsEnum)
        {
            // A PowerShell variable holds the box selected before argument evaluation. A CLR ref
            // preserves its mutation only when argument evaluation cannot replace that storage.
            if (target.Receiver is not PowerShellBoundVariableExpression ||
                arguments.Any(argument => argument is not (PowerShellBoundLiteralExpression or PowerShellBoundVariableExpression)))
                return Reject(diagnostics, "PSB2622", "Protected value-type method invocation requires direct variable storage and literal or variable arguments; other receiver storage and argument side effects remain on the PowerShell runtime path.", span);
            receiverByReference = true;
        }

        return new PowerShellBoundClrInvocationExpression(
            span,
            target.Type,
            selected is ConstructorInfo ? ".ctor" : selected.Name,
            kind,
            target.Receiver,
            receiverBehavior,
            arguments,
            parameters.Select(static parameter => parameter.ParameterType).ToArray(),
            new PowerShellTypeFact(resultType, PowerShellTypeFactProvenance.Inferred, "The semantic binder selected one exact target-compatible CLR overload."),
            capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors) &&
            (argumentConversions.Any(static conversion => conversion.Kind != PowerShellClrArgumentConversionKind.None) ||
             !PowerShellClrPrimitiveInvocationPolicy.IsNonThrowing(target.Type, selected.Name, kind, resultType,
                 parameters.Select(static parameter => parameter.ParameterType))),
            receiverByReference, argumentConversions);
    }

    internal static PowerShellBoundExpression? BindConstructor(
        ParsedSourceDocument document,
        Ast syntax,
        Type targetType,
        ExpressionAst[] argumentSyntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None)
    {
        var span = PowerShellSourceParser.GetSpan(document, syntax.Extent);
        if (!PowerShellGeneratedTypePolicy.IsSupported(targetType, targetFramework))
            return Reject(diagnostics, "PSB2611", $"CLR type '{targetType.FullName}' is not available in the generated project reference set for the requested target.", span);

        var arguments = new PowerShellBoundExpression[argumentSyntax.Length];
        for (var index = 0; index < argumentSyntax.Length; index++)
        {
            var argument = bindExpression(argumentSyntax[index], null);
            if (argument is null) return null;
            if (PowerShellModuleStateOriginPolicy.IsDerived(argument))
                return Reject(
                    diagnostics,
                    "PSB2621",
                    "CLR construction cannot consume an argument derived from live Hybrid module state.",
                    argument.Span);
            arguments[index] = argument;
        }
        var selected = SelectBest(
            targetType.GetConstructors(BindingFlags.Public | BindingFlags.Instance),
            arguments,
            argumentSyntax,
            diagnostics,
            span,
            $"constructor for '{targetType.FullName}'", targetFramework, capabilities)!;
        if (selected is null) return null;
        if (PowerShellRuntimeExceptionCatchPolicy.Contains(syntax) && !capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors))
            return Reject(diagnostics, "PSB2619", $"CLR constructor invocation '{targetType.FullName}' inside a RuntimeException catch cannot preserve PowerShell runtime-error wrapping.", span);

        var parameters = selected.GetParameters();
        for (var index = 0; index < arguments.Length; index++)
            arguments[index] = NormalizeLiteralArgument(arguments[index], argumentSyntax[index], parameters[index].ParameterType);
        var argumentConversions = CreateArgumentConversions(arguments, parameters, argumentSyntax, capabilities);

        return new PowerShellBoundClrInvocationExpression(
            span,
            targetType,
            ".ctor",
            PowerShellClrInvocationKind.Constructor,
            null,
            PowerShellClrReceiverBehavior.None,
            arguments,
            parameters.Select(static parameter => parameter.ParameterType).ToArray(),
            new PowerShellTypeFact(targetType, PowerShellTypeFactProvenance.Inferred, "The semantic binder selected one exact target-compatible CLR constructor."),
            capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors) &&
            (argumentConversions.Any(static conversion => conversion.Kind != PowerShellClrArgumentConversionKind.None) ||
             !PowerShellClrPrimitiveInvocationPolicy.IsNonThrowing(
                 targetType,
                 ".ctor",
                 PowerShellClrInvocationKind.Constructor,
                 targetType,
                 parameters.Select(static parameter => parameter.ParameterType))),
            argumentConversions: argumentConversions);
    }

    private static bool TryResolveTarget(
        ParsedSourceDocument document,
        ExpressionAst syntax,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        out Target target)
    {
        if (syntax is TypeExpressionAst typeExpression)
        {
            var type = typeExpression.TypeName.GetReflectionType();
            if (type is null || !PowerShellGeneratedTypePolicy.IsSupported(type, targetFramework))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2611", $"CLR type '{typeExpression.TypeName.FullName}' is not available in the generated project reference set for the requested target.", PowerShellSourceParser.GetSpan(document, typeExpression.Extent)));
                target = default;
                return false;
            }
            target = new Target(type, true, null, true);
            return true;
        }

        var receiver = bindExpression(syntax, null);
        if (receiver is null) { target = default; return false; }
        var receiverType = receiver.Type.ClrType;
        if (Nullable.GetUnderlyingType(receiverType) is not null ||
            receiverType == typeof(PSObject) && receiver.Type.KnownProperties.Count == 0 ||
            receiverType == typeof(PSCustomObject) ||
            receiver.Type.Explanation.Contains("SwitchParameter", StringComparison.Ordinal))
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2612", $"Receiver type '{receiverType.FullName}' requires PowerShell boxing semantics or preservation of adapted-object identity, including SwitchParameter identity.", receiver.Span));
            target = default;
            return false;
        }
        target = new Target(receiverType, false, receiver, IsKnownNonNull(receiver));
        return true;
    }

    private static PowerShellClrReceiverBehavior SelectReadBehavior(Target target, string memberName, Type resultType)
    {
        if (target.IsStatic || target.Type.IsValueType || target.IsKnownNonNull) return PowerShellClrReceiverBehavior.None;
        if (target.Type.IsArray) return PowerShellClrReceiverBehavior.NormalizeNullArrayLength;
        if (target.Type == typeof(string)) return PowerShellClrReceiverBehavior.NormalizeNullString;
        if ((memberName.Equals("Count", StringComparison.OrdinalIgnoreCase) ||
             memberName.Equals("Length", StringComparison.OrdinalIgnoreCase)) && resultType == typeof(int))
            return PowerShellClrReceiverBehavior.NormalizeNullCount;
        return PowerShellClrReceiverBehavior.PropagateNull;
    }

    private static bool IsClrArray(Type type)
        => type == typeof(Array) || type.IsArray;

    private static bool TrySelectInvocationBehavior(Target target, bool allowPowerShellRuntimeErrors, out PowerShellClrReceiverBehavior behavior)
    {
        behavior = PowerShellClrReceiverBehavior.None;
        if (target.IsStatic || target.Type.IsValueType || target.IsKnownNonNull) return true;
        if (target.Type == typeof(string) && target.Receiver?.Type.Provenance == PowerShellTypeFactProvenance.Explicit)
        {
            behavior = PowerShellClrReceiverBehavior.NormalizeNullString;
            return true;
        }
        if (allowPowerShellRuntimeErrors)
        {
            behavior = PowerShellClrReceiverBehavior.PowerShellRuntimeException;
            return true;
        }
        return false;
    }

    private static bool IsKnownNonNull(PowerShellBoundExpression expression)
        => expression.ValueState == PowerShellValueState.Known && !expression.Type.ClrType.IsValueType ||
           expression is PowerShellBoundLiteralExpression { Value: not null } or PowerShellBoundArrayExpression ||
           expression is PowerShellBoundClrInvocationExpression { InvocationKind: PowerShellClrInvocationKind.Constructor };

    private static bool IsSupportedMember(MemberInfo member, string? targetFramework)
        => string.IsNullOrWhiteSpace(targetFramework) || PowerShellGeneratedMemberPolicy.IsSupported(member, targetFramework!);

    private static bool IsWritableSupportedMember(MemberInfo member, string? targetFramework)
        => string.IsNullOrWhiteSpace(targetFramework) || PowerShellGeneratedMemberPolicy.IsWritableSupported(member, targetFramework!);

    private static MemberInfo[] GetReadableMembers(Type type, string name, BindingFlags flags, string? targetFramework)
    {
        var declaringTypes = type.IsInterface ? new[] { type }.Concat(type.GetInterfaces()) : new[] { type };
        return declaringTypes
            .SelectMany(candidate => candidate.GetMember(name, MemberTypes.Field | MemberTypes.Property, flags))
            .Distinct()
            .Where(member => IsSupportedMember(member, targetFramework))
            .Where(static member => member switch
            {
                PropertyInfo property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0,
                FieldInfo => true,
                _ => false
            })
            .ToArray();
    }

    private static bool TryGetMemberName(
        ParsedSourceDocument document,
        MemberExpressionAst syntax,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        out string name,
        bool allowWhiteSpace = false)
    {
        if (syntax.Member is StringConstantExpressionAst member && (allowWhiteSpace || !string.IsNullOrWhiteSpace(member.Value)))
        {
            name = member.Value;
            return true;
        }
        diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2613", "Dynamic CLR member names require PowerShell runtime binding.", PowerShellSourceParser.GetSpan(document, syntax.Member.Extent)));
        name = string.Empty;
        return false;
    }

    private static bool TryResolveEnumLiteral(Type enumType, string value, out object resolved)
    {
        try
        {
            var candidate = Enum.Parse(enumType, value, ignoreCase: true);
            if (Enum.IsDefined(enumType, candidate)) { resolved = candidate; return true; }
        }
        catch (ArgumentException) { }
        catch (OverflowException) { }
        resolved = default!;
        return false;
    }

    private static PowerShellBoundExpression? Reject(
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        string code,
        string message,
        SourceSpan span)
    {
        diagnostics.Add(new PowerShellSemanticDiagnostic(code, message, span));
        return null;
    }

    private readonly struct Target
    {
        internal Target(Type type, bool isStatic, PowerShellBoundExpression? receiver, bool isKnownNonNull)
        {
            Type = type;
            IsStatic = isStatic;
            Receiver = receiver;
            IsKnownNonNull = isKnownNonNull;
        }

        internal Type Type { get; }
        internal bool IsStatic { get; }
        internal PowerShellBoundExpression? Receiver { get; }
        internal bool IsKnownNonNull { get; }
    }
}
