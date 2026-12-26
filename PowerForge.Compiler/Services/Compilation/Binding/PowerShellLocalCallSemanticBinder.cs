using System.Management.Automation.Language;

namespace PowerForge;

internal sealed class PowerShellLocalCallParameter
{
    internal PowerShellLocalCallParameter(PowerShellSymbolId symbol, Type type, PowerShellCompilationParameter contract)
    {
        Symbol = symbol;
        Type = type;
        Contract = contract;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal Type Type { get; }
    internal PowerShellCompilationParameter Contract { get; }
}

internal sealed class PowerShellLocalCallSignature
{
    internal PowerShellLocalCallSignature(
        PowerShellSymbolId symbol,
        PowerShellLocalCallParameter[] parameters,
        bool isAdvanced,
        PowerShellCompilationCommandBinding commandBinding,
        Type? declaredReturnType,
        PowerShellBoundHelpMetadata? help,
        PowerShellCompiledRegionLocalCall? closedCollectionFactory = null,
        int pipelineLifecycleParameterIndex = -1,
        bool pipelineLifecycleRequiresNonNullInput = false,
        PowerShellStrictPipelineReduction? strictPipelineReduction = null)
    {
        Symbol = symbol;
        Parameters = parameters;
        IsAdvanced = isAdvanced;
        CommandBinding = commandBinding;
        DeclaredReturnType = declaredReturnType;
        Help = help;
        ClosedCollectionFactory = closedCollectionFactory;
        PipelineLifecycleParameterIndex = pipelineLifecycleParameterIndex;
        PipelineLifecycleRequiresNonNullInput = pipelineLifecycleRequiresNonNullInput;
        StrictPipelineReduction = strictPipelineReduction;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal PowerShellLocalCallParameter[] Parameters { get; }
    internal bool IsAdvanced { get; }
    internal PowerShellCompilationCommandBinding CommandBinding { get; }
    internal Type? DeclaredReturnType { get; private set; }
    internal PowerShellBoundHelpMetadata? Help { get; }
    internal PowerShellCompiledRegionLocalCall? ClosedCollectionFactory { get; }
    internal int PipelineLifecycleParameterIndex { get; }
    internal bool IsPipelineLifecycle => PipelineLifecycleParameterIndex >= 0;
    internal bool IsClosedStringPredicate { get; set; }
    internal bool PipelineLifecycleReturnsCollection { get; private set; }
    internal bool PipelineLifecycleHasOutputLimit { get; set; }
    internal bool PipelineLifecycleStreamsOutput { get; set; }
    internal bool PipelineLifecycleSupportsComposition { get; set; }
    internal bool PipelineLifecycleCompositionMayStopEarly { get; set; }
    internal bool PipelineLifecycleWritesFinallyRecords { get; set; }
    internal bool PipelineLifecycleProvesTotalTransfer { get; set; }
    internal PowerShellStrictPipelineReduction? StrictPipelineReduction { get; }
    internal bool PipelineLifecycleRequiresNonNullInput { get; }
    internal bool ReturnsModuleStateDerived { get; private set; }
    internal PowerShellTypeFact? AnalyzedReturnType { get; private set; }

    internal void SetAnalyzedReturnType(PowerShellTypeFact type)
    {
        AnalyzedReturnType = type;
        DeclaredReturnType = type.ClrType;
    }

    internal bool RefineReturnType(Type type)
    {
        if (DeclaredReturnType is not null) return false;
        DeclaredReturnType = type;
        return true;
    }

    internal void SetPipelineLifecycleReturnsCollection()
    {
        if (IsPipelineLifecycle) PipelineLifecycleReturnsCollection = true;
    }

    internal bool MarkReturnsModuleStateDerived()
    {
        if (ReturnsModuleStateDerived) return false;
        ReturnsModuleStateDerived = true;
        return true;
    }
}

/// <summary>Applies deterministic local-function parameter binding before call-graph analysis.</summary>
internal static class PowerShellLocalCallSemanticBinder
{
    // Only a closed executable can prove the arguments of every local call.
    private static Type[]? InferLiteralArguments(ParsedSourceDocument document, FunctionDefinitionAst function)
    {
        if (document.AuthoredProjection is not null || function.Name.Equals("Invoke", StringComparison.OrdinalIgnoreCase))
            return null;
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body).ToArray();
        if (parameters.Length == 0 || parameters.Any(p => p.Attributes.Count != 0 || p.DefaultValue is not null) ||
            function.Body.ParamBlock?.Attributes.Count > 0 ||
            function.Body.Find(static node => node is AssignmentStatementAst or UnaryExpressionAst or ForEachStatementAst, true) is not null)
            return null;
        Type[]? shape = null;
        foreach (var command in document.SyntaxRoot.FindAll(static node => node is CommandAst, true).Cast<CommandAst>())
        {
            if (!string.Equals(command.GetCommandName(), function.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (command.InvocationOperator != TokenKind.Unknown ||
                command.Parent is not PipelineAst { PipelineElements.Count: 1 }) return null;
            var types = new Type[parameters.Length];
            // Infer only complete positional or complete, exactly named calls.
            // Mixed argument reordering and abbreviations require a full signature.
            var named = command.CommandElements.Count > 1 && command.CommandElements[1] is CommandParameterAst;
            if (command.CommandElements.Count != 1 + types.Length * (named ? 2 : 1)) return null;
            for (var index = 0; index < types.Length; index++)
            {
                var slot = index;
                var offset = index + 1;
                if (named)
                {
                    if (command.CommandElements[2 * index + 1] is not CommandParameterAst { Argument: null } argument)
                        return null;
                    slot = Array.FindIndex(parameters, parameter =>
                        argument.ParameterName.Equals(parameter.Name.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase));
                    if (slot < 0 || types[slot] is not null) return null;
                    offset = 2 * index + 2;
                }
                if (command.CommandElements[offset] is not ConstantExpressionAst { Value: int or string } value)
                    return null;
                types[slot] = value.Value.GetType();
            }
            if (shape is not null && !shape.SequenceEqual(types)) return null;
            shape = types;
        }
        return shape;
    }

    internal static PowerShellLocalCallSignature CreateSignature(
        ParsedSourceDocument document,
        FunctionDefinitionAst function,
        PowerShellSymbolId symbol,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        string semanticProfileId = PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId,
        bool inferLocalArguments = false)
    {
        var inferred = inferLocalArguments ? InferLiteralArguments(document, function) : null;
        var parameters = PowerShellParameterSyntax.GetParameters(function.Body)
            .Select((parameter, index) =>
            {
                var name = parameter.Name.VariablePath.UserPath;
                var span = PowerShellSourceParser.GetSpan(document, parameter.Extent);
                var parameterSymbol = new PowerShellSymbolId(PowerShellSymbolKind.Parameter, document.DocumentId, name, span, function.Name + "/parameter/" + name);
                var type = parameter.StaticType == typeof(System.Management.Automation.SwitchParameter) ? typeof(bool) : parameter.StaticType;
                return new PowerShellLocalCallParameter(parameterSymbol, inferred?[index] ?? type, PowerShellParameterContractBinder.Bind(parameter, targetFramework, capabilities, semanticProfileId));
            })
            .ToArray();
        PowerShellOutputTypeSemanticPolicy.TryResolve(
            function.Body,
            targetFramework,
            capabilities,
            out var outputTypeContract,
            out _,
            out _,
            document.NativeDependencyTypes);
        PowerShellClosedLocalCollectionFactoryPolicy.TryCreate(function, symbol, parameters, out var closedCollectionFactory);
        var declaredReturnType = closedCollectionFactory is null
            ? outputTypeContract.SemanticType
            : typeof(System.Collections.ArrayList);
        if (declaredReturnType == typeof(void)) declaredReturnType = null;
        declaredReturnType ??= InferReturnType(function, parameters);
        var pipelineLifecycleParameterIndex = PowerShellRuntimeFreePipelineLifecyclePolicy.TryGetPipelineParameter(
            function.Body,
            capabilities,
            out var pipelineParameter,
            out _)
            ? Array.FindIndex(parameters, parameter => parameter.Symbol.Name.Equals(
                pipelineParameter.Name.VariablePath.UserPath,
                StringComparison.OrdinalIgnoreCase))
            : -1;
        return new PowerShellLocalCallSignature(
            symbol,
            parameters,
            PowerShellAdvancedFunctionPolicy.IsAdvanced(function),
            PowerShellAdvancedFunctionPolicy.GetBodyBinding(function.Body),
            declaredReturnType,
            PowerShellCommentHelpBinder.Bind(function, symbol),
            closedCollectionFactory,
            pipelineLifecycleParameterIndex,
            pipelineLifecycleParameterIndex >= 0 && PowerShellRuntimeFreePipelineLifecyclePolicy.RequiresNonNullCollection(
                parameters[pipelineLifecycleParameterIndex].Type, capabilities),
            capabilities == PowerShellCompilationCapabilities.TypedExecutable && pipelineLifecycleParameterIndex >= 0
                ? PowerShellStrictPipelineReduction.TryDescribe(function.Body, parameters[pipelineLifecycleParameterIndex])
                : null)
        {
            IsClosedStringPredicate = capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
                declaredReturnType == typeof(bool) && PowerShellStrictStringPredicate.IsClosed(function)
        };
    }

    internal static Type? InferReturnType(
        FunctionDefinitionAst function,
        IReadOnlyList<PowerShellLocalCallParameter> parameters,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature>? functions = null)
    {
        var knownTypes = parameters.ToDictionary(static parameter => parameter.Symbol.Name, static parameter => parameter.Type, StringComparer.OrdinalIgnoreCase);
        foreach (var assignment in function.Body.FindAll(static node => node is AssignmentStatementAst, searchNestedScriptBlocks: false)
                     .OfType<AssignmentStatementAst>().OrderBy(static assignment => assignment.Extent.StartOffset))
        {
            if (PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left) is not { } variable ||
                knownTypes.ContainsKey(variable.VariablePath.UserPath))
                continue;
            var expression = Unwrap(assignment.Right);
            var type = assignment.Left is ConvertExpressionAst typed && typed.StaticType != typeof(object)
                ? typed.StaticType
                : InferExpressionType(expression, knownTypes, functions);
            if (type is not null) knownTypes[variable.VariablePath.UserPath] = type;
        }
        var output = function.Body.EndBlock?.Statements
            .SelectMany(static statement => statement.FindAll(
                static node => node is ReturnStatementAst || node is PipelineAst && node.Parent is NamedBlockAst,
                searchNestedScriptBlocks: false))
            .Select(node => node switch
            {
                ReturnStatementAst { Pipeline: not null } returned => InferExpressionType(Unwrap(returned.Pipeline), knownTypes, functions),
                PipelineAst pipeline => InferExpressionType(Unwrap(pipeline), knownTypes, functions),
                _ => null
            })
            .Where(static type => type is not null && type != typeof(void))
            .Cast<Type>()
            .Distinct()
            .ToArray() ?? Array.Empty<Type>();
        return output.Length == 1 ? output[0] : null;
    }

