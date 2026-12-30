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

        /// <summary>False after a statement that never continues with the next one.</summary>
        internal bool Reachable { get; private set; } = true;

        internal void Leave()
        {
            Reachable = false;
            Clear();
        }

        internal bool Matches(State other)
            => Reachable == other.Reachable && Count == other.Count &&
               this.All(item => other.TryGetValue(item.Key, out var origins) && origins.SetEquals(item.Value));

        internal State Copy()
        {
            var copy = new State { Reachable = Reachable };
            foreach (var item in this) copy[item.Key] = new(item.Value);
            return copy;
        }

        internal void ReplaceWith(IEnumerable<State> paths)
        {
            var merged = new State();
            var reachable = paths.Where(static path => path.Reachable).ToArray();
            foreach (var item in reachable.SelectMany(static path => path))
            {
                if (!merged.TryGetValue(item.Key, out var origins)) merged[item.Key] = origins = new();
                origins.UnionWith(item.Value);
            }
            Clear();
            Reachable = reachable.Length != 0;
            foreach (var item in merged) this[item.Key] = item.Value;
        }
    }

    /// <summary>An enclosing loop or switch, with the values held by each break and continue that leaves its body.</summary>
    private sealed class Target
    {
        internal Target(PowerShellBoundStatement statement, bool isLoop)
        {
            Statement = statement;
            IsLoop = isLoop;
        }

        internal PowerShellBoundStatement Statement { get; }
        internal bool IsLoop { get; }
        internal List<State> Breaks { get; } = new();
        internal List<State> Continues { get; } = new();
    }

    private readonly IReadOnlyDictionary<string, PowerShellTypeFact> _locals;
    private readonly ISet<PowerShellBoundStatementErrorBoundary> _guarded;
    private readonly Stack<Target> _targets = new();
    private readonly List<State> _exits = new();
    private HashSet<string> _assigned = new(StringComparer.Ordinal);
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
            guarded.Add(flow._missing.OrderBy(static boundary => boundary.Span.StartOffset).ThenBy(static boundary => boundary.Span.EndOffset).First());
        }
    }

    private void Visit(PowerShellBoundBlock block, State state)
    {
        foreach (var statement in block.Statements) Visit(statement, state);
    }

    private void Visit(PowerShellBoundStatement statement, State state)
    {
        if (!state.Reachable) return;
        switch (statement)
        {
            case PowerShellBoundStatementErrorBoundary boundary:
                var failed = state.Copy();
                var assignedBefore = _assigned;
                _assigned = new(StringComparer.Ordinal);
                Visit(boundary.Body, state);
                var assigned = _assigned;
                assignedBefore.UnionWith(assigned);
                _assigned = assignedBefore;
                if (_guarded.Contains(boundary)) return;
                foreach (var item in failed)
                    if (state.Reachable ? !state.ContainsKey(item.Key) : assigned.Contains(item.Key)) item.Value.Add(boundary);
                // The statement may fail after a nested one has already lost its value.
                foreach (var nested in PowerShellSemanticAnalyzer.EnumerateStatements(boundary.Body).OfType<PowerShellBoundStatementErrorBoundary>())
                    LoseMissingResult(nested, failed);
                state.ReplaceWith(new[] { state.Copy(), failed });
                LoseMissingResult(boundary, state);
                return;
            case PowerShellBoundOutputCaptureStatement capture:
                Visit(capture.Body, state);
                if (capture.Target is not null) Assign(capture.Target, state);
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
            case PowerShellBoundWhileStatement loop:
                VisitLoop(loop, state, entry => Read(loop.Condition, entry), loop.Body, loop.Kind == PowerShellBoundLoopKind.While);
                return;
            case PowerShellBoundForStatement loop:
                if (loop.Initializer is not null) Read(loop.Initializer, state);
                VisitLoop(loop, state, entry => { if (loop.Condition is not null) Read(loop.Condition, entry); }, loop.Body,
                    iterate: next => { if (loop.Iterator is not null) Read(loop.Iterator, next); });
                return;
            case PowerShellBoundForEachStatement loop:
                Read(loop.Collection, state);
                if (loop.NullCollectionElement is not null) Read(loop.NullCollectionElement, state);
                Assign(loop.Variable, state);
                VisitLoop(loop, state, static _ => { }, loop.Body, begin: entry => Assign(loop.Variable, entry));
                return;
            case PowerShellBoundBreakStatement { TransferToCaller: false } breaking:
                if (_targets.FirstOrDefault(target => breaking.TargetLoop is not { } span || target.Statement.Span.Equals(span)) is { } broken)
                    broken.Breaks.Add(state.Copy());
                state.Leave();
                return;
            case PowerShellBoundContinueStatement { TransferToCaller: false } next:
                // A continue inside a switch ends the clause or the enclosing iteration, so both keep its values.
                foreach (var target in _targets)
                {
                    if (next.TargetLoop is { } span && !target.Statement.Span.Equals(span)) continue;
                    (target.IsLoop ? target.Continues : target.Breaks).Add(state.Copy());
                    if (target.IsLoop) break;
                }
                state.Leave();
                return;
            case PowerShellBoundSwitchStatement selection:
                Read(selection.Value, state);
                foreach (var clause in selection.Clauses) Read(clause.Value, state);
                var exits = new Target(selection, isLoop: false);
                _targets.Push(exits);
                var clauses = selection.Clauses.Select(clause => Branch(clause.Body, state)).ToList();
                if (selection.DefaultBlock is not null) clauses.Add(Branch(selection.DefaultBlock, state));
                if (selection.DefaultBlock is null || selection.InputKind != PowerShellBoundSwitchInputKind.Scalar) clauses.Add(state.Copy());
                _targets.Pop();
                state.ReplaceWith(clauses.Concat(exits.Breaks));
                return;
            case PowerShellBoundTryStatement attempted:
                var transfers = _targets.SelectMany(static target => new[] { target.Breaks, target.Continues })
                    .Select(static states => (States: states, Count: states.Count)).ToArray();
                var started = state.Copy();
                var exited = _exits.Count;
                var paths = new List<State> { Branch(attempted.Body, state) };
                paths.AddRange(attempted.Catches.Select(clause => Branch(clause.Body, state)));
                state.ReplaceWith(paths);
                if (attempted.FinallyBlock is null) return;
                Visit(attempted.FinallyBlock, state);
                // A break or continue that leaves the try runs the finally block first.
                foreach (var (states, count) in transfers)
                    foreach (var transfer in states.Skip(count).ToArray()) Visit(attempted.FinallyBlock, transfer);
                // So does a return, and an error that nothing in the try handles.
                foreach (var exit in _exits.Skip(exited).Prepend(started).ToArray()) Visit(attempted.FinallyBlock, exit.Copy());
                return;
        }

        foreach (var expression in PowerShellSemanticAnalyzer.EnumerateDirectExpressions(statement)) Read(expression, state);
        if (statement is PowerShellBoundAssignmentStatement assignment)
        {
            if (assignment.Operation != PowerShellBoundMutationOperator.Assign) RequireValue(assignment.Target, state);
            Assign(assignment.Target, state);
        }
        else if (statement is PowerShellBoundCommandCaptureStatement command) Assign(command.Target, state);
        else if (statement is PowerShellBoundReturnStatement or PowerShellBoundThrowStatement or PowerShellBoundExitStatement or
                 PowerShellBoundBreakStatement or PowerShellBoundContinueStatement)
        {
            _exits.Add(state.Copy());
            state.Leave();
        }
    }

    /// <summary>The called function may report its error and produce nothing, which replaces the earlier value with null.</summary>
    private void LoseMissingResult(PowerShellBoundStatementErrorBoundary boundary, State state)
    {
        if (_guarded.Contains(boundary) || boundary.Resumption?.MissingResultTarget is not { } target ||
            !_locals.TryGetValue(target.StableKey, out var type) || type.Provenance == PowerShellTypeFactProvenance.Explicit) return;
        if (!state.TryGetValue(target.StableKey, out var origins)) state[target.StableKey] = origins = new();
        origins.Add(boundary);
    }

    /// <summary>Repeats a loop until no iteration adds values that an earlier one may have left behind.</summary>
    private void VisitLoop(PowerShellBoundStatement loop, State state, Action<State> condition, PowerShellBoundBlock body,
        bool testsFirst = true, Action<State>? begin = null, Action<State>? iterate = null)
    {
        while (true)
        {
            var target = new Target(loop, isLoop: true);
            var current = state.Copy();
            if (testsFirst) condition(current);
            var completed = current.Copy();
            begin?.Invoke(current);
            _targets.Push(target);
            Visit(body, current);
            _targets.Pop();
            current.ReplaceWith(target.Continues.Append(current.Copy()));
            iterate?.Invoke(current);
            if (!testsFirst)
            {
                condition(current);
                completed = current.Copy();
            }

            var entry = state.Copy();
            entry.ReplaceWith(new[] { state, current });
            if (entry.Matches(state))
            {
                state.ReplaceWith(target.Breaks.Append(completed));
                return;
            }
            state.ReplaceWith(new[] { entry });
        }
    }

    private void Assign(PowerShellSymbolId symbol, State state)
    {
        _assigned.Add(symbol.StableKey);
        state.Remove(symbol.StableKey);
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
        Assign(mutation.Target, state);
    }

    private void RequireValue(PowerShellSymbolId symbol, State state)
    {
        if (state.Reachable && _missing is null && state.TryGetValue(symbol.StableKey, out var origins) && origins.Count != 0)
            _missing = new(origins);
    }
}
