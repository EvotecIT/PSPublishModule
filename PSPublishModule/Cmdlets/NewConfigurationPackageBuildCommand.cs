using System.Collections;
using System.IO;
using System.Management.Automation;
using PowerForge;

namespace PSPublishModule;

/// <summary>
/// References an existing <c>project.build.json</c> package build from the module-build DSL.
/// </summary>
/// <remarks>
/// <para>
/// Use this cmdlet inside <c>Build-Module { }</c> when package build details already live in a JSON file and the
/// module build should coordinate with that package lane.
/// </para>
/// </remarks>
[Cmdlet(VerbsCommon.New, "ConfigurationProjectBuild")]
[OutputType(typeof(ConfigurationProjectBuildSegment))]
public sealed class NewConfigurationProjectBuildCommand : PSCmdlet
{
    /// <summary>Optional friendly name for this package build lane.</summary>
    [Parameter]
    public string? Name { get; set; }

    /// <summary>Path to an existing <c>project.build.json</c> file.</summary>
    [Parameter]
    [ValidateNotNullOrEmpty]
    public string ConfigPath { get; set; } = Path.Combine("Build", "project.build.json");

    /// <summary>Whether this project build lane is enabled. Defaults to true.</summary>
    [Parameter]
    public SwitchParameter Enabled { get; set; }

    /// <summary>Whether package outputs must be produced before the module lane runs.</summary>
    [Parameter]
    public SwitchParameter BuildBeforeModule { get; set; }

    /// <summary>Whether the resolved package version should be used as the unified release version source.</summary>
    [Parameter]
    public SwitchParameter UseAsReleaseVersionSource { get; set; }

    /// <summary>Whether package outputs should be exposed as a temporary local NuGet feed for the module lane.</summary>
    [Parameter]
    public SwitchParameter ProvideLocalNuGetFeed { get; set; }

    /// <summary>Whether project/package versions should be updated, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter UpdateVersions { get; set; }

    /// <summary>Whether package projects should be built/packed, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter Build { get; set; }

    /// <summary>Whether portable symbol packages should be created, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter IncludeSymbols { get; set; }

    /// <summary>Whether NuGet packages should be published, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter PublishNuget { get; set; }

    /// <summary>Whether package GitHub release publishing should be enabled, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter PublishGitHub { get; set; }

    /// <summary>Whether release ZIPs should be created, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter CreateReleaseZip { get; set; }

    /// <summary>Whether assemblies should be signed before packages are created, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter SignAssemblies { get; set; }

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    [Parameter] public string? TimestampFallbackUrl { get; set; }

    /// <summary>Absolute private local Windows directory for reusing verified assembly signatures across retries.</summary>
    [Parameter] public string? SigningCheckpointDirectory { get; set; }

    /// <summary>Maximum simultaneous assembly signing operations (1 to 32). Use 1 for hardware keys.</summary>
    [Parameter, ValidateRange(1, 32)] public int? SignParallelism { get; set; }

    /// <summary>Maximum concurrent aligned NuGet version lookups (1-32, default 4).</summary>
    [Parameter, ValidateRange(1, 32)] public int? VersionLookupParallelism { get; set; }

    /// <summary>Maximum concurrent project payload checks after MSBuild batch packing (1-32, default up to 8).</summary>
    [Parameter, ValidateRange(1, 32)] public int? PackageValidationParallelism { get; set; }

    /// <summary>Maximum concurrent publishes for isolated tool runtimes (1-8, default 2 with at least four logical processors, otherwise 1).</summary>
    [Parameter, ValidateRange(1, 8)] public int? ToolPublishParallelism { get; set; }

    /// <summary>Restore selected SDK projects together. Requires MSBuild batch packing and an output or staging path. Leave disabled for custom restore targets.</summary>
    [Parameter] public bool? GraphRestore { get; set; }

