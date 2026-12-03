namespace PowerForge;

/// <summary>A publish failure accompanied by a secret-free report from the publishing process.</summary>
public sealed class RepositoryPublishDiagnosticException : InvalidOperationException
{
    /// <summary>Diagnostic metadata from the attempted operation; contains no supplied secret values.</summary>
    public RepositoryDiagnosticReport Report { get; }

    internal string? PublishDetail { get; set; }
    internal bool IsTransientUpload { get; set; }
    internal bool VerifyGalleryVersionOnRetry { get; set; }

    internal string ShortPublishDetail()
    {
        const int limit = 210;
        string detail = System.Text.RegularExpressions.Regex.Replace(PublishDetail ?? Message, @"\s+", " ").Trim();
        return detail.Length <= limit ? detail : detail.Substring(0, limit - 3) + "...";
    }

    internal void WriteStatus(ILogger logger)
    {
        string action = VerifyGalleryVersionOnRetry
            ? "Run Publish again to verify the exact version and continue."
            : "Resolve the repository error, then run Publish again.";
        string destination = Report.RepositoryName.Equals("PSGallery", StringComparison.OrdinalIgnoreCase)
            ? "PowerShell Gallery"
            : Report.RepositoryName;
        logger.ReleaseStatus(ReleaseStatusKind.Failure, destination, ShortPublishDetail() + " · " + action);
        logger.Verbose(Message);
    }

    /// <summary>Creates a publish failure without retaining a potentially secret-bearing inner exception.</summary>
    public RepositoryPublishDiagnosticException(string message, RepositoryDiagnosticReport report) : base(message)
        => Report = report ?? throw new ArgumentNullException(nameof(report));
}
