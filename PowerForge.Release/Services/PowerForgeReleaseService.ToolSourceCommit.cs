namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    private static string? CaptureToolSourceCommit(string projectRoot, CancellationToken cancellationToken)
        => string.IsNullOrWhiteSpace(projectRoot)
            ? null
            : ReleaseSourceCommit.Capture(projectRoot, cancellationToken);

    internal static string? ResolveBuiltToolSourceCommit(PowerForgeReleaseResult builtResult)
    {
        if (!string.IsNullOrWhiteSpace(builtResult.ToolSourceCommitSha))
            return builtResult.ToolSourceCommitSha;
        if (GitObjectId.IsFull(builtResult.DotNetSourceCommitSha))
            return builtResult.DotNetSourceCommitSha;
        return null;
    }
}