    /// <summary>Maximum concurrent independent remote NuGet uploads (1-32, default 4). Set to 1 for sequential uploads.</summary>
    [Parameter, ValidateRange(1, 32)] public int? PublishParallelism { get; set; }

    /// <summary>Whether copied dependency assemblies should also be signed, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter SignDependencyAssemblies { get; set; }

    /// <summary>Whether generated NuGet packages should be signed, overriding the referenced JSON when set.</summary>
    [Parameter]
    public SwitchParameter SignPackages { get; set; }

    /// <summary>Whether existing Authenticode assembly signatures may be replaced.</summary>
    [Parameter]
    public SwitchParameter OverwriteSignedAssemblies { get; set; }

    /// <summary>Whether existing NuGet package signatures may be replaced.</summary>
    [Parameter]
    public SwitchParameter OverwriteSignedPackages { get; set; }

    /// <summary>Additional project-build JSON overrides for less common fields.</summary>
    [Parameter]
    public IDictionary? Options { get; set; }

    /// <summary>Emits a project-build configuration segment.</summary>
    protected override void ProcessRecord()
    {
        WriteObject(new ConfigurationProjectBuildSegment
        {
            Configuration = new ProjectBuildConfigurationReference
            {
                Name = Normalize(Name),
                ConfigPath = ConfigPath,
                Enabled = BoundSwitchOrDefault(nameof(Enabled), Enabled, defaultValue: true),
                BuildBeforeModule = BuildBeforeModule.IsPresent,
                UseAsReleaseVersionSource = UseAsReleaseVersionSource.IsPresent,
                ProvideLocalNuGetFeed = ProvideLocalNuGetFeed.IsPresent,
                UpdateVersions = BoundSwitch(nameof(UpdateVersions), UpdateVersions),
                Build = BoundSwitch(nameof(Build), Build),
                IncludeSymbols = BoundSwitch(nameof(IncludeSymbols), IncludeSymbols),
                PublishNuget = BoundSwitch(nameof(PublishNuget), PublishNuget),
                PublishGitHub = BoundSwitch(nameof(PublishGitHub), PublishGitHub),
                CreateReleaseZip = BoundSwitch(nameof(CreateReleaseZip), CreateReleaseZip),
                SignAssemblies = BoundSwitch(nameof(SignAssemblies), SignAssemblies),
                TimestampFallbackUrl = Normalize(TimestampFallbackUrl),
                SigningCheckpointDirectory = Normalize(SigningCheckpointDirectory),
                SignParallelism = SignParallelism,
                VersionLookupParallelism = VersionLookupParallelism,
                PackageValidationParallelism = PackageValidationParallelism,
                ToolPublishParallelism = ToolPublishParallelism,
                PublishParallelism = PublishParallelism,
                GraphRestore = GraphRestore,
                SignDependencyAssemblies = BoundSwitch(nameof(SignDependencyAssemblies), SignDependencyAssemblies),
                SignPackages = BoundSwitch(nameof(SignPackages), SignPackages),
                OverwriteSignedAssemblies = BoundSwitch(nameof(OverwriteSignedAssemblies), OverwriteSignedAssemblies),
                OverwriteSignedPackages = BoundSwitch(nameof(OverwriteSignedPackages), OverwriteSignedPackages),
                Options = PackageBuildConfiguration.ToObjectDictionary(Options)
            }
        });
    }

    private bool? BoundSwitch(string name, SwitchParameter value)
        => MyInvocation.BoundParameters.ContainsKey(name) ? value.IsPresent : null;

    private bool BoundSwitchOrDefault(string name, SwitchParameter value, bool defaultValue)
        => MyInvocation.BoundParameters.ContainsKey(name) ? value.IsPresent : defaultValue;

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
}