    internal static bool HasPipelineLifecycleProcessOutput(
        FunctionDefinitionAst function,
        IReadOnlyList<PowerShellLocalCallParameter> parameters,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        PowerShellCommandSemanticResolver? strictResolver = null)
    {
        if (function.Body.ProcessBlock is null) return false;
        var knownTypes = GetLifecycleKnownTypes(function, parameters, functions);
        var output = strictResolver is not null && function.Body.BeginBlock is { } begin
            ? begin.Statements.Concat(function.Body.ProcessBlock.Statements) : function.Body.ProcessBlock.Statements;
        var localFunctionNames = strictResolver is null ? null : functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return EnumeratePipelineLifecycleProcessOutputs(output, includeTry: strictResolver is not null)
            .Any(pipeline =>
            {
                var syntax = Unwrap(pipeline);
                if (strictResolver is not null && syntax is CommandAst command &&
                    PowerShellCommandIslandPolicy.TryGetTargetStreamCommand(command,
                        PowerShellCompilationCapabilities.TypedExecutable, out _, out var message, out var provider, out _,
                        strictResolver, localFunctionNames) &&
                    PowerShellCommandIslandPolicy.IsStrictWriteOutput(PowerShellCompilationCapabilities.TypedExecutable, provider!))
                    syntax = Unwrap(message);
                var type = InferExpressionType(syntax, knownTypes, functions);
                return type is not null ? type != typeof(void) : syntax is BinaryExpressionAst;
            });
    }

