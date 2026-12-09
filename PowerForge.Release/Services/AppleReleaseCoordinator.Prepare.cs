using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    internal PowerForgeAppleReleasePlan PrepareAppleRelease(
        PowerForgeAppleReleaseOptions options,
        PowerForgeReleaseRequest request,
        string releaseConfigPath,
        string? configurationOverride,
        string? sharedReleaseVersion,
        bool skipBuild,
        string[]? selectedTargetNames,
        bool allowUnresolvedResolvedVersion = false)
    {
        if (skipBuild && options.Archive)
            throw new InvalidOperationException("PowerForge release SkipBuild is not supported when AppleApps.Archive is enabled. Set AppleApps.Archive=false to reuse an existing Apple archive explicitly.");

        var configDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var projectRoot = ResolveOutputPath(configDirectory, string.IsNullOrWhiteSpace(options.ProjectRoot) ? "." : options.ProjectRoot!);
        var configuration = configurationOverride ?? NormalizeAppleConfiguration(options.Configuration) ?? "Release";
        var archiveRoot = ResolveOutputPath(projectRoot, string.IsNullOrWhiteSpace(options.ArchiveRoot) ? Path.Combine("Artifacts", "Apple", "Archives") : options.ArchiveRoot!);
        var exportRoot = ResolveOutputPath(projectRoot, string.IsNullOrWhiteSpace(options.ExportRoot) ? Path.Combine("Artifacts", "Apple", "Exports") : options.ExportRoot!);
        var screenshotConfigPath = string.IsNullOrWhiteSpace(options.ScreenshotConfigPath)
            ? null
            : ResolveOutputPath(projectRoot, options.ScreenshotConfigPath!);
        var screenshotConfigPaths = (options.ScreenshotConfigPaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => ResolveOutputPath(projectRoot, path))
            .ToArray();
        var metadataConfigPath = string.IsNullOrWhiteSpace(options.MetadataConfigPath)
            ? null
            : ResolveOutputPath(projectRoot, options.MetadataConfigPath!);
        var metadataConfigPaths = (options.MetadataConfigPaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => ResolveOutputPath(projectRoot, path))
            .ToArray();
        var appInfoConfigPath = string.IsNullOrWhiteSpace(options.AppInfoConfigPath)
            ? null
            : ResolveOutputPath(projectRoot, options.AppInfoConfigPath!);
        var appInfoConfigPaths = (options.AppInfoConfigPaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => ResolveOutputPath(projectRoot, path))
            .ToArray();
        var governanceConfigPath = string.IsNullOrWhiteSpace(options.GovernanceConfigPath)
            ? null
            : ResolveOutputPath(projectRoot, options.GovernanceConfigPath!);
        var governanceConfigPaths = (options.GovernanceConfigPaths ?? Array.Empty<string>())
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => ResolveOutputPath(projectRoot, path))
            .ToArray();
        foreach (var input in new[] { screenshotConfigPath, metadataConfigPath, appInfoConfigPath, governanceConfigPath }
                     .Where(static path => path is not null)
                     .Concat(screenshotConfigPaths)
                     .Concat(metadataConfigPaths)
                     .Concat(appInfoConfigPaths)
                     .Concat(governanceConfigPaths))
        {
            EnsureInputFileWithinProjectRoot(projectRoot, input!, "AppleApps input config");
        }
        var automation = options.Automation ?? new PowerForgeAppleReleaseAutomationOptions();
        var directDistribution = options.DirectDistribution ?? new PowerForgeAppleDirectDistributionOptions();
        automation.Resume = request.AppleResume ?? automation.Resume;
        automation.WaitForProcessing = request.AppleWaitForProcessing ?? automation.WaitForProcessing;
        automation.ProcessingTimeoutSeconds = request.AppleProcessingTimeoutSeconds ?? automation.ProcessingTimeoutSeconds;
        automation.PollIntervalSeconds = request.ApplePollIntervalSeconds ?? automation.PollIntervalSeconds;
        ValidateAppleAutomation(automation);
        var requestedMarketingVersion = FirstNonEmpty(
            request.AppleMarketingVersion,
            automation.MarketingVersionPattern);
        var observedMarketingVersion = request.AppleAction is PowerForgeAppleReleaseAction.Status or PowerForgeAppleReleaseAction.Doctor &&
            !string.IsNullOrWhiteSpace(request.AppleMarketingVersion) ? request.AppleMarketingVersion!.Trim() : null;
        if (observedMarketingVersion is not null)
            AppleReleaseMarketingVersionResolver.ValidateExactVersion(observedMarketingVersion, "Observed Apple version");
        if (directDistribution.TimeoutSeconds <= 0)
            throw new InvalidOperationException("AppleApps.DirectDistribution.TimeoutSeconds must be greater than zero.");
        var receiptPath = ResolveOutputPath(projectRoot, automation.ReceiptPath);
        EnsurePathWithinProjectRoot(projectRoot, receiptPath, "AppleApps.Automation.ReceiptPath");
        var receiptHistoryPath = ResolveOutputPath(projectRoot, automation.ReceiptHistoryPath);
        EnsurePathWithinProjectRoot(projectRoot, receiptHistoryPath, "AppleApps.Automation.ReceiptHistoryPath");
        var planReceiptPath = ResolveOutputPath(projectRoot, automation.PlanReceiptPath);
        EnsurePathWithinProjectRoot(projectRoot, planReceiptPath, "AppleApps.Automation.PlanReceiptPath");
        var lockPath = ResolveOutputPath(projectRoot, automation.LockPath);
        EnsurePathWithinProjectRoot(projectRoot, lockPath, "AppleApps.Automation.LockPath");
        var versionSourcePath = string.IsNullOrWhiteSpace(automation.VersionSourcePath)
            ? null
            : ResolveOutputPath(projectRoot, automation.VersionSourcePath!);
        if (versionSourcePath is not null)
            EnsurePathWithinProjectRoot(projectRoot, versionSourcePath, "AppleApps.Automation.VersionSourcePath");

        var selectedTargets = NormalizeStrings(selectedTargetNames);
        var configuredApps = (options.Apps ?? Array.Empty<AppleAppConfiguration>())
            .Where(app => app.Enabled)
            .ToArray();
        if ((request.AppleAction == PowerForgeAppleReleaseAction.Version ||
             request.AppleAction == PowerForgeAppleReleaseAction.Ship) &&
            selectedTargets.Length > 0)
        {
            throw new InvalidOperationException(
                $"Apple action '{request.AppleAction}' cannot be restricted with --target because the checked-in version source and build identity are shared across every configured Apple platform.");
        }
        if (selectedTargets.Length > 0)
        {
            var missing = selectedTargets
                .Where(selected => configuredApps.All(app => !AppleAppMatchesTarget(app, selected)))
                .ToArray();
            if (missing.Length > 0)
                throw new ArgumentException($"Unknown Apple app target(s): {string.Join(", ", missing)}", nameof(selectedTargetNames));
        }

        var apps = configuredApps
            .Where(app => selectedTargets.Length == 0 || selectedTargets.Any(selected => AppleAppMatchesTarget(app, selected)))
            .Select(app => PrepareAppleAppPlan(
                app,
                options,
                projectRoot,
                archiveRoot,
                exportRoot,
                configuration,
                sharedReleaseVersion,
                allowUnresolvedResolvedVersion,
                allowMissingProject: request.AppleAction == PowerForgeAppleReleaseAction.Cleanup,
                explicitObservation: observedMarketingVersion is not null))
            .ToArray();

        if (request.AppleAction != PowerForgeAppleReleaseAction.Cleanup && observedMarketingVersion is null)
            ApplyAppleConfigurationVersionSource(apps, versionSourcePath);

        foreach (var app in apps)
        {
            if (!options.Archive &&
                options.Upload &&
                ShouldExecuteAppleTarget(request.AppleAction, app) &&
                (File.Exists(app.ArchivePath) || Directory.Exists(app.ArchivePath)))
            {
                app.ExpectedArchiveSha256 = AppleNotarizationService.ComputeArtifactSha256(app.ArchivePath);
            }
            if (request.AppleExpectedArchiveSha256ByTarget.TryGetValue(app.Name, out var expectedArchiveSha256))
            {
                var expected = expectedArchiveSha256.Trim();
                if (expected.Length != 64 || expected.Any(static value => !Uri.IsHexDigit(value)))
                    throw new InvalidOperationException($"The expected Apple archive SHA-256 for '{app.Name}' is invalid.");
                app.ExpectedArchiveSha256 = expected.ToLowerInvariant();
            }
        }
        var unknownExpectedArchiveTargets = request.AppleExpectedArchiveSha256ByTarget.Keys
            .Where(name => apps.All(app => !app.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (unknownExpectedArchiveTargets.Length > 0)
        {
            throw new InvalidOperationException(
                $"Expected Apple archive evidence references unknown target(s): {string.Join(", ", unknownExpectedArchiveTargets)}");
        }

        if (apps.Length == 0)
            throw new InvalidOperationException("AppleApps.Apps must contain at least one enabled app entry.");
        var duplicateName = apps
            .GroupBy(static app => app.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicateName is not null)
        {
            throw new InvalidOperationException(
                $"AppleApps target names must be unique. '{duplicateName.Key}' is configured more than once. " +
                "Give each platform target a stable name so receipts and artifact paths cannot collide.");
        }
        AppleReleaseSpecInputs.ValidateAppleProductTopology(apps);
        ValidateUniqueAppleArtifactPaths(
            apps,
            static app => app.ArchivePath,
            "archive");
        ValidateUniqueAppleArtifactPaths(
            apps,
            static app => app.ExportPath,
            "export");
        var protectedApplePaths = new List<(string Name, string Path, bool IsDirectory)>
        {
            ("release configuration", releaseConfigPath, false),
            ("archive root", archiveRoot, true),
            ("export root", exportRoot, true)
        };
        if (versionSourcePath is not null)
            protectedApplePaths.Add(("version source", versionSourcePath, false));
        protectedApplePaths.AddRange(
            new[] { screenshotConfigPath, metadataConfigPath, appInfoConfigPath, governanceConfigPath }
                .Where(static path => path is not null)
                .Select(static path => ("Apple mutation input", path!, false)));
        protectedApplePaths.AddRange(screenshotConfigPaths.Select(static path => ("screenshot config", path, false)));
        AddAppleScreenshotProtectedPaths(
            projectRoot,
            new[] { screenshotConfigPath }
                .Where(static path => path is not null)
                .Select(static path => path!)
                .Concat(screenshotConfigPaths),
            protectedApplePaths);
        protectedApplePaths.AddRange(metadataConfigPaths.Select(static path => ("metadata config", path, false)));
        protectedApplePaths.AddRange(appInfoConfigPaths.Select(static path => ("App Information config", path, false)));
        protectedApplePaths.AddRange(governanceConfigPaths.Select(static path => ("governance config", path, false)));
        foreach (var app in apps)
        {
            protectedApplePaths.Add(($"{app.Name} Xcode container", app.ProjectPath, Directory.Exists(app.ProjectPath)));
            protectedApplePaths.Add(($"{app.Name} archive", app.ArchivePath, true));
            protectedApplePaths.Add(($"{app.Name} export", app.ExportPath, true));
        }
        ValidateAppleAutomationOutputPaths(
            receiptPath,
            receiptHistoryPath,
            planReceiptPath,
            lockPath,
            protectedApplePaths);
        var appStoreConnectAction = request.AppleAction == PowerForgeAppleReleaseAction.Status ||
                                    request.AppleAction == PowerForgeAppleReleaseAction.Doctor ||
                                    request.AppleAction == PowerForgeAppleReleaseAction.Version ||
                                    IsUploadAction(request.AppleAction) ||
                                    options.PrepareDistribution ||
                                    options.SyncScreenshots ||
                                    options.SyncMetadata ||
                                    options.SyncAppInfo ||
                                    options.CheckGovernance ||
                                    options.CheckReleaseReadiness ||
                                    options.DistributeTestFlight ||
                                    options.SubmitTestFlightBetaReview ||
                                    options.SubmitForReview ||
                                    options.ReleaseApprovedVersion;
        var appStoreConnectApps = apps.Where(UsesAppStoreConnect).ToArray();
        var requiresAppStoreConnect = appStoreConnectAction && appStoreConnectApps.Length > 0;
        if (request.AppleAction == PowerForgeAppleReleaseAction.Version ||
            request.AppleAction == PowerForgeAppleReleaseAction.Ship)
        {
            if (string.IsNullOrWhiteSpace(requestedMarketingVersion))
            {
                throw new InvalidOperationException(
                    $"Apple action '{request.AppleAction}' requires --apple-version or AppleApps.Automation.MarketingVersionPattern.");
            }
            if (versionSourcePath is null)
                throw new InvalidOperationException($"Apple action '{request.AppleAction}' requires AppleApps.Automation.VersionSourcePath.");
            if (!File.Exists(versionSourcePath))
                throw new FileNotFoundException($"Apple version source was not found: {versionSourcePath}", versionSourcePath);
        }
        if (options.DistributeTestFlight &&
            NormalizeStrings(options.TestFlightBetaGroupIds).Length == 0 &&
            NormalizeStrings(options.TestFlightBetaGroupNames).Length == 0)
            throw new InvalidOperationException("AppleApps DistributeTestFlight requires TestFlightBetaGroupIds or TestFlightBetaGroupNames.");
        if (options.SubmitTestFlightBetaReview && apps.All(static app => !UsesExternalTestFlight(app)))
        {
            throw new InvalidOperationException(
                "AppleApps SubmitTestFlightBetaReview requires at least one target with TestFlightPolicy=External. " +
                "Automatic and Internal policies cannot authorize the protected Beta App Review mutation.");
        }
        if (options.SyncScreenshots && screenshotConfigPath is null && screenshotConfigPaths.Length == 0)
            throw new InvalidOperationException("AppleApps SyncScreenshots requires ScreenshotConfigPath or ScreenshotConfigPaths.");
        var appleSourceCommit = request.AppleSourceCommit?.Trim() ?? string.Empty;
        if (appleSourceCommit.Length > 0 && !GitObjectId.IsFull(appleSourceCommit))
        {
            throw new InvalidOperationException("Apple source commit must be a full SHA-1 or SHA-256 Git commit object id.");
        }
        if (request.AppleAction == PowerForgeAppleReleaseAction.Ship && appleSourceCommit.Length == 0)
        {
            throw new InvalidOperationException(
                "Apple action 'Ship' requires --apple-source-commit so the complete intent is bound to reviewed source.");
        }
        if (request.AppleAdoptExistingBuild &&
            !IsUploadAction(request.AppleAction) &&
            !(request.AppleAction == PowerForgeAppleReleaseAction.Configured && options.Upload))
        {
            throw new InvalidOperationException(
                "Adopting an existing Apple build is supported only for an upload execution.");
        }
        if (request.AppleAdoptExistingBuild && !automation.Resume)
        {
            throw new InvalidOperationException(
                "Adopting an existing Apple build requires AppleApps.Automation.Resume=true and cannot be combined with --no-apple-resume.");
        }
        if (options.SyncMetadata && metadataConfigPath is null && metadataConfigPaths.Length == 0)
            throw new InvalidOperationException("AppleApps SyncMetadata requires MetadataConfigPath or MetadataConfigPaths.");
        if (options.SyncAppInfo && appInfoConfigPath is null && appInfoConfigPaths.Length == 0)
            throw new InvalidOperationException("AppleApps SyncAppInfo requires AppInfoConfigPath or AppInfoConfigPaths.");
        if (options.CheckGovernance && governanceConfigPath is null && governanceConfigPaths.Length == 0)
            throw new InvalidOperationException("AppleApps CheckGovernance requires GovernanceConfigPath or GovernanceConfigPaths.");
        if (request.AppleAction == PowerForgeAppleReleaseAction.Configured &&
            !options.Archive &&
            apps.Any(app => app.VersionUpdateRequested))
        {
            throw new InvalidOperationException(
                "Apple app version updates require AppleApps.Archive=true for the configured legacy workflow. " +
                "Use an explicit Apple action such as Status or Prepare to select a configured release identity without mutating the project.");
        }
        var explicitAppStoreConnectApiConfiguredCount =
            (string.IsNullOrWhiteSpace(options.AppStoreConnectApiKeyPath) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(options.AppStoreConnectApiKeyId) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(options.AppStoreConnectApiIssuerId) ? 0 : 1);
        var allowAppStoreConnectEnvFallback = explicitAppStoreConnectApiConfiguredCount == 0;
        var configuredAppStoreConnectApiKeyPath = allowAppStoreConnectEnvFallback
            ? FirstNonEmpty(
                Environment.GetEnvironmentVariable("APP_STORE_CONNECT_PRIVATE_KEY_PATH"),
                Environment.GetEnvironmentVariable("ASC_PRIVATE_KEY_PATH"))
            : options.AppStoreConnectApiKeyPath;
        var appStoreConnectApiKeyPath = string.IsNullOrWhiteSpace(configuredAppStoreConnectApiKeyPath) ? null : ResolveOutputPath(projectRoot, configuredAppStoreConnectApiKeyPath!);
        var appStoreConnectApiKeyId = allowAppStoreConnectEnvFallback
            ? FirstNonEmpty(
                Environment.GetEnvironmentVariable("APP_STORE_CONNECT_KEY_ID"),
                Environment.GetEnvironmentVariable("ASC_KEY_ID"))
            : options.AppStoreConnectApiKeyId?.Trim();
        var appStoreConnectApiIssuerId = allowAppStoreConnectEnvFallback
            ? FirstNonEmpty(
                Environment.GetEnvironmentVariable("APP_STORE_CONNECT_ISSUER_ID"),
                Environment.GetEnvironmentVariable("ASC_ISSUER_ID"))
            : options.AppStoreConnectApiIssuerId?.Trim();
        var appStoreConnectApiConfiguredCount = (appStoreConnectApiKeyPath is null ? 0 : 1) + (appStoreConnectApiKeyId is null ? 0 : 1) + (appStoreConnectApiIssuerId is null ? 0 : 1);
        if (requiresAppStoreConnect && appStoreConnectApiConfiguredCount != 3)
            throw new InvalidOperationException("AppleApps PrepareDistribution, SyncMetadata, SyncAppInfo, SyncScreenshots, CheckReleaseReadiness, DistributeTestFlight, SubmitTestFlightBetaReview, SubmitForReview, or ReleaseApprovedVersion requires AppStoreConnectApiKeyPath, AppStoreConnectApiKeyId, and AppStoreConnectApiIssuerId.");
        if (appStoreConnectApiConfiguredCount != 0)
        {
            if (appStoreConnectApiConfiguredCount != 3)
                throw new InvalidOperationException("AppleApps App Store Connect API-key authentication requires AppStoreConnectApiKeyPath, AppStoreConnectApiKeyId, and AppStoreConnectApiIssuerId.");
            bool requiresXcodeProvisioning = options.Upload ||
                (options.Archive && appStoreConnectApps.Any(app => string.IsNullOrWhiteSpace(app.DotNetPublishInstallerId)));
            if (requiresXcodeProvisioning &&
                appStoreConnectApps.Length > 0 &&
                !options.AllowProvisioningUpdates)
                throw new InvalidOperationException("AppleApps App Store Connect API-key authentication requires AllowProvisioningUpdates=true so xcodebuild can use the credentials.");
            if (!File.Exists(appStoreConnectApiKeyPath))
                throw new FileNotFoundException($"AppleApps App Store Connect API key file was not found: {appStoreConnectApiKeyPath}", appStoreConnectApiKeyPath);
        }

        if (RequiresDirectNotarizationCredentials(request.AppleAction, options.Upload, apps) &&
            string.IsNullOrWhiteSpace(directDistribution.KeychainProfile) &&
            appStoreConnectApiConfiguredCount != 3)
        {
            throw new InvalidOperationException(
                "Direct-notarized Apple targets require AppleApps.DirectDistribution.KeychainProfile or complete App Store Connect API-key credentials.");
        }

        if (requiresAppStoreConnect)
        {
            var credential = new AppStoreConnectApiCredential
            {
                IssuerId = appStoreConnectApiIssuerId!,
                KeyId = appStoreConnectApiKeyId!,
                PrivateKey = File.ReadAllText(appStoreConnectApiKeyPath!).Trim()
            };
            foreach (var app in appStoreConnectApps.Where(static app => string.IsNullOrWhiteSpace(app.AppStoreConnectAppId)))
                DiscoverAppStoreConnectAppId(app, credential, request.AppleAction);
        }

        var requireImmutableSourceSnapshot =
            request.RequireImmutableAppleSourceSnapshot ||
            request.AppleAction == PowerForgeAppleReleaseAction.Ship ||
            options.Archive && appleSourceCommit.Length > 0;
        var plan = new PowerForgeAppleReleasePlan
        {
            Progress = request.Progress as IPowerForgeReleaseProgressReporterV2,
            ProjectRoot = projectRoot,
            Configuration = configuration,
            Action = request.AppleAction,
            Automation = automation,
            DirectDistribution = directDistribution,
            ReceiptPath = receiptPath,
            ReceiptHistoryPath = receiptHistoryPath,
            PlanReceiptPath = planReceiptPath,
            LockPath = lockPath,
            VersionSourcePath = versionSourcePath,
            RequestedMarketingVersion = requestedMarketingVersion,
            ObservedMarketingVersion = observedMarketingVersion,
            SourceCommit = appleSourceCommit.Length == 0 ? null : appleSourceCommit,
            RequireImmutableSourceSnapshot = requireImmutableSourceSnapshot,
            ApprovedPlanSha256 = request.AppleExpectedPlanSha256?.Trim(),
            ExactSourceConfigPath = requireImmutableSourceSnapshot &&
                                    File.Exists(request.ConfigPath)
                ? request.ConfigPath
                : null,
            ExactSourceConfigSha256 = requireImmutableSourceSnapshot &&
                                      !string.IsNullOrWhiteSpace(request.ConfigPath) &&
                                      !string.IsNullOrWhiteSpace(request.LoadedConfigurationSha256)
                ? request.LoadedConfigurationSha256
                : null,
            AdoptExistingBuild = request.AppleAdoptExistingBuild,
            Archive = options.Archive,
            Upload = options.Upload,
            Rehearse = request.AppleAction == PowerForgeAppleReleaseAction.Rehearse,
            SyncScreenshots = options.SyncScreenshots,
            ScreenshotConfigPath = screenshotConfigPath,
            ScreenshotConfigPaths = screenshotConfigPaths,
            MetadataConfigPath = metadataConfigPath,
            MetadataConfigPaths = metadataConfigPaths,
            AppInfoConfigPath = appInfoConfigPath,
            AppInfoConfigPaths = appInfoConfigPaths,
            GovernanceConfigPath = governanceConfigPath,
            GovernanceConfigPaths = governanceConfigPaths,
            CheckGovernance = options.CheckGovernance,
            PrepareDistribution = options.PrepareDistribution,
            SelectBuildForDistribution = options.SelectBuildForDistribution,
            AllowUnprocessedDistributionBuild = options.AllowUnprocessedDistributionBuild,
            SyncMetadata = options.SyncMetadata,
            SyncAppInfo = options.SyncAppInfo,
            ReplaceScreenshots = options.ReplaceScreenshots,
            CheckReleaseReadiness = options.CheckReleaseReadiness,
            DistributeTestFlight = options.DistributeTestFlight,
            TestFlightBetaGroupIds = NormalizeStrings(options.TestFlightBetaGroupIds),
            TestFlightBetaGroupNames = NormalizeStrings(options.TestFlightBetaGroupNames),
            TestFlightTesterEmails = NormalizeStrings(options.TestFlightTesterEmails),
            CreateMissingTestFlightTesters = options.CreateMissingTestFlightTesters,
            AllowUnprocessedTestFlightBuild = options.AllowUnprocessedTestFlightBuild,
            SubmitTestFlightBetaReview = options.SubmitTestFlightBetaReview,
            SubmitForReview = options.SubmitForReview,
            AllowUnselectedReviewBuild = options.AllowUnselectedReviewBuild,
            AllowUnprocessedReviewBuild = options.AllowUnprocessedReviewBuild,
            SkipReviewReadinessCheck = options.SkipReviewReadinessCheck,
            AllowReviewSubmissionWhenNotReady = options.AllowReviewSubmissionWhenNotReady,
            ReleaseApprovedVersion = options.ReleaseApprovedVersion,
            AllowNonPendingDeveloperRelease = options.AllowNonPendingDeveloperRelease,
            XcodeBuildExecutable = string.IsNullOrWhiteSpace(options.XcodeBuildExecutable) ? "xcodebuild" : options.XcodeBuildExecutable.Trim(),
            AllowProvisioningUpdates = options.AllowProvisioningUpdates,
            ManageAppVersionAndBuildNumber = options.ManageAppVersionAndBuildNumber,
            UploadSymbols = options.UploadSymbols,
            GenerateAppStoreInformation = options.GenerateAppStoreInformation,
            SigningStyle = string.IsNullOrWhiteSpace(options.SigningStyle) ? "automatic" : options.SigningStyle!.Trim(),
            AppStoreConnectApiKeyPath = appStoreConnectApiKeyPath,
            AppStoreConnectApiKeyId = appStoreConnectApiKeyId,
            AppStoreConnectApiIssuerId = appStoreConnectApiIssuerId,
            Apps = apps
        };
        BindAppleShipRoutes(request, plan);
        if (plan.Archive || plan.Upload)
        {
            AppleReleaseSpecInputs.ValidateMacAppStoreExtensionIdentifiers(
                apps.Where(app => ShouldExecuteAppleTarget(plan.Action, app)).ToArray(), configuredApps);
        }
        var validateReusableArchives =
            (!request.PlanOnly && !request.ValidateOnly) || request.CheckpointAppleApps;
        if (validateReusableArchives &&
            request.AppleAction == PowerForgeAppleReleaseAction.Configured &&
            !options.Archive &&
            options.Upload)
        {
            var missingArchive = apps.FirstOrDefault(app =>
                !Directory.Exists(app.ArchivePath) &&
                (!automation.Resume ||
                 !plan.AdoptExistingBuild ||
                 !HasPotentialVerifiedAppleUploadAttestation(plan, app)));
            if (missingArchive is not null)
            {
                throw new FileNotFoundException(
                    $"Apple app archive was not found for upload-only release and no exact upload attestation can resume it: {missingArchive.ArchivePath}",
                    missingArchive.ArchivePath);
            }
        }
        if (!request.PlanOnly &&
            !request.ValidateOnly &&
            !request.CheckpointAppleApps &&
            options.Upload &&
            automation.WaitForProcessing &&
            apps.Any(app => UsesAppStoreConnect(app) && string.IsNullOrWhiteSpace(app.AppStoreConnectAppId)))
        {
            throw new InvalidOperationException(
                "Apple upload processing waits require AppStoreConnectAppId for every App Store Connect target. " +
                "Configure the app id or explicitly disable WaitForProcessing for an upload-only handoff.");
        }
        return plan;
    }

    private static PowerForgeAppleAppReleaseTargetPlan PrepareAppleAppPlan(
        AppleAppConfiguration app,
        PowerForgeAppleReleaseOptions options,
        string projectRoot,
        string archiveRoot,
        string exportRoot,
        string configuration,
        string? sharedReleaseVersion,
        bool allowUnresolvedResolvedVersion,
        bool allowMissingProject,
        bool explicitObservation = false)
    {
        if (string.IsNullOrWhiteSpace(app.ProjectPath))
            throw new InvalidOperationException("Apple app ProjectPath is required.");
        if (string.IsNullOrWhiteSpace(app.Scheme))
            throw new InvalidOperationException($"Apple app '{app.Name ?? app.ProjectPath}' requires Scheme for archive automation.");

        var name = AppleReleaseSpecInputs.ResolveAppleAppName(app);
        var requestedProjectPath = ResolveOutputPath(projectRoot, app.ProjectPath);
        EnsurePathWithinProjectRoot(projectRoot, requestedProjectPath, $"Apple app '{name}' ProjectPath");
        var projectExists = File.Exists(requestedProjectPath) || Directory.Exists(requestedProjectPath);
        if (!projectExists && !app.GenerateProjectIfMissing && !allowMissingProject && !explicitObservation)
            throw new FileNotFoundException($"Apple app project or workspace was not found: {requestedProjectPath}", requestedProjectPath);
        if (app.ProjectGenerationTimeoutSeconds <= 0)
            throw new InvalidOperationException($"Apple app '{name}' ProjectGenerationTimeoutSeconds must be greater than zero.");
        bool dotNet = !string.IsNullOrWhiteSpace(app.DotNetPublishInstallerId);
        if (dotNet && !explicitObservation)
            ValidateDotNetAppleTarget(app, requestedProjectPath, options.TeamId);
        var projectPath = dotNet || explicitObservation ? requestedProjectPath : projectExists
            ? NormalizeAppleArchiveProjectPath(requestedProjectPath, name)
            : ValidateGeneratedAppleProjectPath(requestedProjectPath, name);
        if (!allowMissingProject && !explicitObservation &&
            (!projectExists || app.RegenerateProject) &&
            !File.Exists(Path.Combine(Path.GetDirectoryName(projectPath) ?? projectRoot, "project.yml")))
        {
            throw new FileNotFoundException(
                $"Apple app '{name}' requires project.yml beside the generated Xcode project.",
                Path.Combine(Path.GetDirectoryName(projectPath) ?? projectRoot, "project.yml"));
        }
        var isWorkspace = projectPath.EndsWith(".xcworkspace", StringComparison.OrdinalIgnoreCase);
        var safeName = StageEntryNames.Sanitize(name).Replace(' ', '-');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "AppleApp";
        var platform = app.Platform;
        var archiveVariant = app.ArchiveVariant;
        var destination = AppleAppArchiveService.GetGenericDestination(platform, archiveVariant);
        var archivePath = Path.Combine(archiveRoot, platform.ToString(), $"{safeName}.xcarchive");
        var exportPath = Path.Combine(exportRoot, platform.ToString(), safeName);
        var workspaceVersionMutationRequested = !allowMissingProject && !explicitObservation &&
                                                isWorkspace &&
                                                (app.UseResolvedVersion ||
                                                 app.BuildNumberPolicy != AppleBuildNumberPolicy.KeepExisting);
        if (workspaceVersionMutationRequested)
            throw new InvalidOperationException($"Apple app '{name}' uses a .xcworkspace ProjectPath. Use explicit MarketingVersion and BuildNumber as read-only release identities, or point version mutation at the owning .xcodeproj/project.pbxproj.");
        var versionUpdateRequested = !allowMissingProject && !explicitObservation &&
                                     !dotNet && !isWorkspace &&
                                     (app.UseResolvedVersion ||
                                      !string.IsNullOrWhiteSpace(app.MarketingVersion) ||
                                      !string.IsNullOrWhiteSpace(app.BuildNumber) ||
                                      app.BuildNumberPolicy != AppleBuildNumberPolicy.KeepExisting);
        var marketingVersion = isWorkspace || dotNet
            ? app.MarketingVersion
            : versionUpdateRequested
                ? app.UseResolvedVersion ? sharedReleaseVersion : app.MarketingVersion
                : null;
        if (versionUpdateRequested && string.IsNullOrWhiteSpace(marketingVersion) && !(allowUnresolvedResolvedVersion && app.UseResolvedVersion))
            throw new InvalidOperationException($"Apple app '{name}' requires MarketingVersion unless UseResolvedVersion is enabled with a resolvable release version.");

        var buildNumberMustWaitForGeneration =
            app.BuildNumberPolicy == AppleBuildNumberPolicy.IncrementExisting &&
            (!projectExists || app.RegenerateProject);
        var buildNumber = isWorkspace || dotNet
            ? string.IsNullOrWhiteSpace(app.BuildNumber) ? null : app.BuildNumber!.Trim()
            : versionUpdateRequested && !buildNumberMustWaitForGeneration
                ? ResolveAppleBuildNumber(app, projectPath, new XcodeProjectVersionEditor())
                : null;

        return new PowerForgeAppleAppReleaseTargetPlan
        {
            Name = name,
            BundleId = app.BundleId,
            Platform = platform,
            ArchiveVariant = archiveVariant,
            DistributionRoute = app.DistributionRoute,
            ProductRole = app.ProductRole,
            ParentTarget = string.IsNullOrWhiteSpace(app.ParentTarget) ? null : app.ParentTarget!.Trim(),
            Capabilities = NormalizeStrings(app.Capabilities),
            TestFlightPolicy = app.TestFlightPolicy,
            RequiredEmbeddedBundleIds = NormalizeStrings(app.RequiredEmbeddedBundleIds),
            RequiredPrivacyUsageDescriptionKeys = NormalizeStrings(app.RequiredPrivacyUsageDescriptionKeys),
            RequiredEntitlementKeys = NormalizeStrings(app.RequiredEntitlementKeys),
            AppStoreConnectAppId = string.IsNullOrWhiteSpace(app.AppStoreConnectAppId) ? null : app.AppStoreConnectAppId!.Trim(),
            ProjectPath = projectPath,
            DotNetPublishInstallerId = app.DotNetPublishInstallerId,
            IsWorkspace = isWorkspace,
            Scheme = app.Scheme!.Trim(),
            Configuration = configuration,
            Destination = destination,
            ArchivePath = archivePath,
            ExportPath = exportPath,
            TeamId = options.TeamId,
            Upload = options.Upload,
            VersionUpdateRequested = versionUpdateRequested,
            MarketingVersion = marketingVersion?.Trim(),
            BuildNumber = buildNumber,
            BuildNumberPolicy = app.BuildNumberPolicy,
            GenerateProjectIfMissing = app.GenerateProjectIfMissing,
            RegenerateProject = app.RegenerateProject,
            XcodeGenExecutable = string.IsNullOrWhiteSpace(app.XcodeGenExecutable) ? "xcodegen" : app.XcodeGenExecutable.Trim(),
            ProjectGenerationTimeoutSeconds = app.ProjectGenerationTimeoutSeconds
        };
    }

    private static void ValidateUniqueAppleArtifactPaths(
        PowerForgeAppleAppReleaseTargetPlan[] apps,
        Func<PowerForgeAppleAppReleaseTargetPlan, string> selector,
        string artifactKind)
    {
        var collision = apps
            .GroupBy(
                app => Path.GetFullPath(selector(app))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => group.Count() > 1);
        if (collision is null)
            return;

        throw new InvalidOperationException(
            $"AppleApps target names produce the same {artifactKind} artifact path: {collision.Key}. " +
            $"Choose names that remain unique after file-name normalization ({string.Join(", ", collision.Select(static app => app.Name))}).");
    }
}
