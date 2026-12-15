namespace PowerForge;

internal sealed partial class PowerShellBoundCSharpBackend
{
    private static bool ContainsDiscardValue(IEnumerable<PowerShellLoweredStatement> statements)
        => PowerShellLoweredTreeEnumerator.EnumerateStatements(statements)
            .Any(static statement => statement is PowerShellLoweredExpressionStatement { DiscardValue: true });

    // Return values and captured output can require a success sink even for
    // pure computations. Check callees too, including recursive call graphs.
    private bool WritesOnlySuccess(PowerShellLoweredFunction root)
    {
        var pending = new Stack<PowerShellLoweredFunction>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(root);
        while (pending.Count != 0)
        {
            var body = pending.Pop();
            if (!seen.Add(body.Symbol.StableKey)) continue;
            if (body.RequiresPowerShellCommandRegions ||
                PowerShellLoweredTreeEnumerator.EnumerateStatements(body.Statements)
                    .OfType<PowerShellLoweredStreamWriteStatement>()
                    .Any(static write => write.Kind != PowerShellStreamCommandKind.Success || write.UsesNativeInvocation))
                return false;
            foreach (var expression in PowerShellLoweredTreeEnumerator.EnumerateExpressions(body.Statements))
            {
                if (expression is PowerShellLoweredNativeScriptBlockExpression) return false;
                if (expression is not PowerShellLoweredInvocationExpression { RequiresPowerShellStreams: true } call)
                    continue;
                if (!_functions.TryGetValue(call.Target.StableKey, out var target)) return false;
                pending.Push(target);
            }
        }
        return true;
    }

    private static bool ContainsNonQueryHostedBoundary(IEnumerable<PowerShellLoweredStatement> statements)
        => PowerShellLoweredTreeEnumerator.EnumerateStatements(statements).Any(static statement =>
               statement is PowerShellLoweredCommandRegionStatement or PowerShellLoweredCommandCaptureStatement) ||
           PowerShellLoweredTreeEnumerator.EnumerateExpressions(statements)
               .Any(static expression => expression is PowerShellLoweredInvocationExpression { RequiresPowerShellCommandRegions: true });
}
