namespace PowerForge.Tests;

/// <summary>Reads authored statements through the boundaries that let a Strict executable resume after an error.</summary>
internal static class StrictStatementBoundary
{
    internal static PowerShellBoundStatement Authored(PowerShellBoundStatement statement)
        => statement is PowerShellBoundStatementErrorBoundary { RuntimeFree: true } boundary ? boundary.Body.Statements[0] : statement;

    internal static PowerShellLoweredStatement Authored(PowerShellLoweredStatement statement)
        => statement is PowerShellLoweredStatementErrorBoundary { RuntimeFree: true } boundary ? boundary.Statements[0] : statement;

    internal static IEnumerable<PowerShellBoundLocal> AuthoredLocals(PowerShellBoundFunction function)
        => function.Locals.Where(static local => !local.Symbol.Name.StartsWith("__pf_completed_", StringComparison.Ordinal));
}
