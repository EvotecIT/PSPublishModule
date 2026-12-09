namespace PowerForge;

/// <summary>
/// Prepares, runs, resumes and records Apple app releases for the unified release service.
/// </summary>
internal sealed partial class AppleReleaseCoordinator
{
    private readonly string? _appleAppStateRoot;
    private readonly Func<AppleAppArchiveRequest, AppleAppArchiveResult> _archiveAppleApp;
    private readonly Func<AppleAppArchiveUploadRequest, AppleAppArchiveUploadResult> _uploadAppleApp;
    private readonly Func<AppStoreConnectReleasePreparationRequest, AppStoreConnectReleasePreparationResult> _prepareAppleDistribution;
    private readonly Func<AppStoreConnectTestFlightDistributionRequest, AppStoreConnectTestFlightDistributionResult> _distributeTestFlight;
    private readonly Func<AppStoreConnectBetaAppReviewSubmissionRequest, AppStoreConnectBetaAppReviewSubmissionResult> _submitTestFlightBetaReview;
    private readonly Func<AppStoreConnectReviewSubmissionRequest, AppStoreConnectReviewSubmissionResult> _submitAppleReview;
    private readonly Func<AppStoreConnectApiCredential, AppStoreConnectReleaseReadinessRequest, AppStoreConnectReleaseReadinessResult> _checkAppleReleaseReadiness;
    private readonly Func<AppStoreConnectVersionReleaseRequest, AppStoreConnectVersionReleaseResult> _releaseAppleVersion;
    private readonly Func<AppStoreConnectReleaseStateRequest, AppStoreConnectReleaseStateResult> _getAppleReleaseState;
    private readonly Func<AppStoreConnectApiCredential, string, AppStoreConnectBuildUploadInfo?> _getAppleBuildUpload;
    private readonly Func<AppStoreConnectApiCredential, string, ApplePlatform, long> _getHighestAppleBuildNumber;
    private readonly Func<AppStoreConnectApiCredential, string, ApplePlatform, PowerForgeAppleRemoteVersionInventory> _getAppleVersionInventory;
    private readonly Func<AppStoreConnectApiCredential, string, AppStoreConnectAppInfo[]> _findAppleApps;
    private readonly Func<AppStoreConnectApiCredential, AppStoreConnectGovernanceSpec, AppStoreConnectGovernancePlan> _planAppleGovernance;
    private readonly Func<AppleNotarizationRequest, AppleNotarizationResult> _notarizeAppleArtifact;
    private readonly Func<PowerForgeAppleAppReleaseTargetPlan, bool> _generateAppleProject;
    private readonly Action<TimeSpan> _delay;
    private readonly AppleReleaseArtifactService _appleArtifactService;
    private readonly AppleReleaseReceiptStore _appleReceiptStore;

