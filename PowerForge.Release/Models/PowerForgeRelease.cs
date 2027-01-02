using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>
/// Unified repository release configuration that can drive package and tool outputs from one JSON file.
/// </summary>
internal sealed class PowerForgeReleaseSpec
{
    [JsonIgnore]
    internal string? LoadedConfigurationPath { get; set; }

    [JsonIgnore]
    internal string? LoadedConfigurationSha256 { get; set; }

    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    public int SchemaVersion { get; set; } = 1;

    public PowerForgeModuleReleaseOptions? Module { get; set; }

    public ProjectBuildConfiguration? Packages { get; set; }

    public PowerForgeToolReleaseSpec? Tools { get; set; }

    public PowerForgeAppleReleaseOptions? AppleApps { get; set; }

    public PowerForgeWorkspaceValidationOptions? WorkspaceValidation { get; set; }

    public PowerForgeReleaseValidationOptions? Validation { get; set; }

    public PowerForgeReleaseOutputsOptions Outputs { get; set; } = new();

    public PowerForgeReleaseGitHubOptions? GitHub { get; set; }

    public PowerForgeVirusTotalOptions? VirusTotal { get; set; }

    public PowerForgeReleaseWingetOptions? Winget { get; set; }

    public PowerForgeReleaseScoopOptions? Scoop { get; set; }

    /// <summary>
    /// Saves the version numbers the release wrote into tracked files to Git after every publish step succeeds:
    /// <c>Off</c> (default), <c>Commit</c> or <c>Push</c>. Problems become a warning and never fail the release.
    /// </summary>
    public ReleaseVersionCommitMode CommitVersionChanges { get; set; }
}

/// <summary>
/// Host-facing request for executing a unified release workflow.
/// </summary>
internal sealed class PowerForgeReleaseRequest : IPowerForgeWingetSubmissionRequest
{
    internal string? ResolvedReleaseVersion { get; set; }
    internal IPowerForgeReleaseProgressReporter? Progress { get; set; }
    internal CancellationToken CancellationToken { get; set; }
    internal string? ExactConfigurationContent { get; set; }
    internal string? LoadedConfigurationSha256 { get; set; }
    internal string? EffectiveConfigurationPath { get; set; }

    internal string[] GeneratedProvenancePaths { get; set; } = Array.Empty<string>();
    internal string? GuardedReceiptPath { get; set; }
    internal string? GuardedModuleConfigurationHash { get; set; }
    internal string? GuardedDotNetConfigurationSourcePath { get; set; }

    internal string? SourceRepositoryRoot { get; set; }

    internal string? ExpectedSourceRevision { get; set; }

    /// <summary>Local changes present in <see cref="SourceRepositoryRoot"/> when the release started.</summary>
    internal SourceTreeLocalChanges? SourceLocalChangesAtStart { get; set; }

    internal string[] SourceInputPaths { get; set; } = Array.Empty<string>();

    internal string[] SourceRootPaths { get; set; } = Array.Empty<string>();

    internal DotNetPublishPlan? DotNetPublishPlan { get; set; }

    internal DotNetRepositoryReleaseSpec? PackageBuildSpec { get; set; }

    public string ConfigPath { get; set; } = string.Empty;

    public bool PlanOnly { get; set; }

    public bool ValidateOnly { get; set; }

    /// <summary>
    /// Allows an explicitly isolated validation run to materialize Apple projects and resolve
    /// the exact target identity used by screenshot evidence admission.
    /// </summary>
    internal bool AppleResolveTargetIdentities { get; set; }

    public bool PackagesOnly { get; set; }

    public bool ModuleOnly { get; set; }

    public bool ToolsOnly { get; set; }

    public bool AppleOnly { get; set; }

    /// <summary>
    /// Prevents configured Apple application lanes from running while other unified release lanes execute.
    /// </summary>
    public bool SkipAppleApps { get; set; }

    internal bool CheckpointAppleApps { get; set; }

    internal bool CaptureModuleArtifactProvenance { get; set; }

    internal bool ModulePublisherActive { get; set; }

    /// <summary>
    /// Defers after-staging validation until an external signing checkpoint has replaced the staged artifacts.
    /// </summary>
    internal bool DeferAfterStagingValidation { get; set; }

    /// <summary>Build Apple archives from a private detached exact-commit source worktree.</summary>
    internal bool RequireImmutableAppleSourceSnapshot { get; set; }

    public bool? PublishNuget { get; set; }

