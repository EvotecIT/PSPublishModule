namespace PowerForge;

/// <summary>Reports local reads and compound mutations that are not definitely assigned on every reachable path.</summary>
internal sealed class PowerShellDefiniteAssignmentPass : IPowerShellSemanticPass
{
    public string Id => "10-definite-assignment";

    public PowerShellBoundProgram Run(PowerShellBoundProgram program)
    {
        var diagnostics = new List<PowerShellSemanticDiagnostic>(program.Diagnostics);
        foreach (var function in program.Functions)
        {
            var assigned = function.Parameters.Select(static parameter => parameter.Symbol.StableKey).ToHashSet(StringComparer.Ordinal);
            if (function.Symbol.Kind != PowerShellSymbolKind.ModuleInitializer)
                assigned.UnionWith(function.Locals.Where(static local => local.Symbol.Kind == PowerShellSymbolKind.ModuleState)
                    .Select(static local => local.Symbol.StableKey));
            var locals = function.Locals.ToDictionary(static local => local.Symbol.StableKey, static local => local.Type, StringComparer.Ordinal);
            Analyze(function.Body, assigned, locals, diagnostics, function.Scope.ProcessRecord);
        }
        return program.WithDiagnostics(PowerShellSemanticAnalyzer.OrderDiagnostics(diagnostics));
    }

