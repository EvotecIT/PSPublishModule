namespace PowerForge;

/// <summary>
/// Specification for repository-wide .NET package release (versioning, packing, publishing).
/// </summary>
public sealed class DotNetRepositoryReleaseSpec
{
    internal bool HasPendingVersionBindingChanges { get; set; }
    internal Action? RemotePublishAttempted { get; set; }
    // Only the release owner may opt a whole-inventory check into joint launch admission.
    internal bool ShareReleaseValidation { get; set; }
    internal Action<DotNetRepositoryReleaseResult>? VerifyReleaseVersionBeforePublishing { get; set; }
    internal string? ReleaseVersionFloor { get; set; }
    internal string? ReleaseVersionFloorProject { get; set; }
    internal string? ResolvedReleaseVersionFloorProject { get; set; }
    internal IReadOnlyDictionary<string, string>? PlannedVersionsByProject { get; set; }

    /// <summary>Root path of the repository to scan for projects.</summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>Optional project names to include (csproj file name without extension).</summary>
    public string[]? IncludeProjects { get; set; }

    /// <summary>Project names to exclude from packing/publishing.</summary>
    public string[]? ExcludeProjects { get; set; }

    /// <summary>Directory names to exclude from project discovery.</summary>
    public string[]? ExcludeDirectories { get; set; }

    /// <summary>
    /// Expected version or X-pattern (e.g., 1.2.X). When null/empty, no version stepping occurs.
    /// </summary>
    public string? ExpectedVersion { get; set; }

    /// <summary>
    /// Optional per-project expected versions (project name -> version or X-pattern).
    /// When provided, overrides <see cref="ExpectedVersion"/> for matching projects.
    /// </summary>
    public Dictionary<string, string>? ExpectedVersionsByProject { get; set; }

    /// <summary>When false, skips updating project files and uses existing csproj versions.</summary>
    public bool UpdateVersions { get; set; } = true;

    /// <summary>
    /// When true, only projects matching <see cref="ExpectedVersionsByProject"/> are included.
    /// </summary>
    public bool ExpectedVersionMapAsInclude { get; set; }

    /// <summary>
    /// When true, keys in <see cref="ExpectedVersionsByProject"/> may contain wildcards (*, ?).
    /// </summary>
    public bool ExpectedVersionMapUseWildcards { get; set; }

    /// <summary>
    /// When true, projects using the same X-pattern are stepped from the highest current
    /// package version found across that group and receive one aligned next version.
    /// </summary>
    public bool AlignPackageVersions { get; set; }

    /// <summary>
    /// Repository files whose embedded versions follow a resolved project version.
    /// Bindings are validated during plan mode and applied only when <see cref="UpdateVersions"/> is enabled.
    /// </summary>
    public IReadOnlyList<ProjectVersionBinding>? VersionBindings { get; set; }

    /// <summary>
    /// Project-build version tracks that need package-version alignment after project discovery.
    /// </summary>
    internal IReadOnlyList<ProjectBuildVersionAlignmentGroup>? VersionAlignmentGroups { get; set; }

    /// <summary>Sources used to resolve the current package version (v3 index or local path).</summary>
    public string[]? VersionSources { get; set; }

    /// <summary>Credential used for private version sources.</summary>
    public RepositoryCredential? VersionSourceCredential { get; set; }

    /// <summary>Credentials scoped to individual private version sources.</summary>
    public Dictionary<string, RepositoryCredential>? VersionSourceCredentials { get; set; }

    /// <summary>Whether to include prerelease versions during version resolution.</summary>
    public bool IncludePrerelease { get; set; }

    /// <summary>Build configuration for dotnet pack (Release/Debug).</summary>
    public string Configuration { get; set; } = "Release";

    /// <summary>Optional output path for generated packages.</summary>
    public string? OutputPath { get; set; }

    /// <summary>When true, runs dotnet pack.</summary>
    public bool Pack { get; set; } = true;

