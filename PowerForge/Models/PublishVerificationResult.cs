namespace PowerForge;

/// <summary>
/// Result returned by the shared publish verification host service.
/// </summary>
public sealed class PublishVerificationResult
{
    /// <summary>Verification outcome.</summary>
    public PublishVerificationStatus Status { get; set; }

    /// <summary>Human-readable verification summary.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Earliest UTC time when a throttled destination can be checked again.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RetryNotBeforeUtc { get; set; }

    /// <summary>Whether the exact version appeared in the NuGet flat-container index.</summary>
    public bool Indexed { get; set; }

    /// <summary>Whether the full package was successfully downloaded.</summary>
    public bool Downloaded { get; set; }

    /// <summary>Whether NuGet validated the downloaded package against the submitted content hash.</summary>
    public bool ContentVerified { get; set; }

    internal bool Retryable { get; set; }
}
