namespace PowerForge;

/// <summary>
/// Transport policy options for managed module repository HTTP operations.
/// </summary>
public sealed class ManagedModuleRepositoryClientOptions
{
    /// <summary>
    /// Maximum number of retry attempts after the initial request for transient failures.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Initial delay before retrying a transient failure; doubles per attempt, capped at 30 seconds.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Waits before each further upload of a package the public PowerShell Gallery refused or did not answer for.
    /// Refusals such as HTTP 413 or a closed connection often last some minutes. A <see cref="MaxRetries"/> of 0 turns these off.
    /// </summary>
    internal IReadOnlyList<TimeSpan> GalleryUploadRetryDelays { get; set; } = new[]
    {
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10)
    };

    /// <summary>
    /// Optional timeout applied to each HTTP request attempt.
    /// </summary>
    public TimeSpan? RequestTimeout { get; set; } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Maximum package bytes accepted while downloading or copying a package.
    /// </summary>
    public long MaxPackageBytes { get; set; } = 1024L * 1024L * 1024L;

    /// <summary>
    /// Maximum concurrent HTTP connections allowed per repository host when the managed client owns the HTTP handler.
    /// </summary>
    public int MaxConnectionsPerServer { get; set; } = ManagedModuleConcurrencyDefaults.ResolveDefault();

    /// <summary>
    /// True when HTTP requests should use proxy configuration.
    /// </summary>
    public bool UseProxy { get; set; } = true;

    /// <summary>
    /// Optional explicit proxy address used by the managed repository client when it owns the HTTP handler.
    /// </summary>
    public Uri? ProxyAddress { get; set; }

    /// <summary>
    /// Optional proxy credential for explicit proxy connections.
    /// </summary>
    public RepositoryCredential? ProxyCredential { get; set; }

    /// <summary>
    /// True when the explicit proxy should be bypassed for local addresses.
    /// </summary>
    public bool BypassProxyOnLocal { get; set; } = true;

    /// <summary>
    /// Optional explicit user managed module catalog path used for repository metadata fallback.
    /// </summary>
    public string? ManagedModuleCatalogPath { get; set; }

    /// <summary>
    /// Optional explicit machine managed module catalog path used after the user catalog path.
    /// </summary>
    public string? MachineManagedModuleCatalogPath { get; set; }

    /// <summary>
    /// True to disable managed module catalog metadata fallback for this repository client.
    /// </summary>
    public bool DisableManagedModuleCatalog { get; set; }
}
