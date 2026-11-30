namespace PowerForge;

internal sealed class PowerShellCompilationPrerequisiteException(string prerequisite, string message, string fix)
    : InvalidOperationException(message)
{
    internal string Prerequisite { get; } = prerequisite;
    internal string Fix { get; } = fix;
}