/// <summary>
/// Creates inline .NET/NuGet package build configuration from the module-build DSL.
/// </summary>
/// <remarks>
/// <para>
/// This cmdlet mirrors the repository package build settings normally authored in <c>project.build.json</c>, allowing
/// <c>Build-Module { }</c> to remain the primary authoring surface for combined module and package publishing.
/// </para>
/// </remarks>
[Cmdlet(VerbsCommon.New, "ConfigurationPackageBuild")]
[OutputType(typeof(ConfigurationPackageBuildSegment))]
public sealed class NewConfigurationPackageBuildCommand : PSCmdlet
{
    /// <summary>Optional friendly name for this package build lane.</summary>
    [Parameter] public string? Name { get; set; }

    /// <summary>Whether this package build lane is enabled. Defaults to true.</summary>
    [Parameter] public SwitchParameter Enabled { get; set; }

    /// <summary>Whether package outputs must be produced before the module lane runs.</summary>
    [Parameter] public SwitchParameter BuildBeforeModule { get; set; }

    /// <summary>Whether the resolved package version should be used as the unified release version source.</summary>
    [Parameter] public SwitchParameter UseAsReleaseVersionSource { get; set; }

    /// <summary>Whether package outputs should be exposed as a temporary local NuGet feed for the module lane.</summary>
    [Parameter] public SwitchParameter ProvideLocalNuGetFeed { get; set; }

    /// <summary>Root path used for project discovery.</summary>
    [Parameter] public string? RootPath { get; set; }

    /// <summary>Global expected package version or X-pattern.</summary>
    [Parameter] public string? ExpectedVersion { get; set; }

    /// <summary>Per-project expected package version map.</summary>
    [Parameter] public IDictionary? ExpectedVersionMap { get; set; }

    /// <summary>Shared version tracks keyed by track name.</summary>
    [Parameter] public IDictionary? VersionTracks { get; set; }

    /// <summary>Repository files whose embedded versions follow a resolved project version.</summary>
    [Parameter] public ProjectVersionBinding[]? VersionBindings { get; set; }

    /// <summary>When true, <c>ExpectedVersionMap</c> acts as an include list.</summary>
    [Parameter] public SwitchParameter ExpectedVersionMapAsInclude { get; set; }

    /// <summary>When true, <c>ExpectedVersionMap</c> keys support wildcard matching.</summary>
    [Parameter] public SwitchParameter ExpectedVersionMapUseWildcards { get; set; }

    /// <summary>Align projects sharing an X-pattern to one next version based on the highest current package version in that group.</summary>
    [Parameter] public SwitchParameter AlignPackageVersions { get; set; }

    /// <summary>Project names to include.</summary>
    [Parameter] public string[]? IncludeProjects { get; set; }

    /// <summary>Project names to exclude.</summary>
    [Parameter] public string[]? ExcludeProjects { get; set; }

    /// <summary>Directory names to exclude from project discovery.</summary>
    [Parameter] public string[]? ExcludeDirectories { get; set; }

    /// <summary>NuGet sources used for version lookup.</summary>
    [Parameter] public string[]? NugetSource { get; set; }

    /// <summary>Whether prerelease versions can be considered during version lookup.</summary>
    [Parameter] public SwitchParameter IncludePrerelease { get; set; }

    /// <summary>Build configuration, usually Release or Debug.</summary>
    [Parameter] public string? Configuration { get; set; }

    /// <summary>Package output path override.</summary>
    [Parameter] public string? OutputPath { get; set; }

    /// <summary>Release ZIP output path override.</summary>
    [Parameter] public string? ReleaseZipOutputPath { get; set; }

    /// <summary>Staging root for project-build outputs.</summary>
    [Parameter] public string? StagingPath { get; set; }

    /// <summary>Whether to clean staging before the package build runs.</summary>
    [Parameter] public SwitchParameter CleanStaging { get; set; }

    /// <summary>Whether to produce a plan without executing package build steps.</summary>
    [Parameter] public SwitchParameter PlanOnly { get; set; }

    /// <summary>Plan output path.</summary>
    [Parameter] public string? PlanOutputPath { get; set; }

    /// <summary>Whether project/package versions should be updated.</summary>
    [Parameter] public SwitchParameter UpdateVersions { get; set; }

