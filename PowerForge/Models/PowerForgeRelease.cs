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
internal sealed class PowerForgeReleaseRequest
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

internal sealed class PowerForgeAppleReleaseOptions
{
    public string? ProjectRoot { get; set; }

    public string? Configuration { get; set; }

    public string? ArchiveRoot { get; set; }

    public string? ExportRoot { get; set; }

    public string? TeamId { get; set; }

    public string XcodeBuildExecutable { get; set; } = "xcodebuild";

    public bool Archive { get; set; } = true;

    public bool Upload { get; set; }

    public bool AllowProvisioningUpdates { get; set; } = true;

    public bool ManageAppVersionAndBuildNumber { get; set; }

    public bool UploadSymbols { get; set; } = true;

    public bool GenerateAppStoreInformation { get; set; } = true;

    public string? SigningStyle { get; set; }

    public PowerForgeAppleLocalDeploymentOptions LocalDeployment { get; set; } = new();

    public PowerForgeAppleReleaseAutomationOptions Automation { get; set; } = new();

    public PowerForgeAppleDirectDistributionOptions DirectDistribution { get; set; } = new();

    public string? AppStoreConnectApiKeyPath { get; set; }

    public string? AppStoreConnectApiKeyId { get; set; }

    public string? AppStoreConnectApiIssuerId { get; set; }

    public string? ScreenshotConfigPath { get; set; }

    public string[] ScreenshotConfigPaths { get; set; } = Array.Empty<string>();

    public string? MetadataConfigPath { get; set; }

    /// <summary>Version metadata files, with one file per app, platform, and locale.</summary>
    public string[] MetadataConfigPaths { get; set; } = Array.Empty<string>();

    public string? AppInfoConfigPath { get; set; }

    public string[] AppInfoConfigPaths { get; set; } = Array.Empty<string>();

    public string? GovernanceConfigPath { get; set; }

    public string[] GovernanceConfigPaths { get; set; } = Array.Empty<string>();

    /// <summary>Fail Doctor/Prepare/Advance when declared commercial or compliance state has drift.</summary>
    public bool CheckGovernance { get; set; }

    public bool PrepareDistribution { get; set; }

    public bool SelectBuildForDistribution { get; set; } = true;

    public bool AllowUnprocessedDistributionBuild { get; set; }

    public bool SyncMetadata { get; set; }

    public bool SyncAppInfo { get; set; }

    public bool SyncScreenshots { get; set; }

    public bool ReplaceScreenshots { get; set; }

    public bool CheckReleaseReadiness { get; set; }

    public bool DistributeTestFlight { get; set; }

    public string[] TestFlightBetaGroupIds { get; set; } = Array.Empty<string>();

    public string[] TestFlightBetaGroupNames { get; set; } = Array.Empty<string>();

    public string[] TestFlightTesterEmails { get; set; } = Array.Empty<string>();

    public bool CreateMissingTestFlightTesters { get; set; } = true;

    public bool AllowUnprocessedTestFlightBuild { get; set; }

    public bool SubmitTestFlightBetaReview { get; set; }

    public bool SubmitForReview { get; set; }

    public bool AllowUnselectedReviewBuild { get; set; }

    public bool AllowUnprocessedReviewBuild { get; set; }

    public bool SkipReviewReadinessCheck { get; set; }

    public bool AllowReviewSubmissionWhenNotReady { get; set; }

    public bool ReleaseApprovedVersion { get; set; }

    public bool AllowNonPendingDeveloperRelease { get; set; }

    public AppleAppConfiguration[] Apps { get; set; } = Array.Empty<AppleAppConfiguration>();
}

internal sealed class PowerForgeAppleLocalDeploymentOptions
{
    public bool UseControlledSourceProvenance { get; set; }

    public ApplePlatform DefaultPlatform { get; set; } = ApplePlatform.iOS;

    public string? DefaultDevice { get; set; }

    public string Configuration { get; set; } = "Debug";

    public bool OptimizeSwift { get; set; }

    public string InstallRoot { get; set; } = "/Applications";