    private static IEnumerable<PipelineAst> EnumeratePipelineLifecycleProcessOutputs(
        IEnumerable<StatementAst> statements, bool includeTry)
    {
        foreach (var statement in statements)
        {
            if (statement is PipelineAst pipeline)
            {
                yield return pipeline;
                continue;
            }
            var blocks = statement switch
            {
                IfStatementAst conditional => conditional.Clauses.Select(static clause => clause.Item2)
                    .Concat(conditional.ElseClause is { } alternate ? new[] { alternate } : Array.Empty<StatementBlockAst>()),
                TryStatementAst attempt when includeTry => new[] { attempt.Body }
                    .Concat(attempt.CatchClauses.Select(static clause => clause.Body))
                    .Concat(attempt.Finally is { } cleanup ? new[] { cleanup } : Array.Empty<StatementBlockAst>()),
                _ => Enumerable.Empty<StatementBlockAst>()
            };
            foreach (var block in blocks)
            foreach (var nested in EnumeratePipelineLifecycleProcessOutputs(block.Statements, includeTry))
                yield return nested;
        }
    }

    internal static Type? InferPipelineLifecycleRecordType(FunctionDefinitionAst function,
        PowerShellLocalCallSignature signature, IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions)
    {
        var knownTypes = GetLifecycleKnownTypes(function, signature.Parameters, functions);
        var clauses = new[] { function.Body.BeginBlock, function.Body.ProcessBlock };
        var types = clauses.OfType<NamedBlockAst>()
            .SelectMany(static clause => EnumeratePipelineLifecycleProcessOutputs(clause.Statements, includeTry: true))
            .Select(pipeline => InferExpressionType(Unwrap(pipeline), knownTypes, functions))
            .Where(static type => type is not null && type != typeof(void))
            .Distinct().ToArray();
        return types.Length == 1 ? types[0] : null;
    }

