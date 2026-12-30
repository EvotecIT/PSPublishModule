namespace PowerForge;

/// <summary>
/// Request to prepare an App Store Connect distribution version for a processed build.
/// </summary>
public sealed class AppStoreConnectReleasePreparationRequest
{
    internal AppleReviewReplacement? Replacement { get; set; }

    /// <summary>App Store Connect API credential. Required when the request is executed by the default release runner.</summary>
    public AppStoreConnectApiCredential? Credential { get; set; }

    /// <summary>App Store Connect app id.</summary>
    public string AppId { get; set; } = string.Empty;

    /// <summary>App Store marketing version, for example 1.0.1.</summary>
    public string VersionString { get; set; } = string.Empty;

    /// <summary>Uploaded build number to select for the version.</summary>
    public string BuildNumber { get; set; } = string.Empty;

    /// <summary>Apple platform for the App Store version and uploaded build.</summary>
    public ApplePlatform Platform { get; set; } = ApplePlatform.iOS;

    /// <summary>Create the App Store version when it does not already exist.</summary>
    public bool CreateVersion { get; set; } = true;

    /// <summary>Select the matched build for the App Store version.</summary>
    public bool SelectBuild { get; set; } = true;

    /// <summary>Require the matched build to be valid and not expired before selecting it.</summary>
    public bool RequireValidBuild { get; set; } = true;

    /// <summary>Optional screenshot sync configuration to run after the version exists.</summary>
    public AppStoreConnectScreenshotSyncSpec? ScreenshotSpec { get; set; }

    /// <summary>Additional localized screenshot mappings, with their own path resolution roots.</summary>
    public AppStoreConnectReleaseScreenshotMapping[] ScreenshotMappings { get; set; } = Array.Empty<AppStoreConnectReleaseScreenshotMapping>();

    /// <summary>Optional localized metadata sync configuration to run after the version exists.</summary>
    public AppStoreConnectVersionMetadataSpec? MetadataSpec { get; set; }

    /// <summary>Additional localized version metadata configurations. Locale values must be unique across this array and MetadataSpec.</summary>
    public AppStoreConnectVersionMetadataSpec[] MetadataSpecs { get; set; } = Array.Empty<AppStoreConnectVersionMetadataSpec>();

    /// <summary>App-level metadata sync configurations to apply once per app.</summary>
    public AppStoreConnectAppInfoMetadataSpec[] AppInfoMetadataSpecs { get; set; } = Array.Empty<AppStoreConnectAppInfoMetadataSpec>();

    /// <summary>Deletes existing screenshots before uploading screenshots from the local spec.</summary>
    public bool ReplaceScreenshots { get; set; }

    /// <summary>Run a release readiness check after distribution preparation.</summary>
    public bool CheckReadiness { get; set; }

    /// <summary>Readiness check options. App/version/build/platform are filled from this request.</summary>
    public AppStoreConnectReleaseReadinessRequest? ReadinessRequest { get; set; }

    /// <summary>Base directory for resolving relative screenshot paths.</summary>
    public string BaseDirectory { get; set; } = Directory.GetCurrentDirectory();

    /// <summary>Exact release source commit expected by a reviewed screenshot manifest.</summary>
    public string? ExpectedSourceCommit { get; set; }

    /// <summary>Approved SHA-256 values keyed by absolute screenshot source path.</summary>
    internal IReadOnlyDictionary<string, string>? ExpectedScreenshotFileSha256 { get; set; }

    /// <summary>Approved SHA-256 of the exact ordered remote screenshot inventory.</summary>
    internal string? ExpectedScreenshotInventorySha256 { get; set; }
}

/// <summary>
/// Result of preparing an App Store Connect distribution version.
/// </summary>
public sealed class AppStoreConnectReleasePreparationResult
{
    /// <summary>App Store Connect app id.</summary>
    public string AppId { get; set; } = string.Empty;

    /// <summary>Prepared marketing version.</summary>
    public string VersionString { get; set; } = string.Empty;

    /// <summary>Prepared build number.</summary>
    public string BuildNumber { get; set; } = string.Empty;

    /// <summary>Prepared Apple platform.</summary>
    public ApplePlatform Platform { get; set; } = ApplePlatform.iOS;

    /// <summary>Matched or created App Store version when version-scoped preparation was requested.</summary>
    public AppStoreConnectVersionInfo? Version { get; set; }

    /// <summary>Matched App Store Connect build.</summary>
    public AppStoreConnectBuildInfo? Build { get; set; }

    /// <summary>Whether the App Store version was created by this run.</summary>
    public bool CreatedVersion { get; set; }

    /// <summary>Whether the requested build was selected by this run.</summary>
    public bool SelectedBuild { get; set; }

    /// <summary>Build id that was selected before this run, if any.</summary>
    public string? PreviousBuildId { get; set; }

    /// <summary>Screenshot sync result when screenshots were configured.</summary>
    public AppStoreConnectScreenshotSyncResult? Screenshots { get; set; }

    /// <summary>Screenshot sync results for every configured locale, in configuration order.</summary>
    public AppStoreConnectScreenshotSyncResult[] ScreenshotResults { get; set; } = Array.Empty<AppStoreConnectScreenshotSyncResult>();

    /// <summary>First metadata sync result, retained for single-localization callers. MetadataResults contains every locale.</summary>
    public AppStoreConnectVersionMetadataSyncResult? Metadata { get; set; }

    /// <summary>Version metadata sync results for every configured locale, in configuration order.</summary>
    public AppStoreConnectVersionMetadataSyncResult[] MetadataResults { get; set; } = Array.Empty<AppStoreConnectVersionMetadataSyncResult>();

    /// <summary>App-level metadata sync results when App Information metadata was configured.</summary>
    public AppStoreConnectAppInfoMetadataSyncResult[] AppInfoMetadataResults { get; set; } = Array.Empty<AppStoreConnectAppInfoMetadataSyncResult>();

    /// <summary>Release readiness result when requested.</summary>
    public AppStoreConnectReleaseReadinessResult? Readiness { get; set; }

    /// <summary>Preparation messages useful for release logs.</summary>
    public string[] Messages { get; set; } = Array.Empty<string>();
}

/// <summary>A localized screenshot mapping and the directory owning its relative paths.</summary>
public sealed class AppStoreConnectReleaseScreenshotMapping
{
    /// <summary>Localized screenshot configuration.</summary>
    public AppStoreConnectScreenshotSyncSpec Spec { get; set; } = new();

    /// <summary>Directory used to resolve screenshot and approval manifest paths.</summary>
    public string BaseDirectory { get; set; } = Directory.GetCurrentDirectory();
}
