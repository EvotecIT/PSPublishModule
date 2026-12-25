namespace PowerForge;

/// <summary>
/// Finds statements that cannot simply resume. After such a failure PowerShell reads an unassigned variable as null,
/// which CLR value storage cannot represent, so the script may continue only once the statement has succeeded before.
/// </summary>
internal sealed class PowerShellRuntimeFreeResumptionFlow
{
    // A missing entry means assigned. An entry lists the failed statements that may have left the variable unassigned.
    private sealed class State : Dictionary<string, HashSet<PowerShellBoundStatementErrorBoundary>>
    {
        internal State() : base(StringComparer.Ordinal) { }

        internal State Copy()
        {
            var copy = new State();
            foreach (var item in this) copy[item.Key] = new(item.Value);
            return copy;
        }

        internal void ReplaceWith(IEnumerable<State> paths)
        {
            var merged = new State();
            foreach (var item in paths.SelectMany(static path => path))
            {
                if (!merged.TryGetValue(item.Key, out var origins)) merged[item.Key] = origins = new();
                origins.UnionWith(item.Value);
            }
            Clear();
            foreach (var item in merged) this[item.Key] = item.Value;
        }
    }

    private readonly IReadOnlyDictionary<string, PowerShellTypeFact> _locals;
    private readonly ISet<PowerShellBoundStatementErrorBoundary> _guarded;
    private HashSet<PowerShellBoundStatementErrorBoundary>? _missing;

    private PowerShellRuntimeFreeResumptionFlow(PowerShellBoundFunction function, ISet<PowerShellBoundStatementErrorBoundary> guarded)
    {
        _guarded = guarded;
        _locals = function.Locals.Where(static local => local.Symbol.Kind != PowerShellSymbolKind.ModuleState)
            .ToDictionary(static local => local.Symbol.StableKey, static local => local.Type, StringComparer.Ordinal);
    }

    internal static HashSet<PowerShellBoundStatementErrorBoundary> FindGuardedBoundaries(PowerShellBoundFunction function, PowerShellBoundBlock body)
    {
        // A guarded assignment proves that its variable has a value, so each new guard can make later ones unnecessary.
        var guarded = new HashSet<PowerShellBoundStatementErrorBoundary>();
        while (true)
        {
            var flow = new PowerShellRuntimeFreeResumptionFlow(function, guarded);
            var state = new State();
            foreach (var key in flow._locals.Keys) state[key] = new();
            flow.Visit(body, state);
            if (flow._missing is null) return guarded;
            guarded.UnionWith(flow._missing);
        }
    }

    private void Visit(PowerShellBoundBlock block, State state)
    {
        foreach (var statement in block.Statements) Visit(statement, state);
    }