    private static Dictionary<string, Type> GetLifecycleKnownTypes(FunctionDefinitionAst function,
        IReadOnlyList<PowerShellLocalCallParameter> parameters, IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions)
    {
        var knownTypes = parameters.ToDictionary(static parameter => parameter.Symbol.Name,
            static parameter => parameter.Type, StringComparer.OrdinalIgnoreCase);
        foreach (var assignment in function.Body.FindAll(static node => node is AssignmentStatementAst, searchNestedScriptBlocks: false)
                     .OfType<AssignmentStatementAst>().OrderBy(static assignment => assignment.Extent.StartOffset))
        {
            if (PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left) is not { } variable ||
                knownTypes.ContainsKey(variable.VariablePath.UserPath))
                continue;
            var type = assignment.Left is ConvertExpressionAst typed && typed.StaticType != typeof(object)
                ? typed.StaticType
                : InferExpressionType(Unwrap(assignment.Right), knownTypes, functions);
            if (type is not null) knownTypes[variable.VariablePath.UserPath] = type;
        }
        return knownTypes;
    }

    private static Type? InferExpressionType(
        Ast syntax,
        IReadOnlyDictionary<string, Type> knownTypes,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature>? functions = null)
        => syntax switch
        {
            StringConstantExpressionAst => typeof(string),
            ConstantExpressionAst constant => constant.Value?.GetType() ?? typeof(object),
            VariableExpressionAst { Splatted: false } literal when
                literal.VariablePath.UserPath.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                literal.VariablePath.UserPath.Equals("false", StringComparison.OrdinalIgnoreCase) => typeof(bool),
            VariableExpressionAst variable when knownTypes.TryGetValue(variable.VariablePath.UserPath, out var type) => type,
            ConvertExpressionAst conversion when conversion.StaticType != typeof(object) => conversion.StaticType,
            ArrayLiteralAst array => InferArrayType(array.Elements, knownTypes),
            ArrayExpressionAst array => InferCollectedArrayType(array, knownTypes, functions),
            CommandAst command when functions is not null && command.GetCommandName() is { } name &&
                                    functions.TryGetValue(name, out var signature) => signature.DeclaredReturnType,
            _ => syntax is ExpressionAst expression && expression.StaticType != typeof(object) ? expression.StaticType : null
        };