    public bool? PublishProjectGitHub { get; set; }

    public bool? PublishToolGitHub { get; set; }

    public string? Configuration { get; set; }

    /// <summary>
    /// Exact x.y.z version override for an explicitly tool-only release.
    /// </summary>
    public string? ReleaseVersion { get; set; }

    /// <summary>Directory containing the versioned native PowerForge archives produced on each target OS.</summary>
    public string? NativeArchiveRoot { get; set; }

    public string? ModuleFramework { get; set; }

    public string? ModuleHostPath { get; set; }

    public ConfigurationGateMode? ModuleRunMode { get; set; }

    public bool? ModuleNoDotnetBuild { get; set; }

    public string? ModuleVersion { get; set; }

    public string? ModulePreReleaseTag { get; set; }

    internal string? ModuleStagingPath { get; set; }

    public bool? ModuleNoSign { get; set; }

    public bool? ModuleSkipInstall { get; set; }

    public bool? ModuleSignModule { get; set; }

    internal bool? ModuleIncludePublishing { get; set; }

    public int? ModuleTimeoutSeconds { get; set; }

    public string? ModuleCertificateThumbprint { get; set; }

    public bool? ModuleSignIncludeBinaries { get; set; }

    public bool? ModuleSignIncludeInternals { get; set; }

    public bool? ModuleSignIncludeExe { get; set; }

    public string? ModuleDiagnosticsBaselinePath { get; set; }

    public bool? ModuleGenerateDiagnosticsBaseline { get; set; }

    public bool? ModuleUpdateDiagnosticsBaseline { get; set; }

    public bool? ModuleFailOnNewDiagnostics { get; set; }

    public string? ModuleFailOnDiagnosticsSeverity { get; set; }

    public bool SkipRestore { get; set; }

    public bool SkipBuild { get; set; }

    /// <summary>Project DSL explicitly requested a separate build before no-build publish.</summary>
    internal bool SeparateBuildRequested { get; set; }

    public bool SkipWorkspaceValidation { get; set; }

    public string? WorkspaceConfigPath { get; set; }

    public string? WorkspaceProfile { get; set; }

    public string? WorkspaceTestimoXRoot { get; set; }

    public string[] WorkspaceEnableFeatures { get; set; } = Array.Empty<string>();

    public string[] WorkspaceDisableFeatures { get; set; } = Array.Empty<string>();

    public string? OutputRoot { get; set; }

    public string? StageRoot { get; set; }

    public string? ManifestJsonPath { get; set; }

    public bool AllowOutputOutsideProjectRoot { get; set; }

    public bool AllowManifestOutsideProjectRoot { get; set; }

    public string? ChecksumsPath { get; set; }

    public bool SkipReleaseChecksums { get; set; }

    public bool? KeepSymbols { get; set; }

    public bool? EnableSigning { get; set; }

    public string? SignProfile { get; set; }

    public string? SignToolPath { get; set; }

    public string? SignThumbprint { get; set; }

    public string? SignSubjectName { get; set; }

    public DotNetPublishPolicyMode? SignOnMissingTool { get; set; }

    public DotNetPublishPolicyMode? SignOnFailure { get; set; }

    public int? SignTimeoutSeconds { get; set; }

    public string? SignTimestampUrl { get; set; }

    public string? SignDescription { get; set; }

    public string? SignUrl { get; set; }

    public string? SignCsp { get; set; }

    public string? SignKeyContainer { get; set; }

    public string? PackageSignThumbprint { get; set; }

    public string? PackageSignStore { get; set; }

    public string? PackageSignTimestampUrl { get; set; }

    public bool? SubmitWinget { get; set; }

    public PowerForgeWingetSubmissionMode? WingetSubmitMode { get; set; }

    public string? WingetSubmitToolPath { get; set; }

    public string? WingetSubmitToken { get; set; }

    public string? WingetSubmitTokenFilePath { get; set; }

    public string? WingetSubmitTokenEnvName { get; set; }

    public string? WingetSubmitPrTitle { get; set; }

    public bool? WingetSubmitNoOpen { get; set; }

    public bool? WingetSubmitReplace { get; set; }

    public string? WingetSubmitReplaceVersion { get; set; }

    public bool? WingetSubmitAllowInteractiveAuthentication { get; set; }

    public int? WingetSubmitTimeoutSeconds { get; set; }

    public Dictionary<string, string> InstallerMsBuildProperties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string[] Targets { get; set; } = Array.Empty<string>();

