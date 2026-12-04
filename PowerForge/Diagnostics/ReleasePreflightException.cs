namespace PowerForge;

internal sealed class ReleasePreflightException : InvalidOperationException
{
    internal ReleasePreflightException(string status, string nextAction, Exception? inner = null)
        : base(status + Environment.NewLine + nextAction, inner)
    {
        Status = status;
        NextAction = nextAction;
    }

    internal string Status { get; }
    internal string NextAction { get; }

    internal void Report(ILogger logger)
    {
        logger.ReleaseStatus(ReleaseStatusKind.Failure, "Release preflight", Status + " · " + NextAction);
        if (logger.IsVerbose)
            logger.Verbose(ToString());
    }
}