    private static Type? InferCollectedArrayType(ArrayExpressionAst array, IReadOnlyDictionary<string, Type> knownTypes,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature>? functions)
    {
        if (array.SubExpression.Traps is { Count: > 0 }) return null;
        var recordTypes = new List<Type>();
        foreach (var statement in array.SubExpression.Statements)
        {
            if (statement is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                pipeline.PipelineElements[0] is not CommandExpressionAst command)
                return null;
            var type = InferExpressionType(Unwrap(command.Expression), knownTypes, functions);
            // A discarded value adds no record, and System.Void cannot be an array element.
            if (type is null || type == typeof(void)) return null;
            // Collection expressions enumerate each expression's result once. A comma
            // array contributes its elements; an extra unary comma preserves nesting.
            recordTypes.Add(type.IsArray ? type.GetElementType()! : type);
        }
        var distinct = recordTypes.Distinct().ToArray();
        return distinct.Length == 1 ? distinct[0].MakeArrayType() : null;
    }

    private static Type? InferArrayType(IEnumerable<ExpressionAst> elements, IReadOnlyDictionary<string, Type> parameterTypes)
    {
        var types = elements.Select(element => InferExpressionType(Unwrap(element), parameterTypes)).Distinct().ToArray();
        return types.Length == 1 && types[0] is { } type && type != typeof(void) ? type.MakeArrayType() : null;
    }

    private static Ast Unwrap(Ast syntax)
    {
        while (syntax is PipelineAst { PipelineElements.Count: 1 } pipeline)
            syntax = pipeline.PipelineElements[0];
        while (syntax is CommandExpressionAst command) syntax = command.Expression;
        while (syntax is ParenExpressionAst parenthesized) syntax = parenthesized.Pipeline;
        return syntax;
    }