    /// <summary>Whether package projects should be built/packed.</summary>
    [Parameter] public SwitchParameter Build { get; set; }

    /// <summary>Pack strategy, for example PerProject or MSBuild.</summary>
    [Parameter] public string? PackStrategy { get; set; }

    /// <summary>Whether portable <c>.snupkg</c> symbol packages should be created.</summary>
    [Parameter] public SwitchParameter IncludeSymbols { get; set; }

    /// <summary>Whether NuGet packages should be published.</summary>
    [Parameter] public SwitchParameter PublishNuget { get; set; }

    /// <summary>Whether package GitHub release publishing should be enabled.</summary>
    [Parameter] public SwitchParameter PublishGitHub { get; set; }

    /// <summary>Whether release ZIPs should be created for package projects.</summary>
    [Parameter] public SwitchParameter CreateReleaseZip { get; set; }

    /// <summary>Whether GitHub Packages should be used as the NuGet version lookup and publish feed.</summary>
    [Parameter] public SwitchParameter UseGitHubPackages { get; set; }

    /// <summary>GitHub user or organization that owns the GitHub Packages NuGet feed.</summary>
    [Parameter] public string? GitHubPackagesOwner { get; set; }

    /// <summary>NuGet publish source.</summary>
    [Parameter] public string? PublishSource { get; set; }

    /// <summary>Inline NuGet publish API key. Prefer file or environment forms for automation.</summary>
    [Parameter] public string? PublishApiKey { get; set; }

    /// <summary>Path to a file containing the NuGet publish API key.</summary>
    [Parameter] public string? PublishApiKeyFilePath { get; set; }

    /// <summary>Environment variable containing the NuGet publish API key.</summary>
    [Parameter] public string? PublishApiKeyEnvName { get; set; }

    /// <summary>Whether duplicate NuGet packages should be skipped during push.</summary>
    [Parameter] public SwitchParameter SkipDuplicate { get; set; }

    /// <summary>Whether package publishing should stop on first failure.</summary>
    [Parameter] public SwitchParameter PublishFailFast { get; set; }

    /// <summary>Code signing certificate thumbprint for package signing.</summary>
    [Parameter] public string? CertificateThumbprint { get; set; }

    /// <summary>Certificate store location for package signing.</summary>
    [Parameter] public string? CertificateStore { get; set; }

    /// <summary>Timestamp server URL for package signing.</summary>
    [Parameter] public string? TimeStampServer { get; set; }

    /// <summary>Whether assemblies should be signed before packages are created.</summary>
    [Parameter] public SwitchParameter SignAssemblies { get; set; }

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    [Parameter] public string? TimestampFallbackUrl { get; set; }

    /// <summary>Absolute private local Windows directory for reusing verified assembly signatures across retries.</summary>
    [Parameter] public string? SigningCheckpointDirectory { get; set; }

    /// <summary>Maximum simultaneous assembly signing operations (1 to 32). Use 1 for hardware keys.</summary>
    [Parameter, ValidateRange(1, 32)] public int? SignParallelism { get; set; }

    /// <summary>Maximum concurrent aligned NuGet version lookups (1-32, default 4).</summary>
    [Parameter, ValidateRange(1, 32)] public int? VersionLookupParallelism { get; set; }

    /// <summary>Maximum concurrent project payload checks after MSBuild batch packing (1-32, default up to 8).</summary>
    [Parameter, ValidateRange(1, 32)] public int? PackageValidationParallelism { get; set; }

    /// <summary>Maximum concurrent publishes for isolated tool runtimes (1-8, default 2 with at least four logical processors, otherwise 1).</summary>
    [Parameter, ValidateRange(1, 8)] public int? ToolPublishParallelism { get; set; }

    /// <summary>Restore selected SDK projects together. Requires MSBuild batch packing and an output or staging path. Leave disabled for custom restore targets.</summary>
    [Parameter] public bool? GraphRestore { get; set; }