    public string[] Runtimes { get; set; } = Array.Empty<string>();

    public string[] Frameworks { get; set; } = Array.Empty<string>();

    public DotNetPublishStyle[] Styles { get; set; } = Array.Empty<DotNetPublishStyle>();

    public PowerForgeToolReleaseFlavor[] Flavors { get; set; } = Array.Empty<PowerForgeToolReleaseFlavor>();

    public PowerForgeReleaseToolOutputKind[] ToolOutputs { get; set; } = Array.Empty<PowerForgeReleaseToolOutputKind>();

    public PowerForgeReleaseToolOutputKind[] SkipToolOutputs { get; set; } = Array.Empty<PowerForgeReleaseToolOutputKind>();

    public PowerForgeAppleReleaseAction AppleAction { get; set; } = PowerForgeAppleReleaseAction.Configured;

    public string? AppleMarketingVersion { get; set; }

    public string? AppleSourceCommit { get; set; }

    public string? AppleExpectedPlanSha256 { get; set; }

    /// <summary>Stable target names or schemes that should receive the build through internal TestFlight.</summary>
    public string[] AppleShipTestFlightTargets { get; set; } = Array.Empty<string>();

    /// <summary>Stable target names or schemes that should be submitted to App Store Review.</summary>
    public string[] AppleShipAppStoreTargets { get; set; } = Array.Empty<string>();

    /// <summary>Reuse already-delivered remote screenshots instead of publishing local screenshot bytes.</summary>
    public bool AppleShipReuseRemoteScreenshots { get; set; } = true;

    /// <summary>Submit explicitly selected external TestFlight targets to Beta App Review as part of Ship.</summary>
    public bool AppleShipSubmitBetaReview { get; set; }
    public bool AppleContinue { get; set; }
    public string? AppleReplaceReview { get; set; }
    public bool AppleConfirmReplacement { get; set; }

    /// <summary>Checkpoint-only archive hashes keyed by stable Apple target name.</summary>
    internal Dictionary<string, string> AppleExpectedArchiveSha256ByTarget { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool AppleActionConfirmed { get; set; }

    /// <summary>Explicitly authorize deliberate recovery after independently verifying the remote Apple operation.</summary>
    public bool AppleAdoptExistingBuild { get; set; }

    public bool? AppleResume { get; set; }

    public bool? AppleWaitForProcessing { get; set; }

    public int? AppleProcessingTimeoutSeconds { get; set; }

    public int? ApplePollIntervalSeconds { get; set; }

    public bool AppleSummaryOnly { get; set; }
}

/// <summary>
/// Aggregate result for a unified release run.
/// </summary>
internal sealed class PowerForgeReleaseResult
{
    public bool Success { get; set; }

    /// <summary>Outcome of saving the release's version changes to Git, when that step ran.</summary>
    public ReleaseVersionCommitResult? VersionCommit { get; set; }

    /// <summary>True when the lanes this run selected publish something (resolved before any version is stamped).</summary>
    internal bool PublishesFromSelectedLanes { get; set; }

    public string? ErrorMessage { get; set; }

    public string ConfigPath { get; set; } = string.Empty;

    public bool RegistryPublishingSkippedForVerifiedGitHubRecovery { get; set; }

    public PowerForgeModuleReleasePlanSummary? ModulePlan { get; set; }

    public ModuleBuildHostExecutionResult? Module { get; set; }

    /// <summary>Module build checkout commit retained for unified GitHub publication without clean-source attestation.</summary>
    public string? ModuleSourceCommitSha { get; set; }

    public ModuleBuildHostExecutionResult? ModulePublication { get; set; }

    public string[] ModuleAssets { get; set; } = Array.Empty<string>();

    public string[] ModuleProducedAssets { get; set; } = Array.Empty<string>();

    public PowerForgeModulePackageReleaseCheckpoint[] ModulePackagePlans { get; set; } =
        Array.Empty<PowerForgeModulePackageReleaseCheckpoint>();

    public PowerForgeModulePackagePublicationResult[] ModulePackagePublications { get; set; } =
        Array.Empty<PowerForgeModulePackagePublicationResult>();

    public ProjectBuildHostExecutionResult? Packages { get; set; }

    public PowerForgeToolReleasePlan? ToolPlan { get; set; }

    public PowerForgeToolReleaseResult? Tools { get; set; }

    public DotNetPublishPlan? DotNetToolPlan { get; set; }