    internal static PowerShellBoundInvocationExpression? Bind(
        ParsedSourceDocument document,
        CommandAst command,
        PowerShellLocalCallSignature signature,
        Func<Ast, Type?, PowerShellBoundExpression?> bindExpression,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellBoundExpression? pipelineInput = null,
        int lifecycleLimit = 0,
        PowerShellBoundExpression? lifecycleStage = null)
    {
        var span = PowerShellSourceParser.GetSpan(document, command.Extent);
        if (signature.IsPipelineLifecycle && pipelineInput is null)
            return Reject(diagnostics, "PSB2920", $"Local function '{signature.Symbol.Name}' has a begin/process/end lifecycle and must be invoked through a bounded typed input pipeline.", span);
        if (command.Redirections.Count != 0)
            return Reject(diagnostics, "PSB2801", "Typed local function calls do not support stream redirection.", span);
        if (signature.Parameters.SelectMany(static parameter => parameter.Contract.Bindings)
            .Any(static binding => !string.IsNullOrWhiteSpace(binding.ParameterSetName)))
            return Reject(diagnostics, "PSB2802", $"Local function '{signature.Symbol.Name}' uses named parameter sets that require PowerShell binding.", span);

        var bound = new Dictionary<int, PowerShellBoundExpression>();
        var authoredOrder = new List<int>();
        if (pipelineInput is not null)
        {
            bound.Add(signature.PipelineLifecycleParameterIndex, pipelineInput);
            authoredOrder.Add(signature.PipelineLifecycleParameterIndex);
        }
        var positionalParameters = GetPositionalParameters(signature);
        var positionalIndex = 0;
        var elements = command.CommandElements.Skip(1).ToArray();
        for (var elementIndex = 0; elementIndex < elements.Length; elementIndex++)
        {
            int parameterIndex;
            Ast argumentSyntax;
            if (elements[elementIndex] is CommandParameterAst named)
            {
                parameterIndex = ResolveParameter(signature, named.ParameterName, targetFramework, diagnostics, PowerShellSourceParser.GetSpan(document, named.Extent));
                if (parameterIndex < 0) return null;
                if (bound.ContainsKey(parameterIndex))
                    return Reject(diagnostics, "PSB2803", $"Local function parameter '-{signature.Parameters[parameterIndex].Contract.Name}' is bound more than once.", PowerShellSourceParser.GetSpan(document, named.Extent));
                if (signature.Parameters[parameterIndex].Contract.IsSwitch && named.Argument is null)
                {
                    bound[parameterIndex] = Literal(span, true, typeof(bool));
                    authoredOrder.Add(parameterIndex);
                    continue;
                }
                if (named.Argument is not null) argumentSyntax = named.Argument;
                else if (elementIndex + 1 < elements.Length && elements[elementIndex + 1] is ExpressionAst expression)
                {
                    argumentSyntax = expression;
                    elementIndex++;
                }
                else return Reject(diagnostics, "PSB2804", $"Local function parameter '-{signature.Parameters[parameterIndex].Contract.Name}' requires a statically typed argument.", PowerShellSourceParser.GetSpan(document, named.Extent));
            }
            else if (elements[elementIndex] is ExpressionAst positional)
            {
                if (pipelineInput is not null)
                    return Reject(diagnostics, "PSB2923",
                        "Runtime-free lifecycle calls currently accept named switch arguments only; positional command binding must precede pipeline binding.",
                        PowerShellSourceParser.GetSpan(document, positional.Extent));
                while (positionalIndex < positionalParameters.Length && bound.ContainsKey(positionalParameters[positionalIndex])) positionalIndex++;
                if (positionalIndex >= positionalParameters.Length)
                {
                    var code = positionalParameters.Length == 0 ? "PSB2805" : "PSB2806";
                    var message = positionalParameters.Length == 0
                        ? $"Local function '{signature.Symbol.Name}' does not expose a parameter that accepts positional arguments."
                        : $"Local function '{signature.Symbol.Name}' received too many positional arguments.";
                    return Reject(diagnostics, code, message, PowerShellSourceParser.GetSpan(document, positional.Extent));
                }
                parameterIndex = positionalParameters[positionalIndex++];
                argumentSyntax = positional;
            }
            else return Reject(diagnostics, "PSB2807", "Typed local calls accept scalar named or positional arguments only.", PowerShellSourceParser.GetSpan(document, elements[elementIndex].Extent));

            var parameter = signature.Parameters[parameterIndex];
            var argument = bindExpression(argumentSyntax, parameter.Type);
            if (argument is null) return null;
            if (argument.Type.ClrType == typeof(object) &&
                capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors))
                argument = new PowerShellBoundUnaryExpression(argument.Span, PowerShellBoundUnaryOperator.NormalizeCommandArgument,
                    argument, new PowerShellTypeFact(typeof(object), PowerShellTypeFactProvenance.CommandContract,
                        "Parameter binding normalizes an empty-output sentinel to null before conversion."));
            if (!PowerShellClrTypeSemantics.CanAssign(parameter.Type, argument.Type.ClrType) &&
                !(argument.ValueState == PowerShellValueState.Null && !parameter.Type.IsValueType))
            {
                if (PowerShellStringificationScopePolicy.RequiresCallerScope(parameter.Type, argument))
                    return Reject(diagnostics, PowerShellStringificationScopePolicy.DiagnosticCode,
                        PowerShellStringificationScopePolicy.DiagnosticMessage, argument.Span);
                if (!capabilities.HasFlag(PowerShellCompilationCapability.PowerShellLanguageConversions))
                    return Reject(diagnostics, "PSB2808", $"Argument for '-{parameter.Contract.Name}' has CLR type '{argument.Type.ClrType.FullName}', not assignable to '{parameter.Type.FullName}'.", argument.Span);
                argument = new PowerShellBoundConversionExpression(
                    argument.Span,
                    new PowerShellTypeFact(
                        parameter.Type,
                        PowerShellTypeFactProvenance.CommandContract,
                        $"PowerShell parameter binding converts the argument for '-{parameter.Contract.Name}' to its declared type."),
                    argument,
                    usePowerShellLanguageRuntime: true);
            }
            bound[parameterIndex] = argument;
            authoredOrder.Add(parameterIndex);
        }

