namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    private PowerForgeAppleAppReleaseResult[] RunAppleRelease(
        PowerForgeAppleReleasePlan plan,
        out PowerForgeAppleReleaseCleanupReceipt cleanup,
        AppleReleaseAppState? deliveryReservations = null)
    {
        using var sourceSnapshot = AppleReleaseSourceSnapshot.CreateIfRequired(plan);
        cleanup = new PowerForgeAppleReleaseCleanupReceipt();
        var preflightCompleted = false;
        var releaseApps = plan.Apps
            .Where(app => ShouldExecuteAppleTarget(plan.Action, app))
            .ToArray();
        if (releaseApps.Length == 0 && IsNamedAppleMutationAction(plan.Action))
        {
            throw new InvalidOperationException(
                $"Apple action '{plan.Action}' cannot execute for any selected target. " +
                "Choose a target whose distribution route and TestFlight policy support the requested transition.");
        }
        var needsScreenshotSpecs = plan.SyncScreenshots ||
                                   plan.CheckReleaseReadiness ||
                                   (plan.SubmitForReview && !plan.SkipReviewReadinessCheck);
        var screenshotSpecs = needsScreenshotSpecs
            ? AppleReleaseSpecInputs.LoadAppleScreenshotSpecs(plan)
            : Array.Empty<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)>();
        var metadataSpecs = AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan)
            ? AppleReleaseSpecInputs.LoadAppleMetadataSpecs(plan)
            : Array.Empty<(AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)>();
        var appInfoSpecs = plan.SyncAppInfo
            ? AppleReleaseSpecInputs.LoadAppleAppInfoSpecs(plan)
            : Array.Empty<(AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath)>();
        var appInfoSpecsByAppId = plan.SyncAppInfo
            ? AppleReleaseSpecInputs.IndexAppInfoSpecsByAppId(
                appInfoSpecs,
                plan.Apps
                    .Where(app => app.DistributionRoute == AppleDistributionRoute.AppStore &&
                                  ShouldRunAppleShipAppStoreStep(plan, app))
                    .ToArray())
            : new Dictionary<string, AppStoreConnectAppInfoMetadataSpec[]>(StringComparer.OrdinalIgnoreCase);
        var pendingAppInfoAppIds = new HashSet<string>(appInfoSpecsByAppId.Keys, StringComparer.OrdinalIgnoreCase);
        var governanceSpecsByAppId = plan.CheckGovernance
            ? LoadAppleGovernanceSpecs(plan)
            : new Dictionary<string, AppStoreConnectGovernanceSpec>(StringComparer.OrdinalIgnoreCase);
        var resultsByApp = plan.Apps.ToDictionary(
            static app => app,
            static app => new PowerForgeAppleAppReleaseResult
            {
                Plan = app,
                Success = true
            });
        foreach (var app in plan.Apps.Except(releaseApps))
        {
            resultsByApp[app].SkippedSteps = new[] { "independentRelease" };
        }
        var valuesByApp = new Dictionary<PowerForgeAppleAppReleaseTargetPlan, (string MarketingVersion, string BuildNumber)>();
        var screenshotsByApp = new Dictionary<
            PowerForgeAppleAppReleaseTargetPlan,
            (AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)[]>();
        var metadataByApp = new Dictionary<
            PowerForgeAppleAppReleaseTargetPlan,
            (AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)[]>();
        var resumedByApp = new Dictionary<PowerForgeAppleAppReleaseTargetPlan, bool>();
        var governancePlansByAppId = new Dictionary<string, AppStoreConnectGovernancePlan>(StringComparer.OrdinalIgnoreCase);
        var preflightAttempted = new HashSet<PowerForgeAppleAppReleaseTargetPlan>();
        var screenshotIdentityPrepared = new HashSet<PowerForgeAppleAppReleaseTargetPlan>();

        foreach (var app in releaseApps.Where(app =>
                     screenshotSpecs.Length > 0 &&
                     app.DistributionRoute == AppleDistributionRoute.AppStore &&
                     ShouldRunAppleShipAppStoreStep(plan, app)))
        {
            var result = resultsByApp[app];
            preflightAttempted.Add(app);
            try
            {
                result.ProjectGenerated = PrepareAppleProjectAndReleaseIdentity(plan, app);
                if (RequiresAppleReleaseIdentity(plan))
                    valuesByApp[app] = (app.MarketingVersion!, app.BuildNumber!);
                screenshotIdentityPrepared.Add(app);
            }
            catch (Exception exception)
            {
                foreach (var target in plan.Apps)
                {
                    var targetResult = resultsByApp[target];
                    targetResult.Success = false;
                    targetResult.SkippedSteps = MergeAppleSkippedSteps(
                        targetResult.SkippedSteps,
                        ReferenceEquals(target, app) || preflightAttempted.Contains(target)
                            ? new[] { "remoteActions" }
                            : new[] { "preflight", "remoteActions" });
                    if (ReferenceEquals(target, app))
                        targetResult.ErrorMessage = exception.Message;
                }

                return plan.Apps.Select(target => resultsByApp[target]).ToArray();
            }
        }

        if (string.IsNullOrWhiteSpace(plan.ApprovedPlanSha256) &&
            !string.IsNullOrWhiteSpace(plan.SourceCommit) &&
            HasAppleExecutionMutation(plan))
        {
            _ = CreateAppleMutationInputEvidence(
                plan,
                ResolveSelectedAppleScreenshotSpecs(plan, screenshotSpecs));
            CaptureApprovedMutationInputContents(plan);
            screenshotSpecs = needsScreenshotSpecs
                ? AppleReleaseSpecInputs.LoadAppleScreenshotSpecs(plan)
                : Array.Empty<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)>();
            metadataSpecs = AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan)
                ? AppleReleaseSpecInputs.LoadAppleMetadataSpecs(plan)
                : Array.Empty<(AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)>();
            appInfoSpecs = plan.SyncAppInfo
                ? AppleReleaseSpecInputs.LoadAppleAppInfoSpecs(plan)
                : Array.Empty<(AppStoreConnectAppInfoMetadataSpec Spec, string ConfigPath)>();
            appInfoSpecsByAppId = plan.SyncAppInfo
                ? AppleReleaseSpecInputs.IndexAppInfoSpecsByAppId(
                    appInfoSpecs,
                    plan.Apps
                        .Where(app => app.DistributionRoute == AppleDistributionRoute.AppStore &&
                                      ShouldRunAppleShipAppStoreStep(plan, app))
                        .ToArray())
                : new Dictionary<string, AppStoreConnectAppInfoMetadataSpec[]>(StringComparer.OrdinalIgnoreCase);
            pendingAppInfoAppIds = new HashSet<string>(appInfoSpecsByAppId.Keys, StringComparer.OrdinalIgnoreCase);
            governanceSpecsByAppId = plan.CheckGovernance
                ? LoadAppleGovernanceSpecs(plan)
                : new Dictionary<string, AppStoreConnectGovernanceSpec>(StringComparer.OrdinalIgnoreCase);
        }

        preflightAttempted.Clear();
        foreach (var app in releaseApps)
        {
            var result = resultsByApp[app];
            preflightAttempted.Add(app);
            try
            {
                if (!screenshotIdentityPrepared.Contains(app))
                {
                    result.ProjectGenerated = PrepareAppleProjectAndReleaseIdentity(plan, app);
                    if (RequiresAppleReleaseIdentity(plan))
                        valuesByApp[app] = (app.MarketingVersion!, app.BuildNumber!);
                }

                var matchingScreenshotSpecs = app.DistributionRoute == AppleDistributionRoute.AppStore &&
                                             ShouldRunAppleShipAppStoreStep(plan, app) &&
                                             (plan.SyncScreenshots || plan.CheckReleaseReadiness ||
                                              (plan.SubmitForReview && !plan.SkipReviewReadinessCheck))
                    ? AppleReleaseSpecInputs.ResolveMatchingScreenshotSpecs(screenshotSpecs, app, valuesByApp[app].MarketingVersion,
                        required: plan.SyncScreenshots || screenshotSpecs.Length > 0)
                        .Select(value => (Spec: AppleReleaseSpecInputs.BindScreenshotSpec(value.Spec, app, valuesByApp[app].MarketingVersion), value.ConfigPath)).ToArray()
                    : Array.Empty<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)>();
                screenshotsByApp[app] = matchingScreenshotSpecs;
                if (plan.SyncScreenshots)
                    foreach (var configured in matchingScreenshotSpecs)
                        AppleReleaseSpecInputs.ValidateAppleScreenshotPreflight(configured, plan.SourceCommit);

                var matchingMetadataSpecs = AppleReleaseSpecInputs.RequiresAppleMetadataSpecs(plan) &&
                                           ShouldRunAppleShipAppStoreStep(plan, app) &&
                                           app.DistributionRoute == AppleDistributionRoute.AppStore
                    ? AppleReleaseSpecInputs.ResolveMatchingMetadataSpecs(
                        metadataSpecs,
                        app,
                        valuesByApp[app].MarketingVersion,
                        required: plan.SyncMetadata || metadataSpecs.Length > 0)
                    : Array.Empty<(AppStoreConnectVersionMetadataSpec Spec, string ConfigPath)>();
                metadataByApp[app] = matchingMetadataSpecs;
                foreach (var matchingMetadataSpec in matchingMetadataSpecs)
                    AppleReleaseSpecInputs.ValidateAppleMetadataPreflight(matchingMetadataSpec);

                if (plan.CheckGovernance &&
                    UsesAppStoreConnect(app) &&
                    ShouldRunAppleShipAppStoreStep(plan, app))
                {
                    if (!governanceSpecsByAppId.TryGetValue(app.AppStoreConnectAppId!, out var governanceSpec))
                        throw new InvalidOperationException($"No governance config matches Apple app '{app.Name}' (AppStoreConnectAppId '{app.AppStoreConnectAppId}').");
                    if (!governancePlansByAppId.TryGetValue(app.AppStoreConnectAppId!, out var governancePlan))
                    {
                        governancePlan = _planAppleGovernance(CreateAppStoreConnectCredential(plan), governanceSpec);
                        governancePlansByAppId.Add(app.AppStoreConnectAppId!, governancePlan);
                    }
                    result.Governance = governancePlan;
                    if (!governancePlan.IsConverged)
                    {
                        throw new InvalidOperationException(
                            $"Apple governance drift blocks '{app.Name}': {governancePlan.DriftCount} change(s), " +
                            $"{governancePlan.BlockedCount} blocked, {governancePlan.Findings.Count(finding => finding.IsError)} config error(s). " +
                            "Review the governance plan receipt and run 'powerforge apple-governance apply --reviewed-plan <plan-receipt> --confirm'.");
                    }
                }

                if (UsesAppStoreConnect(app) && (plan.Upload || HasAppleReleaseStateMutation(plan)))
                    EnsureAppleUploadIntegrityQualified(plan, app, app.MarketingVersion, app.BuildNumber);

                var resumedUpload = UsesAppStoreConnect(app)
                    ? TryResumeAppleUpload(plan, app, result)
                    : app.DistributionRoute == AppleDistributionRoute.DirectNotarized &&
                      TryResumeDirectAppleNotarization(plan, app, result);
                resumedByApp[app] = resumedUpload;
                if (plan.Upload &&
                    !plan.Archive &&
                    !resumedUpload &&
                    !Directory.Exists(app.ArchivePath))
                {
                    throw new FileNotFoundException(
                        $"Apple app archive was not found for upload-only release: {app.ArchivePath}",
                        app.ArchivePath);
                }
            }
            catch (Exception exception)
            {
                foreach (var target in plan.Apps)
                {
                    var targetResult = resultsByApp[target];
                    targetResult.Success = false;
                    targetResult.SkippedSteps = MergeAppleSkippedSteps(
                        targetResult.SkippedSteps,
                        ReferenceEquals(target, app) || preflightAttempted.Contains(target)
                            ? new[] { "remoteActions" }
                            : new[] { "preflight", "remoteActions" });
                    if (ReferenceEquals(target, app))
                    {
                        targetResult.ErrorMessage = exception.Message;
                        if (exception is AppleBuildProcessingException processing)
                        {
                            targetResult.RemoteState = processing.State;
                            targetResult.WaitingForAppleBuildProcessing = processing.WaitingForProcessing;
                        }
                    }
                }

                return plan.Apps.Select(target => resultsByApp[target]).ToArray();
            }
        }

        // A journaled multi-platform Ship can use Apple's processing time to archive
        // the next platform. Keep Xcode serial and preserve the existing resume path.
        var pipelineUploads = plan.Action == PowerForgeAppleReleaseAction.Ship &&
                              plan.Upload && !plan.Rehearse && plan.Automation.WaitForProcessing &&
                              plan.Automation.WriteReceipt && releaseApps.Length > 1 &&
                              releaseApps.All(UsesAppStoreConnect);
        var delivered = pipelineUploads ? new HashSet<PowerForgeAppleAppReleaseTargetPlan>() : null;

        foreach (var app in releaseApps)
        {
            var result = resultsByApp[app];
            try
            {
                var resumedUpload = resumedByApp[app];
                if (plan.Upload && !plan.Rehearse && !resumedUpload && UsesAppStoreConnect(app))
                    deliveryReservations?.Reserve(plan, ResolveAppleDistributionValues(app, result.VersionUpdate).BuildNumber, app.BundleId);
                using var archiveBuildSnapshot = plan.Archive && !resumedUpload
                    ? AppleArchiveBuildSnapshot.Create(app.ArchivePath)
                    : null;
                var approvedArchiveInputPath = app.ArchivePath;

                if (plan.Archive && !resumedUpload)
                {
                    if (!preflightCompleted)
                    {
                        cleanup = _appleArtifactService.Preflight(
                            plan,
                            GetProtectedAppleRecoveryArtifactPaths(plan));
                        preflightCompleted = true;
                    }
                }

                if (plan.Archive && app.VersionUpdateRequested && !resumedUpload)
                {
                    if (sourceSnapshot is not null)
                    {
                        throw new InvalidOperationException(
                            $"Apple app '{app.Name}' cannot mutate project versions while building an exact-source archive. " +
                            "Commit the requested version first, then create the checkpoint from that commit.");
                    }
                    AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                    result.VersionUpdate = new XcodeProjectVersionEditor().Update(app.ProjectPath, app.MarketingVersion!, app.BuildNumber);
                }

                if (plan.Archive && !resumedUpload)
                {
                    ReportAppleProgress(plan, app, PowerForgeReleaseProgressItemState.Started, "Preparing exact-source archive");
                    var directArchive = app.DistributionRoute == AppleDistributionRoute.DirectNotarized;
                    using var sourceMutationMonitor = sourceSnapshot?.MonitorChanges();
                    AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                    var archive = _archiveAppleApp(new AppleAppArchiveRequest
                    {
                        ProjectPath = sourceSnapshot?.MapPath(app.ProjectPath) ?? app.ProjectPath,
                        DotNetPublishInstallerId = app.DotNetPublishInstallerId,
                        IsWorkspace = app.IsWorkspace,
                        Scheme = app.Scheme,
                        Configuration = app.Configuration,
                        Platform = app.Platform,
                        ArchiveVariant = app.ArchiveVariant,
                        Destination = app.Destination,
                        ArchivePath = archiveBuildSnapshot?.ArchivePath ?? app.ArchivePath,
                        XcodeBuildExecutable = plan.XcodeBuildExecutable,
                        RequireExactPackageSnapshot = sourceSnapshot is not null,
                        AllowProvisioningUpdates = plan.AllowProvisioningUpdates,
                        Progress = detail => ReportAppleProgress(
                            plan,
                            app,
                            PowerForgeReleaseProgressItemState.Started,
                            detail),
                        AppStoreConnectApiKeyPath = directArchive ? null : plan.AppStoreConnectApiKeyPath,
                        AppStoreConnectApiKeyId = directArchive ? null : plan.AppStoreConnectApiKeyId,
                        AppStoreConnectApiIssuerId = directArchive ? null : plan.AppStoreConnectApiIssuerId,
                        AdditionalArguments = AppleBuildProvenance.AppendXcodeBuildSetting(
                            null,
                            plan.SourceCommit).ToArray()
                    });
                    result.Archive = archive;
                    sourceMutationMonitor?.ValidateNoChanges();
                    sourceSnapshot?.ValidateUnchanged();
                    if (!archive.Succeeded)
                    {
                        result.Success = false;
                        result.ErrorMessage = AppleToolFailureFormatter.Format(archive.ProcessResult, AppleToolCredentials(plan),
                            $"xcodebuild archive failed for '{app.Name}' with exit code {archive.ProcessResult.ExitCode}.");
                        return CompleteAppleExecutionFailure(plan, resultsByApp, app, delivered);
                    }

                    var publishedArchiveSha256 = archiveBuildSnapshot!.Publish(app.ArchivePath, archive.ArchiveSha256);
                    approvedArchiveInputPath = archiveBuildSnapshot.ArchivePath;
                    result.ArchiveSha256 = publishedArchiveSha256;
                    app.ExpectedArchiveSha256 = publishedArchiveSha256;
                    archive.ArchivePath = app.ArchivePath;
                }

            if ((plan.Upload || plan.Rehearse) && result.Success && !resumedUpload)
            {
                ReportAppleProgress(
                    plan,
                    app,
                    PowerForgeReleaseProgressItemState.Started,
                    plan.Rehearse ? "Archive complete; validating local export" : "Archive complete; starting distribution export");
                CaptureAppleArchiveSha256(result, app);
                var approvedArchiveSha256 = result.ArchiveSha256;
                var direct = app.DistributionRoute == AppleDistributionRoute.DirectNotarized;
                var localExportOnly = plan.Rehearse || direct;
                using var uploadSnapshot = string.IsNullOrWhiteSpace(approvedArchiveSha256)
                    ? null
                    : AppleArchiveUploadSnapshot.Create(approvedArchiveInputPath, approvedArchiveSha256!, allowXcodeDistributionHistory: !localExportOnly);
                using var directExportSnapshot = localExportOnly ? AppleDirectExportSnapshot.Create() : null;
                using var uploadMutationMonitor = uploadSnapshot is null
                    ? null
                    : uploadSnapshot.MonitorChanges();
                AppleAppArchiveUploadResult upload;
                var uploadRemoteMutationStarted = false;
                try
                {
                    AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                    var expectedIdentity = ResolveAppleArchiveValidationValues(plan, app, result.VersionUpdate);
                    upload = _uploadAppleApp(new AppleAppArchiveUploadRequest
                    {
                        ArchivePath = uploadSnapshot?.ArchivePath ?? app.ArchivePath,
                        BundleId = app.BundleId,
                        MarketingVersion = expectedIdentity.MarketingVersion,
                        BuildNumber = expectedIdentity.BuildNumber,
                        RequiredPrivacyUsageDescriptionKeys = app.RequiredPrivacyUsageDescriptionKeys,
                        RequiredEmbeddedBundleIds = app.RequiredEmbeddedBundleIds,
                        RequiredEntitlementKeys = app.RequiredEntitlementKeys,
                        RequireArchiveAttestation = true,
                        ExportPath = directExportSnapshot?.ExportPath ?? app.ExportPath,
                        TeamId = app.TeamId,
                        XcodeBuildExecutable = plan.XcodeBuildExecutable,
                        RequireTrustedSystemTools = !string.IsNullOrWhiteSpace(plan.SourceCommit),
                        SigningStyle = plan.SigningStyle,
                        Destination = localExportOnly ? "export" : "upload",
                        Method = direct ? plan.DirectDistribution.ExportMethod : "app-store-connect",
                        ManageAppVersionAndBuildNumber = plan.ManageAppVersionAndBuildNumber,
                        UploadSymbols = plan.UploadSymbols,
                        GenerateAppStoreInformation = !direct && plan.GenerateAppStoreInformation,
                        AppStoreConnectApiKeyPath = direct ? null : plan.AppStoreConnectApiKeyPath,
                        AppStoreConnectApiKeyId = direct ? null : plan.AppStoreConnectApiKeyId,
                        AppStoreConnectApiIssuerId = direct ? null : plan.AppStoreConnectApiIssuerId,
                        AllowProvisioningUpdates = plan.AllowProvisioningUpdates,
                        RemoteMutationStarted = plan.Rehearse ? null : () => uploadRemoteMutationStarted = true
                    });
                }
                catch (Exception ex) when (!direct && uploadRemoteMutationStarted)
                {
                    try
                    {
                        WriteAppleUploadAmbiguity(plan, app, result, $"The upload process did not return a definitive result: {ex.Message}");
                    }
                    catch (Exception checkpointException)
                    {
                        throw new AggregateException(
                            $"The App Store upload attempt for '{app.Name}' was indeterminate and its ambiguity checkpoint could not be persisted. Do not upload again until remote state is reconciled.",
                            ex,
                            checkpointException);
                    }
                    // A lost response does not waive the private-input guard. Record the
                    // remote ambiguity first, then retain and reject any changed input.
                    ValidateAppleUploadIntegrity(plan, app, result, uploadSnapshot, uploadMutationMonitor, approvedArchiveSha256);
                    throw new InvalidOperationException(
                        $"The App Store upload attempt for '{app.Name}' ended without a definitive result. Do not upload again until App Store Connect state is reconciled.",
                        ex);
                }
                upload.ArchivePath = app.ArchivePath;
                result.Upload = upload;
                if (!direct && !plan.Rehearse && upload.Succeeded)
                {
                    try
                    {
                        WriteAppleUploadCheckpoint(plan, app, result);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"The App Store upload completed for '{app.Name}', but its durable delivery checkpoint could not be persisted. " +
                            "Do not upload the archive again until App Store Connect state has been reconciled.",
                            ex);
                    }
                }
                else if (!direct && !plan.Rehearse && uploadRemoteMutationStarted)
                {
                    try
                    {
                        WriteAppleUploadAmbiguity(
                            plan,
                            app,
                            result,
                            $"xcodebuild exited with code {upload.ProcessResult.ExitCode} (timed out: {upload.ProcessResult.TimedOut}).");
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"The App Store upload attempt for '{app.Name}' was indeterminate and its ambiguity checkpoint could not be persisted. " +
                            "Do not upload again until remote state is reconciled.",
                            ex);
                    }
                }
                if (localExportOnly && upload.Succeeded)
                    directExportSnapshot!.BindProducedArtifact(upload.ExportArtifactPath, upload.ExportArtifactSha256);
                // xcodebuild can return before its approved Info.plist sandbox scratch file is
                // removed. Let that narrowly recognized cleanup settle while the mutation monitor
                // remains active, so every unrelated transient archive mutation still fails closed.
                ValidateAppleUploadIntegrity(plan, app, result, uploadSnapshot, uploadMutationMonitor, approvedArchiveSha256);
                if (!direct && !plan.Rehearse && upload.Succeeded)
                {
                    try
                    {
                        WriteAppleUploadCheckpoint(plan, app, result, integrityVerified: true);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"The App Store upload completed for '{app.Name}' and its private input integrity was validated, but its durable qualification checkpoint could not be persisted. " +
                            "Do not upload the archive again until App Store Connect state and the receipt journal have been reconciled.",
                            ex);
                    }
                }
                if (!upload.Succeeded)
                {
                    result.Success = false;
                    result.ErrorMessage = AppleToolFailureFormatter.Format(upload.ProcessResult, AppleToolCredentials(plan),
                        $"xcodebuild exportArchive {(direct ? "Developer ID export" : "upload")} failed for '{app.Name}' with exit code {upload.ProcessResult.ExitCode}.");
                    return CompleteAppleExecutionFailure(plan, resultsByApp, app, delivered);
                }
                VerifyAppleArchiveUnchangedAfterUpload(app, result);

                if (localExportOnly)
                {
                    var published = directExportSnapshot!.Publish(app.ExportPath);
                    upload.ExportPath = published.ExportPath;
                    upload.ExportArtifactPath = published.ArtifactPath;
                    upload.ExportArtifactSha256 = published.ArtifactSha256;
                    upload.RehearsalArtifactSha256 = published.RehearsalArtifactSha256;
                    upload.RehearsalArtifactSha256Kind = published.RehearsalArtifactSha256Kind;
                    upload.ExportOptionsPlistPath = MapDirectExportOutputPath(
                        directExportSnapshot.ExportPath,
                        published.ExportPath,
                        upload.ExportOptionsPlistPath) ?? upload.ExportOptionsPlistPath;
                    upload.DistributionLogPath = MapDirectExportOutputPath(
                        directExportSnapshot.ExportPath,
                        published.ExportPath,
                        upload.DistributionLogPath);
                    if (!plan.Rehearse)
                    {
                        result.Notarization = NotarizeDirectAppleExport(
                            plan,
                            app,
                            published.ArtifactPath,
                            expectedArtifactSha256: published.ArtifactSha256);
                        WriteAppleNotarizationAttestation(plan, app, result);
                        if (!result.Notarization.Succeeded)
                            throw CreateAppleNotarizationFailure(app, result.Notarization);
                    }
                    directExportSnapshot.CommitPublication();
                }
                else if (!pipelineUploads && IsUploadExecution(plan) &&
                         plan.Automation.WaitForProcessing && UsesAppStoreConnect(app))
                {
                    result.RemoteState = WaitForAppleBuild(plan, app, buildUploadId: upload.BuildUploadId);
                }
            }

                if (!pipelineUploads)
                    Deliver(app);
            }
            catch (Exception exception)
            {
                return Fail(app, exception);
            }
        }

        if (pipelineUploads)
            return FinishAppleUploads(plan, releaseApps, resultsByApp, Deliver, Fail);

        return plan.Apps.Select(app => resultsByApp[app]).ToArray();

        PowerForgeAppleAppReleaseResult[] Fail(PowerForgeAppleAppReleaseTargetPlan app, Exception exception)
        {
            ReportAppleProgress(plan, app, PowerForgeReleaseProgressItemState.Failed, exception.Message);
            var result = resultsByApp[app];
            result.Success = false;
            result.ErrorMessage = exception.Message;
            if (exception is AppleBuildProcessingException processing)
            {
                result.RemoteState = processing.State;
                result.WaitingForAppleBuildProcessing = processing.WaitingForProcessing;
            }
            result.MutationGateClosed = exception is AppleReleaseGateClosedException;
            return CompleteAppleExecutionFailure(plan, resultsByApp, app, delivered);
        }

        void Deliver(PowerForgeAppleAppReleaseTargetPlan app)
        {
            var result = resultsByApp[app];
            var existingReview = plan.Action == PowerForgeAppleReleaseAction.Ship &&
                                 result.RemoteState is { } remoteState &&
                                 AssertSinglePlatformState(remoteState, app) is { MatchedBuildSelected: true, Version: { } existingVersion } &&
                                 AppStoreConnectReviewSubmissionService.IsSubmittedVersion(existingVersion);
            ReplacementDraft? resumedDraft = null;
            if (plan.ShipRun?.Replacement is { } replacement && app.ShipToAppStoreReview && !existingReview)
            {
                if (!result.Success || replacement.Previous.AppId != app.AppStoreConnectAppId ||
                    replacement.Previous.Platform != app.Platform || !plan.PrepareDistribution ||
                    !plan.SelectBuildForDistribution || !plan.SubmitForReview)
                    throw new InvalidOperationException("The selected target is not ready for review replacement.");
                resumedDraft = PrepareReplacement(plan, app, replacement);
            }
            var appInfoMetadataSpecs = app.DistributionRoute == AppleDistributionRoute.AppStore &&
                                       !existingReview && resumedDraft == null &&
                                       ShouldRunAppleShipAppStoreStep(plan, app) &&
                                       plan.SyncAppInfo &&
                                       pendingAppInfoAppIds.Remove(app.AppStoreConnectAppId!)
                ? appInfoSpecsByAppId[app.AppStoreConnectAppId!]
                : Array.Empty<AppStoreConnectAppInfoMetadataSpec>();
            if (app.DistributionRoute == AppleDistributionRoute.AppStore &&
                !existingReview && resumedDraft == null &&
                ShouldRunAppleShipAppStoreStep(plan, app) &&
                (plan.PrepareDistribution || plan.SyncScreenshots || plan.SyncMetadata || appInfoMetadataSpecs.Length > 0 || plan.CheckReleaseReadiness) &&
                result.Success)
            {
                var needsVersionDistribution = plan.PrepareDistribution ||
                                               plan.SyncScreenshots ||
                                               plan.SyncMetadata ||
                                               plan.CheckReleaseReadiness;
                var distributionValues = needsVersionDistribution
                    ? valuesByApp[app]
                    : (MarketingVersion: string.Empty, BuildNumber: string.Empty);
                var matchingScreenshotSpecs = screenshotsByApp[app];
                var matchingMetadataSpecs = metadataByApp[app];
                if (plan.PrepareDistribution || plan.SyncScreenshots || plan.SyncMetadata || appInfoMetadataSpecs.Length > 0)
                    AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.Distribution = _prepareAppleDistribution(new AppStoreConnectReleasePreparationRequest
                {
                    Credential = CreateAppStoreConnectCredential(plan),
                    AppId = app.AppStoreConnectAppId!,
                    VersionString = distributionValues.MarketingVersion,
                    BuildNumber = distributionValues.BuildNumber,
                    Platform = app.Platform,
                    Replacement = plan.ShipRun?.Replacement,
                    CreateVersion = plan.PrepareDistribution && plan.ShipRun?.Replacement == null,
                    SelectBuild = plan.PrepareDistribution && plan.SelectBuildForDistribution,
                    RequireValidBuild = !plan.AllowUnprocessedDistributionBuild,
                    ScreenshotSpec = plan.SyncScreenshots && matchingScreenshotSpecs.Length == 1 ? matchingScreenshotSpecs[0].Spec : null,
                    ScreenshotMappings = plan.SyncScreenshots && matchingScreenshotSpecs.Length > 1
                        ? matchingScreenshotSpecs.Select(value => new AppStoreConnectReleaseScreenshotMapping
                        {
                            Spec = value.Spec,
                            BaseDirectory = Path.GetDirectoryName(value.ConfigPath) ?? plan.ProjectRoot
                        }).ToArray()
                        : Array.Empty<AppStoreConnectReleaseScreenshotMapping>(),
                    MetadataSpecs = plan.SyncMetadata ? matchingMetadataSpecs.Select(static value => value.Spec).ToArray() : Array.Empty<AppStoreConnectVersionMetadataSpec>(),
                    AppInfoMetadataSpecs = appInfoMetadataSpecs,
                    ReplaceScreenshots = plan.ReplaceScreenshots,
                    ExpectedSourceCommit = plan.SourceCommit,
                    ExpectedScreenshotFileSha256 = plan.ApprovedMutationInputFilesSha256.Count == 0
                        ? null
                        : plan.ApprovedMutationInputFilesSha256.ToDictionary(
                            value => Path.GetFullPath(Path.Combine(plan.ProjectRoot, value.Key)),
                            static value => value.Value,
                            Path.DirectorySeparatorChar == '\\'
                                ? StringComparer.OrdinalIgnoreCase
                                : StringComparer.Ordinal),
                    ExpectedScreenshotInventorySha256 = app.ExpectedScreenshotInventorySha256,
                    CheckReadiness = plan.CheckReleaseReadiness,
                    ReadinessRequest = plan.CheckReleaseReadiness
                        ? AppleReleaseSpecInputs.CreateAppleReadinessRequest(matchingMetadataSpecs, matchingScreenshotSpecs)
                        : null,
                    BaseDirectory = matchingScreenshotSpecs.Length == 1 ? Path.GetDirectoryName(matchingScreenshotSpecs[0].ConfigPath) ?? plan.ProjectRoot : plan.ProjectRoot
                });
                if (appInfoMetadataSpecs.Length > 0)
                    AppleReleaseSpecInputs.ValidateAppleAppInfoMutationResults(appInfoMetadataSpecs, result.Distribution.AppInfoMetadataResults);
            }

            if (plan.DistributeTestFlight &&
                result.Success &&
                UsesTestFlight(app) &&
                ShouldRunAppleShipTestFlightDistribution(plan, app))
            {
                var testFlightValues = valuesByApp[app];
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.TestFlight = _distributeTestFlight(new AppStoreConnectTestFlightDistributionRequest
                {
                    Credential = CreateAppStoreConnectCredential(plan),
                    AppId = app.AppStoreConnectAppId!,
                    VersionString = testFlightValues.MarketingVersion,
                    BuildNumber = testFlightValues.BuildNumber,
                    Platform = app.Platform,
                    BetaGroupIds = plan.TestFlightBetaGroupIds,
                    BetaGroupNames = plan.TestFlightBetaGroupNames,
                    TestFlightPolicy = app.TestFlightPolicy,
                    Testers = plan.TestFlightTesterEmails
                        .Select(static email => new AppStoreConnectBetaTesterSpec { Email = email })
                        .ToArray(),
                    CreateMissingTesters = plan.CreateMissingTestFlightTesters,
                    RequireValidBuild = !plan.AllowUnprocessedTestFlightBuild
                });
            }

            if (plan.SubmitTestFlightBetaReview && result.Success && UsesExternalTestFlight(app) &&
                ShouldRunAppleShipTestFlightDistribution(plan, app))
            {
                var testFlightValues = valuesByApp[app];
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.TestFlightBetaReviewSubmission = _submitTestFlightBetaReview(new AppStoreConnectBetaAppReviewSubmissionRequest
                {
                    Credential = CreateAppStoreConnectCredential(plan),
                    AppId = app.AppStoreConnectAppId!,
                    VersionString = testFlightValues.MarketingVersion,
                    BuildNumber = testFlightValues.BuildNumber,
                    Platform = app.Platform,
                    RequireValidBuild = !plan.AllowUnprocessedTestFlightBuild
                });
            }

            if (plan.SubmitForReview &&
                result.Success &&
                ShouldRunAppleShipAppStoreStep(plan, app) &&
                app.DistributionRoute == AppleDistributionRoute.AppStore)
            {
                var reviewValues = valuesByApp[app];
                var matchingScreenshotSpecs = !plan.SkipReviewReadinessCheck
                    ? screenshotsByApp[app]
                    : Array.Empty<(AppStoreConnectScreenshotSyncSpec Spec, string ConfigPath)>();
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.ReviewSubmission = _submitAppleReview(new AppStoreConnectReviewSubmissionRequest
                {
                    Credential = CreateAppStoreConnectCredential(plan),
                    AppId = app.AppStoreConnectAppId!,
                    VersionString = reviewValues.MarketingVersion,
                    BuildNumber = reviewValues.BuildNumber,
                    Platform = app.Platform,
                    Replacement = plan.ShipRun?.Replacement,
                    ResumedDraft = resumedDraft,
                    BeforeReplacementSubmission = plan.ShipRun?.Replacement == null ? null :
                        () =>
                        {
                            if (existingReview)
                                throw new InvalidOperationException("The existing submission changed during verification.");
                            RecordReplacementCheckpoint(plan, app, "ReviewSubmitStarted");
                        },
                    RequireSelectedBuild = !plan.AllowUnselectedReviewBuild,
                    RequireValidBuild = !plan.AllowUnprocessedReviewBuild,
                    CheckReadiness = !plan.SkipReviewReadinessCheck,
                    RequireReady = !plan.AllowReviewSubmissionWhenNotReady,
                    ReadinessRequest = !plan.SkipReviewReadinessCheck
                        ? AppleReleaseSpecInputs.CreateAppleReadinessRequest(metadataByApp[app], matchingScreenshotSpecs)
                        : null
                });
            }

            if (plan.ReleaseApprovedVersion &&
                result.Success &&
                app.DistributionRoute == AppleDistributionRoute.AppStore)
            {
                var releaseValues = valuesByApp[app];
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.VersionRelease = _releaseAppleVersion(new AppStoreConnectVersionReleaseRequest
                {
                    Credential = CreateAppStoreConnectCredential(plan),
                    AppId = app.AppStoreConnectAppId!,
                    VersionString = releaseValues.MarketingVersion,
                    Platform = app.Platform,
                    RequirePendingDeveloperRelease = !plan.AllowNonPendingDeveloperRelease
                });
            }

            delivered?.Add(app);
            ReportAppleProgress(plan, app, PowerForgeReleaseProgressItemState.Completed, "Apple target completed");
        }
    }

    private static void CaptureAppleArchiveSha256(
        PowerForgeAppleAppReleaseResult result,
        PowerForgeAppleAppReleaseTargetPlan app,
        string? requiredSha256 = null)
    {
        if (!File.Exists(app.ArchivePath) && !Directory.Exists(app.ArchivePath))
            return;
        var actual = AppleNotarizationService.ComputeArtifactSha256(app.ArchivePath);
        var expected = requiredSha256 ?? app.ExpectedArchiveSha256 ?? result.ArchiveSha256;
        if (!string.IsNullOrWhiteSpace(expected) &&
            !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The Apple archive for '{app.Name}' changed during upload or between approval and validation. " +
                $"Expected SHA-256 '{expected}', received '{actual}'. Rebuild and approve a new exact archive.");
        }
        result.ArchiveSha256 = actual;
        app.ExpectedArchiveSha256 = actual;
    }

    private PowerForgeAppleAppReleaseResult[] RunAppleArchiveCheckpoint(
        PowerForgeAppleReleasePlan plan,
        out PowerForgeAppleReleaseCleanupReceipt cleanup)
    {
        var checkpointPlan = new PowerForgeAppleReleasePlan
        {
            ProjectRoot = plan.ProjectRoot,
            Configuration = plan.Configuration,
            Action = PowerForgeAppleReleaseAction.Archive,
            Automation = new PowerForgeAppleReleaseAutomationOptions(),
            ReceiptPath = plan.ReceiptPath,
            ReceiptHistoryPath = plan.ReceiptHistoryPath,
            SourceCommit = plan.SourceCommit,
            RequireImmutableSourceSnapshot = plan.RequireImmutableSourceSnapshot,
            ExactSourceConfigPath = plan.ExactSourceConfigPath,
            ExactSourceConfigSha256 = plan.ExactSourceConfigSha256,
            Archive = true,
            Upload = false,
            XcodeBuildExecutable = plan.XcodeBuildExecutable,
            AllowProvisioningUpdates = plan.AllowProvisioningUpdates,
            ManageAppVersionAndBuildNumber = plan.ManageAppVersionAndBuildNumber,
            UploadSymbols = plan.UploadSymbols,
            GenerateAppStoreInformation = plan.GenerateAppStoreInformation,
            SigningStyle = plan.SigningStyle,
            AppStoreConnectApiKeyPath = plan.AppStoreConnectApiKeyPath,
            AppStoreConnectApiKeyId = plan.AppStoreConnectApiKeyId,
            AppStoreConnectApiIssuerId = plan.AppStoreConnectApiIssuerId,
            Apps = plan.Apps
        };
        var results = RunAppleRelease(checkpointPlan, out cleanup);
        if (results.All(static app => app.Success))
        {
            var missingEvidence = results.FirstOrDefault(result =>
                ShouldExecuteAppleTarget(PowerForgeAppleReleaseAction.Archive, result.Plan) &&
                string.IsNullOrWhiteSpace(result.ArchiveSha256));
            if (missingEvidence is not null)
            {
                throw new InvalidOperationException(
                    $"Apple archive checkpoint for '{missingEvidence.Plan.Name}' did not produce exact archive SHA-256 evidence.");
            }
            plan.Archive = false;
        }
        return results;
    }

    private static string[] MergeAppleSkippedSteps(
        string[] existing,
        string[] additional)
        => existing
            .Concat(additional)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
