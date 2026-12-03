namespace PowerForge;

internal enum ReleaseStatusKind { Info, Success, Warning, Failure }

internal interface IReleaseStatusLogger
{
    void WriteReleaseStatus(ReleaseStatusKind kind, string destination, string detail);
}

internal static class ReleaseStatusLogging
{
    internal static void ReleaseStatus(this ILogger logger, ReleaseStatusKind kind, string destination, string detail)
    {
        if (logger is IReleaseStatusLogger statusLogger)
        {
            statusLogger.WriteReleaseStatus(kind, destination, detail);
            return;
        }

        string message = $"{destination}: {detail}";
        switch (kind)
        {
            case ReleaseStatusKind.Success: logger.Success(message); break;
            case ReleaseStatusKind.Warning: logger.Warn(message); break;
            case ReleaseStatusKind.Failure: logger.Error(message); break;
            default: logger.Info(message); break;
        }
    }
}