        var stateArgument = bound.Values.FirstOrDefault(PowerShellModuleStateOriginPolicy.IsDerived);
        if (stateArgument is not null)
            return Reject(
                diagnostics,
                "PSB2811",
                $"Local function invocation '{signature.Symbol.Name}' cannot carry a value derived from live Hybrid module state across a call boundary.",
                stateArgument.Span);

        var composition = lifecycleStage is not null;
        var capsLifecycleOutput = capabilities == PowerShellCompilationCapabilities.TypedExecutable && signature.PipelineLifecycleHasOutputLimit;
        var arguments = new PowerShellBoundExpression[signature.Parameters.Length + (capsLifecycleOutput ? 1 : 0) + (composition ? 1 : 0)];
        for (var index = 0; index < signature.Parameters.Length; index++)
        {
            if (bound.TryGetValue(index, out var value)) { arguments[index] = value; continue; }
            var parameter = signature.Parameters[index];
            if (parameter.Contract.IsMandatory)
                return Reject(diagnostics, "PSB2809", $"Mandatory local function parameter '-{parameter.Contract.Name}' was not supplied.", span);
            arguments[index] = DefaultValue(span, parameter.Type);
        }
        if (capsLifecycleOutput)
        {
            arguments[signature.Parameters.Length] = Literal(span, lifecycleLimit, typeof(int));
            authoredOrder.Add(signature.Parameters.Length);
        }
        if (composition)
        {
            arguments[arguments.Length - 1] = lifecycleStage!;
            authoredOrder.Add(arguments.Length - 1);
        }
        var invocationReturnType = signature.ClosedCollectionFactory is not null
            ? typeof(System.Collections.ArrayList)
            : signature.DeclaredReturnType is not null && signature.PipelineLifecycleReturnsCollection
            ? signature.DeclaredReturnType.MakeArrayType()
            : signature.DeclaredReturnType;
        var returnType = signature.AnalyzedReturnType ?? (invocationReturnType is null
            ? PowerShellTypeFact.Unknown
            : new PowerShellTypeFact(invocationReturnType, PowerShellTypeFactProvenance.Explicit, $"Local function '{signature.Symbol.Name}' declares its success-output type."));
        var capturesSuccessOutput = returnType.Provenance == PowerShellTypeFactProvenance.CapturedCommandOutput &&
            command.Parent is PipelineAst { PipelineElements.Count: 1 } pipeline &&
            pipeline.Parent is not (StatementBlockAst or NamedBlockAst or ReturnStatementAst);
        if (returnType.Provenance == PowerShellTypeFactProvenance.CapturedCommandOutput && !capturesSuccessOutput)
            returnType = new PowerShellTypeFact(returnType.UncapturedReturnType ?? typeof(void),
                PowerShellTypeFactProvenance.CommandContract,
                "An unconsumed local command writes to its caller's success stream and passes on its CLR return value.");
        return new PowerShellBoundInvocationExpression(
            span,
            signature.Symbol,
            arguments,
            returnType,
            authoredOrder.ToArray(),
            bound.Keys.Where(index => lifecycleStage is null || index != signature.PipelineLifecycleParameterIndex)
                .Select(index => signature.Parameters[index].Contract.Name).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            signature.ReturnsModuleStateDerived,
            capturesSuccessOutput,
            signature.ClosedCollectionFactory is null
                ? PowerShellLocalCallResultProjection.None
                : PowerShellLocalCallResultProjection.ClosedCollectionFactory,
            signature.ClosedCollectionFactory);
    }

