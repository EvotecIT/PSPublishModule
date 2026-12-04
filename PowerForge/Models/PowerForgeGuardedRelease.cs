namespace PowerForge;

/// <summary>Operations available when releasing from an exact, clean Git source.</summary>
public enum PowerForgeGuardedReleaseOperation
{
    /// <summary>Plan the configured release.</summary>
    Plan,
    /// <summary>Update project and module version metadata without signing or publishing.</summary>
    PrepareMetadata,
    /// <summary>Build a signed local candidate.</summary>
    Prepare,
    /// <summary>Publish the authorized version or recover its verified public release.</summary>
    Publish
}

internal sealed class PowerForgeGuardedReleaseRequest
{
    public PowerForgeGuardedReleaseOperation Operation { get; set; }
    public string ConfigPath { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string ExpectedSourceRevision { get; set; } = string.Empty;
    public string? SourceRepositoryRoot { get; set; }
    public string? ExpectedToolRevision { get; set; }
    public string? PublicationConfirmation { get; set; }
    public string? ReceiptPath { get; set; }
    public string? GitHubTokenEnvironmentVariable { get; set; }
    public string? ModuleHostPath { get; set; }
    public CancellationToken CancellationToken { get; set; }
}

internal sealed class PowerForgeModuleMetadataRequest
{
    public PowerForgeModuleMetadataRequest(
        string configPath, string version, string stagingPath, string preparedManifestPath, string? expectedConfigurationHash)
    {
        ConfigPath = configPath;
        Version = version;
        StagingPath = stagingPath;
        PreparedManifestPath = preparedManifestPath;
        ExpectedConfigurationHash = expectedConfigurationHash;
    }

    public string ConfigPath { get; }
    public string Version { get; }
    public string StagingPath { get; }
    public string PreparedManifestPath { get; }
    public string? ExpectedConfigurationHash { get; }
}

internal sealed class PowerForgeGuardedReleaseResult
{
    public bool Success { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string? Commit { get; set; }
    public string? ToolCommit { get; set; }
    public string? ReleaseSourceRoot { get; set; }
    public string? CertificateThumbprint { get; set; }
    public DateTime? CertificateExpiresUtc { get; set; }
    public GuardedReleaseRecovery? GitHubRecovery { get; set; }
    public string? EffectiveConfigPath { get; set; }
    public string? EffectiveConfigSha256 { get; set; }
    public string? ReceiptPath { get; set; }
    /// <summary>Whether the release checkout had uncommitted or untracked changes when the release started.</summary>
    public bool? SourceDirty { get; set; }
    /// <summary>Changed paths, relative to the release checkout, observed when the release started.</summary>
    public string[] SourceDirtyPaths { get; set; } = Array.Empty<string>();
    public string? ErrorMessage { get; set; }
    public string? ReceiptError { get; set; }
}

internal sealed class GuardedReleaseRecovery
{
    public bool ReuseEnabled { get; set; }
    public bool RegistryRecovery { get; set; } = true;
    public string TagName { get; set; } = string.Empty;
    public long? ReleaseId { get; set; }
    public string[] PublishedPackages { get; set; } = Array.Empty<string>();
    public bool ModulePublished { get; set; }
}