    public bool Launch { get; set; } = true;

    public bool UseBuildMirror { get; set; }

    public string? DefaultProfile { get; set; }

    public PowerForgeAppleLocalDeploymentProfile[] Profiles { get; set; } = Array.Empty<PowerForgeAppleLocalDeploymentProfile>();
}

internal sealed class PowerForgeAppleLocalDeploymentProfile
{
    public string Name { get; set; } = string.Empty;

    public Dictionary<string, string> Environment { get; set; } = new(StringComparer.Ordinal);

    public string[] Arguments { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeAppleReleasePlan
{
    internal IPowerForgeReleaseProgressReporterV2? Progress { get; set; }

    public string ProjectRoot { get; set; } = string.Empty;

    public string Configuration { get; set; } = "Release";

    public PowerForgeAppleReleaseAction Action { get; set; }

    public PowerForgeAppleReleaseAutomationOptions Automation { get; set; } = new();

    public PowerForgeAppleDirectDistributionOptions DirectDistribution { get; set; } = new();

    public string ReceiptPath { get; set; } = string.Empty;

    public string ReceiptHistoryPath { get; set; } = string.Empty;

    public string PlanReceiptPath { get; set; } = string.Empty;

    public string LockPath { get; set; } = string.Empty;

    public string? VersionSourcePath { get; set; }

    public string? RequestedMarketingVersion { get; set; }

    /// <summary>Explicit version to observe for read-only Status or Doctor, separate from the versioning pattern.</summary>
    public string? ObservedMarketingVersion { get; set; }

    public string? SourceCommit { get; set; }

    public bool RequireImmutableSourceSnapshot { get; set; }

    /// <summary>Reviewed Ship intent hash supplied for execution or recovery.</summary>
    internal string? ApprovedPlanSha256 { get; set; }

    /// <summary>Version identity bound by the reviewed Ship intent.</summary>
    internal PowerForgeAppleVersionReceipt? ApprovedVersioning { get; set; }

    public bool AdoptExistingBuild { get; set; }

    public PowerForgeAppleShipPhase? ShipPhase { get; set; }

    public string[] ShipTestFlightTargets { get; set; } = Array.Empty<string>();

    public string[] ShipAppStoreTargets { get; set; } = Array.Empty<string>();

    public bool ShipReuseRemoteScreenshots { get; set; } = true;

    public bool Archive { get; set; }

    public bool Upload { get; set; }

    /// <summary>Archive and export locally without App Store upload or notarization submission.</summary>
    public bool Rehearse { get; set; }

    public bool SyncScreenshots { get; set; }

    public string? ScreenshotConfigPath { get; set; }

    public string[] ScreenshotConfigPaths { get; set; } = Array.Empty<string>();

    public Dictionary<string, string> ApprovedMutationInputFilesSha256 { get; set; } = new(StringComparer.Ordinal);

    internal Dictionary<string, string> ApprovedMutationInputContents { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal string? ExactSourceConfigPath { get; set; }

    internal string? ExactSourceConfigSha256 { get; set; }

    public string? MetadataConfigPath { get; set; }

    /// <summary>Version metadata files, with one file per app, platform, and locale.</summary>
    public string[] MetadataConfigPaths { get; set; } = Array.Empty<string>();

    public string? AppInfoConfigPath { get; set; }

    public string[] AppInfoConfigPaths { get; set; } = Array.Empty<string>();

    public string? GovernanceConfigPath { get; set; }

    public string[] GovernanceConfigPaths { get; set; } = Array.Empty<string>();

    public bool CheckGovernance { get; set; }

    public bool PrepareDistribution { get; set; }

    public bool SelectBuildForDistribution { get; set; } = true;

    public bool AllowUnprocessedDistributionBuild { get; set; }

    public bool SyncMetadata { get; set; }

    public bool SyncAppInfo { get; set; }

    public bool ReplaceScreenshots { get; set; }

    public bool CheckReleaseReadiness { get; set; }

    public bool DistributeTestFlight { get; set; }

    public string[] TestFlightBetaGroupIds { get; set; } = Array.Empty<string>();

    public string[] TestFlightBetaGroupNames { get; set; } = Array.Empty<string>();

    public string[] TestFlightTesterEmails { get; set; } = Array.Empty<string>();

    public bool CreateMissingTestFlightTesters { get; set; } = true;

    public bool AllowUnprocessedTestFlightBuild { get; set; }

    public bool SubmitTestFlightBetaReview { get; set; }

    public bool SubmitForReview { get; set; }

    public bool AllowUnselectedReviewBuild { get; set; }

    public bool AllowUnprocessedReviewBuild { get; set; }

    public bool SkipReviewReadinessCheck { get; set; }

    public bool AllowReviewSubmissionWhenNotReady { get; set; }

    public bool ReleaseApprovedVersion { get; set; }

    public bool AllowNonPendingDeveloperRelease { get; set; }

    public string XcodeBuildExecutable { get; set; } = "xcodebuild";

    public bool AllowProvisioningUpdates { get; set; } = true;

    public bool ManageAppVersionAndBuildNumber { get; set; }

    public bool UploadSymbols { get; set; } = true;

    public bool GenerateAppStoreInformation { get; set; } = true;

    public string SigningStyle { get; set; } = "automatic";

    public string? AppStoreConnectApiKeyPath { get; set; }

    public string? AppStoreConnectApiKeyId { get; set; }

    public string? AppStoreConnectApiIssuerId { get; set; }

    public PowerForgeAppleAppReleaseTargetPlan[] Apps { get; set; } = Array.Empty<PowerForgeAppleAppReleaseTargetPlan>();
}

internal sealed class PowerForgeAppleAppReleaseTargetPlan
{
    public string? DotNetPublishInstallerId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? BundleId { get; set; }

    public ApplePlatform Platform { get; set; }

    public AppleArchiveVariant ArchiveVariant { get; set; }

    public AppleDistributionRoute DistributionRoute { get; set; } = AppleDistributionRoute.AppStore;

    public AppleProductRole ProductRole { get; set; } = AppleProductRole.PrimaryApp;

    public string? ParentTarget { get; set; }

    public string[] Capabilities { get; set; } = Array.Empty<string>();

    public AppleTestFlightPolicy TestFlightPolicy { get; set; } = AppleTestFlightPolicy.Automatic;

    public bool ShipToTestFlight { get; set; }

    public bool ShipToAppStoreReview { get; set; }

    public string[] RequiredEmbeddedBundleIds { get; set; } = Array.Empty<string>();

    public string[] RequiredPrivacyUsageDescriptionKeys { get; set; } = Array.Empty<string>();

    /// <summary>Entitlement keys required in the final primary app's verified code signature.</summary>
    public string[] RequiredEntitlementKeys { get; set; } = Array.Empty<string>();

    public string? AppStoreConnectAppId { get; set; }

    public bool AppStoreConnectAppIdDiscovered { get; set; }

    public string ProjectPath { get; set; } = string.Empty;

    public bool IsWorkspace { get; set; }

    public string Scheme { get; set; } = string.Empty;

    public string Configuration { get; set; } = "Release";

    public string Destination { get; set; } = string.Empty;

    public string ArchivePath { get; set; } = string.Empty;

    public string ExportPath { get; set; } = string.Empty;

    /// <summary>SHA-256 of the exact retained archive approved by a prior build checkpoint.</summary>
    public string? ExpectedArchiveSha256 { get; set; }

    /// <summary>SHA-256 of the exact remote screenshot inventory approved for destructive replacement.</summary>
    public string? ExpectedScreenshotInventorySha256 { get; set; }

    public string? TeamId { get; set; }

    public bool Upload { get; set; }

    public bool VersionUpdateRequested { get; set; }

    public string? MarketingVersion { get; set; }

    public string? BuildNumber { get; set; }

    public AppleBuildNumberPolicy BuildNumberPolicy { get; set; } = AppleBuildNumberPolicy.KeepExisting;

    public bool GenerateProjectIfMissing { get; set; }

    public bool RegenerateProject { get; set; }

    public string XcodeGenExecutable { get; set; } = "xcodegen";

    public int ProjectGenerationTimeoutSeconds { get; set; } = 120;
}

internal sealed class PowerForgeAppleAppReleaseResult
{
    public bool WaitingForAppleBuildProcessing { get; set; }

    /// <summary>The next mutation was refused by the local pause or worker heartbeat gate.</summary>
    public bool MutationGateClosed { get; set; }

    private string? _errorMessage;

    public PowerForgeAppleAppReleaseTargetPlan Plan { get; set; } = new();

    public AppleAppArchiveResult? Archive { get; set; }

    public AppleAppArchiveUploadResult? Upload { get; set; }

    public AppleNotarizationResult? Notarization { get; set; }

    public XcodeProjectVersionUpdateResult? VersionUpdate { get; set; }

    public AppStoreConnectReleasePreparationResult? Distribution { get; set; }

    public AppStoreConnectTestFlightDistributionResult? TestFlight { get; set; }

    public AppStoreConnectBetaAppReviewSubmissionResult? TestFlightBetaReviewSubmission { get; set; }

    public AppStoreConnectReviewSubmissionResult? ReviewSubmission { get; set; }

    public AppStoreConnectVersionReleaseResult? VersionRelease { get; set; }

    public AppStoreConnectReleaseStateResult? RemoteState { get; set; }

    public AppStoreConnectGovernancePlan? Governance { get; set; }

    public bool ResumedExistingBuild { get; set; }

    public bool AdoptedExistingBuild { get; set; }

    public string? ArchiveSha256 { get; set; }

    public string? UploadAttestationAttemptId { get; set; }

    public string? ResumedUploadAttestationAttemptId { get; set; }

    public PowerForgeAppleReleaseTargetReceipt? ResumedUploadAttestation { get; set; }

    public bool ResumedAcceptedNotarization { get; set; }

    public bool ProjectGenerated { get; set; }

    public string[] SkippedSteps { get; set; } = Array.Empty<string>();

    public bool Success { get; set; }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            _errorMessage = value;
            // A later failure cannot inherit the retry permission of a prior processing wait.
            WaitingForAppleBuildProcessing = false;
            MutationGateClosed = false;
        }
    }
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

internal sealed class PowerForgeReleaseWingetOptions
{
    public bool Enabled { get; set; }

    public string? OutputPath { get; set; }

    public string? InstallerUrlTemplate { get; set; }

    public string ManifestVersion { get; set; } = "1.28.0";

    public string PackageLocale { get; set; } = "en-US";

    public bool Submit { get; set; }

    public PowerForgeReleaseWingetSubmissionOptions Submission { get; set; } = new();

    public PowerForgeReleaseWingetPackage[] Packages { get; set; } = Array.Empty<PowerForgeReleaseWingetPackage>();
}

internal sealed class PowerForgeReleaseWingetSubmissionOptions
{
    public bool? Enabled { get; set; }

    public PowerForgeWingetSubmissionMode Mode { get; set; } = PowerForgeWingetSubmissionMode.Manifest;

    public string ToolPath { get; set; } = "wingetcreate";

    public string? Token { get; set; }

    public string? TokenFilePath { get; set; }

    public string TokenEnvName { get; set; } = "WINGET_CREATE_GITHUB_TOKEN";

    public string? PullRequestTitle { get; set; }

    public bool NoOpen { get; set; } = true;

    public bool Replace { get; set; }

    public string? ReplaceVersion { get; set; }

    public bool AllowInteractiveAuthentication { get; set; }

    public int TimeoutSeconds { get; set; } = 900;
}

internal enum PowerForgeWingetSubmissionMode
{
    Manifest,
    Update
}

internal sealed class PowerForgeWingetManifestArtifact
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string? ManifestDirectory { get; set; }

    public string[] InstallerUrls { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeWingetSubmissionPlan
{
    public bool Enabled { get; set; }

    public PowerForgeWingetSubmissionMode Mode { get; set; }

    public string ToolPath { get; set; } = "wingetcreate";

    public string WorkingDirectory { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 900;

    public bool UsesToken { get; set; }

    public bool UsesInteractiveAuthentication { get; set; }

    public bool NoOpen { get; set; }

    public PowerForgeWingetSubmissionEntryPlan[] Entries { get; set; } = Array.Empty<PowerForgeWingetSubmissionEntryPlan>();
}

internal sealed class PowerForgeWingetSubmissionEntryPlan
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string[] InstallerUrls { get; set; } = Array.Empty<string>();

    [JsonIgnore]
    internal string[] Arguments { get; set; } = Array.Empty<string>();

    public string[] RedactedArguments { get; set; } = Array.Empty<string>();
}

internal sealed class PowerForgeWingetSubmissionResult
{
    public bool Succeeded { get; set; }

    public string? ErrorMessage { get; set; }

    public PowerForgeWingetSubmissionEntryResult[] Entries { get; set; } = Array.Empty<PowerForgeWingetSubmissionEntryResult>();
}

internal sealed class PowerForgeWingetSubmissionEntryResult
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string PackageVersion { get; set; } = string.Empty;

    public string ManifestPath { get; set; } = string.Empty;

    public string[] RedactedArguments { get; set; } = Array.Empty<string>();

    public int ExitCode { get; set; }

    public bool Succeeded { get; set; }

    public bool TimedOut { get; set; }

    public string StdOut { get; set; } = string.Empty;

    public string StdErr { get; set; } = string.Empty;
}

internal sealed class PowerForgeReleaseWingetPackage
{
    public string PackageIdentifier { get; set; } = string.Empty;

    public string? PackageVersion { get; set; }

    public string? PackageLocale { get; set; }

    public string Publisher { get; set; } = string.Empty;

    public string? PublisherUrl { get; set; }

    public string PackageName { get; set; } = string.Empty;

    public string? PackageUrl { get; set; }

    public string License { get; set; } = string.Empty;

    public string? LicenseUrl { get; set; }

    public string ShortDescription { get; set; } = string.Empty;

    public string? Moniker { get; set; }

    public string[] Tags { get; set; } = Array.Empty<string>();

    public string[] Platform { get; set; } = new[] { "Windows.Desktop" };

    public string? MinimumOSVersion { get; set; }

    public string? ManifestVersion { get; set; }

    public PowerForgeReleaseWingetInstaller[] Installers { get; set; } = Array.Empty<PowerForgeReleaseWingetInstaller>();
}

internal sealed class PowerForgeReleaseWingetInstaller
{
    public PowerForgeReleaseAssetCategory Category { get; set; } = PowerForgeReleaseAssetCategory.Portable;

    public string? Target { get; set; }

    public string? Runtime { get; set; }

    public string? Framework { get; set; }

    public string? Architecture { get; set; }

    public string InstallerType { get; set; } = "zip";

    public string? NestedInstallerType { get; set; } = "portable";

    public string? RelativeFilePath { get; set; }

    public string? UrlTemplate { get; set; }
}

internal enum PowerForgeReleaseToolOutputKind
{
    Tool,
    Portable,
    Installer,
    Store
}

internal enum PowerForgeReleaseAssetCategory
{
    Module,
    Package,
    Portable,
    Installer,
    Store,
    Tool,
    Metadata,
    Other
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

internal sealed class PowerForgeReleaseAssetEntry
{
    public string Path { get; set; } = string.Empty;

    public PowerForgeReleaseAssetCategory Category { get; set; }

    public string? Source { get; set; }

    public string? Target { get; set; }

    public string? PackageId { get; set; }

    public string? Version { get; set; }

    public string? Runtime { get; set; }

    public string? Framework { get; set; }

    public string? Style { get; set; }

    public string? BundleId { get; set; }

    public string? RelativeStagePath { get; set; }

    public string? StagedPath { get; set; }

    internal string? StagedSha256 { get; set; }

    public bool IsFinalPackageOutput { get; set; }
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
