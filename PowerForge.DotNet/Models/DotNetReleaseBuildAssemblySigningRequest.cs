namespace PowerForge;

/// <summary>
/// Request describing which assemblies should be signed as part of a .NET release build.
/// </summary>
public sealed class DotNetReleaseBuildAssemblySigningRequest
{
    /// <summary>Release output path containing the assemblies.</summary>
    public string ReleasePath { get; set; } = string.Empty;

    /// <summary>Certificate store location used when searching for the signing certificate.</summary>
    public CertificateStoreLocation LocalStore { get; set; } = CertificateStoreLocation.CurrentUser;

    /// <summary>Certificate thumbprint used to select the signing certificate.</summary>
    public string CertificateThumbprint { get; set; } = string.Empty;

    /// <summary>RFC3161 timestamp server URL used during signing.</summary>
    public string TimeStampServer { get; set; } = string.Empty;

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    public string? TimestampFallbackUrl { get; set; }

    /// <summary>Absolute private local Windows directory for reusing verified assembly signatures across retries.</summary>
    public string? SigningCheckpointDirectory { get; set; }

    /// <summary>Glob patterns used to select which files should be signed.</summary>
    public string[] IncludePatterns { get; set; } = Array.Empty<string>();

    /// <summary>Explicit files to sign. When set, signing services can use these instead of enumerating <see cref="ReleasePath"/>.</summary>
    public string[]? FilePaths { get; set; }

    /// <summary>Explicitly replaces existing Authenticode signatures. Defaults to false.</summary>
    public bool OverwriteSigned { get; set; }

    /// <summary>
    /// Maximum number of files signed and timestamped at the same time after the first file.
    /// 1 signs serially; 0 uses <c>POWERFORGE_SIGNING_PARALLELISM</c> or the built-in default.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; }
}