    private static int[] GetPositionalParameters(PowerShellLocalCallSignature signature)
    {
        var explicitlyPositioned = signature.Parameters
            .Select((parameter, index) => new
            {
                Index = index,
                Position = parameter.Contract.Bindings
                    .Where(static binding => binding.Position.HasValue)
                    .Select(static binding => binding.Position!.Value)
                    .DefaultIfEmpty(-1)
                    .Min()
            })
            .Where(static item => item.Position >= 0)
            .OrderBy(static item => item.Position)
            .ThenBy(static item => item.Index)
            .Select(static item => item.Index)
            .ToArray();
        if (explicitlyPositioned.Length > 0)
            return explicitlyPositioned;
        if (!signature.CommandBinding.PositionalBinding)
            return Array.Empty<int>();
        return Enumerable.Range(0, signature.Parameters.Length).ToArray();
    }

    private static int ResolveParameter(
        PowerShellLocalCallSignature signature,
        string name,
        string? targetFramework,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        SourceSpan span)
    {
        var exact = signature.Parameters.Select((parameter, index) => new { parameter, index }).Where(item =>
            item.parameter.Contract.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            item.parameter.Contract.Aliases.Any(alias => alias.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (exact.Length == 1) return exact[0].index;
        var abbreviated = signature.Parameters.Select((parameter, index) => new { parameter, index }).Where(item =>
            item.parameter.Contract.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
            item.parameter.Contract.Aliases.Any(alias => alias.StartsWith(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        var common = PowerShellCommonParameterPolicy.GetStandard(signature.IsAdvanced, targetFramework);
        var commonMatches = common.Count(parameter => parameter.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) || parameter.Alias.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        if (abbreviated.Length == 1 && commonMatches == 0) return abbreviated[0].index;
        diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2810", abbreviated.Length == 0 && commonMatches == 0
            ? $"Local function '{signature.Symbol.Name}' has no parameter matching '-{name}'."
            : $"Local function parameter abbreviation '-{name}' is ambiguous or names an unsupported common parameter.", span));
        return -1;
    }

    private static PowerShellBoundExpression DefaultValue(SourceSpan span, Type type)
        => Literal(span, type.IsValueType ? Activator.CreateInstance(type) : type == typeof(string) ? string.Empty : null, type);

    private static PowerShellBoundExpression Literal(SourceSpan span, object? value, Type type)
        => new PowerShellBoundLiteralExpression(span, value, new PowerShellTypeFact(type, PowerShellTypeFactProvenance.Literal, "The local-call binder materializes one omitted or switch argument placeholder."), value is null ? PowerShellValueState.Null : PowerShellValueState.Known);

    private static PowerShellBoundInvocationExpression? Reject(ICollection<PowerShellSemanticDiagnostic> diagnostics, string code, string message, SourceSpan span)
    {
        diagnostics.Add(new PowerShellSemanticDiagnostic(code, message, span));
        return null;
    }
}