    /// <summary>Maximum concurrent independent remote NuGet uploads (1-32, default 4). Set to 1 for sequential uploads.</summary>
    [Parameter, ValidateRange(1, 32)] public int? PublishParallelism { get; set; }

    /// <summary>Whether copied dependency assemblies should also be signed.</summary>
    [Parameter] public SwitchParameter SignDependencyAssemblies { get; set; }

    /// <summary>Whether generated NuGet packages should be signed.</summary>
    [Parameter] public SwitchParameter SignPackages { get; set; }

    /// <summary>Whether existing Authenticode assembly signatures may be replaced.</summary>
    [Parameter] public SwitchParameter OverwriteSignedAssemblies { get; set; }

    /// <summary>Whether existing NuGet package signatures may be replaced.</summary>
    [Parameter] public SwitchParameter OverwriteSignedPackages { get; set; }

    /// <summary>NuGet version lookup credential user name.</summary>
    [Parameter] public string? NugetCredentialUserName { get; set; }

    /// <summary>NuGet version lookup credential secret.</summary>
    [Parameter] public string? NugetCredentialSecret { get; set; }

    /// <summary>Path to a file containing the NuGet version lookup credential secret.</summary>
    [Parameter] public string? NugetCredentialSecretFilePath { get; set; }

    /// <summary>Environment variable containing the NuGet version lookup credential secret.</summary>
    [Parameter] public string? NugetCredentialSecretEnvName { get; set; }

    /// <summary>Inline GitHub access token. Prefer file or environment forms for automation.</summary>
    [Parameter] public string? GitHubAccessToken { get; set; }

    /// <summary>Path to a file containing the GitHub access token.</summary>
    [Parameter] public string? GitHubAccessTokenFilePath { get; set; }

    /// <summary>Environment variable containing the GitHub access token.</summary>
    [Parameter] public string? GitHubAccessTokenEnvName { get; set; }

    /// <summary>GitHub owner/user name.</summary>
    [Parameter] public string? GitHubUsername { get; set; }

    /// <summary>GitHub repository name.</summary>
    [Parameter] public string? GitHubRepositoryName { get; set; }

    /// <summary>Whether GitHub releases should be marked prerelease.</summary>
    [Parameter] public SwitchParameter GitHubIsPreRelease { get; set; }

    /// <summary>Whether project name should be included in generated package GitHub tags. Defaults to true.</summary>
    [Parameter] public SwitchParameter GitHubIncludeProjectNameInTag { get; set; }

    /// <summary>Whether GitHub should generate release notes.</summary>
    [Parameter] public SwitchParameter GitHubGenerateReleaseNotes { get; set; }

    /// <summary>GitHub release name template or override.</summary>
    [Parameter] public string? GitHubReleaseName { get; set; }

    /// <summary>GitHub tag name override.</summary>
    [Parameter] public string? GitHubTagName { get; set; }

    /// <summary>GitHub tag template.</summary>
    [Parameter] public string? GitHubTagTemplate { get; set; }

    /// <summary>GitHub release mode, for example Single or PerProject.</summary>
    [Parameter] public string? GitHubReleaseMode { get; set; }

    /// <summary>Primary project used for single-release version resolution.</summary>
    [Parameter] public string? GitHubPrimaryProject { get; set; }

    /// <summary>GitHub tag conflict policy.</summary>
    [Parameter] public string? GitHubTagConflictPolicy { get; set; }

    /// <summary>Additional project-build options for fields not yet modeled as first-class parameters.</summary>
    [Parameter] public IDictionary? Options { get; set; }

