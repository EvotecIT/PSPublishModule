using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class PowerShellSemanticBinder
{
    private static bool EmitsExpressionValue(PowerShellBoundExpression? expression)
        => expression is not null && expression.Type.ClrType != typeof(void) &&
           (expression is not PowerShellBoundMutationExpression mutation || mutation.UsesNativeInvocation);

    private PowerShellBoundStatement? BindStatement(
        ParsedSourceDocument document,
        StatementAst statement,
        IReadOnlyDictionary<string, PowerShellSemanticSymbolBinding> symbols,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        bool isTerminal,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        bool allowNonTerminalSuccessOutput = false,
        Type? nonTerminalSuccessOutputType = null,
        StrictStreamingBinding? strictStreaming = null)
    {
        allowNonTerminalSuccessOutput |= capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding);
        // The native function declaration installs the type before invoking CLR clauses.
        if (statement is TypeDefinitionAst definition &&
            definition.Parent is NamedBlockAst { Parent: ScriptBlockAst { Parent: FunctionDefinitionAst owner } } &&
            PowerShellHostedLocalTypePolicy.FindDeclarations(owner).Contains(definition) &&
            PowerShellHostedLocalTypePolicy.IsQualified(document, targetFramework, capabilities))
            return new PowerShellBoundStatementErrorBoundary(
                new PowerShellBoundBlock(PowerShellSourceParser.GetSpan(document, statement.Extent), Array.Empty<PowerShellBoundStatement>()),
                document.Path, PowerShellNativeFunctionBindingPolicy.SourceLines(document, PowerShellSourceParser.GetSpan(document, statement.Extent)));
        PowerShellSemanticSymbolBinding? assignedSymbol = null;
        if (statement is AssignmentStatementAst authoredAssignment &&
            PowerShellAssignmentTargetPolicy.FindDirectVariable(authoredAssignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) is { } assignedVariable)
            symbols.TryGetValue(assignedVariable.VariablePath.UserPath, out assignedSymbol);
        var priorValueState = assignedSymbol?.ValueState;
        var bound = statement is FunctionDefinitionAst nested && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)
            ? BindNativeFunctionDeclaration(document, nested, functions, diagnostics)
            : BindStatementCore(document, statement, symbols, functions, diagnostics, isTerminal,
                targetFramework, capabilities, allowNonTerminalSuccessOutput, nonTerminalSuccessOutputType, strictStreaming);
        if (bound is null) return null;
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            statement is AssignmentStatementAst consoleAssignment &&
            UnwrapExpression(consoleAssignment.Right) is CommandAst consoleCommand &&
            PowerShellRuntimeStateCommandSemanticBinder.TryGetConsoleErrorRoute(consoleCommand, out var catchesConsoleError) &&
            !catchesConsoleError &&
            PowerShellSemanticAnalyzer.EnumerateDirectExpressions(bound).SelectMany(PowerShellSemanticAnalyzer.EnumerateExpressions)
                .Any(static expression => expression is PowerShellBoundRuntimeStateExpression
                    { Kind: PowerShellRuntimeStateIntrinsicKind.PlainConsoleInput }))
        {
            assignedSymbol?.ForgetValueState();
            return new PowerShellBoundStatementErrorBoundary(new PowerShellBoundBlock(bound.Span, new[] { bound }),
                document.Path, string.Empty, runtimeFree: true);
        }
        // Native pipeline compilation owns its error and status route, including
        // direct returned records. Routing an escaping pipeline error again would
        // append it twice to the native function's ErrorVariable.
        if (PowerShellCommandRegionSemanticBinder.OwnsNativeStatementErrors(bound)) return bound;
        var nativeSuccessStatus = capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)
            ? PowerShellNativeStatementStatusPolicy.OnCompletion(statement, bound,
                _semanticProfile.Family == PowerShellCompilationSemanticHostFamily.WindowsPowerShell51)
            : null;
        var nativeSequencePoint = capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
            statement is AssignmentStatementAst or PipelineAst or BreakStatementAst or ContinueStatementAst or ReturnStatementAst or ThrowStatementAst or ExitStatementAst;
        if (!nativeSequencePoint && !nativeSuccessStatus.HasValue && !bound.Capabilities.HasFlag(PowerShellRequiredCapability.PowerShellStatementErrors) &&
            !(bound is PowerShellBoundThrowStatement && capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors))) return bound;
        // A failed RHS leaves the previous slot intact. A successful constructor's
        // non-null fact cannot override a possible null value on the error edge.
        if (bound is PowerShellBoundAssignmentStatement && assignedSymbol is not null &&
            !assignedSymbol.Type.ClrType.IsValueType && assignedSymbol.ValueState != priorValueState)
            assignedSymbol.ForgetValueState();
        var sourceText = capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)
            ? PowerShellSourceParser.GetSourceLines(document, PowerShellSourceParser.GetSpan(document, statement.Extent))
            : string.Join("\n", document.Text.Replace("\r\n", "\n").Split('\n').Skip(statement.Extent.StartLineNumber - 1)
                .Take(statement.Extent.EndLineNumber - statement.Extent.StartLineNumber + 1));
        if (bound is PowerShellBoundThrowStatement thrown)
            bound = new PowerShellBoundThrowStatement(thrown.Span, thrown.Expression, true, document.Path, sourceText);
        return new PowerShellBoundStatementErrorBoundary(new PowerShellBoundBlock(bound.Span, new[] { bound }), document.Path, sourceText,
            nativeSuccessStatus, nativeSequencePoint);
    }

    private PowerShellBoundStatement? BindStatementCore(
        ParsedSourceDocument document,
        StatementAst statement,
        IReadOnlyDictionary<string, PowerShellSemanticSymbolBinding> symbols,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        bool isTerminal,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        bool allowNonTerminalSuccessOutput = false,
        Type? nonTerminalSuccessOutputType = null,
        StrictStreamingBinding? strictStreaming = null)
    {
        var closedCollectionFactoryAssignment = IsClosedCollectionFactoryAssignment(statement, functions);
        if (!closedCollectionFactoryAssignment &&
            PowerShellCommandRegionSemanticBinder.TryBindNativePipeline(document, statement, _commandResolver,
            functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), capabilities, out var nativeRegion))
            return nativeRegion;
        if (statement is AssignmentStatementAst assignment)
        {
            if (TryBindStableScalarVectorCapture(document, assignment, symbols, functions, diagnostics,
                    targetFramework, capabilities, out var stableVectorCapture))
                return stableVectorCapture;
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                UnwrapExpression(assignment.Right) is ArrayExpressionAst { SubExpression: { } collectedStatements } collectedArray &&
                collectedStatements.FindAll(static node => node is ForEachStatementAst or TryStatementAst, searchNestedScriptBlocks: false).Any())
                return BindOutputCapture(document, assignment, symbols, functions, diagnostics, targetFramework,
                    capabilities, collectedArray);
            if (assignment.Right is IfStatementAst or ForStatementAst or ForEachStatementAst or WhileStatementAst or DoWhileStatementAst or DoUntilStatementAst)
                return BindOutputCapture(document, assignment, symbols, functions, diagnostics, targetFramework, capabilities);
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) && assignment.Right is SwitchStatementAst or TryStatementAst)
                return BindOutputCapture(document, assignment, symbols, functions, diagnostics, targetFramework, capabilities);
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                assignment.Operator == TokenKind.Equals && NativeTupleVariables(assignment.Left) is { } tuple)
            {
                if (assignment.Right is PipelineAst tuplePipeline && tuplePipeline.GetPureExpression() is null)
                    return BindOutputCapture(document, assignment, symbols, functions, diagnostics, targetFramework, capabilities);
                var value = BindExpression(document, assignment.Right, symbols, functions, diagnostics,
                    targetFramework: targetFramework, capabilities: capabilities);
                if (value is null || value.Type.ClrType == typeof(void)) return null;
                return new PowerShellBoundNativeAssignmentStatement(
                    PowerShellSourceParser.GetSpan(document, assignment.Extent), tuple[0], value,
                    PowerShellBoundMutationOperator.Assign,
                    new PowerShellNativeAssignmentTarget(assignment.Left.Extent.Text, document.Path, document.Text,
                        PowerShellSourceParser.GetSpan(document, assignment.Left.Extent),
                        assignment.Left.Extent.StartOffset, assignment.Left.Extent.EndOffset,
                        WrittenVariables: tuple));
            }
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                NativeStaticAssignmentReceiver(assignment.Left, targetFramework,
                    document.NativeDependencyTypes, capabilities, assignment.Right) is { } staticReceiver)
                return BindNativeStaticAssignment(document, assignment, staticReceiver, symbols, functions,
                    diagnostics, targetFramework, capabilities);
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                NativeAssignmentReceiver(assignment.Left) is { } receiver &&
                PowerShellMutationSemanticBinder.GetAssignmentOperator(assignment.Operator) is { } memberOperation)
            {
                var memberValue = BindExpression(document, assignment.Right, symbols, functions, diagnostics,
                    targetFramework: targetFramework, capabilities: capabilities);
                if (memberValue is null || memberValue.Type.ClrType == typeof(void)) return null;
                return new PowerShellBoundNativeAssignmentStatement(
                    PowerShellSourceParser.GetSpan(document, assignment.Extent), receiver.VariablePath.UserPath,
                    memberValue, memberOperation, new PowerShellNativeAssignmentTarget(assignment.Left.Extent.Text,
                        document.Path, document.Text, PowerShellSourceParser.GetSpan(document, assignment.Left.Extent),
                        assignment.Left.Extent.StartOffset, assignment.Left.Extent.EndOffset,
                        MutatesReceiver: true, ReadVariables: assignment.Left.FindAll(static node => node is VariableExpressionAst, false)
                            .Cast<VariableExpressionAst>().Select(static variable => variable.VariablePath.UserPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
            }
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                closedCollectionFactoryAssignment &&
                assignment.Operator == TokenKind.Equals &&
                assignment.Left is VariableExpressionAst { VariablePath.IsUnqualified: true } factoryTarget &&
                !PowerShellAssignmentTargetPolicy.IsAutomaticVariable(factoryTarget.VariablePath.UserPath))
            {
                var factoryValue = BindExpression(
                    document,
                    assignment.Right,
                    symbols,
                    functions,
                    diagnostics,
                    targetFramework: targetFramework,
                    capabilities: capabilities & ~PowerShellCompilationCapability.NativeFunctionBinding);
                if (factoryValue is not PowerShellBoundInvocationExpression
                    {
                        ResultProjection: PowerShellLocalCallResultProjection.ClosedCollectionFactory,
                        ClosedCollectionFactory: not null
                    } factoryInvocation ||
                    factoryInvocation.Type.ClrType != typeof(System.Collections.ArrayList))
                    return null;
                return new PowerShellBoundNativeAssignmentStatement(
                    PowerShellSourceParser.GetSpan(document, assignment.Extent),
                    factoryTarget.VariablePath.UserPath,
                    factoryInvocation,
                    PowerShellBoundMutationOperator.Assign,
                    new PowerShellNativeAssignmentTarget(
                        assignment.Left.Extent.Text,
                        document.Path,
                        document.Text,
                        PowerShellSourceParser.GetSpan(document, assignment.Left.Extent),
                        assignment.Left.Extent.StartOffset,
                        assignment.Left.Extent.EndOffset),
                    closesNativeLocalCallBinding: true);
            }
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                !closedCollectionFactoryAssignment &&
                PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) is { } nativeVariable)
            {
                Type? nativeContext = null;
                if (symbols.TryGetValue(nativeVariable.VariablePath.UserPath, out var nativeTarget) &&
                    PowerShellClosedValueAlternativePolicy.TryGetAssignmentType(nativeTarget.Type, assignment, out var alternativeType))
                    nativeContext = alternativeType;
                if ((assignment.Left is VariableExpressionAst || nativeContext is not null) &&
                    PowerShellMutationSemanticBinder.GetAssignmentOperator(assignment.Operator) is { } nativeOperation)
                {
                    var nativeValue = BindExpression(document, assignment.Right, symbols, functions, diagnostics,
                        contextualType: nativeContext, targetFramework: targetFramework, capabilities: capabilities);
                    if (nativeValue is null || nativeValue.Type.ClrType == typeof(void)) return null;
                    return new PowerShellBoundNativeAssignmentStatement(
                        PowerShellSourceParser.GetSpan(document, assignment.Extent), nativeVariable.VariablePath.UserPath,
                        nativeValue, nativeOperation, new PowerShellNativeAssignmentTarget(assignment.Left.Extent.Text, document.Path,
                            document.Text, PowerShellSourceParser.GetSpan(document, assignment.Left.Extent),
                            assignment.Left.Extent.StartOffset, assignment.Left.Extent.EndOffset));
                }
                var nativeMutation = BindExpression(document, assignment, symbols, functions, diagnostics,
                    targetFramework: targetFramework, capabilities: capabilities);
                return nativeMutation is null ? null : new PowerShellBoundExpressionStatement(
                    PowerShellSourceParser.GetSpan(document, assignment.Extent), nativeMutation, emitsOutput: false);
            }
            if (PowerShellRuntimeStateIntrinsicPolicy.TryGetModuleVariableAssignmentName(
                    assignment,
                    capabilities,
                    out var moduleVariableName))
            {
                var moduleValue = BindExpression(
                    document,
                    assignment.Right,
                    symbols,
                    functions,
                    diagnostics,
                    targetFramework: targetFramework,
                    capabilities: capabilities);
                if (moduleValue is null) return null;
                if (moduleValue.Type.ClrType == typeof(void))
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic(
                        PowerShellCompilationFeatureIds.RuntimeScope,
                        $"Assignment to live module variable '$script:{moduleVariableName}' requires a value-producing typed expression.",
                        PowerShellSourceParser.GetSpan(document, assignment.Right.Extent)));
                    return null;
                }
                return new PowerShellBoundModuleVariableAssignmentStatement(
                    PowerShellSourceParser.GetSpan(document, assignment.Extent),
                    moduleVariableName,
                    moduleValue);
            }
            if (PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) is { } scopedTarget &&
                IsRuntimeOwnedScope(scopedTarget.VariablePath.UserPath) &&
                !(_runtimeFreeModule is not null && symbols.TryGetValue(scopedTarget.VariablePath.UserPath, out var ownedTarget) &&
                    ownedTarget.Symbol.Kind == PowerShellSymbolKind.ModuleState))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic(
                    PowerShellCompilationFeatureIds.RuntimeScope,
                    $"Assignment to runtime-owned scope '${scopedTarget.VariablePath.UserPath}' is outside the bounded runtime-state contract.",
                    PowerShellSourceParser.GetSpan(document, assignment.Extent)));
                return null;
            }
            if (PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) is { } automatic &&
                PowerShellAssignmentTargetPolicy.IsReadOnlyAutomaticVariable(automatic.VariablePath.UserPath))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic(
                    PowerShellCompilationFeatureIds.AutomaticVariableAssignment,
                    $"Assignment to read-only automatic variable '${automatic.VariablePath.UserPath}' cannot be preserved by a typed artifact.",
                    PowerShellSourceParser.GetSpan(document, assignment.Extent)));
                return null;
            }
            if (PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left, capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) is { } discarded &&
                discarded.VariablePath.UserPath.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                if (assignment.Operator.ToString() != "Equals")
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2405", "The $null discard target supports simple '=' assignment only.", PowerShellSourceParser.GetSpan(document, assignment.Extent)));
                    return null;
                }
                var discardedValue = BindExpression(document, assignment.Right, symbols, functions, diagnostics, targetFramework: targetFramework, capabilities: capabilities);
                return discardedValue is null
                    ? null
                    : new PowerShellBoundExpressionStatement(
                        PowerShellSourceParser.GetSpan(document, assignment.Extent), discardedValue,
                        emitsOutput: false, discardsSuccessOutput: true);
            }
            if (assignment.Left is IndexExpressionAst index)
            {
                return PowerShellDictionarySemanticBinder.BindAssignment(
                    document,
                    assignment,
                    index,
                    (item, itemType) => BindExpression(document, item, symbols, functions, diagnostics, itemType, targetFramework, capabilities),
                    capabilities,
                    diagnostics);
            }
            if (assignment.Left is MemberExpressionAst member)
            {
                return PowerShellClrMemberSemanticBinder.BindAssignment(
                    document,
                    assignment,
                    member,
                    (item, itemType) => BindExpression(document, item, symbols, functions, diagnostics, itemType, targetFramework, capabilities),
                    targetFramework,
                    capabilities,
                    diagnostics);
            }
            var assignmentCapabilities = closedCollectionFactoryAssignment
                ? capabilities & ~PowerShellCompilationCapability.NativeFunctionBinding
                : capabilities;
            var mutation = PowerShellMutationSemanticBinder.BindAssignment(
                document,
                assignment,
                symbols,
                (item, itemType) => BindExpression(document, item, symbols, functions, diagnostics, itemType, targetFramework, assignmentCapabilities),
                diagnostics,
                assignmentCapabilities,
                _semanticProfile.ProfileId);
            return mutation is null
                ? null
                : new PowerShellBoundAssignmentStatement(
                    mutation.Span,
                    mutation.Target,
                    mutation.Value!,
                    mutation.Operation,
                    mutation.NormalizeNullString,
                    mutation.IntegralSemantics, mutation.PreserveStatementErrors);
        }
        if (statement is ExitStatementAst exitStatement &&
            (capabilities == PowerShellCompilationCapabilities.TypedExecutable ||
             capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)))
        {
            var runtimeFree = capabilities == PowerShellCompilationCapabilities.TypedExecutable;
            var span = PowerShellSourceParser.GetSpan(document, exitStatement.Extent);
            var expression = exitStatement.Pipeline is null ? null : BindExpression(document, exitStatement.Pipeline,
                symbols, functions, diagnostics, targetFramework: targetFramework, capabilities: capabilities);
            if (runtimeFree && expression is not null && expression.Type.ClrType != typeof(int))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2317",
                    "Strict executable exit requires an omitted status or an Int32 expression.", span));
                return null;
            }
            return exitStatement.Pipeline is null || expression is not null
                ? new PowerShellBoundExitStatement(span, expression, runtimeFree)
                : null;
        }
        if (statement is ReturnStatementAst returnStatement)
        {
            var expression = returnStatement.Pipeline is null
                ? null
                : BindExpression(document, returnStatement.Pipeline, symbols, functions, diagnostics, targetFramework: targetFramework, capabilities: capabilities);
            return returnStatement.Pipeline is null || expression is not null
                ? new PowerShellBoundReturnStatement(
                    PowerShellSourceParser.GetSpan(document, returnStatement.Extent),
                    expression,
                    EmitsExpressionValue(expression))
                : null;
        }
        if (statement is IfStatementAst ifStatement)
            return BindIfStatement(document, ifStatement, symbols, functions, diagnostics, targetFramework, capabilities,
                allowNonTerminalSuccessOutput, nonTerminalSuccessOutputType, strictStreaming);
        if (statement is WhileStatementAst whileStatement)
            return BindWhileStatement(document, whileStatement, PowerShellBoundLoopKind.While, symbols, functions, diagnostics,
                targetFramework, capabilities, strictStreaming);
        if (statement is DoWhileStatementAst doWhileStatement)
            return BindWhileStatement(document, doWhileStatement, PowerShellBoundLoopKind.DoWhile, symbols, functions, diagnostics,
                targetFramework, capabilities, strictStreaming);
        if (statement is DoUntilStatementAst doUntilStatement)
            return BindWhileStatement(document, doUntilStatement, PowerShellBoundLoopKind.DoUntil, symbols, functions, diagnostics,
                targetFramework, capabilities, strictStreaming);
        if (statement is ForStatementAst forStatement)
            return BindForStatement(document, forStatement, symbols, functions, diagnostics, targetFramework, capabilities, strictStreaming);
        if (statement is ForEachStatementAst forEachStatement)
            return BindForEachStatement(document, forEachStatement, symbols, functions, diagnostics, targetFramework, capabilities, strictStreaming);
        if (statement is SwitchStatementAst switchStatement)
            return BindSwitchStatement(document, switchStatement, symbols, functions, diagnostics, targetFramework, capabilities, strictStreaming);
        if (statement is ThrowStatementAst throwStatement)
        {
            if (throwStatement.IsRethrow)
            {
                if (!PowerShellControlFlowBindingPolicy.HasAncestor<CatchClauseAst>(throwStatement))
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2307", "A bare typed rethrow is valid only inside a catch clause.", PowerShellSourceParser.GetSpan(document, throwStatement.Extent)));
                    return null;
                }
                return new PowerShellBoundThrowStatement(PowerShellSourceParser.GetSpan(document, statement.Extent), null);
            }
            if (throwStatement.Pipeline is null)
            {
                if (!capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding)) return null;
                var throwSpan = PowerShellSourceParser.GetSpan(document, statement.Extent);
                return new PowerShellBoundThrowStatement(throwSpan, new PowerShellBoundLiteralExpression(throwSpan, null,
                    LiteralType(typeof(object), "A bare non-rethrow passes null to native exception conversion."), PowerShellValueState.Null));
            }
            var expression = BindExpression(document, throwStatement.Pipeline, symbols, functions, diagnostics, targetFramework: targetFramework, capabilities: capabilities);
            if (expression is null) return null;
            if (capabilities == PowerShellCompilationCapabilities.TypedExecutable && expression.Type.ClrType == typeof(string) &&
                PowerShellStrictCatchObservation.HasContainingUntypedCatch(throwStatement))
            {
                var span = PowerShellSourceParser.GetSpan(document, statement.Extent);
                var line = new PowerShellBoundLiteralExpression(span, PowerShellStrictCatchObservation.GetAuthoredLine(document, statement.Extent),
                    LiteralType(typeof(int), "Source line of the throw statement."), PowerShellValueState.Known);
                expression = new PowerShellBoundClrInvocationExpression(span, typeof(Generated.Runtime.PowerShellScriptCommandError),
                    nameof(Generated.Runtime.PowerShellScriptCommandError.FromMessage), PowerShellClrInvocationKind.StaticMethod,
                    null, PowerShellClrReceiverBehavior.None, new[] { expression, line }, new[] { typeof(string), typeof(int) },
                    StrictPipelineType(typeof(Exception)));
            }
            if (!typeof(Exception).IsAssignableFrom(expression.Type.ClrType) &&
                !capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2308", $"Typed throw requires a CLR exception expression; resolved type was '{expression.Type.ClrType.FullName}'.", expression.Span));
                return null;
            }
            return new PowerShellBoundThrowStatement(PowerShellSourceParser.GetSpan(document, statement.Extent), expression);
        }
        if (statement is TryStatementAst tryStatement)
        {
            if (tryStatement.Finally is not null && PowerShellControlFlowBindingPolicy.HasTransferLeavingFinally(tryStatement.Finally))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2309", "Typed finally blocks cannot alter enclosing return, break, or continue control flow.", PowerShellSourceParser.GetSpan(document, tryStatement.Finally.Extent)));
                return null;
            }
            var baselineSymbols = CloneSymbols(symbols);
            var trySymbols = CloneSymbols(baselineSymbols);
            var body = BindBlock(document, tryStatement.Body, trySymbols, functions, diagnostics, targetFramework, capabilities,
                terminalOutputReturns: isTerminal, strictStreaming: strictStreaming);
            if (body is null) return null;
            var catches = new List<PowerShellBoundCatchClause>();
            var pathSymbols = new List<IReadOnlyDictionary<string, PowerShellSemanticSymbolBinding>> { trySymbols };
            foreach (var clause in tryStatement.CatchClauses)
            {
                var types = new List<Type>();
                foreach (var constraint in clause.CatchTypes)
                {
                    var type = constraint.TypeName.GetReflectionType();
                    var supportedPowerShellException = type is not null &&
                                                               (type == typeof(System.Management.Automation.RuntimeException) ||
                                                                type == typeof(System.Management.Automation.PSInvalidCastException) ||
                                                                type == typeof(System.Management.Automation.SessionStateUnauthorizedAccessException)) &&
                                                               capabilities.HasFlag(PowerShellCompilationCapability.PowerShellObjects);
                    if (type is null || !typeof(Exception).IsAssignableFrom(type) ||
                        !supportedPowerShellException && !PowerShellGeneratedTypePolicy.IsSupported(type, targetFramework))
                    {
                        diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2310", $"Typed catch '{constraint.TypeName.FullName}' is outside the generated project reference set.", PowerShellSourceParser.GetSpan(document, constraint.Extent)));
                        return null;
                    }
                    types.Add(type);
                }
                var catchSymbols = CloneSymbols(baselineSymbols);
                ForgetTryMutationsOnCatchEntry(catchSymbols, tryStatement.Body);
                var catchBody = BindBlock(document, clause.Body, catchSymbols, functions, diagnostics, targetFramework, capabilities,
                    terminalOutputReturns: isTerminal, strictStreaming: strictStreaming);
                if (catchBody is null) return null;
                catches.Add(new PowerShellBoundCatchClause(types.ToArray(), catchBody));
                pathSymbols.Add(catchSymbols);
            }
            var catchAll = catches.FindIndex(static clause => clause.ExceptionTypes.Length == 0);
            if (catchAll >= 0 && catchAll != catches.Count - 1)
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2311", "A catch-all clause must follow all typed catches on the conservative typed path.", PowerShellSourceParser.GetSpan(document, tryStatement.CatchClauses[catchAll].Extent)));
                return null;
            }
            var flattened = catches.SelectMany((clause, clauseIndex) =>
                clause.ExceptionTypes.Select(type => new { ClauseIndex = clauseIndex, Type = type })).ToArray();
            for (var index = 0; index < flattened.Length; index++)
            {
                if (flattened.Take(index).Any(previous => previous.Type.IsAssignableFrom(flattened[index].Type)))
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2312", $"Typed catch '{flattened[index].Type.FullName}' is unreachable after a broader earlier catch.", PowerShellSourceParser.GetSpan(document, tryStatement.CatchClauses[flattened[index].ClauseIndex].Extent)));
                    return null;
                }
            }
            var joinedSymbols = CloneSymbols(baselineSymbols);
            MergeSymbolValueStates(joinedSymbols, pathSymbols.ToArray());
            PowerShellBoundBlock? finallyBlock = null;
            if (tryStatement.Finally is not null)
            {
                finallyBlock = BindBlock(document, tryStatement.Finally, joinedSymbols, functions, diagnostics, targetFramework, capabilities,
                    strictStreaming: strictStreaming);
                if (finallyBlock is null) return null;
            }
            MergeSymbolValueStates(symbols, joinedSymbols);
            return new PowerShellBoundTryStatement(PowerShellSourceParser.GetSpan(document, statement.Extent), body, catches.ToArray(), finallyBlock,
                finallyBlock is not null && PowerShellLoopInterruptContract.IsAvailable(capabilities));
        }
        if (statement is BreakStatementAst { Label: null } breakStatement && PowerShellControlFlowBindingPolicy.HasBreakableAncestor(breakStatement))
            return new PowerShellBoundBreakStatement(PowerShellSourceParser.GetSpan(document, statement.Extent),
                capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                PowerShellControlFlowBindingPolicy.FindLocalLoop(breakStatement) is { } breakLoop
                    ? PowerShellSourceParser.GetSpan(document, breakLoop.Extent) : null);
        if (statement is ContinueStatementAst { Label: null } continueStatement && PowerShellControlFlowBindingPolicy.HasContinuableAncestor(continueStatement))
            return new PowerShellBoundContinueStatement(PowerShellSourceParser.GetSpan(document, statement.Extent),
                capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                PowerShellControlFlowBindingPolicy.FindLocalLoop(continueStatement) is { } continueLoop
                    ? PowerShellSourceParser.GetSpan(document, continueLoop.Extent) : null);
        if (statement is BreakStatementAst labeledBreak && labeledBreak.Label is not null)
        {
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                PowerShellControlFlowBindingPolicy.FindLocalLabeledLoop(labeledBreak, labeledBreak.Label) is { } targetLoop)
                return new PowerShellBoundBreakStatement(PowerShellSourceParser.GetSpan(document, labeledBreak.Extent),
                    PowerShellSourceParser.GetSpan(document, targetLoop.Extent));
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                !PowerShellControlFlowBindingPolicy.HasBreakableAncestor(labeledBreak) &&
                BindExpression(document, labeledBreak.Label, symbols, functions, diagnostics,
                    targetFramework: targetFramework, capabilities: capabilities) is { } callerLabel)
                return new PowerShellBoundBreakStatement(PowerShellSourceParser.GetSpan(document, labeledBreak.Extent),
                    transferToCaller: true, callerLabel: callerLabel);
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSB2313",
                "Labeled break requires a literal label resolving to one enclosing native loop in the same authored body.",
                PowerShellSourceParser.GetSpan(document, labeledBreak.Extent)));
            return null;
        }
        if (statement is BreakStatementAst invalidBreak)
        {
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
                return new PowerShellBoundBreakStatement(PowerShellSourceParser.GetSpan(document, invalidBreak.Extent), transferToCaller: true);
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSB2314",
                "break must be inside a supported loop or scalar switch.",
                PowerShellSourceParser.GetSpan(document, invalidBreak.Extent)));
            return null;
        }
        if (statement is ContinueStatementAst labeledContinue && labeledContinue.Label is not null)
        {
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                PowerShellControlFlowBindingPolicy.FindLocalLabeledLoop(labeledContinue, labeledContinue.Label) is { } targetLoop)
                return new PowerShellBoundContinueStatement(PowerShellSourceParser.GetSpan(document, labeledContinue.Extent),
                    PowerShellSourceParser.GetSpan(document, targetLoop.Extent));
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                !PowerShellControlFlowBindingPolicy.HasContinuableAncestor(labeledContinue) &&
                BindExpression(document, labeledContinue.Label, symbols, functions, diagnostics,
                    targetFramework: targetFramework, capabilities: capabilities) is { } callerLabel)
                return new PowerShellBoundContinueStatement(PowerShellSourceParser.GetSpan(document, labeledContinue.Extent),
                    transferToCaller: true, callerLabel: callerLabel);
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSB2315",
                "Labeled continue requires a literal label resolving to one enclosing native loop in the same authored body.",
                PowerShellSourceParser.GetSpan(document, labeledContinue.Extent)));
            return null;
        }
        if (statement is ContinueStatementAst invalidContinue)
        {
            if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
                return new PowerShellBoundContinueStatement(PowerShellSourceParser.GetSpan(document, invalidContinue.Extent), transferToCaller: true);
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSB2316",
                "continue must be inside a supported loop.",
                PowerShellSourceParser.GetSpan(document, invalidContinue.Extent)));
            return null;
        }
        if (capabilities == PowerShellCompilationCapabilities.HybridModule && statement is DataStatementAst data)
            return PowerShellCommandRegionSemanticBinder.BindNativeData(document, data, _commandResolver,
                functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), capabilities);
        if (TryBindStatementDiscard(document, statement, symbols, functions, diagnostics, targetFramework, capabilities, out var discard))
            return discard;
        if (statement is PipelineAst { PipelineElements.Count: 1 } streamPipeline &&
            streamPipeline.PipelineElements[0] is CommandAst streamCommand &&
            PowerShellCommandIslandPolicy.TryGetTargetStreamCommand(
                streamCommand,
                capabilities,
                out var streamKind,
                out var messageSyntax,
                out var streamProvider,
                out var outputBinding,
                _commandResolver,
                functions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)))
        {
            var namedNoEnumerate = outputBinding == PowerShellOutputBindingKind.NoEnumerate;
            if (outputBinding == PowerShellOutputBindingKind.PositionalNoEnumerate)
                outputBinding = _semanticProfile.Family == PowerShellCompilationSemanticHostFamily.PowerShell7
                    ? PowerShellOutputBindingKind.PositionalNoEnumeratePowerShell7
                    : PowerShellOutputBindingKind.NoEnumerate;
            var strictOutput = PowerShellCommandIslandPolicy.IsStrictWriteOutput(capabilities, streamProvider!);
            var expectedType = strictOutput ? InferPipelineInputType(messageSyntax, symbols) :
                streamKind == PowerShellStreamCommandKind.Success ? null : typeof(string);
            var message = BindExpression(document, messageSyntax, symbols, functions, diagnostics, expectedType, targetFramework, capabilities);
            if (strictOutput && message is not null)
            {
                if (!IsStableOutputType(message.Type.ClrType) &&
                    message.ValueState != PowerShellValueState.Null &&
                    message is not PowerShellBoundArrayExpression { Elements.Length: 0 })
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2948",
                        "Strict Write-Output requires a stable scalar, an explicit null, or a one-dimensional stable-scalar array.", message.Span));
                    return null;
                }
                return StrictSuccessOutput(message);
            }
            if (message is not null && namedNoEnumerate &&
                _semanticProfile.Family == PowerShellCompilationSemanticHostFamily.WindowsPowerShell51 &&
                !PowerShellStableScalarTypePolicy.IsSupported(message.Type))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2940",
                    "Windows PowerShell named Write-Output input requires qualified PSObject[] conversion and enumeration; non-scalar inputs retain the host binder.", message.Span));
                return null;
            }
            return message is null
                ? null
                : new PowerShellBoundStreamWriteStatement(PowerShellSourceParser.GetSpan(document, statement.Extent), streamKind, streamProvider!, message, outputBinding,
                    runtimeFree: capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
                        PowerShellCommandIslandPolicy.IsStrictDiagnosticProvider(streamProvider));
        }
        if (statement is PipelineAst mappingPipeline &&
            TryBindRuntimeFreePipelineEnumeration(
                document,
                mappingPipeline,
                symbols,
                functions,
                diagnostics,
                targetFramework,
                capabilities,
                out var enumeration))
            return enumeration;
        if (statement is PipelineAst lifecyclePipeline &&
            TryGetRuntimeFreePipelineLifecycleSelection(lifecyclePipeline, functions, capabilities, out _))
        {
            var invocation = BindRuntimeFreePipelineLifecycleInvocation(
                document,
                lifecyclePipeline,
                symbols,
                functions,
                diagnostics,
                targetFramework,
                capabilities);
            if (invocation is null) return null;
            if (!isTerminal)
            {
                if (allowNonTerminalSuccessOutput)
                    return new PowerShellBoundExpressionStatement(
                        PowerShellSourceParser.GetSpan(document, lifecyclePipeline.Extent),
                        invocation,
                        emitsOutput: invocation.Type.ClrType != typeof(void));
                diagnostics.Add(new PowerShellSemanticDiagnostic(
                    "PSB2924",
                    "Runtime-free lifecycle success output must be the terminal result of its enclosing typed function.",
                    PowerShellSourceParser.GetSpan(document, lifecyclePipeline.Extent)));
                return null;
            }
            return new PowerShellBoundReturnStatement(
                PowerShellSourceParser.GetSpan(document, lifecyclePipeline.Extent),
                invocation,
                emitsValue: invocation.Type.ClrType != typeof(void));
        }
        if (statement is PipelineAst pipeline)
        {
            if (isTerminal && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                FindTerminalBooleanConditional(pipeline) is { } conditional)
                return BindStatementCore(document, conditional, symbols, functions, diagnostics, isTerminal,
                    targetFramework, capabilities, allowNonTerminalSuccessOutput, nonTerminalSuccessOutputType);

            var expression = BindExpression(
                document,
                pipeline,
                symbols,
                functions,
                diagnostics,
                allowNonTerminalSuccessOutput ? nonTerminalSuccessOutputType : null,
                targetFramework,
                capabilities);
            if (expression is null) return null;
            var emitsOutput = EmitsExpressionValue(expression);
            if (capabilities == PowerShellCompilationCapabilities.TypedExecutable && !isTerminal &&
                emitsOutput && !allowNonTerminalSuccessOutput &&
                expression is not PowerShellBoundInvocationExpression &&
                (PowerShellStableScalarTypePolicy.IsSupported(expression.Type) || IsStableOutputType(expression.Type.ClrType)))
                return StrictSuccessOutput(expression);
            if (!isTerminal && !allowNonTerminalSuccessOutput && emitsOutput &&
                capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStreams) &&
                capabilities.HasFlag(PowerShellCompilationCapability.PipelineParameterBinding) &&
                (capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors) ||
                 expression is PowerShellBoundArrayExpression ||
                 expression is PowerShellBoundLiteralExpression or PowerShellBoundVariableExpression or
                    PowerShellBoundClrInvocationExpression { PreserveStatementErrors: true } or
                    PowerShellBoundBinaryExpression { Operation: PowerShellBoundBinaryOperator.PowerShellScalarFormat } &&
                 PowerShellStableScalarTypePolicy.IsSupported(expression.Type)))
                return new PowerShellBoundStreamWriteStatement(
                    PowerShellSourceParser.GetSpan(document, statement.Extent),
                    PowerShellStreamCommandKind.Success, provider: null, expression);
            if (!isTerminal && emitsOutput && !IsLocalFunctionPipeline(pipeline, functions, capabilities) && !allowNonTerminalSuccessOutput) return null;
            if (isTerminal && IsLocalFunctionPipeline(pipeline, functions, capabilities))
                return new PowerShellBoundReturnStatement(PowerShellSourceParser.GetSpan(document, statement.Extent), expression, emitsOutput);
            return expression is null
                ? null
                : new PowerShellBoundExpressionStatement(
                    PowerShellSourceParser.GetSpan(document, statement.Extent), expression, emitsOutput,
                    requiresOutputContinuation: emitsOutput && !isTerminal && !allowNonTerminalSuccessOutput);
        }
        return null;
    }

    private static bool IsStableOutputType(Type type) =>
        PowerShellStableScalarTypePolicy.IsSupported(type) ||
        type.IsArray && type.GetArrayRank() == 1 && PowerShellStableScalarTypePolicy.IsSupported(type.GetElementType()!);

    private static bool IsClosedCollectionFactoryAssignment(
        StatementAst statement,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions)
    {
        if (statement is not AssignmentStatementAst assignment) return false;
        var commands = assignment.Right.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: false)
            .OfType<CommandAst>()
            .ToArray();
        return commands.Length == 1 && commands[0].GetCommandName() is { } name &&
               functions.TryGetValue(name, out var signature) && signature.ClosedCollectionFactory is not null;
    }

    private PowerShellBoundBlock? BindBlock(
        ParsedSourceDocument document,
        StatementBlockAst syntax,
        IReadOnlyDictionary<string, PowerShellSemanticSymbolBinding> symbols,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        bool terminalOutputReturns = false,
        bool allowNonTerminalSuccessOutput = false,
        Type? nonTerminalSuccessOutputType = null,
        StrictStreamingBinding? strictStreaming = null)
    {
        if (RejectUnrepresentedTraps(document, syntax.Traps, diagnostics)) return null;
        var statements = new List<PowerShellBoundStatement>();
        for (var index = 0; index < syntax.Statements.Count; index++)
        {
            var statement = syntax.Statements[index];
            var diagnosticCount = diagnostics.Count;
            var isTerminal = terminalOutputReturns && index == syntax.Statements.Count - 1;
            if (TryBindStrictAssignments(strictStreaming, document, statement, symbols, functions,
                    diagnostics, targetFramework, out var streaming) ||
                TryBindStrictStreamingStatement(strictStreaming, document, statement, symbols, functions, statements,
                    diagnostics, isTerminal: false, targetFramework, out streaming))
            {
                if (streaming is null) return null;
                statements.AddRange(streaming);
                continue;
            }
            var bound = BindStatement(
                document,
                statement,
                symbols,
                functions,
                diagnostics,
                isTerminal,
                targetFramework,
                capabilities,
                allowNonTerminalSuccessOutput,
                nonTerminalSuccessOutputType,
                strictStreaming);
            if (bound is null)
            {
                if (diagnostics.Count == diagnosticCount)
                    diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2001", $"Statement '{statement.GetType().Name}' is not yet represented by the bound pipeline.", PowerShellSourceParser.GetSpan(document, statement.Extent)));
                return null;
            }
            statements.Add(bound);
        }
        return new PowerShellBoundBlock(PowerShellSourceParser.GetSpan(document, syntax.Extent), statements.ToArray());
    }

}