    public DotNetPublishResult? DotNetTools { get; set; }

    /// <summary>Exact source commit bound to the built DotNet release and retained across publish checkpoints.</summary>
    public string? DotNetSourceCommitSha { get; set; }

    /// <summary>Tool build checkout commit retained for later per-target GitHub publication, without requiring clean-source attestation.</summary>
    public string? ToolSourceCommitSha { get; set; }

    public PowerForgeAppleReleasePlan? AppleAppPlan { get; set; }

    public PowerForgeAppleAppReleaseResult[] AppleApps { get; set; } = Array.Empty<PowerForgeAppleAppReleaseResult>();

    public PowerForgeAppleReleaseReceipt? AppleReceipt { get; set; }

    public WorkspaceValidationPlan? WorkspaceValidationPlan { get; set; }

    public WorkspaceValidationResult? WorkspaceValidation { get; set; }

    public PowerForgeReleaseValidationResult[] ReleaseValidations { get; set; } =
        Array.Empty<PowerForgeReleaseValidationResult>();

    internal ReleaseValidationIntegrityCheckpoint? ReleaseValidationIntegrity { get; set; }

    public PowerForgeToolGitHubReleaseResult[] ToolGitHubReleases { get; set; } = Array.Empty<PowerForgeToolGitHubReleaseResult>();

    public PowerForgeToolGitHubReleaseResult[] ToolGitHubReleasePlans { get; set; } = Array.Empty<PowerForgeToolGitHubReleaseResult>();

    public string[] ReleaseAssets { get; set; } = Array.Empty<string>();

    public PowerForgeReleaseAssetEntry[] ReleaseAssetEntries { get; set; } = Array.Empty<PowerForgeReleaseAssetEntry>();

    public PowerForgeUnifiedGitHubReleaseResult? UnifiedGitHubRelease { get; set; }

    public VirusTotalMonitorPublishResult? VirusTotalMonitor { get; set; }

    public string? VirusTotalMonitorReceiptPath { get; set; }

    public string? ReleaseManifestPath { get; set; }

    public string? ReleaseChecksumsPath { get; set; }

    public string[] WingetManifestPaths { get; set; } = Array.Empty<string>();

    public PowerForgeWingetManifestArtifact[] WingetManifests { get; set; } = Array.Empty<PowerForgeWingetManifestArtifact>();

    public PowerForgeWingetSubmissionPlan? WingetSubmissionPlan { get; set; }

    public PowerForgeWingetSubmissionResult? WingetSubmission { get; set; }
}

/// <summary>
/// Optional output settings for unified release aggregation.
/// </summary>
internal sealed class PowerForgeReleaseOutputsOptions
{
    public string? ManifestJsonPath { get; set; }

    public string? ChecksumsPath { get; set; }

    /// <summary>Optional generated consumer lock manifest for the standalone PowerForge tool.</summary>
    public string? PowerForgeToolManifestPath { get; set; }

    /// <summary>Additional tracked release files included in staging, checksums, and the unified GitHub release.</summary>
    public string[] AdditionalAssetPaths { get; set; } = Array.Empty<string>();

    /// <summary>Verified native PowerForge archives keyed by runtime.</summary>
    public Dictionary<string, string> NativePowerForgeArchivePaths { get; set; } = new();

    public PowerForgeReleaseStagingOptions? Staging { get; set; }
}

internal sealed class PowerForgeReleaseStagingOptions
{
    public string? RootPath { get; set; }

    public string ModulesPath { get; set; } = "modules";

    public string PackagesPath { get; set; } = "nuget";

    public string PortablePath { get; set; } = "portable";

    public string InstallerPath { get; set; } = "installer";

    public string StorePath { get; set; } = "store";

    public string ToolsPath { get; set; } = "tools";

    public string MetadataPath { get; set; } = "metadata";

    public string OtherPath { get; set; } = "assets";

    public string? ModulesNameTemplate { get; set; }

    public string? PackagesNameTemplate { get; set; }

    public string? PortableNameTemplate { get; set; }

    public string? InstallerNameTemplate { get; set; }

    public string? StoreNameTemplate { get; set; }

    public string? ToolsNameTemplate { get; set; }

    public string? MetadataNameTemplate { get; set; }

    public string? OtherNameTemplate { get; set; }
}

internal sealed class PowerForgeReleaseGitHubOptions
{
    public bool Publish { get; set; }

    public PowerForgeReleaseVersionSource VersionSource { get; set; } = PowerForgeReleaseVersionSource.Auto;