    /// <summary>Emits an inline package-build configuration segment.</summary>
    protected override void ProcessRecord()
    {
        WriteObject(new ConfigurationPackageBuildSegment
        {
            Configuration = new PackageBuildConfiguration
            {
                Name = Normalize(Name),
                Enabled = BoundSwitchOrDefault(nameof(Enabled), Enabled, defaultValue: true),
                BuildBeforeModule = BuildBeforeModule.IsPresent,
                UseAsReleaseVersionSource = UseAsReleaseVersionSource.IsPresent,
                ProvideLocalNuGetFeed = ProvideLocalNuGetFeed.IsPresent,
                RootPath = Normalize(RootPath),
                ExpectedVersion = Normalize(ExpectedVersion),
                ExpectedVersionMap = PackageBuildConfiguration.ToStringDictionary(ExpectedVersionMap),
                VersionTracks = PackageBuildConfiguration.ToVersionTracksDictionary(VersionTracks),
                VersionBindings = VersionBindings,
                ExpectedVersionMapAsInclude = ExpectedVersionMapAsInclude.IsPresent,
                ExpectedVersionMapUseWildcards = ExpectedVersionMapUseWildcards.IsPresent,
                AlignPackageVersions = AlignPackageVersions.IsPresent,
                IncludeProjects = IncludeProjects,
                ExcludeProjects = ExcludeProjects,
                ExcludeDirectories = ExcludeDirectories,
                NugetSource = NugetSource,
                IncludePrerelease = IncludePrerelease.IsPresent,
                Configuration = Normalize(Configuration),
                OutputPath = Normalize(OutputPath),
                ReleaseZipOutputPath = Normalize(ReleaseZipOutputPath),
                StagingPath = Normalize(StagingPath),
                CleanStaging = BoundSwitch(nameof(CleanStaging), CleanStaging),
                PlanOnly = BoundSwitch(nameof(PlanOnly), PlanOnly),
                PlanOutputPath = Normalize(PlanOutputPath),
                UpdateVersions = BoundSwitch(nameof(UpdateVersions), UpdateVersions),
                Build = BoundSwitch(nameof(Build), Build),
                PackStrategy = Normalize(PackStrategy),
                IncludeSymbols = BoundSwitch(nameof(IncludeSymbols), IncludeSymbols),
                PublishNuget = BoundSwitch(nameof(PublishNuget), PublishNuget),
                PublishGitHub = BoundSwitch(nameof(PublishGitHub), PublishGitHub),
                CreateReleaseZip = BoundSwitch(nameof(CreateReleaseZip), CreateReleaseZip),
                UseGitHubPackages = UseGitHubPackages.IsPresent,
                GitHubPackagesOwner = Normalize(GitHubPackagesOwner),
                PublishSource = Normalize(PublishSource),
                PublishApiKey = PublishApiKey,
                PublishApiKeyFilePath = Normalize(PublishApiKeyFilePath),
                PublishApiKeyEnvName = Normalize(PublishApiKeyEnvName),
                SkipDuplicate = BoundSwitch(nameof(SkipDuplicate), SkipDuplicate),
                PublishFailFast = BoundSwitch(nameof(PublishFailFast), PublishFailFast),
                CertificateThumbprint = Normalize(CertificateThumbprint),
                CertificateStore = Normalize(CertificateStore),
                TimeStampServer = Normalize(TimeStampServer),
                SignAssemblies = BoundSwitch(nameof(SignAssemblies), SignAssemblies),
                TimestampFallbackUrl = Normalize(TimestampFallbackUrl),
                SigningCheckpointDirectory = Normalize(SigningCheckpointDirectory),
                SignParallelism = SignParallelism,
                VersionLookupParallelism = VersionLookupParallelism,
                PackageValidationParallelism = PackageValidationParallelism,
                ToolPublishParallelism = ToolPublishParallelism,
                PublishParallelism = PublishParallelism,
                GraphRestore = GraphRestore,
                SignDependencyAssemblies = BoundSwitch(nameof(SignDependencyAssemblies), SignDependencyAssemblies),
                SignPackages = BoundSwitch(nameof(SignPackages), SignPackages),
                OverwriteSignedAssemblies = BoundSwitch(nameof(OverwriteSignedAssemblies), OverwriteSignedAssemblies),
                OverwriteSignedPackages = BoundSwitch(nameof(OverwriteSignedPackages), OverwriteSignedPackages),
                NugetCredentialUserName = Normalize(NugetCredentialUserName),
                NugetCredentialSecret = NugetCredentialSecret,
                NugetCredentialSecretFilePath = Normalize(NugetCredentialSecretFilePath),
                NugetCredentialSecretEnvName = Normalize(NugetCredentialSecretEnvName),
                GitHubAccessToken = GitHubAccessToken,
                GitHubAccessTokenFilePath = Normalize(GitHubAccessTokenFilePath),
                GitHubAccessTokenEnvName = Normalize(GitHubAccessTokenEnvName),
                GitHubUsername = Normalize(GitHubUsername),
                GitHubRepositoryName = Normalize(GitHubRepositoryName),
                GitHubIsPreRelease = GitHubIsPreRelease.IsPresent,
                GitHubIncludeProjectNameInTag = BoundSwitchOrDefault(nameof(GitHubIncludeProjectNameInTag), GitHubIncludeProjectNameInTag, defaultValue: true),
                GitHubGenerateReleaseNotes = GitHubGenerateReleaseNotes.IsPresent,
                GitHubReleaseName = Normalize(GitHubReleaseName),
                GitHubTagName = Normalize(GitHubTagName),
                GitHubTagTemplate = Normalize(GitHubTagTemplate),
                GitHubReleaseMode = Normalize(GitHubReleaseMode),
                GitHubPrimaryProject = Normalize(GitHubPrimaryProject),
                GitHubTagConflictPolicy = Normalize(GitHubTagConflictPolicy),
                Options = PackageBuildConfiguration.ToObjectDictionary(Options)
            }
        });
    }

