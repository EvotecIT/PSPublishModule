using static PowerForge.ReleaseToolPlanner;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Resolves the release commit and verifies the tool source checkout before any remote side effect.</summary>
    private void VerifyReleaseSourceCommits(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var expectedLoadedConfigurationPath = context.ExpectedLoadedConfigurationPath;
        var willRunTools = context.WillRunTools;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;
        var dotNetSpecForTools = context.DotNetSpecForTools;
        var dotNetSourcePathForTools = context.DotNetSourcePathForTools;
        var publicReleaseModuleDirectory = context.PublicReleaseModuleDirectory;
        var selectedToolOutputs = context.SelectedToolOutputs;
        var selectedTargets = context.SelectedTargets;
        var toolTargetMatches = context.ToolTargetMatches;
        var runAppleApps = context.RunAppleApps;
        var appleTargetMatches = context.AppleTargetMatches;

        // Resolve the release commit and capture local edits before any remote side effect.
        // Planning below verifies that the selected DotNet project belongs to this same checkout.
        string? configuredCommit = spec.GitHub?.Commitish?.Trim();
        if (configuredCommit == "HEAD" && spec.GitHub is not null)
            spec.GitHub.Commitish = configuredCommit;
        ValidateHeadSourceSelection(
            spec, willRunTools, publishUnifiedGitHub, dotNetSpecForTools, dotNetSourcePathForTools);
        if (willRunTools && dotNetSpecForTools is not null && dotNetSourcePathForTools is not null &&
            (configuredCommit == "HEAD" || GitObjectId.IsFull(configuredCommit)))
        {
            string dotNetSourceRoot = ResolveDotNetSourceRootForPreflight(dotNetSpecForTools, dotNetSourcePathForTools);
            result.DotNetSourceCommitSha = VerifySharedReleaseSourceCommit(
                dotNetSourceRoot, configuredCommit, expectedLoadedConfigurationPath, publicReleaseModuleDirectory, request.GuardedReceiptPath,
                _logger);
            BindToolReleaseSourceGuard(request, dotNetSourceRoot, result.DotNetSourceCommitSha);
        }
        else if (willRunTools && !UsesDotNetToolWorkflow(spec.Tools!) && GitObjectId.IsFull(configuredCommit) &&
                 !HasPostBuildSourceStateGuard(request) &&
                 !string.IsNullOrWhiteSpace(spec.Outputs?.PowerForgeToolManifestPath) &&
                 selectedToolOutputs.Contains(PowerForgeReleaseToolOutputKind.Tool) &&
                 (selectedTargets.Length == 0 || toolTargetMatches.Contains("PowerForge", StringComparer.OrdinalIgnoreCase)))
        {
            var targets = GetSectionSelectedTargets(selectedTargets, toolTargetMatches, runAppleApps, appleTargetMatches);
            var toolPlan = WithRequestTargets(request, targets, () => _tools.PlanTools(spec.Tools!, configPath, request));
            if (IsStandalonePowerForgeToolSelected(toolPlan))
            {
                string? verified = VerifySharedReleaseSourceCommit(toolPlan.ProjectRoot, configuredCommit,
                    expectedLoadedConfigurationPath, publicReleaseModuleDirectory, request.GuardedReceiptPath, _logger);
                BindToolReleaseSourceGuard(request, toolPlan.ProjectRoot, verified);
            }
        }
    }

    /// <summary>Runs workspace validation. Returns false when the release must stop.</summary>
    private bool RunReleaseWorkspaceValidation(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var runWorkspaceValidation = context.RunWorkspaceValidation;
        var configurationOverride = context.ConfigurationOverride;

        if (runWorkspaceValidation)
        {
            var workspace = PrepareWorkspaceValidation(spec.WorkspaceValidation!, configPath, request, configurationOverride);
            result.WorkspaceValidationPlan = workspace.Plan;

            if (!request.PlanOnly && !request.ValidateOnly)
            {
                var workspaceResult = workspace.Service.RunAsync(workspace.Spec, workspace.ConfigPath, workspace.Request).GetAwaiter().GetResult();
                result.WorkspaceValidation = workspaceResult;
                if (!workspaceResult.Succeeded)
                {
                    result.Success = false;
                    result.ErrorMessage = workspaceResult.ErrorMessage ?? "Workspace validation failed.";
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Resolves the shared module and package version. Returns false when the release must stop.</summary>
    private bool RunCoordinatedVersioning(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var runModule = context.RunModule;
        var runPackages = context.RunPackages;
        var configurationOverride = context.ConfigurationOverride;
        var publishUnifiedGitHub = context.PublishUnifiedGitHub;

        var coordinateModuleAndPackageVersions = ShouldCoordinateModuleAndPackageVersions(spec, runModule, runPackages);
        context.CoordinateModuleAndPackageVersions = coordinateModuleAndPackageVersions;
        if (coordinateModuleAndPackageVersions)
        {
            var versionFloor = ResolveCoordinatedModuleVersionFloor(spec.Module!, configPath, request);
            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Versioning,
                CountConfiguredPackageProjects(spec.Packages!),
                $"Resolving shared version from {spec.Module!.VersionPrimaryProject}");
            var coordination = ResolveCoordinatedReleaseVersion(
                spec,
                configPath,
                request,
                configurationOverride,
                publishUnifiedGitHub,
                versionFloor);
            result.Packages = coordination.Packages;
            if (!coordination.Packages.Success)
            {
                request.Progress?.PhaseFailed(
                    PowerForgeReleaseProgressPhase.Versioning,
                    coordination.Packages.ErrorMessage);
                result.Success = false;
                result.ErrorMessage = coordination.Packages.ErrorMessage ?? "Package release workflow failed.";
                return false;
            }

            request.ResolvedReleaseVersion = coordination.Version;
            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Versioning,
                $"Shared version {request.ResolvedReleaseVersion}");
        }

        return true;
    }

    /// <summary>Selects and verifies the native standalone PowerForge archives for the tool lane.</summary>
    private void PrepareNativeToolArchives(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configPath = context.ConfigPath;
        var configDirectory = context.ConfigDirectory;
        var temporaryReleaseDirectory = context.TemporaryReleaseDirectory;
        var willRunTools = context.WillRunTools;
        var selectedToolOutputs = context.SelectedToolOutputs;
        var selectedTargets = context.SelectedTargets;
        var toolTargetMatches = context.ToolTargetMatches;
        var runAppleApps = context.RunAppleApps;
        var appleTargetMatches = context.AppleTargetMatches;
        var runModule = context.RunModule;
        var runPackages = context.RunPackages;
        var coordinateModuleAndPackageVersions = context.CoordinateModuleAndPackageVersions;

        PowerForgeToolReleasePlan? preparedNativeToolPlan = null;
        PowerForgeReleaseAssetEntry[] nativeArchives = Array.Empty<PowerForgeReleaseAssetEntry>();
        var explicitNativeArchives = !string.IsNullOrWhiteSpace(request.NativeArchiveRoot);
        var nativeToolLaneSelected = willRunTools &&
                                     selectedToolOutputs.Contains(PowerForgeReleaseToolOutputKind.Tool) &&
                                     !UsesDotNetToolWorkflow(spec.Tools!) &&
                                     (selectedTargets.Length == 0 ||
                                      toolTargetMatches.Contains("PowerForge", StringComparer.OrdinalIgnoreCase));
        if (explicitNativeArchives && !nativeToolLaneSelected)
            throw new ArgumentException("Native archives require the standalone PowerForge tool output.");

        if (nativeToolLaneSelected && (explicitNativeArchives || spec.Outputs?.NativePowerForgeArchivePaths?.Count > 0))
        {
            var legacyTargets = GetSectionSelectedTargets(selectedTargets, toolTargetMatches, runAppleApps, appleTargetMatches);
            var plan = WithRequestTargets(request, legacyTargets, () => _tools.PlanTools(spec.Tools!, configPath, request));
            var powerForgeTarget = plan.Targets.SingleOrDefault(target =>
                target.Name.Equals("PowerForge", StringComparison.OrdinalIgnoreCase));
            if (explicitNativeArchives && powerForgeTarget is null)
                throw new ArgumentException("Native archives require the PowerForge tool target.");

            if (powerForgeTarget is not null)
            {
                var inputs = SelectNativePowerForgeArchives(spec, powerForgeTarget, request.NativeArchiveRoot);
                if (explicitNativeArchives && inputs.Length == 0)
                    throw new ArgumentException("The PowerForge tool plan has no matching native standalone archive combinations.");

                if (inputs.Length > 0)
                {
                    if (result.PublishesFromSelectedLanes)
                        throw new ArgumentException("Native PowerForge archives can only be staged in a build without publishing.");
                    if ((runModule || runPackages) && !coordinateModuleAndPackageVersions)
                    {
                        throw new ArgumentException(
                            "Native archives require a standalone PowerForge tool-only plan or a module-and-package plan with a shared version resolved before building.");
                    }

                    nativeArchives = ResolveNativePowerForgeArchives(spec, configDirectory, powerForgeTarget,
                        inputs, temporaryReleaseDirectory, verifyContents: !request.PlanOnly,
                        cancellationToken: request.CancellationToken);
                    preparedNativeToolPlan = plan;
                }
            }
        }

        context.PreparedNativeToolPlan = preparedNativeToolPlan;
        context.NativeArchives = nativeArchives;
    }
}