    internal AppleReleaseCoordinator(
        Func<AppleAppArchiveRequest, AppleAppArchiveResult>? archiveAppleApp,
        Func<AppleAppArchiveUploadRequest, AppleAppArchiveUploadResult>? uploadAppleApp,
        Func<AppStoreConnectReleasePreparationRequest, AppStoreConnectReleasePreparationResult>? prepareAppleDistribution,
        Func<AppStoreConnectTestFlightDistributionRequest, AppStoreConnectTestFlightDistributionResult>? distributeTestFlight,
        Func<AppStoreConnectBetaAppReviewSubmissionRequest, AppStoreConnectBetaAppReviewSubmissionResult>? submitTestFlightBetaReview,
        Func<AppStoreConnectReviewSubmissionRequest, AppStoreConnectReviewSubmissionResult>? submitAppleReview,
        Func<AppStoreConnectApiCredential, AppStoreConnectReleaseReadinessRequest, AppStoreConnectReleaseReadinessResult>? checkAppleReleaseReadiness,
        Func<AppStoreConnectVersionReleaseRequest, AppStoreConnectVersionReleaseResult>? releaseAppleVersion,
        Func<AppStoreConnectReleaseStateRequest, AppStoreConnectReleaseStateResult>? getAppleReleaseState,
        Func<AppStoreConnectApiCredential, string, AppStoreConnectBuildUploadInfo?>? getAppleBuildUpload,
        Func<AppStoreConnectApiCredential, string, ApplePlatform, long>? getHighestAppleBuildNumber,
        Func<AppStoreConnectApiCredential, string, ApplePlatform, PowerForgeAppleRemoteVersionInventory>? getAppleVersionInventory,
        Func<AppStoreConnectApiCredential, string, AppStoreConnectAppInfo[]>? findAppleApps,
        Func<AppStoreConnectApiCredential, AppStoreConnectGovernanceSpec, AppStoreConnectGovernancePlan>? planAppleGovernance,
        Func<AppleNotarizationRequest, AppleNotarizationResult>? notarizeAppleArtifact,
        Func<PowerForgeAppleAppReleaseTargetPlan, bool>? generateAppleProject,
        Action<TimeSpan>? delay,
        string? appleAppStateRoot,
        AppleReleaseArtifactService? appleArtifactService,
        AppleReleaseReceiptStore? appleReceiptStore)
    {
        _archiveAppleApp = archiveAppleApp ?? (request => new AppleAppArchiveService().CreateArchiveAsync(request).GetAwaiter().GetResult());
        _uploadAppleApp = uploadAppleApp ?? (request => new AppleAppArchiveService().UploadArchiveAsync(request).GetAwaiter().GetResult());
        _prepareAppleDistribution = prepareAppleDistribution ?? PrepareAppleDistribution;
        _distributeTestFlight = distributeTestFlight ?? DistributeTestFlight;
        _submitTestFlightBetaReview = submitTestFlightBetaReview ?? SubmitTestFlightBetaReview;
        _submitAppleReview = submitAppleReview ?? SubmitAppleReview;
        _checkAppleReleaseReadiness = checkAppleReleaseReadiness ?? CheckAppleReleaseReadiness;
        _releaseAppleVersion = releaseAppleVersion ?? ReleaseAppleVersion;
        _getAppleReleaseState = getAppleReleaseState ?? GetAppleReleaseState;
        _getAppleBuildUpload = getAppleBuildUpload ?? GetAppleBuildUpload;
        _getHighestAppleBuildNumber = getHighestAppleBuildNumber ?? GetHighestAppleBuildNumber;
        _getAppleVersionInventory = getAppleVersionInventory ?? GetAppleVersionInventory;
        _findAppleApps = findAppleApps ?? FindAppleApps;
        _planAppleGovernance = planAppleGovernance ?? PlanAppleGovernance;
        _notarizeAppleArtifact = notarizeAppleArtifact ?? (request =>
            new AppleNotarizationService().NotarizeAsync(request).GetAwaiter().GetResult());
        _generateAppleProject = generateAppleProject ?? (app => new AppleProjectGenerationService().Generate(app));
        _delay = delay ?? Thread.Sleep;
        _appleAppStateRoot = appleAppStateRoot;
        _appleArtifactService = appleArtifactService ?? new AppleReleaseArtifactService();
        _appleReceiptStore = appleReceiptStore ?? new AppleReleaseReceiptStore();
    }