    private bool? BoundSwitch(string name, SwitchParameter value)
        => MyInvocation.BoundParameters.ContainsKey(name) ? value.IsPresent : null;

    private bool BoundSwitchOrDefault(string name, SwitchParameter value, bool defaultValue)
        => MyInvocation.BoundParameters.ContainsKey(name) ? value.IsPresent : defaultValue;

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
}

/// <summary>
/// Creates repo-level release coordination settings for a module and package build.
/// </summary>
[Cmdlet(VerbsCommon.New, "ConfigurationRelease")]
[OutputType(typeof(ConfigurationReleaseSegment))]
public sealed class NewConfigurationReleaseCommand : PSCmdlet
{
    /// <summary>Staged release root where upload-ready assets should be copied.</summary>
    [Parameter] public string? StageRoot { get; set; } = Path.Combine("Artefacts", "UploadReady");

    /// <summary>Source used to resolve the coordinated release version.</summary>
    [Parameter] public ReleaseVersionSource VersionSource { get; set; } = ReleaseVersionSource.Module;

    /// <summary>Explicit release version used when <see cref="VersionSource"/> is <see cref="ReleaseVersionSource.Manual"/>.</summary>
    [Parameter] public string? Version { get; set; }

    /// <summary>
    /// Primary package/project used when the version source is a package/project build.
    /// Required by <c>SynchronizeModuleVersion</c> to identify the package coordinated with module history.
    /// </summary>
    [Parameter] public string? PrimaryProject { get; set; }

    /// <summary>
    /// Coordinates the module and selected primary package on one version.
    /// This is enabled automatically when <c>VersionSource</c> is <c>ProjectBuild</c> or
    /// <c>PackageBuild</c> and <c>PrimaryProject</c> is configured.
    /// The next available module version becomes a floor for the primary package; a higher numeric package version still wins.
    /// At the same numeric version, a stable X-pattern candidate does not erase the configured module prerelease;
    /// explicit prerelease versions retain normal semantic-version ordering.
    /// <c>PrimaryProject</c> is required, and exactly one selected lane must run before the module and use
    /// <c>UseAsReleaseVersionSource</c>. Package groups using <c>AlignPackageVersions</c> are raised together.
    /// Publish runs resume a compatible incomplete checkpoint and skip destinations that already completed.
    /// </summary>
    [Parameter] public SwitchParameter SynchronizeModuleVersion { get; set; }

