namespace PowerForge;

/// <summary>Read-only verification evidence for a previously published release.</summary>
public sealed class PublishedReleaseVerificationReport
{
    /// <summary>The report format version.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>The coordinated release version.</summary>
    public string ReleaseVersion { get; set; } = string.Empty;

    /// <summary>Exact targets and their latest verification results.</summary>
    public PublishedReleaseVerificationCheck[] Checks { get; set; } = Array.Empty<PublishedReleaseVerificationCheck>();
}

/// <summary>A destination check and its current outcome.</summary>
public sealed class PublishedReleaseVerificationCheck
{
    /// <summary>Read-only target information for a subsequent verification pass.</summary>
    public PublishVerificationRequest Target { get; set; } = new();

    /// <summary>Elapsed time from starting the latest verification pass until this check finished, including indexing waits.</summary>
    public TimeSpan? VerificationDuration { get; set; }

    /// <summary>The latest observation, or null before verification starts.</summary>
    public PublishVerificationResult? Result { get; set; }
}