    private static AppStoreConnectReleasePreparationResult PrepareAppleDistribution(AppStoreConnectReleasePreparationRequest request)
    {
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectReleasePreparationService(client).PrepareAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectTestFlightDistributionResult DistributeTestFlight(AppStoreConnectTestFlightDistributionRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectTestFlightDistributionService(client).DistributeAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectBetaAppReviewSubmissionResult SubmitTestFlightBetaReview(AppStoreConnectBetaAppReviewSubmissionRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectBetaAppReviewSubmissionService(client).SubmitAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectReviewSubmissionResult SubmitAppleReview(AppStoreConnectReviewSubmissionRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectReviewSubmissionService(client).SubmitAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectReleaseReadinessResult CheckAppleReleaseReadiness(
        AppStoreConnectApiCredential credential,
        AppStoreConnectReleaseReadinessRequest request)
    {
        if (credential is null)
            throw new ArgumentNullException(nameof(credential));
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        using var client = new AppStoreConnectClient(credential);
        return new AppStoreConnectReleaseReadinessService(client).CheckAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectVersionReleaseResult ReleaseAppleVersion(AppStoreConnectVersionReleaseRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.Credential is null)
            throw new ArgumentException("Credential is required.", nameof(request));

        using var client = new AppStoreConnectClient(request.Credential);
        return new AppStoreConnectVersionReleaseService(client).ReleaseAsync(request).GetAwaiter().GetResult();
    }

    private static AppStoreConnectGovernancePlan PlanAppleGovernance(
        AppStoreConnectApiCredential credential,
        AppStoreConnectGovernanceSpec spec)
    {
        using var client = new AppStoreConnectClient(credential);
        return new AppStoreConnectGovernanceService(client).PlanAsync(spec).GetAwaiter().GetResult();
    }

    private static AppStoreConnectApiCredential CreateAppStoreConnectCredential(PowerForgeAppleReleasePlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.AppStoreConnectApiKeyPath) ||
            string.IsNullOrWhiteSpace(plan.AppStoreConnectApiKeyId) ||
            string.IsNullOrWhiteSpace(plan.AppStoreConnectApiIssuerId))
            throw new InvalidOperationException("AppleApps App Store Connect API-key authentication requires AppStoreConnectApiKeyPath, AppStoreConnectApiKeyId, and AppStoreConnectApiIssuerId.");

        return new AppStoreConnectApiCredential
        {
            IssuerId = plan.AppStoreConnectApiIssuerId!.Trim(),
            KeyId = plan.AppStoreConnectApiKeyId!.Trim(),
            PrivateKey = File.ReadAllText(plan.AppStoreConnectApiKeyPath!).Trim()
        };
    }

    internal static void ScrubApplePlanCredentials(PowerForgeAppleReleasePlan? plan)
    {
        if (plan is null)
            return;

        plan.AppStoreConnectApiKeyPath = null;
        plan.AppStoreConnectApiKeyId = null;
        plan.AppStoreConnectApiIssuerId = null;
    }

    private static (string MarketingVersion, string BuildNumber) ResolveAppleDistributionValues(
        PowerForgeAppleAppReleaseTargetPlan app,
        XcodeProjectVersionUpdateResult? versionUpdate)
    {
        var marketingVersion = versionUpdate?.After.MarketingVersion ?? app.MarketingVersion;
        var buildNumber = versionUpdate?.After.BuildNumber ?? app.BuildNumber;
        if (string.IsNullOrWhiteSpace(marketingVersion) || string.IsNullOrWhiteSpace(buildNumber))
        {
            if (app.IsWorkspace)
                throw new InvalidOperationException($"Apple app '{app.Name}' requires MarketingVersion and BuildNumber for Distribution preparation because workspace paths cannot be inspected for Xcode project versions.");

            var local = new XcodeProjectVersionEditor().Read(app.ProjectPath);
            if (string.IsNullOrWhiteSpace(marketingVersion))
                marketingVersion = local.MarketingVersion;
            if (string.IsNullOrWhiteSpace(buildNumber))
                buildNumber = local.BuildNumber;
        }

        if (string.IsNullOrWhiteSpace(marketingVersion))
            throw new InvalidOperationException($"Apple app '{app.Name}' requires a resolved marketing version before Distribution preparation.");
        if (string.IsNullOrWhiteSpace(buildNumber))
            throw new InvalidOperationException($"Apple app '{app.Name}' requires a resolved build number before Distribution preparation.");

        return (marketingVersion!.Trim(), buildNumber!.Trim());
    }

    private static Dictionary<string, AppStoreConnectGovernanceSpec> LoadAppleGovernanceSpecs(PowerForgeAppleReleasePlan plan)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.GovernanceConfigPath)) paths.Add(plan.GovernanceConfigPath!);
        paths.AddRange(plan.GovernanceConfigPaths.Where(static path => !string.IsNullOrWhiteSpace(path)));
        var configuration = new AppStoreConnectGovernanceConfiguration();
        var result = new Dictionary<string, AppStoreConnectGovernanceSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var spec = configuration.LoadContent(ReadApprovedMutationInputText(plan, path), path);
            var findings = configuration.Validate(spec);
            var errors = findings.Where(static finding => finding.IsError).ToArray();
            if (errors.Length > 0)
                throw new InvalidOperationException($"Apple governance config '{path}' is invalid: {string.Join(" ", errors.Select(error => $"{error.Path}: {error.Message}"))}");
            if (result.ContainsKey(spec.AppId.Trim()))
                throw new InvalidOperationException($"Multiple Apple governance configs target AppStoreConnectAppId '{spec.AppId}'.");
            result.Add(spec.AppId.Trim(), spec);
        }
        return result;
    }

    private static string NormalizeAppleArchiveProjectPath(string projectPath, string appName)
    {
        var normalizedProjectPath = TrimTrailingDirectorySeparators(projectPath);
        if (Directory.Exists(normalizedProjectPath))
        {
            var extension = Path.GetExtension(normalizedProjectPath);
            if (string.Equals(extension, ".xcodeproj", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".xcworkspace", StringComparison.OrdinalIgnoreCase))
            {
                return normalizedProjectPath;
            }

            throw new InvalidOperationException($"Apple app '{appName}' ProjectPath must point to a .xcodeproj or .xcworkspace directory for archive automation: {normalizedProjectPath}");
        }

        if (File.Exists(normalizedProjectPath) &&
            string.Equals(Path.GetExtension(normalizedProjectPath), ".xcodeproj", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedProjectPath;
        }

        if (File.Exists(normalizedProjectPath) &&
            string.Equals(Path.GetFileName(normalizedProjectPath), "project.pbxproj", StringComparison.OrdinalIgnoreCase))
        {
            var projectDirectory = Path.GetDirectoryName(normalizedProjectPath);
            if (!string.IsNullOrWhiteSpace(projectDirectory) &&
                string.Equals(Path.GetExtension(projectDirectory), ".xcodeproj", StringComparison.OrdinalIgnoreCase))
            {
                return projectDirectory;
            }
        }

        throw new InvalidOperationException($"Apple app '{appName}' ProjectPath must point to a .xcodeproj or .xcworkspace for archive automation. project.pbxproj paths are only supported when they are inside a .xcodeproj directory.");
    }

    private static string ValidateGeneratedAppleProjectPath(string projectPath, string appName)
    {
        var normalized = TrimTrailingDirectorySeparators(projectPath);
        var extension = Path.GetExtension(normalized);
        if (!string.Equals(extension, ".xcodeproj", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".xcworkspace", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Apple app '{appName}' generated ProjectPath must end with .xcodeproj or .xcworkspace: {normalized}");
        }
        return normalized;
    }

    private static string TrimTrailingDirectorySeparators(string path)
    {
        var trimmed = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(trimmed) ?? string.Empty;
        while (trimmed.Length > root.Length &&
               (trimmed[trimmed.Length - 1] == Path.DirectorySeparatorChar || trimmed[trimmed.Length - 1] == Path.AltDirectorySeparatorChar))
        {
            trimmed = trimmed.Substring(0, trimmed.Length - 1);
        }

        return trimmed;
    }

    internal static bool AppleAppMatchesTarget(AppleAppConfiguration app, string targetName)
    {
        var trimmed = targetName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        return string.Equals(app.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(app.Scheme?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(app.BundleId?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool AppleAppNameOrSchemeMatchesTarget(AppleAppConfiguration app, string targetName)
    {
        var trimmed = targetName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        return string.Equals(app.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(app.Scheme?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveAppleBuildNumber(
        AppleAppConfiguration app,
        string projectPath,
        XcodeProjectVersionEditor editor)
    {
        if (!string.IsNullOrWhiteSpace(app.BuildNumber))
            return app.BuildNumber!.Trim();

        return app.BuildNumberPolicy switch
        {
            AppleBuildNumberPolicy.KeepExisting => null,
            AppleBuildNumberPolicy.Explicit => throw new InvalidOperationException("AppleApps.Apps.BuildNumber is required when BuildNumberPolicy is Explicit."),
            AppleBuildNumberPolicy.IncrementExisting => IncrementExistingAppleBuildNumber(editor.Read(projectPath)),
            _ => throw new InvalidOperationException($"Unsupported Apple build number policy: {app.BuildNumberPolicy}.")
        };
    }

    private static string IncrementExistingAppleBuildNumber(XcodeProjectVersionInfo info)
    {
        if (info.BuildNumber is null)
            throw new InvalidOperationException($"Cannot increment Apple build number because CURRENT_PROJECT_VERSION is missing or inconsistent in '{info.ProjectFilePath}'.");

        if (!long.TryParse(info.BuildNumber, out var current))
            throw new InvalidOperationException($"Cannot increment Apple build number '{info.BuildNumber}' in '{info.ProjectFilePath}'. Only integer build numbers are supported.");

        return (current + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