    /// <summary>
    /// Preserves the existing incomplete checkpoint even when the commit or requested version differs.
    /// Source and payload validation still apply.
    /// </summary>
    [Parameter] public SwitchParameter ResumeIncompleteRelease { get; set; }

    /// <summary>Archives the incomplete checkpoint and starts a fresh release.</summary>
    [Parameter, Alias("Fresh")] public SwitchParameter RestartRelease { get; set; }

    /// <summary>Changelog configuration from New-ConfigurationChangelog.</summary>
    [Parameter] public ReleaseChangelogConfiguration? Changelog { get; set; }

    /// <summary>
    /// Reuses the verified package and release archive payloads from an incomplete release without rebuilding or signing them again.
    /// Requires ResumeIncompleteRelease and its complete payload cache. Module preparation and destination checks still run.
    /// </summary>
    [Parameter] public SwitchParameter ReusePreparedPackages { get; set; }

    /// <summary>Retain validated release packages without publishing or installing them.</summary>
    [Parameter] public SwitchParameter PrepareOnly { get; set; }

    /// <summary>
    /// Saves the version numbers a publish run wrote into tracked files (module manifest, project files and other
    /// version metadata) to Git once every publish step succeeds. <c>Off</c> (default) leaves them uncommitted,
    /// <c>Commit</c> commits them locally and <c>Push</c> also pushes the commit to the branch's configured upstream.
    /// Only files whose changes are limited to version numbers are committed; other uncommitted work is left alone.
    /// Anything that goes wrong becomes a warning with the command to finish by hand, and never fails the release.
    /// </summary>
    [Parameter] public ReleaseVersionCommitMode CommitVersionChanges { get; set; }

    /// <summary>
    /// Checks recorded public NuGet.org packages, PowerShell Gallery modules and GitHub release assets.
    /// Inspect the verification report for pending, failed or skipped checks. Retry the report without running the publisher again.
    /// </summary>
    [Parameter] public SwitchParameter VerifyPublished { get; set; }

    /// <summary>Maximum time to wait for public destinations after publishing. Defaults to 7200 seconds.</summary>
    [Parameter, ValidateRange(1, 86400)] public int? VerificationTimeoutSeconds { get; set; }

    /// <summary>Preferred build order for high-level release lanes.</summary>
    [Parameter] public string[]? BuildOrder { get; set; }

    /// <summary>Preferred publish order for destinations such as NuGet, PowerShellGallery, and GitHub.</summary>
    [Parameter] public string[]? PublishOrder { get; set; }

    /// <summary>Emits a release coordination configuration segment.</summary>
    protected override void ProcessRecord()
    {
        WriteObject(new ConfigurationReleaseSegment
        {
            Configuration = new ReleaseConfiguration
            {
                StageRoot = Normalize(StageRoot),
                VersionSource = VersionSource,
                Version = Normalize(Version),
                PrimaryProject = Normalize(PrimaryProject),
                SynchronizeModuleVersion = SynchronizeModuleVersion.IsPresent ||
                    (!string.IsNullOrWhiteSpace(PrimaryProject) &&
                     VersionSource is ReleaseVersionSource.ProjectBuild or ReleaseVersionSource.PackageBuild),
                ResumeIncompleteRelease = ResumeIncompleteRelease.IsPresent,
                RestartRelease = RestartRelease.IsPresent,
                Changelog = Changelog,
                ReusePreparedPackages = ReusePreparedPackages.IsPresent,
                PrepareOnly = PrepareOnly.IsPresent,
                CommitVersionChanges = CommitVersionChanges,
                VerifyPublished = VerifyPublished.IsPresent,
                VerificationTimeoutSeconds = VerificationTimeoutSeconds,
                BuildOrder = BuildOrder,
                PublishOrder = PublishOrder
            }
        });
    }

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
}