    public string? Owner { get; set; }

    public string? Repository { get; set; }

    public string? Token { get; set; }

    public string? TokenFilePath { get; set; }

    public string? TokenEnvName { get; set; }

    /// <summary>Optional exact commit, or HEAD resolved and verified from the clean DotNet publish checkout, used for the unified release tag.</summary>
    public string? Commitish { get; set; }

    public bool GenerateReleaseNotes { get; set; } = true;

    /// <summary>Create the unified GitHub release as a draft so its exact assets can be qualified before promotion.</summary>
    public bool IsDraft { get; set; }

    public bool IsPreRelease { get; set; }

    public bool ReuseExistingRelease { get; set; }

    public bool RequireExpectedExistingRelease { get; set; }

    public long? ExpectedExistingReleaseId { get; set; }

    public bool RequirePublishedStableRelease { get; set; }

    public bool ReplaceExistingAssets { get; set; }

    /// <summary>
    /// During verified recovery, replace locally rebuilt NuGet assets with the exact bytes already
    /// published by the configured package source before regenerating checksums and uploading.
    /// </summary>
    public bool RequirePublishedNuGetAssets { get; set; }

    /// <summary>Seconds to allow each NuGet package to become available for exact-byte restoration.</summary>
    public int? NuGetIndexingTimeoutSeconds { get; set; }

    /// <summary>
    /// During verified recovery, replace rebuilt module archive payloads with the exact module
    /// files already published by <see cref="PublishedModuleSource"/> before checksums are regenerated.
    /// </summary>
    public bool RequirePublishedModuleAssets { get; set; }

    /// <summary>NuGet repository source containing the already-published module package used for recovery.</summary>
    public string? PublishedModuleSource { get; set; }

    /// <summary>Restore registry-published payloads before creating the first GitHub release for the exact commit.</summary>
    public bool RecoverPublishedRegistryAssetsBeforeGitHubRelease { get; set; }

    /// <summary>The exact module version was already present in the public gallery at recovery preflight.</summary>
    public bool PublishedModuleAlreadyExists { get; set; }

    public string? TagTemplate { get; set; }

    public string? ReleaseNameTemplate { get; set; }
}

internal enum PowerForgeReleaseVersionSource
{
    Auto,
    Module,
    Packages,
    Assets
}

internal enum PowerForgeReleaseToolOutputKind
{
    Tool,
    Portable,
    Installer,
    Store
}

internal sealed class PowerForgeModuleReleaseOptions
{
    public string? RepositoryRoot { get; set; }

    public string? ModuleName { get; set; }

    public string? ConfigPath { get; set; }

    public string? ScriptPath { get; set; }

    public string? ModulePath { get; set; }

    public string? ManifestPath { get; set; }

    public bool IncludesPackages { get; set; }

    public bool SynchronizeVersionWithPackages { get; set; }

    public string? VersionPrimaryProject { get; set; }

    public string? Framework { get; set; }

    public bool? NoDotnetBuild { get; set; }

    public string? ModuleVersion { get; set; }

    public string? PreReleaseTag { get; set; }

    public bool? NoSign { get; set; }

    public bool? SignModule { get; set; }

    public int TimeoutSeconds { get; set; } = 7200;