    private static void Analyze(
        PowerShellBoundBlock block,
        ISet<string> assigned,
        IReadOnlyDictionary<string, PowerShellTypeFact> locals,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        bool processBody = false)
    {
        foreach (var statement in block.Statements)
        {
            if (statement is PowerShellBoundOutputCaptureStatement captureOutput)
            {
                Analyze(captureOutput.Body, assigned, locals, diagnostics);
                if (captureOutput.Target is not null) assigned.Add(captureOutput.Target.StableKey);
                continue;
            }
            if (statement is PowerShellBoundStatementErrorBoundary boundary)
            {
                // A failed statement can skip its first assignment and still reach the next statement.
                // A closed primitive call may need the host solely to unwrap Object
                // arguments. That conversion cannot introduce a failed-assignment edge.
                var preservesAssignment = boundary.Body.Statements.Length == 1 &&
                    boundary.Body.Statements[0] is PowerShellBoundAssignmentStatement
                    { Operation: PowerShellBoundMutationOperator.Assign, Value: PowerShellBoundClrInvocationExpression
                        { InvocationKind: PowerShellClrInvocationKind.StaticMethod } primitive } &&
                    primitive.Arguments.All(static argument => argument is PowerShellBoundLiteralExpression or PowerShellBoundVariableExpression) &&
                    primitive.ArgumentConversions.All(static conversion => conversion.Kind is PowerShellClrArgumentConversionKind.None or
                        PowerShellClrArgumentConversionKind.PowerShellObjectToClrObject) &&
                    PowerShellClrPrimitiveInvocationPolicy.IsNonThrowing(primitive.DeclaringType, primitive.MemberName,
                        primitive.InvocationKind, primitive.Type.ClrType, primitive.ParameterTypes);
                Analyze(boundary.Body, preservesAssignment ? assigned : assigned.ToHashSet(StringComparer.Ordinal), locals, diagnostics);
                if (boundary.Body.Statements.Length == 1 &&
                    boundary.Body.Statements[0] is PowerShellBoundOutputCaptureStatement { Target: not null } capture &&
                    locals.TryGetValue(capture.Target.StableKey, out var captureType) &&
                    captureType.ClrType == typeof(object) &&
                    captureType.Provenance != PowerShellTypeFactProvenance.Explicit)
                    // A failed first capture leaves its unconstrained local slot null;
                    // later failures preserve the value assigned before the capture.
                    assigned.Add(capture.Target.StableKey);
                if (boundary.Body.Statements.Length == 1 && boundary.Body.Statements[0] is PowerShellBoundAssignmentStatement
                    { Operation: PowerShellBoundMutationOperator.Assign, Value: PowerShellBoundInvocationExpression
                        { CapturesSuccessOutput: true } } commandCapture &&
                    locals.TryGetValue(commandCapture.Target.StableKey, out var commandCaptureType) &&
                    commandCaptureType.ClrType == typeof(object) &&
                    commandCaptureType.Provenance != PowerShellTypeFactProvenance.Explicit)
                    // A consumed command uses the same nullable initial slot as a
                    // statement-output capture. Failure leaves the previous slot intact.
                    assigned.Add(commandCapture.Target.StableKey);
                if (boundary.Body.Statements.Length == 1 && boundary.Body.Statements[0] is PowerShellBoundAssignmentStatement
                    { Operation: PowerShellBoundMutationOperator.Assign, Value: PowerShellBoundClrInvocationExpression } initialization &&
                    locals.TryGetValue(initialization.Target.StableKey, out var targetType) &&
                    // Process-only functions retain top-level locals in untyped slots.
                    // A failed string assignment can leave null or a callback value.
                    !targetType.ClrType.IsValueType && (processBody || targetType.ClrType != typeof(string)) &&
                    targetType.Provenance != PowerShellTypeFactProvenance.Int32OrDouble)
                    // Direct reference-valued CLR calls use a null initial slot when
                    // their first assignment fails. Later failures preserve that slot.
                    assigned.Add(initialization.Target.StableKey);
                continue;
            }
            if (statement is PowerShellBoundIfStatement conditional)
            {
                foreach (var clause in conditional.Clauses) ReportReads(clause.Condition, assigned, locals, diagnostics);
                var branchStates = conditional.Clauses.Select(clause =>
                {
                    var state = assigned.ToHashSet(StringComparer.Ordinal);
                    Analyze(clause.Body, state, locals, diagnostics);
                    return state;
                }).ToList();
                if (conditional.ElseBlock is null)
                    branchStates.Add(assigned.ToHashSet(StringComparer.Ordinal));
                else
                {
                    var elseState = assigned.ToHashSet(StringComparer.Ordinal);
                    Analyze(conditional.ElseBlock, elseState, locals, diagnostics);
                    branchStates.Add(elseState);
                }
                MergeBranchStates(assigned, branchStates);
                continue;
            }
            if (statement is PowerShellBoundWhileStatement loop)
            {
                var loopState = assigned.ToHashSet(StringComparer.Ordinal);
                if (loop.Kind == PowerShellBoundLoopKind.While)
                    ReportReads(loop.Condition, assigned, locals, diagnostics);
                Analyze(loop.Body, loopState, locals, diagnostics);
                if (loop.Kind != PowerShellBoundLoopKind.While)
                {
                    var hasFlowTransfer = HasFlowTransfer(loop.Body);
                    ReportReads(loop.Condition, hasFlowTransfer ? assigned : loopState, locals, diagnostics);
                    if (!hasFlowTransfer)
                    {
                        assigned.Clear();
                        assigned.UnionWith(loopState);
                    }
                }
                continue;
            }
            if (statement is PowerShellBoundForStatement forLoop)
            {
                if (forLoop.Initializer is not null)
                {
                    ReportReads(forLoop.Initializer, assigned, locals, diagnostics);
                    if (forLoop.Initializer.Operation == PowerShellBoundMutationOperator.Assign)
                        assigned.Add(forLoop.Initializer.Target.StableKey);
                }
                if (forLoop.Condition is not null) ReportReads(forLoop.Condition, assigned, locals, diagnostics);
                var loopState = assigned.ToHashSet(StringComparer.Ordinal);
                Analyze(forLoop.Body, loopState, locals, diagnostics);
                if (forLoop.Iterator is not null) ReportReads(forLoop.Iterator, loopState, locals, diagnostics);
                continue;
            }
            if (statement is PowerShellBoundForEachStatement forEachLoop)
            {
                ReportReads(forEachLoop.Collection, assigned, locals, diagnostics);
                if (forEachLoop.NullCollectionElement is not null)
                    ReportReads(forEachLoop.NullCollectionElement, assigned, locals, diagnostics);
                var loopState = assigned.ToHashSet(StringComparer.Ordinal);
                loopState.Add(forEachLoop.Variable.StableKey);
                Analyze(forEachLoop.Body, loopState, locals, diagnostics);
                if (forEachLoop.EnumerationKind == PowerShellForEachEnumerationKind.StableScalar &&
                    forEachLoop.ElementType.IsValueType &&
                    Nullable.GetUnderlyingType(forEachLoop.ElementType) is null)
                    assigned.Add(forEachLoop.Variable.StableKey);
                continue;
            }
            if (statement is PowerShellBoundSwitchStatement switchStatement)
            {
                ReportReads(switchStatement.Value, assigned, locals, diagnostics);
                foreach (var clause in switchStatement.Clauses) ReportReads(clause.Value, assigned, locals, diagnostics);
                var branchStates = switchStatement.Clauses.Select(clause =>
                {
                    var state = assigned.ToHashSet(StringComparer.Ordinal);
                    Analyze(clause.Body, state, locals, diagnostics);
                    return state;
                }).ToList();
                if (switchStatement.DefaultBlock is null || switchStatement.InputKind != PowerShellBoundSwitchInputKind.Scalar)
                    branchStates.Add(assigned.ToHashSet(StringComparer.Ordinal));
                if (switchStatement.DefaultBlock is not null)
                {
                    var defaultState = assigned.ToHashSet(StringComparer.Ordinal);
                    Analyze(switchStatement.DefaultBlock, defaultState, locals, diagnostics);
                    branchStates.Add(defaultState);
                }
                MergeBranchStates(assigned, branchStates);
                continue;
            }
            if (statement is PowerShellBoundTryStatement tryStatement)
            {
                var branchStates = new List<HashSet<string>>();
                var tryState = assigned.ToHashSet(StringComparer.Ordinal);
                Analyze(tryStatement.Body, tryState, locals, diagnostics);
                branchStates.Add(tryState);
                foreach (var clause in tryStatement.Catches)
                {
                    var catchState = assigned.ToHashSet(StringComparer.Ordinal);
                    Analyze(clause.Body, catchState, locals, diagnostics);
                    branchStates.Add(catchState);
                }
                var definitelyAssigned = branchStates.Aggregate((left, right) => left.Intersect(right, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
                if (tryStatement.FinallyBlock is not null)
                    Analyze(tryStatement.FinallyBlock, definitelyAssigned, locals, diagnostics);
                assigned.Clear();
                assigned.UnionWith(definitelyAssigned);
                continue;
            }

            var expression = PowerShellSemanticAnalyzer.GetExpression(statement);
            if (expression is not null) ReportReads(expression, assigned, locals, diagnostics);
            if (statement is PowerShellBoundAssignmentStatement assignment)
            {
                if (assignment.Operation != PowerShellBoundMutationOperator.Assign &&
                    locals.ContainsKey(assignment.Target.StableKey) &&
                    !assigned.Contains(assignment.Target.StableKey))
                {
                    diagnostics.Add(new PowerShellSemanticDiagnostic(
                        "PSD1001",
                        $"Local variable '${assignment.Target.Name}' may remain unassigned before this compound mutation.",
                        assignment.Span));
                }
                assigned.Add(assignment.Target.StableKey);
            }
            else if (statement is PowerShellBoundCommandCaptureStatement capture)
            {
                assigned.Add(capture.Target.StableKey);
            }
        }
    }

    private static void MergeBranchStates(ISet<string> assigned, IReadOnlyList<HashSet<string>> branchStates)
    {
        if (branchStates.Count == 0) return;
        var definitelyAssigned = branchStates.Aggregate((left, right) => left.Intersect(right, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
        assigned.Clear();
        assigned.UnionWith(definitelyAssigned);
    }

    private static bool HasFlowTransfer(PowerShellBoundBlock block)
        => PowerShellSemanticAnalyzer.EnumerateStatements(block).Any(static statement =>
            statement is PowerShellBoundBreakStatement or PowerShellBoundContinueStatement or
                PowerShellBoundReturnStatement or PowerShellBoundThrowStatement or PowerShellBoundExitStatement);

    private static void ReportReads(
        PowerShellBoundExpression expression,
        ISet<string> assigned,
        IReadOnlyDictionary<string, PowerShellTypeFact> locals,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        foreach (var read in PowerShellSemanticAnalyzer.EnumerateVariableReads(expression).Where(read => locals.ContainsKey(read.Symbol.StableKey)))
        {
            if (assigned.Contains(read.Symbol.StableKey)) continue;
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                "PSD1001",
                $"Local variable '${read.Symbol.Name}' is read before it is definitely assigned and may remain unassigned on at least one reachable path.",
                read.Span));
        }
    }
}
