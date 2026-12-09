using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Uses a shared Xcode configuration without introducing per-target project mutations.</summary>
    private static void ApplyAppleConfigurationVersionSource(
        PowerForgeAppleAppReleaseTargetPlan[] apps,
        string? sourcePath)
    {
        if (!string.Equals(Path.GetExtension(sourcePath), ".xcconfig", StringComparison.OrdinalIgnoreCase))
            return;
        var version = new AppleReleaseVersionSourceService().Read(sourcePath!);
        foreach (var app in apps)
        {
            if (app.VersionUpdateRequested || !string.IsNullOrWhiteSpace(app.DotNetPublishInstallerId))
                throw new InvalidOperationException("A shared .xcconfig version source cannot be combined with per-target version mutation or a .NET installer target.");
            app.MarketingVersion = version.MarketingVersion;
            app.BuildNumber = version.BuildNumber;
        }
    }

    private PowerForgeAppleReleaseReceipt? AssertApplePlanStillApproved(
        PowerForgeAppleReleasePlan plan,
        string? expectedPlanSha256)
    {
        if (plan.SyncScreenshots && plan.ReplaceScreenshots && string.IsNullOrWhiteSpace(expectedPlanSha256))
        {
            throw new InvalidOperationException(
                "Destructive App Store screenshot replacement requires the SHA-256 from a reviewed exact Apple plan.");
        }
        if (plan.Action == PowerForgeAppleReleaseAction.Ship &&
            string.IsNullOrWhiteSpace(expectedPlanSha256))
        {
            throw new InvalidOperationException(
                "Apple Ship execution requires --apple-expected-plan-sha256 from the reviewed exact Ship plan.");
        }
        if (string.IsNullOrWhiteSpace(expectedPlanSha256) &&
            plan.Action != PowerForgeAppleReleaseAction.Version)
        {
            return null;
        }

        var expected = expectedPlanSha256?.Trim();
        if (expected is not null &&
            (expected.Length != 64 || expected.Any(static value => !Uri.IsHexDigit(value))))
        {
            throw new InvalidOperationException("The expected Apple plan SHA-256 must contain exactly 64 hexadecimal characters.");
        }

        var current = CreateApplePlanReceipt(plan);
        if (expected is not null &&
            !string.Equals(expected, current.PlanSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Apple state or release inputs changed after plan approval. Review a new exact plan before allowing mutation.");
        }

        plan.ApprovedPlanSha256 = current.PlanSha256;
        plan.ApprovedVersioning = current.Versioning;
        CaptureApprovedMutationInputContents(plan);
        return current;
    }

    internal static void CaptureApprovedMutationInputContents(PowerForgeAppleReleasePlan plan)
    {
        var paths = new List<string>();
        if (plan.SyncScreenshots || plan.CheckReleaseReadiness ||
            (plan.SubmitForReview && !plan.SkipReviewReadinessCheck))
        {
            if (!string.IsNullOrWhiteSpace(plan.ScreenshotConfigPath)) paths.Add(plan.ScreenshotConfigPath!);
            paths.AddRange(plan.ScreenshotConfigPaths);
        }
        if (AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan))
        {
            if (!string.IsNullOrWhiteSpace(plan.MetadataConfigPath)) paths.Add(plan.MetadataConfigPath!);
            paths.AddRange(plan.MetadataConfigPaths);
        }
        if (plan.SyncAppInfo)
        {
            if (!string.IsNullOrWhiteSpace(plan.AppInfoConfigPath)) paths.Add(plan.AppInfoConfigPath!);
            paths.AddRange(plan.AppInfoConfigPaths);
        }
        if (plan.CheckGovernance)
        {
            if (!string.IsNullOrWhiteSpace(plan.GovernanceConfigPath)) paths.Add(plan.GovernanceConfigPath!);
            paths.AddRange(plan.GovernanceConfigPaths);
        }
        if ((plan.Action == PowerForgeAppleReleaseAction.Version || plan.Action == PowerForgeAppleReleaseAction.Ship) &&
            !string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            paths.Add(plan.VersionSourcePath!);

        paths.AddRange(EnumerateDotNetAppleInputs(plan));
        var pathComparer = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var captured = new Dictionary<string, string>(pathComparer);
        foreach (var path in paths.Where(static value => !string.IsNullOrWhiteSpace(value)).Distinct(pathComparer))
        {
            var fullPath = Path.GetFullPath(path);
            var relative = PathNormalization.GetRelativePath(plan.ProjectRoot, fullPath).Replace('\\', '/');
            if (!plan.ApprovedMutationInputFilesSha256.TryGetValue(relative, out var expected))
                continue;
            var bytes = File.ReadAllBytes(fullPath);
            using var sha256 = SHA256.Create();
            var actual = BitConverter.ToString(sha256.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Approved Apple mutation input changed before execution: {relative}");
            }
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            captured[fullPath] = reader.ReadToEnd();
        }
        plan.ApprovedMutationInputContents = captured;
    }

    internal static string ReadApprovedMutationInputText(PowerForgeAppleReleasePlan plan, string path)
    {
        var fullPath = Path.GetFullPath(path);
        return plan.ApprovedMutationInputContents.TryGetValue(fullPath, out var content)
            ? content
            : File.ReadAllText(fullPath);
    }

    private PowerForgeAppleReleaseReceipt CreateApplePlanReceipt(
        PowerForgeAppleReleasePlan plan,
        IReadOnlyCollection<PowerForgeAppleAppReleaseResult>? checkpointResults = null)
    {
        if (checkpointResults is not null)
        {
            foreach (var app in plan.Apps)
            {
                var result = checkpointResults.SingleOrDefault(candidate =>
                    candidate.Plan.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
                app.ExpectedArchiveSha256 = result?.ArchiveSha256;
            }
        }
        PowerForgeAppleVersionReceipt? versioning = null;
        if (plan.Action == PowerForgeAppleReleaseAction.Version ||
            plan.Action == PowerForgeAppleReleaseAction.Ship)
            versioning = PlanAppleVersion(plan, whatIf: true);
        if (plan.Action == PowerForgeAppleReleaseAction.Ship)
        {
            plan.ShipPhase = versioning?.Changed == true
                ? PowerForgeAppleShipPhase.VersionCheckpoint
                : PowerForgeAppleShipPhase.Release;
            if (plan.AdoptExistingBuild && versioning is not null)
            {
                foreach (var app in plan.Apps.Where(app => UsesAppStoreConnect(app) && ShouldExecuteAppleTarget(plan.Action, app)))
                {
                    app.MarketingVersion = versioning.MarketingVersion;
                    app.BuildNumber = versioning.BuildNumber;
                }
            }
        }

        var screenshotSpecs = (plan.SyncScreenshots ||
                               plan.CheckReleaseReadiness ||
                               (plan.SubmitForReview && !plan.SkipReviewReadinessCheck))
            ? AppleReleaseSpecInputs.LoadAppleScreenshotSpecs(plan)
            : Array.Empty<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)>();
        var metadataSpecs = AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan)
            ? AppleReleaseSpecInputs.LoadAppleMetadataSpecs(plan)
            : Array.Empty<(AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)>();
        var targets = plan.Apps
            .Select(app => CreateApplePlanTarget(plan, app, versioning, screenshotSpecs, metadataSpecs))
            .ToArray();
        var selectedScreenshotSpecs = ResolveSelectedAppleScreenshotSpecs(plan, screenshotSpecs);
        var mutationInputs = CreateAppleMutationInputEvidence(plan, selectedScreenshotSpecs);
        var receipt = new PowerForgeAppleReleaseReceipt
        {
            Action = plan.Action,
            SourceCommit = plan.SourceCommit,
            PlanOnly = true,
            CheckedAt = DateTimeOffset.UtcNow,
            Success = true,
            ReceiptPath = PathNormalization.GetRelativePath(plan.ProjectRoot, plan.PlanReceiptPath).Replace('\\', '/'),
            AdoptExistingBuild = plan.AdoptExistingBuild,
            ShipPhase = plan.ShipPhase,
            MutationInputsSha256 = mutationInputs.Sha256,
            MutationInputFiles = mutationInputs.Files,
            Versioning = versioning,
            Targets = targets,
            NextActions = plan.ShipPhase == PowerForgeAppleShipPhase.VersionCheckpoint
                ? new[]
                {
                    "Confirm this Ship plan to update the checked-in Apple version source, then review and merge that source change before rerunning the same Ship intent."
                }
                : new[] { $"Run Apple action '{plan.Action}' without --plan after reviewing this plan receipt." }
        };
        receipt.PlanSha256 = AppleReleaseSpecInputs.ComputeApplePlanSha256(receipt);

        if (plan.Automation.WriteReceipt)
            _appleReceiptStore.WritePlan(plan.ProjectRoot, plan.PlanReceiptPath, receipt);
        return receipt;
    }

    private PowerForgeAppleReleaseReceipt CreateAppleCheckpointedPlanReceipt(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleReleaseReceipt approvedReceipt,
        IReadOnlyCollection<PowerForgeAppleAppReleaseResult> checkpointResults)
    {
        foreach (var app in plan.Apps)
        {
            var checkpoint = checkpointResults.Single(candidate =>
                candidate.Plan.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
            app.ExpectedArchiveSha256 = checkpoint.ArchiveSha256;
            var target = approvedReceipt.Targets.Single(candidate =>
                candidate.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
            target.ArchivePath = string.IsNullOrWhiteSpace(checkpoint.ArchiveSha256)
                ? null
                : PathNormalization.GetRelativePath(plan.ProjectRoot, app.ArchivePath).Replace('\\', '/');
            target.ArchiveSha256 = checkpoint.ArchiveSha256;
        }

        plan.ApprovedMutationInputFilesSha256 = new Dictionary<string, string>(
            approvedReceipt.MutationInputFiles,
            StringComparer.Ordinal);
        approvedReceipt.MutationInputsSha256 = ComputeAppleMutationInputsSha256(
            plan,
            approvedReceipt.MutationInputFiles);
        approvedReceipt.CheckedAt = DateTimeOffset.UtcNow;
        approvedReceipt.PlanSha256 = AppleReleaseSpecInputs.ComputeApplePlanSha256(approvedReceipt);
        if (plan.Automation.WriteReceipt)
            _appleReceiptStore.WritePlan(plan.ProjectRoot, plan.PlanReceiptPath, approvedReceipt);
        return approvedReceipt;
    }

    private PowerForgeAppleReleaseTargetReceipt CreateApplePlanTarget(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleAppReleaseTargetPlan app,
        PowerForgeAppleVersionReceipt? versioning,
        (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)[] screenshotSpecs,
        (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)[] metadataSpecs)
    {
        var explicitObservation = IsExplicitAppleVersionObservation(plan);
        var observesTarget = IsExplicitAppleVersionObservation(plan, app);
        var skippedObservationTarget = explicitObservation && !observesTarget;
        var target = new PowerForgeAppleReleaseTargetReceipt
        {
            Name = app.Name,
            BundleId = app.BundleId,
            Platform = app.Platform,
            Configuration = app.Configuration,
            ProjectPath = PathNormalization.GetRelativePath(plan.ProjectRoot, app.ProjectPath).Replace('\\', '/'),
            DotNetPublishInstallerId = app.DotNetPublishInstallerId,
            IsWorkspace = app.IsWorkspace,
            Scheme = app.Scheme,
            ArchiveVariant = app.ArchiveVariant,
            Destination = app.Destination,
            DistributionRoute = app.DistributionRoute,
            ProductRole = app.ProductRole,
            ParentTarget = app.ParentTarget,
            Capabilities = app.Capabilities,
            TestFlightPolicy = app.TestFlightPolicy,
            ShipToTestFlight = app.ShipToTestFlight,
            ShipToAppStoreReview = app.ShipToAppStoreReview,
            AppId = app.AppStoreConnectAppId,
            AppIdDiscovered = app.AppStoreConnectAppIdDiscovered,
            Version = explicitObservation ? (observesTarget ? plan.ObservedMarketingVersion : null) : versioning?.MarketingVersion ?? app.MarketingVersion,
            Build = explicitObservation ? null : versioning?.BuildNumber ?? app.BuildNumber,
            ArchivePath = string.IsNullOrWhiteSpace(app.ExpectedArchiveSha256)
                ? null
                : PathNormalization.GetRelativePath(plan.ProjectRoot, app.ArchivePath).Replace('\\', '/'),
            ArchiveSha256 = app.ExpectedArchiveSha256,
            DirectExecutionSha256 = !skippedObservationTarget && app.DistributionRoute == AppleDistributionRoute.DirectNotarized
                ? ComputeDirectExecutionSha256(plan, app)
                : null,
            SkippedSteps = skippedObservationTarget ? new[] { "plan-only", "independentRelease" } : new[] { "plan-only" }
        };
        if (plan.ShipPhase == PowerForgeAppleShipPhase.VersionCheckpoint ||
            !RequiresObservedApplePlanState(plan, app))
        {
            return target;
        }

        if (RequiresObservedAppleReleaseState(plan))
        {
            var state = ReadAppleReleaseState(plan, app);
            var platform = AssertSinglePlatformState(state, app);
            if ((RequiresReadyAppleBetaPlanBuild(plan, app) ||
                 (plan.Action == PowerForgeAppleReleaseAction.Ship && plan.AdoptExistingBuild)) &&
                (string.IsNullOrWhiteSpace(platform.MatchedBuild?.Id) ||
                 platform.MatchedBuild?.Expired != false ||
                 (!plan.AllowUnprocessedTestFlightBuild &&
                  !string.Equals(platform.MatchedBuild?.ProcessingState, "VALID", StringComparison.OrdinalIgnoreCase))))
            {
                throw new InvalidOperationException(
                    $"Apple action '{plan.Action}' requires the exact matched TestFlight build for '{app.Name}' to be available, processed and not expired. " +
                    "Upload and finish processing the intended exact build, then review a new plan.");
            }
            if (RequiresSelectedApplePlanBuild(plan) &&
                (platform.MatchedBuildSelected != true || string.IsNullOrWhiteSpace(platform.MatchedBuild?.Id)))
            {
                throw new InvalidOperationException(
                    $"Apple action '{plan.Action}' requires one uniquely selected App Store Connect build for '{app.Name}'. " +
                    "Upload and finish processing the intended exact build, then review a new plan.");
            }
            var reviewSubmission = platform.ReviewSubmissions.FirstOrDefault(static value => value.IsSubmitted == true) ??
                                   platform.ReviewSubmissions.FirstOrDefault();
            target.Version = state.VersionString ?? target.Version;
            target.Build = state.BuildNumber ?? target.Build;
            target.BuildId = platform.MatchedBuild?.Id;
            target.BuildProcessingState = platform.MatchedBuild?.ProcessingState;
            target.BuildExpired = platform.MatchedBuild?.Expired;
            target.DistributionVersionId = platform.Version?.Id;
            target.DistributionState = platform.Version?.AppStoreState ?? platform.Version?.AppVersionState;
            target.BuildSelected = platform.MatchedBuildSelected;
            target.TestFlightInternalState = platform.BetaDetail?.InternalBuildState;
            target.TestFlightExternalState = platform.BetaDetail?.ExternalBuildState;
            target.TestFlightReviewState = platform.BetaReviewSubmission?.BetaReviewState;
            target.AppReviewSubmissionId = reviewSubmission?.Id;
            target.AppReviewState = reviewSubmission?.State;
            target.NextActions = platform.NextActions;
        }

        var bindScreenshotInventory = plan.SyncScreenshots && plan.ReplaceScreenshots;
        var checkReadiness = (plan.CheckReleaseReadiness ||
                              (plan.SubmitForReview && !plan.SkipReviewReadinessCheck)) &&
                             ShouldRunAppleShipAppStoreStep(plan, app) &&
                             (plan.Action != PowerForgeAppleReleaseAction.Ship ||
                              target.BuildSelected == true &&
                              string.Equals(target.BuildProcessingState, "VALID", StringComparison.OrdinalIgnoreCase));
        if (bindScreenshotInventory || checkReadiness)
        {
            var values = ResolveAppleDistributionValues(app, versionUpdate: null);
            var matchingScreenshotSpecs = AppleReleaseSpecInputs.ResolveMatchingScreenshotSpecs(screenshotSpecs, app,
                values.MarketingVersion, required: screenshotSpecs.Length > 0);
            var boundScreenshotSpecs = matchingScreenshotSpecs
                .Select(value => (Spec: AppleReleaseSpecInputs.BindScreenshotSpec(value.Spec, app, values.MarketingVersion), value.ConfigPath)).ToArray();
            var matchingMetadataSpecs = checkReadiness
                ? AppleReleaseSpecInputs.ResolveMatchingMetadataSpecs(metadataSpecs, app, values.MarketingVersion, required: metadataSpecs.Length > 0)
                : Array.Empty<(AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)>();
            foreach (var configured in matchingMetadataSpecs)
                AppleReleaseSpecInputs.ValidateAppleMetadataPreflight(configured);
            var readinessRequest = AppleReleaseSpecInputs.CreateAppleReadinessRequest(matchingMetadataSpecs, boundScreenshotSpecs);
            readinessRequest.AppId = app.AppStoreConnectAppId!;
            readinessRequest.VersionString = values.MarketingVersion;
            readinessRequest.BuildNumber = checkReadiness ? values.BuildNumber : null;
            readinessRequest.Platform = app.Platform;
            readinessRequest.RequireSelectedBuild = checkReadiness;
            readinessRequest.RequireValidBuild = checkReadiness;
            readinessRequest.RequireDescription = checkReadiness;
            readinessRequest.RequireKeywords = checkReadiness;
            readinessRequest.RequireSupportUrl = checkReadiness;
            var readiness = _checkAppleReleaseReadiness(CreateAppStoreConnectCredential(plan), readinessRequest);
            target.ScreenshotCount = readiness.ScreenshotSets.Sum(static set => set.Count);
            target.ScreenshotDeliveryStates = readiness.ScreenshotSets
                .SelectMany(static set => set.AssetDeliveryStates)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static stateValue => stateValue, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (bindScreenshotInventory)
            {
                target.ScreenshotInventorySha256 = AppStoreConnectScreenshotInventory.ComputeSha256(readiness.ScreenshotSets);
                app.ExpectedScreenshotInventorySha256 = target.ScreenshotInventorySha256;
            }
            if (checkReadiness)
            {
                target.ReadinessChecked = true;
                target.ReadyForSubmission = readiness.IsReady;
                target.ReadinessChecks = readiness.Checks
                    .OrderBy(static check => check.Name, StringComparer.Ordinal)
                    .ThenBy(static check => check.Message, StringComparer.Ordinal)
                    .ToArray();
                target.ReadinessSha256 = ComputeReadinessSha256(readiness);
            }
        }
        return target;
    }

    internal static bool RequiresObservedApplePlanState(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleAppReleaseTargetPlan app)
    {
        if (!UsesAppStoreConnect(app) || !ShouldExecuteAppleTarget(plan.Action, app))
            return false;
        return RequiresObservedAppleReleaseState(plan) ||
               (plan.SyncScreenshots && plan.ReplaceScreenshots) ||
               plan.CheckReleaseReadiness ||
               (plan.SubmitForReview && !plan.SkipReviewReadinessCheck);
    }

    private static bool RequiresObservedAppleReleaseState(PowerForgeAppleReleasePlan plan)
    {
        if (plan.Action is PowerForgeAppleReleaseAction.SubmitTestFlightReview or
            PowerForgeAppleReleaseAction.SubmitAppReview or
            PowerForgeAppleReleaseAction.Release or
            PowerForgeAppleReleaseAction.Prepare or
            PowerForgeAppleReleaseAction.TestFlight or
            PowerForgeAppleReleaseAction.Advance or
            PowerForgeAppleReleaseAction.Ship)
        {
            return true;
        }

        return plan.AdoptExistingBuild ||
               plan.PrepareDistribution ||
               plan.DistributeTestFlight ||
               plan.SubmitTestFlightBetaReview ||
               plan.SubmitForReview ||
               plan.ReleaseApprovedVersion;
    }

    private static bool RequiresSelectedApplePlanBuild(PowerForgeAppleReleasePlan plan)
    {
        if (plan.Action is PowerForgeAppleReleaseAction.Ship or
            PowerForgeAppleReleaseAction.SubmitTestFlightReview or PowerForgeAppleReleaseAction.TestFlight)
            return false;

        return plan.Action is PowerForgeAppleReleaseAction.SubmitAppReview or
               PowerForgeAppleReleaseAction.Release ||
           plan.AdoptExistingBuild ||
           plan.SubmitForReview ||
           plan.ReleaseApprovedVersion;
    }

    /// <summary>Checks existing beta builds without requiring an upload to already exist at planning time.</summary>
    private static bool RequiresReadyAppleBetaPlanBuild(
        PowerForgeAppleReleasePlan plan, PowerForgeAppleAppReleaseTargetPlan app)
        => plan.Action != PowerForgeAppleReleaseAction.Ship && !IsUploadExecution(plan) &&
           ((plan.DistributeTestFlight && UsesTestFlight(app)) ||
            (plan.SubmitTestFlightBetaReview && UsesExternalTestFlight(app)));

    private (Dictionary<string, string> Files, string Sha256) CreateAppleMutationInputEvidence(
        PowerForgeAppleReleasePlan plan,
        IReadOnlyCollection<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)> screenshotSpecs)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var configuredInputs = new List<string>();
        if (plan.SyncScreenshots || plan.CheckReleaseReadiness ||
            (plan.SubmitForReview && !plan.SkipReviewReadinessCheck))
        {
            configuredInputs.AddRange(screenshotSpecs.Select(static configured => configured.ConfigPath));
        }
        if (AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan))
        {
            if (!string.IsNullOrWhiteSpace(plan.MetadataConfigPath))
                configuredInputs.Add(plan.MetadataConfigPath!);
            configuredInputs.AddRange(plan.MetadataConfigPaths);
        }
        if (plan.SyncAppInfo)
        {
            if (!string.IsNullOrWhiteSpace(plan.AppInfoConfigPath))
                configuredInputs.Add(plan.AppInfoConfigPath!);
            configuredInputs.AddRange(plan.AppInfoConfigPaths);
        }
        if (plan.CheckGovernance)
        {
            if (!string.IsNullOrWhiteSpace(plan.GovernanceConfigPath))
                configuredInputs.Add(plan.GovernanceConfigPath!);
            configuredInputs.AddRange(plan.GovernanceConfigPaths);
        }
        if ((plan.Action == PowerForgeAppleReleaseAction.Version || plan.Action == PowerForgeAppleReleaseAction.Ship) &&
            !string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            configuredInputs.Add(plan.VersionSourcePath!);
        configuredInputs.AddRange(EnumerateDotNetAppleInputs(plan));
        var effectiveInputs = configuredInputs
            .Distinct(Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToArray();
        foreach (var path in effectiveInputs)
            AddApplePlanInputFile(plan.ProjectRoot, path!, files);

        if (plan.SyncScreenshots)
        {
            foreach (var configured in screenshotSpecs)
            {
                var baseDirectory = Path.GetDirectoryName(configured.ConfigPath) ?? plan.ProjectRoot;
                if (configured.Spec.Quality?.RequireApprovalManifest == true &&
                    !string.IsNullOrWhiteSpace(configured.Spec.Quality.ApprovalManifestPath))
                {
                    var approvalManifestPath = ResolveOutputPath(
                        baseDirectory,
                        configured.Spec.Quality.ApprovalManifestPath!);
                    EnsurePathWithinProjectRoot(
                        plan.ProjectRoot,
                        approvalManifestPath,
                        "Apple screenshot approval manifest plan input");
                    AddApplePlanInputFile(plan.ProjectRoot, approvalManifestPath, files);
                }
                foreach (var set in configured.Spec.ScreenshotSets)
                {
                    if (string.IsNullOrWhiteSpace(set.Path))
                        continue;
                    var assetPath = ResolveOutputPath(baseDirectory, set.Path);
                    EnsurePathWithinProjectRoot(plan.ProjectRoot, assetPath, "Apple screenshot plan input");
                    if (File.Exists(assetPath))
                    {
                        AddApplePlanInputFile(plan.ProjectRoot, assetPath, files);
                    }
                    else if (Directory.Exists(assetPath))
                    {
                        foreach (var file in Directory.EnumerateFiles(assetPath, "*", SearchOption.AllDirectories)
                                     .OrderBy(static value => value, StringComparer.Ordinal))
                            AddApplePlanInputFile(plan.ProjectRoot, file, files);
                    }
                    else if (!set.RetainRemoteWhenCaptureMissing)
                    {
                        throw new FileNotFoundException($"Apple screenshot plan input was not found: {assetPath}", assetPath);
                    }
                }
            }
        }

        plan.ApprovedMutationInputFilesSha256 = new Dictionary<string, string>(files, StringComparer.Ordinal);
        return (files, ComputeAppleMutationInputsSha256(plan, files));
    }

    private static string ComputeAppleMutationInputsSha256(
        PowerForgeAppleReleasePlan plan,
        IReadOnlyDictionary<string, string> files)
    {
        var options = new
        {
            plan.Configuration,
            plan.Archive,
            plan.Upload,
            plan.XcodeBuildExecutable,
            plan.AllowProvisioningUpdates,
            plan.ManageAppVersionAndBuildNumber,
            plan.UploadSymbols,
            plan.GenerateAppStoreInformation,
            plan.SigningStyle,
            plan.ShipPhase,
            plan.ShipReuseRemoteScreenshots,
            ShipTestFlightTargets = plan.ShipTestFlightTargets.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
            ShipAppStoreTargets = plan.ShipAppStoreTargets.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
            XcodeTargets = plan.Apps
                .OrderBy(static app => app.Name, StringComparer.Ordinal)
                .Select(app => new
                {
                    app.Name,
                    app.TeamId,
                    app.Upload,
                    app.VersionUpdateRequested,
                    app.BuildNumberPolicy,
                    app.GenerateProjectIfMissing,
                    app.RegenerateProject,
                    app.XcodeGenExecutable,
                    app.ProjectGenerationTimeoutSeconds,
                    app.ShipToTestFlight,
                    app.ShipToAppStoreReview,
                    ArchivePath = PathNormalization.GetRelativePath(plan.ProjectRoot, app.ArchivePath).Replace('\\', '/'),
                    ExportPath = PathNormalization.GetRelativePath(plan.ProjectRoot, app.ExportPath).Replace('\\', '/'),
                    RequiredEmbeddedBundleIds = app.RequiredEmbeddedBundleIds.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
                    RequiredEntitlementKeys = app.RequiredEntitlementKeys.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
                    RequiredPrivacyUsageDescriptionKeys = app.RequiredPrivacyUsageDescriptionKeys.OrderBy(static value => value, StringComparer.Ordinal).ToArray()
                })
                .ToArray(),
            DirectDistribution = new
            {
                plan.DirectDistribution.ExportMethod,
                plan.DirectDistribution.XcrunExecutable,
                plan.DirectDistribution.DittoExecutable,
                plan.DirectDistribution.SpctlExecutable,
                plan.DirectDistribution.KeychainProfile,
                plan.DirectDistribution.TimeoutSeconds,
                plan.DirectDistribution.Staple,
                plan.DirectDistribution.Assess
            },
            Automation = new
            {
                plan.Automation.WriteReceipt,
                plan.Automation.ReceiptPath,
                plan.Automation.ReceiptHistoryPath,
                plan.Automation.PlanReceiptPath,
                plan.Automation.LockPath,
                plan.Automation.VersionSourcePath,
                plan.Automation.MarketingVersionPattern,
                plan.Automation.Resume,
                plan.Automation.WaitForProcessing,
                plan.Automation.ProcessingTimeoutSeconds,
                plan.Automation.PollIntervalSeconds,
                plan.Automation.MinimumFreeSpaceGB,
                plan.Automation.CleanupBeforeArchive,
                plan.Automation.CleanupAfterProcessing,
                plan.Automation.ArtifactRetentionDays
            },
            plan.PrepareDistribution,
            plan.SelectBuildForDistribution,
            plan.AllowUnprocessedDistributionBuild,
            plan.SyncMetadata,
            plan.SyncAppInfo,
            plan.SyncScreenshots,
            plan.ReplaceScreenshots,
            plan.CheckGovernance,
            plan.CheckReleaseReadiness,
            plan.DistributeTestFlight,
            TestFlightBetaGroupIds = plan.TestFlightBetaGroupIds.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
            TestFlightBetaGroupNames = plan.TestFlightBetaGroupNames.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
            TestFlightTesterEmails = plan.TestFlightTesterEmails.OrderBy(static value => value, StringComparer.OrdinalIgnoreCase).ToArray(),
            plan.CreateMissingTestFlightTesters,
            plan.AllowUnprocessedTestFlightBuild,
            plan.SubmitTestFlightBetaReview,
            plan.SubmitForReview,
            plan.AllowUnselectedReviewBuild,
            plan.AllowUnprocessedReviewBuild,
            plan.SkipReviewReadinessCheck,
            plan.AllowReviewSubmissionWhenNotReady,
            plan.ReleaseApprovedVersion,
            plan.AllowNonPendingDeveloperRelease,
            Files = files.OrderBy(static value => value.Key, StringComparer.Ordinal).ToArray()
        };
        return ComputeStableSha256(options);
    }

    private static void AddApplePlanInputFile(
        string projectRoot,
        string path,
        IDictionary<string, string> files)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Apple plan input was not found: {fullPath}", fullPath);
        EnsurePathWithinProjectRoot(projectRoot, fullPath, "Apple plan input");
        using var stream = File.OpenRead(fullPath);
        using var sha256 = SHA256.Create();
        var hash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        var relative = PathNormalization.GetRelativePath(projectRoot, fullPath).Replace('\\', '/');
        files[relative] = hash;
    }

    internal static string ComputeStableSha256<T>(T value)
    {
        var options = CreateJsonOptions();
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, options);
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(payload)).Replace("-", string.Empty);
    }

    private static string ComputeReadinessSha256(AppStoreConnectReleaseReadinessResult readiness)
    {
        var canonical = new
        {
            readiness.AppId,
            readiness.VersionString,
            readiness.BuildNumber,
            readiness.Platform,
            readiness.IsReady,
            readiness.Version,
            readiness.Build,
            readiness.SelectedBuildId,
            readiness.Localization,
            Localizations = readiness.Localizations.OrderBy(static localization => localization.Locale, StringComparer.Ordinal).ToArray(),
            ScreenshotSets = readiness.ScreenshotSets
                .OrderBy(static set => set.Locale, StringComparer.Ordinal)
                .ThenBy(static set => set.ScreenshotDisplayType, StringComparer.Ordinal)
                .Select(static set => new
                {
                    set.Locale,
                    set.ScreenshotDisplayType,
                    set.ScreenshotSetId,
                    set.Count,
                    AssetDeliveryStates = set.AssetDeliveryStates.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
                    FileNames = set.FileNames.OrderBy(static value => value, StringComparer.Ordinal).ToArray(),
                    Screenshots = (set.Screenshots ?? Array.Empty<AppStoreConnectReleaseScreenshotAssetReadiness>()).Select(static screenshot => new
                    {
                        screenshot.Id,
                        screenshot.FileName,
                        screenshot.FileSize,
                        screenshot.SourceFileChecksum,
                        screenshot.AssetDeliveryState
                    }).ToArray()
                })
                .ToArray(),
            Checks = readiness.Checks
                .OrderBy(static check => check.Name, StringComparer.Ordinal)
                .ThenBy(static check => check.Message, StringComparer.Ordinal)
                .Select(static check => new { check.Name, check.Passed, check.Message })
                .ToArray()
        };
        return ComputeStableSha256(canonical);
    }

    private static PowerForgeAppleVersionReceipt SelectAppleVersion(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleVersionReceipt approved)
    {
        if (string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            throw new InvalidOperationException($"Apple version source path is required for {plan.Action}.");
        var source = new AppleReleaseVersionSourceService();
        var approvedContent = ReadApprovedMutationInputText(plan, plan.VersionSourcePath!);
        var versioning = source.Update(
            plan.VersionSourcePath!,
            approvedContent,
            approved.MarketingVersion,
            approved.BuildNumber,
            approved.HighestRemoteBuildNumber,
            whatIf: false);
        versioning.RequestedMarketingVersion = approved.RequestedMarketingVersion;
        versioning.MarketingVersionPattern = approved.MarketingVersionPattern;
        versioning.HighestRemoteMarketingVersion = approved.HighestRemoteMarketingVersion;
        versioning.HighestReservedBuildNumber = approved.HighestReservedBuildNumber;
        versioning.ReusedUnreleasedMarketingVersion = approved.ReusedUnreleasedMarketingVersion;
        versioning.SourcePath = approved.SourcePath;
        foreach (var app in plan.Apps)
        {
            app.MarketingVersion = versioning.MarketingVersion;
            app.BuildNumber = versioning.BuildNumber;
        }

        return versioning;
    }

    private PowerForgeAppleAppReleaseResult[] RunAppleVersion(PowerForgeAppleReleasePlan plan)
    {
        var generatedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<PowerForgeAppleAppReleaseResult>();
        foreach (var app in plan.Apps)
        {
            var result = new PowerForgeAppleAppReleaseResult
            {
                Plan = app,
                Success = true,
                SkippedSteps = new[] { "archive", "upload", "distribution", "review", "release" }
            };
            if (string.IsNullOrWhiteSpace(app.DotNetPublishInstallerId) &&
                !string.Equals(Path.GetExtension(plan.VersionSourcePath), ".xcconfig", StringComparison.OrdinalIgnoreCase) &&
                generatedProjects.Add(app.ProjectPath))
            {
                var generationPlan = new PowerForgeAppleAppReleaseTargetPlan
                {
                    Name = app.Name,
                    ProjectPath = app.ProjectPath,
                    GenerateProjectIfMissing = true,
                    RegenerateProject = true,
                    XcodeGenExecutable = app.XcodeGenExecutable,
                    ProjectGenerationTimeoutSeconds = app.ProjectGenerationTimeoutSeconds
                };
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.ProjectGenerated = _generateAppleProject(generationPlan);
            }
            results.Add(result);
        }

        return results.ToArray();
    }

    private PowerForgeAppleVersionReceipt PlanAppleVersion(PowerForgeAppleReleasePlan plan, bool whatIf)
    {
        if (string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            throw new InvalidOperationException($"Apple version source path is required for {plan.Action}.");
        if (string.IsNullOrWhiteSpace(plan.RequestedMarketingVersion))
            throw new InvalidOperationException($"Requested Apple marketing version is required for {plan.Action}.");

        var source = new AppleReleaseVersionSourceService();
        var approvedContent = ReadApprovedMutationInputText(plan, plan.VersionSourcePath!);
        var current = source.Read(plan.VersionSourcePath!, approvedContent);
        if (!long.TryParse(current.BuildNumber, out var currentBuild) || currentBuild < 0)
            throw new InvalidOperationException($"Apple version source build number '{current.BuildNumber}' is not a non-negative integer.");

        var storeApps = plan.Apps.Where(UsesAppStoreConnect).ToArray();
        var requested = plan.RequestedMarketingVersion!.Trim();
        if (plan.Action == PowerForgeAppleReleaseAction.Ship && plan.AdoptExistingBuild)
        {
            if (!string.Equals(requested, current.MarketingVersion, StringComparison.OrdinalIgnoreCase) || currentBuild <= 0)
                throw new InvalidOperationException("Apple Ship adoption requires the exact marketing version and a positive build number in the checked-in Apple version source.");

            current.RequestedMarketingVersion = requested;
            current.PreviousMarketingVersion = current.MarketingVersion;
            current.PreviousBuildNumber = current.BuildNumber;
            current.SourcePath = PathNormalization.GetRelativePath(plan.ProjectRoot, plan.VersionSourcePath!).Replace('\\', '/');
            return current;
        }

        var resumed = ResolveApprovedAppleShipVersion(plan, current, requested);
        if (resumed is not null)
            return resumed;
        var isPattern = requested.IndexOf("X", StringComparison.OrdinalIgnoreCase) >= 0;
        var highestRemote = 0L;
        AppleReleaseMarketingVersionResolution? resolution = null;
        if (storeApps.Length > 0)
        {
            var credential = CreateAppStoreConnectCredential(plan);
            if (isPattern)
            {
                var inventories = storeApps
                    .Select(app => _getAppleVersionInventory(credential, app.AppStoreConnectAppId!, app.Platform))
                    .ToArray();
                highestRemote = GetHighestRemoteBuildNumber(
                    inventories.SelectMany(static inventory => inventory.Builds));
                resolution = AppleReleaseMarketingVersionResolver.Resolve(
                    requested,
                    current.MarketingVersion,
                    inventories.SelectMany(static inventory => inventory.AppStoreVersions),
                    inventories.SelectMany(static inventory => inventory.Builds));
            }
            else
            {
                highestRemote = storeApps
                    .Select(app => _getHighestAppleBuildNumber(credential, app.AppStoreConnectAppId!, app.Platform))
                    .DefaultIfEmpty(0)
                    .Max();
            }
        }
        else if (isPattern)
        {
            resolution = AppleReleaseMarketingVersionResolver.Resolve(
                requested,
                current.MarketingVersion,
                Array.Empty<AppStoreConnectVersionInfo>(),
                Array.Empty<AppStoreConnectBuildInfo>());
        }

        var requestedVersion = resolution?.MarketingVersion ?? requested;
        var highestReserved = AppleReleaseAppState.HighestReserved(plan, plan.SourceCommit, currentBuild, _appleAppStateRoot);
        var allocationFloor = Math.Max(highestRemote, highestReserved);
        var nextBuild = string.Equals(current.MarketingVersion, requestedVersion, StringComparison.OrdinalIgnoreCase) &&
                        currentBuild > allocationFloor
            ? currentBuild
            : checked(Math.Max(currentBuild, allocationFloor) + 1);
        var receipt = source.Update(
            plan.VersionSourcePath!,
            approvedContent,
            requestedVersion,
            nextBuild.ToString(System.Globalization.CultureInfo.InvariantCulture),
            highestRemote,
            whatIf);
        receipt.RequestedMarketingVersion = requested;
        receipt.HighestReservedBuildNumber = highestReserved;
        receipt.MarketingVersionPattern = resolution?.Pattern;
        receipt.HighestRemoteMarketingVersion = resolution?.HighestRemoteMarketingVersion;
        receipt.ReusedUnreleasedMarketingVersion = resolution?.ReusedUnreleasedMarketingVersion == true;
        receipt.SourcePath = PathNormalization.GetRelativePath(plan.ProjectRoot, plan.VersionSourcePath!).Replace('\\', '/');
        return receipt;
    }

    private static long GetHighestAppleBuildNumber(
        AppStoreConnectApiCredential credential,
        string appId,
        ApplePlatform platform)
    {
        using var client = new AppStoreConnectClient(credential);
        return GetHighestRemoteBuildNumber(GetAppleBuildInventory(client, appId, platform));
    }

    private static PowerForgeAppleRemoteVersionInventory GetAppleVersionInventory(
        AppStoreConnectApiCredential credential,
        string appId,
        ApplePlatform platform)
    {
        using var client = new AppStoreConnectClient(credential);
        var builds = GetAppleBuildInventory(client, appId, platform);
        return new PowerForgeAppleRemoteVersionInventory
        {
            AppStoreVersions = client.GetVersionsAsync(appId, platform: platform, limit: 200)
                .GetAwaiter()
                .GetResult(),
            Builds = builds
        };
    }

    private static AppStoreConnectBuildInfo[] GetAppleBuildInventory(
        AppStoreConnectClient client,
        string appId,
        ApplePlatform platform)
    {
        var expectedPlatform = AppStoreConnectClient.ToAppStoreConnectPlatform(platform);
        var builds = client.GetBuildsWithPreReleaseVersionAsync(appId, limit: 200)
            .GetAwaiter()
            .GetResult();
        AppleReleaseMarketingVersionResolver.ValidateRemoteEvidence(
            Array.Empty<AppStoreConnectVersionInfo>(),
            builds);

        return builds
            .Where(build => string.Equals(build.Platform, expectedPlatform, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static long GetHighestRemoteBuildNumber(IEnumerable<AppStoreConnectBuildInfo> builds)
    {
        var highest = 0L;
        foreach (var build in builds)
        {
            if (string.IsNullOrWhiteSpace(build.Version) ||
                !long.TryParse(
                    build.Version,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var number) ||
                number < 0)
            {
                throw new InvalidOperationException(
                    $"App Store Connect build number '{build.Version ?? "<missing>"}' is not a non-negative integer. Resolve the incompatible remote build before automatic version selection.");
            }

            highest = Math.Max(highest, number);
        }

        return highest;
    }
}