    public string[] ArtifactPaths { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeWorkspaceValidationOptions
{
    public string? ConfigPath { get; set; }

    public string? Profile { get; set; }

    public string[] EnableFeatures { get; set; } = Array.Empty<string>();

    public string[] DisableFeatures { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Validation actions that inspect the complete staged release before publication continues.
/// </summary>
internal sealed class PowerForgeReleaseValidationOptions
{
    /// <summary>PowerShell scripts executed after release assets and manifests are staged.</summary>
    public PowerForgeReleaseValidationAction[] AfterStaging { get; set; } =
        Array.Empty<PowerForgeReleaseValidationAction>();
}

/// <summary>One staged-release validation action.</summary>
internal sealed class PowerForgeReleaseValidationAction
{
    /// <summary>Enables or disables the action.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Runs the action only when a selected module, package, or tool lane publishes.</summary>
    public bool PublishOnly { get; set; }

    /// <summary>Friendly name used in progress and result output.</summary>
    public string? Name { get; set; }

    /// <summary>PowerShell script path. Relative paths resolve from the release configuration directory.</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Shared release-validation JSON path, mutually exclusive with FilePath.</summary>
    public string? ConfigPath { get; set; }

    /// <summary>Optional working directory. Relative paths resolve from the release configuration directory.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Environment variable overrides passed to the validation process.</summary>
    public Dictionary<string, string?> Environment { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Timeout in seconds. Defaults to thirty minutes.</summary>
    public int TimeoutSeconds { get; set; } = 1800;

    /// <summary>Prefer Windows PowerShell over PowerShell 7 on Windows.</summary>
    public bool PreferWindowsPowerShell { get; set; }
}

/// <summary>Stable JSON context supplied to staged-release validation scripts.</summary>
internal sealed class PowerForgeReleaseValidationContext
{
    public int SchemaVersion { get; set; } = 1;

    public string Stage { get; set; } = "AfterStaging";

    public string ActionName { get; set; } = string.Empty;

    public string ConfigPath { get; set; } = string.Empty;

    public string ProjectRoot { get; set; } = string.Empty;

    public string ResolvedVersion { get; set; } = string.Empty;

    public string? ReleaseManifestPath { get; set; }

    public string? ReleaseChecksumsPath { get; set; }

    public string? StagingRoot { get; set; }

    public string? ModuleStagingPath { get; set; }

    public string[] ReleaseAssets { get; set; } = Array.Empty<string>();

    public string[] StagedAssets { get; set; } = Array.Empty<string>();

    public PowerForgeReleaseAssetEntry[] AssetEntries { get; set; } = Array.Empty<PowerForgeReleaseAssetEntry>();

    public bool ModuleSelected { get; set; } = true;

    public bool PackagesSelected { get; set; } = true;

    public bool ToolsSelected { get; set; } = true;

    /// <summary>Whether base Tool artifacts, rather than only packaged outputs, were selected.</summary>
    public bool ToolArtifactsSelected { get; set; } = true;

    /// <summary>The effective tool plan is shared in-process, not serialized into script context.</summary>
    internal DotNetPublishPlan? PublishPlan { get; set; }

    /// <summary>Effective tool target names after an explicit release target selection; null means no target filter.</summary>
    internal string[]? SelectedToolTargets { get; set; }

    public string ContextPath { get; set; } = string.Empty;
}

/// <summary>Result of one staged-release validation action.</summary>
internal sealed class PowerForgeReleaseValidationResult
{
    public string Name { get; set; } = string.Empty;

    public bool Succeeded { get; set; }

    public int ExitCode { get; set; }

    public string Executable { get; set; } = string.Empty;

    public string FilePath { get; set; } = string.Empty;

    public string WorkingDirectory { get; set; } = string.Empty;

    public string StdOut { get; set; } = string.Empty;

    public string StdErr { get; set; } = string.Empty;

    public bool TimedOut { get; set; }
}

/// <summary>
/// GitHub publishing result for one tool release group.
/// </summary>
internal sealed class PowerForgeToolGitHubReleaseResult
{
    public string Owner { get; set; } = string.Empty;

    public string Repository { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string TagName { get; set; } = string.Empty;

    public string ReleaseName { get; set; } = string.Empty;

    public string[] AssetPaths { get; set; } = Array.Empty<string>();

    public bool Success { get; set; }

    public string? ReleaseUrl { get; set; }

    public bool ReusedExistingRelease { get; set; }

    public string? ErrorMessage { get; set; }

    public string[] SkippedExistingAssets { get; set; } = Array.Empty<string>();

    public string[] ReplacedExistingAssets { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeUnifiedGitHubReleaseResult
{
    public string Owner { get; set; } = string.Empty;

    public string Repository { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string TagName { get; set; } = string.Empty;

    public string ReleaseName { get; set; } = string.Empty;

    public string[] AssetPaths { get; set; } = Array.Empty<string>();

    public bool Success { get; set; }

    public string? ReleaseUrl { get; set; }

    public bool ReusedExistingRelease { get; set; }

    public string? ErrorMessage { get; set; }

    public string[] SkippedExistingAssets { get; set; } = Array.Empty<string>();

    public string[] ReplacedExistingAssets { get; set; } = Array.Empty<string>();

    public string[] UploadedAssets { get; set; } = Array.Empty<string>();

    public string[] RecoveredPublishedNuGetAssets { get; set; } = Array.Empty<string>();

    public string[] RecoveredPublishedPackageReleaseZips { get; set; } = Array.Empty<string>();

    public string[] RecoveredPublishedModuleAssets { get; set; } = Array.Empty<string>();
}
