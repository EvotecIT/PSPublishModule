using static PowerForge.ReleaseToolPlanner;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Plans or builds the PowerShell module lane. Returns false when the release must stop.</summary>
    private bool RunReleaseModuleBuild(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var configDirectory = context.ConfigDirectory;
        var temporaryReleaseDirectory = context.TemporaryReleaseDirectory;
        var runModule = context.RunModule;
        var runPackages = context.RunPackages;
        var willRunTools = context.WillRunTools;
        var willRunAppleApps = context.WillRunAppleApps;
        var configurationOverride = context.ConfigurationOverride;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;
        var captureModuleArtifactProvenance = context.CaptureModuleArtifactProvenance;

        if (runModule)
        {
            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Module,
                1,
                request.PlanOnly || request.ValidateOnly ? "Planning module build" : "Building PowerShell module");
            var packagePublishingRequested =
                !request.ModuleOnly &&
                ((request.PublishNuget ?? spec.Packages?.PublishNuget) == true ||
                 (request.PublishProjectGitHub ?? spec.Packages?.PublishGitHub) == true);
            var module = PrepareModuleRelease(
                spec.Module!,
                configPath,
                request,
                configurationOverride,
                packagePublishingRequested,
                publishUnifiedGitHub);
            if (runPackages && spec.Packages != null)
                ApplyPackageRequestOverrides(spec.Packages, request, configurationOverride);
            // The module builds before package signing (including coordinated releases).
            // Share only protected receipts, never the signing key or process-wide state.
            if (Path.DirectorySeparatorChar == '\\' && runPackages && !request.PlanOnly && !request.ValidateOnly &&
                spec.Packages is { SignAssemblies: not false } packages &&
                !string.IsNullOrWhiteSpace(packages.CertificateThumbprint) && (!module.Request.SignModuleWasSpecified || module.Request.SignModule))
            {
                context.ModuleSigningCheckpoint = SigningRecoverySettings.Checkpoint(packages.SigningCheckpointDirectory)
                    ?? temporaryReleaseDirectory.GetOrCreateSubdirectory("signatures");
                module.Request.ModuleSigningCheckpoint = context.ModuleSigningCheckpoint;
            }
            result.ModulePlan = module.Plan;
            result.ModuleAssets = module.ArtifactPaths;
            if (captureModuleArtifactProvenance)
                context.ModuleArtifactBaseline = CaptureModuleArtifactBaseline(result.ModuleAssets, result.ModulePlan);
            var deferModulePublishing = ShouldDeferModulePublishing(
                module.Request,
                request,
                runPackages,
                willRunTools,
                willRunAppleApps,
                HasAfterStagingValidation(spec, result));
            if (!request.PlanOnly &&
                !request.ValidateOnly &&
                (deferModulePublishing ||
                 (result.PublishesFromSelectedLanes && !request.DeferAfterStagingValidation &&
                  HasAfterStagingValidation(spec, result))) &&
                string.IsNullOrWhiteSpace(module.Request.StagingPath))
            {
                module.Request.StagingPath = temporaryReleaseDirectory.GetOrCreateSubdirectory("module-staging");
                module.Plan.StagingPath = module.Request.StagingPath;
            }
            if (deferModulePublishing)
            {
                module.Request.RequireReusableOutput = module.Request.ScriptPath is not null;
                context.DeferredModulePublishRequest = module.Request;
            }

            if (!request.PlanOnly && !request.ValidateOnly)
            {
                result.ModuleSourceCommitSha = ReleaseSourceCommit.Capture(
                    module.ConfigurationContext?.ProjectRoot ?? module.Request.RepositoryRoot,
                    request.CancellationToken);
                var releaseCheckpointBuild =
                    deferModulePublishing ||
                    (module.Request.RunMode == ConfigurationGateMode.Build && module.Plan.IncludesProjectPackages);
                var moduleResult = releaseCheckpointBuild
                    ? ExecuteModuleRequest(
                        module.Request,
                        ConfigurationGateMode.Build,
                        includeModulePublishing: deferModulePublishing
                            ? false
                            : module.Request.IncludeModulePublishing,
                        releaseCheckpoint: true,
                        cancellationToken: request.CancellationToken)
                    : ExecuteModuleBuildWithDiagnostics(module.Request, request.CancellationToken);
                result.Module = moduleResult;
                if (!moduleResult.Succeeded)
                {
                    var moduleSource = module.Request.ConfigPath ?? module.Request.ScriptPath ?? "module build";
                    request.Progress?.PhaseFailed(
                        PowerForgeReleaseProgressPhase.Module,
                        BuildModuleFailureMessage(moduleSource, moduleResult));
                    result.Success = false;
                    result.ErrorMessage = BuildModuleFailureMessage(moduleSource, moduleResult);
                    return false;
                }

                if (result.ModulePlan is not null && moduleResult.ArtefactOutputs.Length > 0)
                    result.ModulePlan.ArtefactOutputs = moduleResult.ArtefactOutputs;

                var resolvedVersionEvidence = result.ModuleAssets;
                if (captureModuleArtifactProvenance)
                {
                    result.ModuleProducedAssets = ResolveProducedModuleArtifacts(
                        result.ModuleAssets,
                        context.ModuleArtifactBaseline,
                        result.ModulePlan,
                        ResolvePersistentModuleScriptArchiveRoot(result.ModulePlan, configDirectory));
                    if (result.ModuleProducedAssets.Length > 0)
                        resolvedVersionEvidence = result.ModuleProducedAssets;
                }

                UpdateResolvedModuleVersion(result.ModulePlan, resolvedVersionEvidence);
                if (result.ModulePlan is not null)
                {
                    if (moduleResult.ArtefactOutputs.Length == 0)
                    {
                        result.ModulePlan.ArtefactOutputs = ResolveModuleArtefactOutputs(
                            module.ConfigurationContext,
                            result.ModulePlan.ModuleName,
                            result.ModulePlan.ModuleVersion,
                            result.ModulePlan.PreReleaseTag);
                    }
                    result.ModulePlan.PackedModuleRoots = ResolvePackedModuleRoots(
                        module.ConfigurationContext,
                        result.ModulePlan.ModuleName,
                        result.ModulePlan.ModuleVersion,
                        result.ModulePlan.PreReleaseTag);
                }

                if (context.DeferredModulePublishRequest is not null && result.ModulePlan is not null)
                {
                    context.DeferredModulePublishRequest.ModuleVersion = result.ModulePlan.ModuleVersion;
                    context.DeferredModulePublishRequest.PreReleaseTag = result.ModulePlan.PreReleaseTag;
                }
                result.ModuleAssets = ExpandModuleArtifactPaths(
                    result.ModuleAssets,
                    result.ModulePlan?.ModuleName,
                    result.ModulePlan?.ModuleVersion,
                    result.ModulePlan?.PreReleaseTag);
                if (result.ModulePlan is not null)
                    result.ModulePlan.ArtifactPaths = result.ModuleAssets;

                if (result.ModulePlan?.IncludesProjectPackages == true &&
                    module.Request.ConfigPath is not null)
                {
                    result.ModulePackagePlans = new ModulePackageReleaseCheckpointService()
                        .Capture(configPath, spec);
                }
            }
            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Module,
                string.IsNullOrWhiteSpace(result.ModulePlan?.ModuleVersion)
                    ? "Module lane complete"
                    : $"Version {result.ModulePlan!.ModuleVersion}");
        }

        return true;
    }

    /// <summary>Validates the Apple release inputs before the package lane runs.</summary>
    private void PrepareEarlyAppleRelease(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var willRunAppleApps = context.WillRunAppleApps;
        var selectedTargets = context.SelectedTargets;
        var appleTargetMatches = context.AppleTargetMatches;
        var runTools = context.RunTools;
        var toolTargetMatches = context.ToolTargetMatches;
        var appleConfigurationOverride = context.AppleConfigurationOverride;

        var earlyAppleReleaseVersion = ResolveAppleSharedReleaseVersion(spec, request, result);
        if (willRunAppleApps)
        {
            var selectedAppleTargets = GetSectionSelectedTargets(selectedTargets, appleTargetMatches, runTools, toolTargetMatches);
            _ = _apple.PrepareAppleRelease(
                spec.AppleApps!,
                request,
                configPath,
                appleConfigurationOverride,
                earlyAppleReleaseVersion,
                request.SkipBuild,
                selectedAppleTargets,
                allowUnresolvedResolvedVersion: true);
        }
    }

    /// <summary>Plans or builds the project package lane. Returns false when the release must stop.</summary>
    private bool RunReleasePackageBuild(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var runPackages = context.RunPackages;
        var configurationOverride = context.ConfigurationOverride;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;

        if (runPackages && result.Packages is null)
        {
            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Packages,
                CountConfiguredPackageProjects(spec.Packages!),
                request.PlanOnly || request.ValidateOnly ? "Planning package build" : "Building project packages");
            var packages = ExecutePackageRelease(
                spec.Packages!,
                configPath,
                request,
                configurationOverride,
                publishUnifiedGitHub,
                moduleSigningCheckpoint: context.ModuleSigningCheckpoint,
                deferPublishing: HasAfterStagingValidation(spec, result));
            result.Packages = packages;
            if (!packages.Success)
            {
                request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Packages, packages.ErrorMessage);
                result.Success = false;
                result.ErrorMessage = packages.ErrorMessage ?? "Package release workflow failed.";
                return false;
            }
            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Packages,
                string.IsNullOrWhiteSpace(ResolveSharedReleaseVersion(spec, result))
                    ? "Package lane complete"
                    : $"Version {ResolveSharedReleaseVersion(spec, result)}");
        }

        return true;
    }

    /// <summary>Prepares the Apple release plan for the selected Apple targets.</summary>
    private void PrepareReleaseApplePlan(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var willRunAppleApps = context.WillRunAppleApps;
        var selectedTargets = context.SelectedTargets;
        var appleTargetMatches = context.AppleTargetMatches;
        var runTools = context.RunTools;
        var toolTargetMatches = context.ToolTargetMatches;
        var appleConfigurationOverride = context.AppleConfigurationOverride;

        PowerForgeAppleReleasePlan? applePlan = null;
        if (willRunAppleApps)
        {
            var selectedAppleTargets = GetSectionSelectedTargets(selectedTargets, appleTargetMatches, runTools, toolTargetMatches);
            var appleReleaseVersion = ResolveAppleSharedReleaseVersion(spec, request, result);
            applePlan = _apple.PrepareAppleRelease(
                spec.AppleApps!,
                request,
                configPath,
                appleConfigurationOverride,
                appleReleaseVersion,
                request.SkipBuild,
                selectedAppleTargets);
            if (request.AppleResolveTargetIdentities)
                _apple.ResolveAppleValidationTargetIdentities(applePlan);
            result.AppleAppPlan = applePlan;
            if (request.PlanOnly)
                result.AppleReceipt = _apple.CreateApplePlanReceipt(applePlan);
            if (request.PlanOnly || request.ValidateOnly || request.CheckpointAppleApps)
                AppleReleaseCoordinator.ScrubApplePlanCredentials(result.AppleAppPlan);
        }

        context.ApplePlan = applePlan;
    }

    /// <summary>Plans or publishes the executable tool outputs. Returns false when the release must stop.</summary>
    private bool RunReleaseTools(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var runTools = context.RunTools;
        var willRunTools = context.WillRunTools;
        var dotNetSpecForTools = context.DotNetSpecForTools;
        var dotNetSourcePathForTools = context.DotNetSourcePathForTools;
        var selectedTargets = context.SelectedTargets;
        var toolTargetMatches = context.ToolTargetMatches;
        var runAppleApps = context.RunAppleApps;
        var appleTargetMatches = context.AppleTargetMatches;
        var selectedToolOutputs = context.SelectedToolOutputs;
        var sharedReleaseVersion = context.SharedReleaseVersion;
        var publicReleaseModuleDirectory = context.PublicReleaseModuleDirectory;
        var preparedNativeToolPlan = context.PreparedNativeToolPlan;
        var nativeArchives = context.NativeArchives;

        if (runTools)
        {
            if (willRunTools)
            {
                request.Progress?.PhaseStarted(
                    PowerForgeReleaseProgressPhase.Tools,
                    CountConfiguredToolOutputs(spec.Tools!, dotNetSpecForTools),
                    request.PlanOnly || request.ValidateOnly ? "Planning executable outputs" : "Publishing executable outputs");
            }
            if (UsesDotNetToolWorkflow(spec.Tools!))
            {
                if (dotNetSpecForTools is not null &&
                    dotNetSourcePathForTools is not null &&
                    willRunTools)
                {
                    var dotNetTargets = GetSectionSelectedTargets(selectedTargets, toolTargetMatches, runAppleApps, appleTargetMatches);
                    var dotNetPlan = WithRequestTargets(
                        request,
                        dotNetTargets,
                        () => _tools.PlanConfiguredDotNetTools(dotNetSpecForTools, dotNetSourcePathForTools, request, selectedToolOutputs));
                    var verifiedSourceCommit = ApplySharedReleaseVersion(
                        dotNetPlan,
                        sharedReleaseVersion,
                        spec.GitHub?.Commitish,
                        request.EffectiveConfigurationPath ?? configPath,
                        publicReleaseModuleDirectory,
                        request.GuardedReceiptPath,
                        // The preflight check has already reported local changes when it ran.
                        result.DotNetSourceCommitSha is null ? _logger : null);
                    if (result.DotNetSourceCommitSha is not null &&
                        !string.Equals(result.DotNetSourceCommitSha, verifiedSourceCommit, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The DotNet source checkout changed between preflight and planning.");
                    result.DotNetSourceCommitSha = verifiedSourceCommit;
                    if (spec.GitHub is { Commitish: "HEAD" } && verifiedSourceCommit is not null)
                        spec.GitHub.Commitish = verifiedSourceCommit;
                    ApplyDotNetPublishSkipFlags(dotNetPlan, request.SkipRestore, request.SkipBuild);
                    dotNetPlan.SeparateBuildRequested = request.SeparateBuildRequested && !request.SkipBuild;
                    result.DotNetToolPlan = dotNetPlan;

                    if (!request.PlanOnly && !request.ValidateOnly)
                    {
                        result.ToolSourceCommitSha = CaptureToolSourceCommit(
                            dotNetPlan.ProjectRoot, request.CancellationToken);
                        request.CancellationToken.ThrowIfCancellationRequested();
                        var toolProgress = request.Progress is IPowerForgeReleaseProgressReporterV2 detailedProgress
                            ? new DotNetPublishReleaseProgressAdapter(detailedProgress, dotNetPlan)
                            : null;
                        var dotNetTools = _tools.RunDotNetTools(dotNetPlan, toolProgress, request.CancellationToken);
                        request.CancellationToken.ThrowIfCancellationRequested();
                        FilterDotNetToolResult(dotNetTools, selectedToolOutputs);
                        result.DotNetTools = dotNetTools;
                        if (!dotNetTools.Succeeded)
                        {
                            request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Tools, dotNetTools.ErrorMessage);
                            result.Success = false;
                            result.ErrorMessage = dotNetTools.ErrorMessage ?? "DotNet tool release workflow failed.";
                            return false;
                        }

                        IncludeReleaseOutputsInSourceGuard(request, dotNetPlan.ProjectRoot,
                            MsiVersionStateLedger.EnumerateGeneratedProvenancePaths(
                                dotNetPlan, dotNetTools.Artefacts, dotNetTools.StorePackages, dotNetTools.MsiBuilds),
                            dotNetTools.Artefacts.Select(static artefact => artefact.ZipPath)
                                .Concat(new[] { dotNetTools.ManifestJsonPath, dotNetTools.ManifestTextPath, dotNetTools.ChecksumsPath,
                                    dotNetTools.RunReportPath, dotNetTools.RunReportMarkdownPath }));

                    }
                }
            }
            else
            {
                if (willRunTools)
                {
                    var legacyToolTargets = GetSectionSelectedTargets(selectedTargets, toolTargetMatches, runAppleApps, appleTargetMatches);
                    var toolPlan = preparedNativeToolPlan ?? WithRequestTargets(
                        request,
                        legacyToolTargets,
                        () => _tools.PlanTools(spec.Tools!, configPath, request));
                    result.ToolPlan = toolPlan;
                    if (!string.IsNullOrWhiteSpace(spec.Outputs?.PowerForgeToolManifestPath) &&
                        ResolveSelectedToolOutputs(request).Contains(PowerForgeReleaseToolOutputKind.Tool) &&
                        IsStandalonePowerForgeToolSelected(result))
                    {
                        VerifySharedReleaseSourceCommit(
                            toolPlan.ProjectRoot,
                            spec.GitHub?.Commitish,
                            request.EffectiveConfigurationPath ?? configPath,
                            publicReleaseModuleDirectory,
                            request.GuardedReceiptPath,
                            HasPostBuildSourceStateGuard(request) ? null : _logger);
                    }
                    if (nativeArchives.Length > 0)
                        SkipManagedBuildsCoveredByNativeArchives(toolPlan, nativeArchives);

                    if (!request.PlanOnly && !request.ValidateOnly)
                    {
                        request.CancellationToken.ThrowIfCancellationRequested();
                        ValidatePostBuildSourceState(request);
                        result.ToolSourceCommitSha = CaptureToolSourceCommit(toolPlan.ProjectRoot, request.CancellationToken);
                        var tools = _tools.RunTools(
                            toolPlan,
                            request.Progress as IPowerForgeReleaseProgressReporterV2,
                            request.CancellationToken);
                        request.CancellationToken.ThrowIfCancellationRequested();
                        result.Tools = tools;
                        if (!tools.Success)
                        {
                            request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Tools, tools.ErrorMessage);
                            result.Success = false;
                            result.ErrorMessage = tools.ErrorMessage ?? "Tool release workflow failed.";
                            return false;
                        }

                        IncludeReleaseOutputsInSourceGuard(request, toolPlan.ProjectRoot,
                            tools.Artefacts.SelectMany(static artefact => new[] { artefact.OutputPath, artefact.ZipPath ?? string.Empty })
                                .Concat(tools.ManifestPaths),
                            tools.Artefacts.Select(static artefact => artefact.ZipPath).Concat(tools.ManifestPaths));

                    }
                }
            }
            if (willRunTools)
            {
                var outputCount = result.ToolPlan?.Targets.Sum(target => target.Combinations.Length)
                    ?? result.DotNetToolPlan?.Steps.Length
                    ?? CountConfiguredToolOutputs(spec.Tools!, dotNetSpecForTools);
                var outputDetail = request.PlanOnly || request.ValidateOnly
                    ? $"{outputCount} planned output step(s)"
                    : $"{outputCount} output step(s) completed";
                request.Progress?.PhaseCompleted(PowerForgeReleaseProgressPhase.Tools, outputDetail);
            }
        }

        return true;
    }

    /// <summary>Builds and publishes the packages at the shared module version. Returns false when the release must stop.</summary>
    private bool RunCoordinatedPackageRelease(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var coordinateModuleAndPackageVersions = context.CoordinateModuleAndPackageVersions;
        var configurationOverride = context.ConfigurationOverride;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;

        if (coordinateModuleAndPackageVersions && !request.PlanOnly && !request.ValidateOnly)
        {
            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Packages,
                CountConfiguredPackageProjects(spec.Packages!),
                $"Building and publishing version {request.ResolvedReleaseVersion}");
            var packages = ExecutePackageRelease(
                spec.Packages!,
                configPath,
                request,
                configurationOverride,
                publishUnifiedGitHub,
                request.ResolvedReleaseVersion,
                spec.Module!.VersionPrimaryProject,
                moduleSigningCheckpoint: context.ModuleSigningCheckpoint,
                deferPublishing: HasAfterStagingValidation(spec, result));
            result.Packages = packages;
            if (!packages.Success)
            {
                request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Packages, packages.ErrorMessage);
                result.Success = false;
                result.ErrorMessage = packages.ErrorMessage ?? "Package release workflow failed.";
                return false;
            }

            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Packages,
                $"Version {request.ResolvedReleaseVersion}");
        }

        return true;
    }
}