    /// <summary>When true, creates portable <c>.snupkg</c> symbol packages alongside primary packages.</summary>
    public bool IncludeSymbols { get; set; }

    /// <summary>Strategy used for packing selected projects.</summary>
    public DotNetRepositoryPackStrategy PackStrategy { get; set; } = DotNetRepositoryPackStrategy.PerProject;

    /// <summary>
    /// When true, creates one release ZIP containing files recorded by the current MSBuild
    /// output manifest for every evaluated target framework.
    /// </summary>
    public bool CreateReleaseZip { get; set; }

    /// <summary>Optional output path for release zips.</summary>
    public string? ReleaseZipOutputPath { get; set; }

    /// <summary>Certificate thumbprint used for signing assemblies and packages (optional).</summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>Certificate store location used to resolve the signing certificate.</summary>
    public CertificateStoreLocation CertificateStore { get; set; } = CertificateStoreLocation.CurrentUser;

    /// <summary>Timestamp server URL used during signing.</summary>
    public string? TimeStampServer { get; set; }

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    public string? TimestampFallbackUrl { get; set; }

    /// <summary>Absolute private local Windows directory for reusing verified assembly signatures across retries.</summary>
    public string? SigningCheckpointDirectory { get; set; }

    /// <summary>Maximum simultaneous assembly signing operations (1 to 32). Use 1 for hardware keys.</summary>
    public int? SignParallelism { get; set; }

    /// <summary>Maximum concurrent aligned NuGet version lookups (1-32, default 4).</summary>
    public int? VersionLookupParallelism { get; set; }

    /// <summary>Maximum concurrent project payload checks after MSBuild batch packing (1-32, default up to 8).</summary>
    public int? PackageValidationParallelism { get; set; }

    /// <summary>Maximum concurrent publishes for isolated tool runtimes (1-8, default 2 with at least four logical processors, otherwise 1).</summary>
    public int? ToolPublishParallelism { get; set; }

    /// <summary>Restore selected SDK projects together in MSBuild batch mode. Leave disabled for custom restore targets.</summary>
    public bool? GraphRestore { get; set; }

    /// <summary>Maximum concurrent independent remote NuGet uploads (1-32, default 4). Set to 1 for sequential uploads.</summary>
    public int? PublishParallelism { get; set; }

    /// <summary>Requests signing of build outputs before packing. Requires a certificate thumbprint.</summary>
    public bool SignAssemblies { get; set; }

    /// <summary>When true, assembly signing also signs copied dependency assemblies from build outputs.</summary>
    public bool SignDependencyAssemblies { get; set; }

    /// <summary>Explicitly replaces existing Authenticode assembly signatures. Defaults to false.</summary>
    public bool OverwriteSignedAssemblies { get; set; }

    /// <summary>Requests signing of generated NuGet packages. Requires a certificate thumbprint.</summary>
    public bool SignPackages { get; set; }

    /// <summary>Explicitly replaces existing NuGet package signatures. Defaults to false.</summary>
    public bool OverwriteSignedPackages { get; set; }

    /// <summary>When true, publishes packages with dotnet nuget push.</summary>
    public bool Publish { get; set; }

    /// <summary>Publish source URL (defaults to nuget.org v3 index).</summary>
    public string? PublishSource { get; set; }

    /// <summary>API key used for publishing packages.</summary>
    public string? PublishApiKey { get; set; }

    /// <summary>When publishing, skip duplicates on push.</summary>
    public bool SkipDuplicate { get; set; }

    /// <summary>When true, stop on the first publish/signing failure.</summary>
    public bool PublishFailFast { get; set; }

    /// <summary>
    /// When true, computes a plan without modifying project files, packing, or publishing.
    /// Planning invokes MSBuild evaluation and therefore observes evaluated properties and items,
    /// but it does not execute custom pack targets that mutate package dependencies. Projects that
    /// add or update references from pack targets must build packages and use artifact-based ordering.
    /// </summary>
    public bool WhatIf { get; set; }
}
