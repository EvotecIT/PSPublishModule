using System.Collections.Generic;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private void ExecutePublishOperations(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state)
    {
        if (plan.GateMode is ConfigurationGateMode.Manifest or ConfigurationGateMode.Build)
        {
            _logger.Info($"Gate mode {plan.GateMode} enabled: skipping publish phase for this run.");
            return;
        }

        state.ReleaseChangelog?.VerifyUnchangedForPublication(state.SynchronizedReleaseCheckpoint?.ChangelogOriginalHash);
        var publishBuildResult = SynchronizedReleaseCheckpointStore.BindSynchronizedReleasePayload(_logger, plan, buildResult, state);
        ValidateSelectedModuleReleaseProvenanceSourceContext(plan, state);
        var publishOrder = ResolvePublishOrder(plan);
        var packageNuGetPublished = false;
        var packageGitHubPublished = false;
        var modulePublished = new HashSet<ConfigurationPublishSegment>();
        PreflightSynchronizedModulePublishVersions(plan, state, modulePublished);
        if (state.SynchronizedReleaseCheckpoint is not null)
        {
            foreach (var github in plan.Publishes.Where(p => p.Configuration.Destination == PublishDestination.GitHub))
            {
                if (!SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, github)))
                    _ = ResolveUnifiedGitHubPublishKey(plan, github.Configuration);
            }
        }
        PreflightRepositoryPublishPayload(plan, publishBuildResult, state, modulePublished);
        PreflightSynchronizedPackageGitHubRetrySafety(plan, state);

        foreach (var destination in publishOrder)
        {
            switch (destination)
            {
                case ReleasePublishDestination.NuGet:
                    if (!packageNuGetPublished)
                    {
                        ExecutePackageBuildPublishes(plan, session, state, PackageBuildPublishDestination.NuGet);
                        packageNuGetPublished = true;
                    }
                    break;
                case ReleasePublishDestination.PowerShellGallery:
                    ExecuteModulePublishes(plan, session, publishBuildResult, state, modulePublished, PublishDestination.PowerShellGallery);
                    break;
                case ReleasePublishDestination.GitHub:
                    if (!packageGitHubPublished)
                    {
                        ExecutePackageBuildPublishes(plan, session, state, PackageBuildPublishDestination.GitHub);
                        packageGitHubPublished = true;
                    }

                    ExecuteModulePublishes(plan, session, publishBuildResult, state, modulePublished, PublishDestination.GitHub);
                    break;
            }

        }

        if (!packageNuGetPublished)
            ExecutePackageBuildPublishes(plan, session, state, PackageBuildPublishDestination.NuGet);
        if (!packageGitHubPublished)
            ExecutePackageBuildPublishes(plan, session, state, PackageBuildPublishDestination.GitHub);

        ExecuteModulePublishes(plan, session, publishBuildResult, state, modulePublished, PublishDestination.PowerShellGallery);
        ExecuteModulePublishes(plan, session, publishBuildResult, state, modulePublished, PublishDestination.GitHub);
    }

    private void PreflightRepositoryPublishPayload(
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state,
        HashSet<ConfigurationPublishSegment> completed)
    {
        if (plan.ImportModules?.Self != true || plan.ImportModules.SkipBinaryDependencyCheck == true ||
            !(plan.Publishes?.Any(publish =>
                publish?.Configuration is { Enabled: true, Destination: PublishDestination.PowerShellGallery } &&
                !completed.Contains(publish) &&
                !SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish))) ?? false))
        {
            return;
        }

        string? packagePath = null;
        try
        {
            packagePath = ModulePublisher.PrepareModulePackageForRepositoryPublish(
                buildResult.StagingPath,
                plan.ModuleName,
                plan.Information,
                plan.Delivery,
                includeScriptFolders: !state.PackageWithoutScriptFolders,
                finalizedPayloadFiles: buildResult.FinalizedPayloadFiles);
            FinalizeAndValidateRepositoryModulePayload(plan, state, packagePath, plan.ModuleName, finalizeSignatures: false);
        }
        finally
        {
            ModulePublisher.CleanupTemporaryPublishPath(packagePath);
        }
    }

    private ReleaseValidationIntegrityCheckpoint? FinalizeAndValidateRepositoryModulePayload(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        string moduleRoot,
        string moduleName,
        bool finalizeSignatures)
    {
        ValidateDeliveredBinaryDependencies(plan, moduleRoot);
        if (state.PublicationIntegrity is not null)
        {
            return SynchronizedReleaseCheckpointStore.ValidateFinalizedRepositoryPayload(state, moduleRoot);
        }
        // Preflight validates the derived layout without invoking either signing path.
        SigningOptionsConfiguration? signing = finalizeSignatures && plan.SignModule ? plan.Signing : null;
        if (signing is not null)
        {
            string manifestPath = Path.Combine(moduleRoot, moduleName + ".psd1");
            string[] loadedContentFiles = ResolveManifestLoadedSigningFiles(moduleRoot, manifestPath);
            if (loadedContentFiles.Length > 0)
            {
                ModuleSigningResult signingResult = SignManifestLoadedContent(
                    moduleName, moduleRoot, loadedContentFiles, signing);
                state.SigningResult = AggregateSigningResults(state.SigningResult, signingResult);
            }
        }
        PowerShellModuleCompilationIntegrator.FinalizeDeliveredCanonicalManifest(
            moduleRoot,
            moduleName,
            state.SigningResult,
            signing);
        ValidateDeliveredBinaryDependencies(plan, moduleRoot);
        return null;
    }

    private void PreflightSynchronizedPackageGitHubRetrySafety(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        bool onlyAvailableResults = false)
    {
        if (state.SynchronizedReleaseCheckpoint is null)
            return;

        foreach (var segment in plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
        {
            if (segment?.Configuration is null ||
                !ShouldExecuteProjectBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                continue;
            }

            var operationKey = CreateProjectBuildPublishOperationFingerprint(
                plan,
                segment,
                PackageBuildPublishDestination.GitHub);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
                continue;

            if (!TryGetProjectBuildReleaseForCoordinatedGitHubPreflight(state, segment, out var release))
            {
                if (onlyAvailableResults)
                    continue;
                throw CreateMissingCoordinatedGitHubPreflightReleaseException();
            }

            var configPath = ResolvePackageBuildPath(plan.ProjectRoot, segment.Configuration.ConfigPath);
            ValidateCoordinatedProjectBuildGitHubRetrySafety(
                LoadProjectBuildConfiguration(configPath, segment.Configuration),
                release);
        }

        foreach (var segment in plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
        {
            if (segment?.Configuration is null ||
                !ShouldExecutePackageBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                continue;
            }

            var operationKey = SynchronizedReleaseCheckpointStore.CreatePackageBuildPublishOperationFingerprint(
                plan,
                segment,
                PackageBuildPublishDestination.GitHub);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
                continue;

            if (!TryGetProjectBuildReleaseForCoordinatedGitHubPreflight(state, segment, out var release))
            {
                if (onlyAvailableResults)
                    continue;
                throw CreateMissingCoordinatedGitHubPreflightReleaseException();
            }

            ValidateCoordinatedProjectBuildGitHubRetrySafety(
                MapPackageBuildConfiguration(segment.Configuration, plan.ProjectRoot),
                release);
        }
    }

    private void PreflightSynchronizedPackageGitHubConfigurationRetrySafety(
        ModulePipelinePlan plan,
        ModulePipelineRunState state)
    {
        if (!SynchronizedReleaseCheckpointStore.ShouldUseSynchronizedReleaseCheckpoint(plan, state))
            return;

        foreach (var segment in plan.ProjectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>())
        {
            if (segment?.Configuration is null ||
                !ShouldExecuteProjectBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                continue;
            }

            var operationKey = CreateProjectBuildPublishOperationFingerprint(
                plan,
                segment,
                PackageBuildPublishDestination.GitHub);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
                continue;

            var configPath = ResolvePackageBuildPath(plan.ProjectRoot, segment.Configuration.ConfigPath);
            ValidateCoordinatedProjectBuildGitHubConfigurationRetrySafety(
                LoadProjectBuildConfiguration(configPath, segment.Configuration));
        }

        foreach (var segment in plan.PackageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>())
        {
            if (segment?.Configuration is null ||
                !ShouldExecutePackageBuildPublish(plan, segment, PackageBuildPublishDestination.GitHub))
            {
                continue;
            }

            var operationKey = SynchronizedReleaseCheckpointStore.CreatePackageBuildPublishOperationFingerprint(
                plan,
                segment,
                PackageBuildPublishDestination.GitHub);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
                continue;

            ValidateCoordinatedProjectBuildGitHubConfigurationRetrySafety(
                MapPackageBuildConfiguration(segment.Configuration, plan.ProjectRoot));
        }
    }

    private static bool TryGetProjectBuildReleaseForCoordinatedGitHubPreflight(
        ModulePipelineRunState state,
        object segment,
        out DotNetRepositoryReleaseResult release)
    {
        if (state.PackageBuildResultsBySegment.TryGetValue(segment, out var existing) &&
            existing.Result.Release is not null)
        {
            release = existing.Result.Release;
            return true;
        }

        release = null!;
        return false;
    }

    private static InvalidOperationException CreateMissingCoordinatedGitHubPreflightReleaseException()
        => new(
            "Coordinated GitHub retry preflight requires the planned package release result before any remote publish destination can run.");

    private static void ValidateCoordinatedProjectBuildGitHubRetrySafety(
        ProjectBuildConfiguration configuration,
        DotNetRepositoryReleaseResult release)
    {
        var retrySafetyError = ProjectBuildGitHubRetrySafety.Validate(configuration, release);
        if (!string.IsNullOrWhiteSpace(retrySafetyError))
            throw new InvalidOperationException(retrySafetyError);
    }

    private static void ValidateCoordinatedProjectBuildGitHubConfigurationRetrySafety(
        ProjectBuildConfiguration configuration)
    {
        var retrySafetyError = ProjectBuildGitHubRetrySafety.ValidateConfiguration(configuration);
        if (!string.IsNullOrWhiteSpace(retrySafetyError))
            throw new InvalidOperationException(retrySafetyError);
    }

    private void PreflightSynchronizedModulePublishVersions(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        HashSet<ConfigurationPublishSegment> completed)
    {
        if (plan.Release?.Configuration?.SynchronizeModuleVersion != true)
        {
            return;
        }

        var modulePublishes = (plan.Publishes ?? Array.Empty<ConfigurationPublishSegment>())
            .Where(static publish => publish?.Configuration is { Enabled: true, Destination: PublishDestination.PowerShellGallery })
            .ToArray();
        if (modulePublishes.Length == 0)
        {
            return;
        }

        if (_hostedOperations is not IModulePipelinePublishPreflightOperations preflight)
        {
            throw new InvalidOperationException(
                "Synchronized module publishing requires module version preflight support.");
        }

        foreach (var publish in modulePublishes)
        {
            var operationKey = SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
            {
                completed.Add(publish);
                continue;
            }

            var allowExistingExactVersion = SynchronizedReleaseCheckpointStore.WasSynchronizedReleaseOperationAttempted(state, operationKey);
            string? earlierPayloadHash = null;
            bool earlierUploadVerified = state.SynchronizedReleaseCheckpoint?.RepositoryUploadPayloads
                .TryGetValue(operationKey, out earlierPayloadHash) == true;
            string version = ModulePathTokenFormatter.FormatVersionWithPreRelease(plan.ResolvedVersion, plan.PreRelease);
            if (earlierPayloadHash is not null && new PublishedModuleAssetRecoveryService(_logger)
                    .MatchesPublicGalleryPayload(plan.ModuleName, version, earlierPayloadHash, CancellationToken.None))
            {
                if (plan.Release?.Configuration?.VerifyPublished == true)
                    RecordVerificationTargets(state, operationKey, [GalleryVerificationTarget(
                        plan.ModuleName, version, PublishedModuleAssetRecoveryService.PublicGallerySource)]);
                completed.Add(publish);
                SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseOperationCompleted(_logger, state, operationKey, destination: "PowerShell Gallery");
                continue;
            }
            var availability = preflight.ValidateModulePublishVersion(
                    publish.Configuration,
                    plan,
                    allowExistingExactVersion);
            if (availability != ModulePublishVersionPreflightResult.Available)
            {
                if (!allowExistingExactVersion)
                {
                    throw new InvalidOperationException(
                        "The synchronized module version already exists, but the coordinated release checkpoint does not record an earlier attempt for this publish operation.");
                }

                if (earlierPayloadHash is not null ||
                    !earlierUploadVerified && ModulePublisher.IsPublicGalleryPublish(publish.Configuration) ||
                    availability == ModulePublishVersionPreflightResult.AlreadyPublishedInPublicGallery)
                    throw RepositoryUploadRetry.UnverifiedPublishedVersion();
                if (!earlierUploadVerified && availability == ModulePublishVersionPreflightResult.AlreadyPublishedWithoutVerifiedEndpoint)
                    throw new ReleasePreflightException("The previous upload could not be tied to a verified repository endpoint.",
                        "Check the repository registration before resuming the release.");

                completed.Add(publish);
                SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseOperationCompleted(_logger, state, operationKey, destination: "PowerShell Gallery");
            }
        }
    }

    private void ExecuteModulePublishes(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state,
        HashSet<ConfigurationPublishSegment> completed,
        PublishDestination destination)
    {
        foreach (var publish in plan.Publishes ?? Array.Empty<ConfigurationPublishSegment>())
        {
            if (publish?.Configuration is null ||
                publish.Configuration.Destination != destination ||
                completed.Contains(publish))
            {
                continue;
            }

            var operationKey = SynchronizedReleaseCheckpointStore.CreateModulePublishOperationFingerprint(plan, publish);
            if (SynchronizedReleaseCheckpointStore.ShouldSkipSynchronizedReleaseOperation(state, operationKey))
            {
                completed.Add(publish);
                continue;
            }

            var result = ExecuteModulePublish(
                plan,
                session,
                buildResult,
                state,
                publish,
                operationKey);
            RecordModuleVerification(plan, state, operationKey, result);
            completed.Add(publish);
            SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseOperationCompleted(_logger, state, operationKey, destination: DescribeModulePublishDestination(destination));
        }
    }

    private static string DescribeModulePublishDestination(PublishDestination destination)
        => destination == PublishDestination.GitHub ? "GitHub" : "PowerShell Gallery";

    private ModulePublishResult ExecuteModulePublish(
        ModulePipelinePlan plan,
        ModulePipelineExecutionSession session,
        ModuleBuildResult buildResult,
        ModulePipelineRunState state,
        ConfigurationPublishSegment publish,
        string operationKey)
    {
        var step = session.GetPublishStep(publish);
        string destination = DescribeModulePublishDestination(publish.Configuration.Destination);
        var gitHubProgress = publish.Configuration.Destination == PublishDestination.GitHub
            ? new ModulePipelineGitHubReleaseProgressAdapter(session, step)
            : null;
        session.Start(step);
        try
        {
            ValidateModuleReleaseSourceUnchangedBeforePublish(plan, state, buildResult);
            ReleaseValidationIntegrityCheckpoint? repositoryPayloadIntegrity = null;
            string? galleryPayloadHash = null;
            bool uploadDestinationVerified = false;
            void ValidatePreparedRepositoryPayload()
            {
                if (repositoryPayloadIntegrity is { } checkpoint)
                    PowerForgeReleaseService.ValidateIntegrityUnchanged(checkpoint.Paths, checkpoint.Hashes, CancellationToken.None);
            }
            Action guardedRemotePublishAttempted = () =>
            {
                ValidateModuleReleaseSourceUnchangedBeforePublish(plan, state, buildResult);
                ValidatePreparedRepositoryPayload();
                SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseOperationAttempted(_logger, state, operationKey, destination, galleryPayloadHash, uploadDestinationVerified);
            };
            Action guardedRemoteSideEffectObserved = () =>
            {
                ValidateModuleReleaseSourceUnchangedBeforePublish(plan, state, buildResult);
                ValidatePreparedRepositoryPayload();
                SynchronizedReleaseCheckpointStore.MarkSynchronizedReleaseRemoteSideEffectObserved(state);
            };
            var result = ShouldPublishUnifiedGitHubRelease(plan, publish.Configuration)
                ? PublishUnifiedGitHubRelease(publish.Configuration, plan, state, guardedRemotePublishAttempted, gitHubProgress)
                : _hostedOperations.PublishModule(
                    publish.Configuration,
                    plan,
                    buildResult,
                    state.ArtefactResults,
                    includeScriptFolders: !state.PackageWithoutScriptFolders,
                    remotePublishAttempted: guardedRemotePublishAttempted,
                    remoteSideEffectObserved: guardedRemoteSideEffectObserved,
                    finalizeRepositoryModule: (root, moduleName) =>
                    {
                        repositoryPayloadIntegrity = FinalizeAndValidateRepositoryModulePayload(
                            plan, state, root, moduleName, finalizeSignatures: true);
                    },
                    gitHubProgress: gitHubProgress,
                    uploadFailed: state.SynchronizedReleaseCheckpoint is not null
                        ? error => SynchronizedReleaseCheckpointStore.RecordCoordinatedOperationFailure(
                            _logger, state, operationKey, destination, error, SynchronizedReleaseCheckpointStore.ModuleDiagnosticSecrets(plan, publish.Configuration))
                        : null,
                    galleryPayloadPrepared: state.SynchronizedReleaseCheckpoint is not null
                        ? hash => { galleryPayloadHash = hash; uploadDestinationVerified = true; }
                        : null);
            if (state.SynchronizedReleaseCheckpoint is not null && !result.Succeeded)
                throw new InvalidOperationException($"{publish.Configuration.Destination} publishing did not succeed. Run Publish again to continue the release.");
            state.PublishResults.Add(result);
            session.Done(step);
            return result;
        }
        catch (Exception ex)
        {
            string? detail = state.SynchronizedReleaseCheckpoint is not null
                ? SynchronizedReleaseCheckpointStore.RecordCoordinatedOperationFailure(_logger, state, operationKey, destination, ex, SynchronizedReleaseCheckpointStore.ModuleDiagnosticSecrets(plan, publish.Configuration))
                : null;
            if (ex is RepositoryPublishDiagnosticException upload)
            {
                string message = detail ?? SynchronizedReleaseCheckpointStore.SanitizeReleaseDiagnostic(upload.PublishDetail ?? upload.Message);
                session.Fail(step, new InvalidOperationException(message));
            }
            else
            {
                session.Fail(step, ex);
            }
            throw;
        }
    }

    private static void ValidateModuleReleaseSourceUnchangedBeforePublish(
        ModulePipelinePlan plan,
        ModulePipelineRunState state,
        ModuleBuildResult buildResult)
    {
        SynchronizedReleaseCheckpointStore.ValidatePublicationCheckpointIntegrity(state);
        if (!plan.RequireReleaseSourceUnchanged)
            return;

        string projectManifestPath = Path.Combine(plan.ProjectRoot, plan.ModuleName + ".psd1");
        string[] generatedOutputs = state.ArtefactResults
            .SelectMany(static result =>
                new[] { result.OutputPath }.Concat(result.EvidencePaths ?? Array.Empty<string>()))
            .Concat(new[] { buildResult.StagingPath })
            .ToArray();
        ValidateReleaseSourceUnchanged(
            plan,
            generatedOutputs,
            File.Exists(projectManifestPath) ? new[] { projectManifestPath } : Array.Empty<string>());
    }

    private static ReleasePublishDestination[] ResolvePublishOrder(ModulePipelinePlan plan)
    {
        var configured = plan.Release?.Configuration?.PublishOrder ?? Array.Empty<string>();
        var resolved = new List<ReleasePublishDestination>();
        foreach (var item in configured)
        {
            if (string.IsNullOrWhiteSpace(item))
                continue;

            if (TryParseReleasePublishDestination(item, out var destination) &&
                !resolved.Contains(destination))
            {
                resolved.Add(destination);
            }
        }

        foreach (var destination in new[]
                 {
                     ReleasePublishDestination.NuGet,
                     ReleasePublishDestination.PowerShellGallery,
                     ReleasePublishDestination.GitHub
                 })
        {
            if (!resolved.Contains(destination))
                resolved.Add(destination);
        }

        return resolved.ToArray();
    }

    private static bool TryParseReleasePublishDestination(string value, out ReleasePublishDestination destination)
    {
        var normalized = value.Trim().Replace("-", string.Empty).Replace("_", string.Empty);
        if (string.Equals(normalized, "NuGet", StringComparison.OrdinalIgnoreCase))
        {
            destination = ReleasePublishDestination.NuGet;
            return true;
        }

        if (string.Equals(normalized, "PowerShellGallery", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, "PSGallery", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, "Gallery", StringComparison.OrdinalIgnoreCase))
        {
            destination = ReleasePublishDestination.PowerShellGallery;
            return true;
        }

        if (string.Equals(normalized, "GitHub", StringComparison.OrdinalIgnoreCase))
        {
            destination = ReleasePublishDestination.GitHub;
            return true;
        }

        destination = default;
        return false;
    }

    internal enum ReleasePublishDestination
    {
        NuGet,
        PowerShellGallery,
        GitHub
    }
}