    private void Visit(PowerShellBoundStatement statement, State state)
    {
        switch (statement)
        {
            case PowerShellBoundStatementErrorBoundary boundary:
                var failed = state.Copy();
                Visit(boundary.Body, state);
                if (_guarded.Contains(boundary)) return;
                foreach (var item in failed)
                    if (!state.ContainsKey(item.Key)) item.Value.Add(boundary);
                state.ReplaceWith(new[] { state.Copy(), failed });
                if (boundary.Resumption?.MissingResultTarget is { } target && _locals.TryGetValue(target.StableKey, out var targetType) &&
                    targetType.Provenance != PowerShellTypeFactProvenance.Explicit)
                {
                    // The called function may report its error and produce nothing, which replaces the earlier value with null.
                    if (!state.TryGetValue(target.StableKey, out var origins)) state[target.StableKey] = origins = new();
                    origins.Add(boundary);
                }
                return;
            case PowerShellBoundOutputCaptureStatement capture:
                Visit(capture.Body, state);
                if (capture.Target is not null) state.Remove(capture.Target.StableKey);
                return;
            case PowerShellBoundIfStatement conditional:
                var branches = new List<State>();
                foreach (var clause in conditional.Clauses)
                {
                    Read(clause.Condition, state);
                    branches.Add(Branch(clause.Body, state));
                }
                branches.Add(conditional.ElseBlock is null ? state.Copy() : Branch(conditional.ElseBlock, state));
                state.ReplaceWith(branches);
                return;
            case PowerShellBoundWhileStatement { Kind: PowerShellBoundLoopKind.While } loop:
                Read(loop.Condition, state);
                VisitLoop(loop.Body, state);
                return;
            case PowerShellBoundWhileStatement loop:
                state.ReplaceWith(new[] { VisitLoop(loop.Body, state) });
                Read(loop.Condition, state);
                return;
            case PowerShellBoundForStatement loop:
                if (loop.Initializer is not null) Read(loop.Initializer, state);
                if (loop.Condition is not null) Read(loop.Condition, state);
                var iteration = VisitLoop(loop.Body, state);
                if (loop.Iterator is not null) Read(loop.Iterator, iteration);
                return;
            case PowerShellBoundForEachStatement loop:
                Read(loop.Collection, state);
                if (loop.NullCollectionElement is not null) Read(loop.NullCollectionElement, state);
                state.Remove(loop.Variable.StableKey);
                VisitLoop(loop.Body, state);
                return;
            case PowerShellBoundSwitchStatement selection:
                Read(selection.Value, state);
                foreach (var clause in selection.Clauses) Read(clause.Value, state);
                var clauses = selection.Clauses.Select(clause => Branch(clause.Body, state)).ToList();
                if (selection.DefaultBlock is not null) clauses.Add(Branch(selection.DefaultBlock, state));
                if (selection.DefaultBlock is null || selection.InputKind != PowerShellBoundSwitchInputKind.Scalar) clauses.Add(state.Copy());
                state.ReplaceWith(clauses);
                return;
            case PowerShellBoundTryStatement attempted:
                var paths = new List<State> { Branch(attempted.Body, state) };
                paths.AddRange(attempted.Catches.Select(clause => Branch(clause.Body, state)));
                state.ReplaceWith(paths);
                if (attempted.FinallyBlock is not null) Visit(attempted.FinallyBlock, state);
                return;
        }

        foreach (var expression in PowerShellSemanticAnalyzer.EnumerateDirectExpressions(statement)) Read(expression, state);
        if (statement is PowerShellBoundAssignmentStatement assignment)
        {
            if (assignment.Operation != PowerShellBoundMutationOperator.Assign) RequireValue(assignment.Target, state);
            state.Remove(assignment.Target.StableKey);
        }
        else if (statement is PowerShellBoundCommandCaptureStatement command) state.Remove(command.Target.StableKey);
    }

    /// <summary>Visits a loop body a second time with the values that the first iteration may have left behind.</summary>
    private State VisitLoop(PowerShellBoundBlock body, State state)
    {
        state.ReplaceWith(new[] { state.Copy(), Branch(body, state) });
        return Branch(body, state);
    }

    private State Branch(PowerShellBoundBlock block, State state)
    {
        var branch = state.Copy();
        Visit(block, branch);
        return branch;
    }

    private void Read(PowerShellBoundExpression expression, State state, bool acceptsNullString = false)
    {
        if (expression is PowerShellBoundVariableExpression variable)
        {
            // Text and truth contexts already give a null String the same meaning as an unassigned variable.
            if (!acceptsNullString || variable.ValueState == PowerShellValueState.Known ||
                !_locals.TryGetValue(variable.Symbol.StableKey, out var type) || type.ClrType != typeof(string))
                RequireValue(variable.Symbol, state);
            return;
        }
        var nullStringContext = expression is PowerShellBoundInterpolatedStringExpression ||
            expression is PowerShellBoundClrInvocationExpression { DeclaringType: var owner } &&
                owner == typeof(Generated.Runtime.PowerShellStrictTruth) ||
            expression is PowerShellBoundConversionExpression { Type.ClrType: var target } &&
                (target == typeof(bool) || target == typeof(object) && acceptsNullString);
        foreach (var child in PowerShellSemanticAnalyzer.EnumerateExpressionChildren(expression)) Read(child, state, nullStringContext);
        if (expression is not PowerShellBoundMutationExpression mutation) return;
        if (mutation.Operation != PowerShellBoundMutationOperator.Assign) RequireValue(mutation.Target, state);
        state.Remove(mutation.Target.StableKey);
    }

    private void RequireValue(PowerShellSymbolId symbol, State state)
    {
        if (_missing is null && state.TryGetValue(symbol.StableKey, out var origins) && origins.Count != 0)
            _missing = new(origins);
    }
}
