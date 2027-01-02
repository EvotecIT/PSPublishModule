namespace PowerForge;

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
    public AppleShipRun? ShipRun { get; set; }
    internal string? ReplaceReview { get; set; }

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
