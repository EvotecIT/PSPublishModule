namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Publishes the validated package checkpoint. Returns false when the release must stop.</summary>
    private bool PublishValidatedReleasePackages(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var runPackages = context.RunPackages;

        if (runPackages && HasAfterStagingValidation(spec, result) && !request.PlanOnly && !request.ValidateOnly)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.Packages) ||
                !PublishValidatedPackageCheckpoint(spec, request, configPath, result))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Publishes the validated module-owned packages. Returns false when the release must stop.</summary>
    private bool PublishModuleOwnedPackages(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var deferredModulePublishRequest = context.DeferredModulePublishRequest;

        if (deferredModulePublishRequest is not null &&
            result.ModulePlan?.IncludesProjectPackages == true &&
            result.ModulePackagePlans.Any(checkpoint =>
                (request.PublishNuget != false && checkpoint.PublishNuget) ||
                (request.PublishProjectGitHub != false && checkpoint.PublishGitHub)) &&
            !request.PlanOnly &&
            !request.ValidateOnly)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.Packages))
            {
                return false;
            }

            if (result.ModulePackagePlans.Length == 0)
            {
                result.Success = false;
                result.ErrorMessage =
                    "Deferred publication of module-owned packages requires Module.ConfigPath so PowerForge can publish the exact validated package checkpoint without rebuilding it.";
                return false;
            }

            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Packages,
                result.ModulePackagePlans.Length,
                "Publishing validated module-owned NuGet packages");
            try
            {
                using var reads = new PublicationIntegrityReads();
                result.ModulePackagePublications = new ModulePackageReleaseCheckpointService(logger: _logger)
                    .Publish(
                        configPath,
                        spec,
                        result.ModulePackagePlans,
                        result.ReleaseAssetEntries,
                        requireStagedAssets: HasAfterStagingValidation(spec, result),
                        publishNuget: request.PublishNuget != false,
                        publishGitHub: request.PublishProjectGitHub != false,
                        remotePublishAttempted: () =>
                        {
                            ValidatePostBuildSourceState(request);
                            ValidateReleaseValidationIntegrity(result, request.CancellationToken, reads);
                        },
                        progress: null,
                        cancellationToken: request.CancellationToken);
                request.Progress?.PhaseCompleted(
                    PowerForgeReleaseProgressPhase.Packages,
                    $"{result.ModulePackagePublications.Length} module package lane(s) published");
            }
            catch (Exception exception)
            {
                request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Packages, exception.Message);
                result.Success = false;
                result.ErrorMessage = exception.Message;
                return false;
            }
        }

        return true;
    }

    /// <summary>Publishes the checkpointed PowerShell module. Returns false when the release must stop.</summary>
    private bool PublishDeferredModule(ReleaseExecutionContext context)
    {
        var request = context.Request;
        var result = context.Result;
        var configDirectory = context.ConfigDirectory;
        var deferredModulePublishRequest = context.DeferredModulePublishRequest;
        var captureModuleArtifactProvenance = context.CaptureModuleArtifactProvenance;
        var moduleArtifactBaseline = context.ModuleArtifactBaseline;

        if (deferredModulePublishRequest is not null &&
            !request.PlanOnly &&
            !request.ValidateOnly)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.Module))
            {
                return false;
            }

            ValidatePostBuildSourceState(request);
            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Module,
                1,
                "Publishing the checkpointed PowerShell module after prerequisite lanes");
            var modulePublication = ExecuteModuleRequest(
                deferredModulePublishRequest,
                ConfigurationGateMode.Publish,
                includeModulePublishing: true,
                noDotnetBuild: true,
                skipInstall: true,
                includeProjectPackages: false,
                reuseStaging: deferredModulePublishRequest.ConfigPath is not null,
                releaseCheckpoint: true,
                cancellationToken: request.CancellationToken);
            result.ModulePublication = modulePublication;
            if (!modulePublication.Succeeded)
            {
                var moduleSource = deferredModulePublishRequest.ConfigPath
                    ?? deferredModulePublishRequest.ScriptPath
                    ?? "module publish";
                request.Progress?.PhaseFailed(
                    PowerForgeReleaseProgressPhase.Module,
                    BuildModuleFailureMessage(moduleSource, modulePublication));
                result.Success = false;
                result.ErrorMessage = BuildModuleFailureMessage(
                    moduleSource,
                    modulePublication);
                return false;
            }

            if (captureModuleArtifactProvenance)
            {
                result.ModuleProducedAssets = ResolveProducedModuleArtifacts(
                    result.ModuleAssets,
                    moduleArtifactBaseline,
                    result.ModulePlan,
                    ResolvePersistentModuleScriptArchiveRoot(result.ModulePlan, configDirectory));
            }

            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Module,
                "Module publication complete");
        }

        return true;
    }

    /// <summary>Publishes the tool and unified GitHub releases, Winget submissions and the VirusTotal monitor. Returns false when the release must stop.</summary>
    private bool PublishReleaseTargets(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configDirectory = context.ConfigDirectory;
        var explicitAppleAction = context.ExplicitAppleAction;
        var sharedReleaseVersion = context.SharedReleaseVersion;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;
        var publishVirusTotalMonitor = context.PublishVirusTotalMonitor;
        var virusTotalApiKey = context.VirusTotalApiKey;

        if (!request.PlanOnly &&
            !request.ValidateOnly &&
            !explicitAppleAction &&
            !PublishToolGitHubAfterStaging(
                spec,
                request,
                configDirectory,
                result,
                sharedReleaseVersion))
        {
            return false;
        }

        if (!request.PlanOnly && !request.ValidateOnly && !explicitAppleAction)
        {
            if (publishUnifiedGitHub)
            {
                if (!ValidateReleaseValidationIntegrityBeforePublication(
                        request,
                        result,
                        PowerForgeReleaseProgressPhase.GitHub))
                {
                    return false;
                }

                ValidatePostBuildSourceState(request);
                request.Progress?.PhaseStarted(
                    PowerForgeReleaseProgressPhase.GitHub,
                    result.ReleaseAssets.Length,
                    $"Uploading {result.ReleaseAssets.Length} release asset(s)");
                var unifiedGitHubRelease = _gitHub.PublishUnifiedGitHubRelease(
                    spec,
                    configDirectory,
                    result,
                    sharedReleaseVersion,
                    request);
                result.UnifiedGitHubRelease = unifiedGitHubRelease;
                if (!unifiedGitHubRelease.Success)
                {
                    request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.GitHub, unifiedGitHubRelease.ErrorMessage);
                    result.Success = false;
                    result.ErrorMessage = unifiedGitHubRelease.ErrorMessage ?? "Unified GitHub release publishing failed.";
                    return false;
                }
                request.Progress?.PhaseCompleted(
                    PowerForgeReleaseProgressPhase.GitHub,
                    unifiedGitHubRelease.ReleaseUrl ?? "GitHub release published");
            }
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.GitHub))
            {
                return false;
            }

            ValidatePostBuildSourceState(request);
            SubmitWingetOutputs(spec, request, configDirectory, result);
            if (result.Success && publishVirusTotalMonitor)
            {
                if (!ValidateReleaseValidationIntegrityBeforePublication(
                        request,
                        result,
                        PowerForgeReleaseProgressPhase.VirusTotal))
                {
                    return false;
                }

                ValidatePostBuildSourceState(request);
                if (!_virusTotalMonitor.TryPublishVirusTotalMonitor(spec, request, configDirectory, result, sharedReleaseVersion, virusTotalApiKey))
                    return false;
            }
        }

        return true;
    }
}
