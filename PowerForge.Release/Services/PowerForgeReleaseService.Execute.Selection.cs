using static PowerForge.ReleaseToolPlanner;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Resolves and validates the release configuration paths, recovery overrides and Apple action.</summary>
    private void ResolveReleaseExecutionConfiguration(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;

        if (string.IsNullOrWhiteSpace(request.ConfigPath))
            throw new ArgumentException("ConfigPath is required.", nameof(request));

        var configPath = Path.GetFullPath(request.ConfigPath.Trim().Trim('"'));
        if (File.Exists(configPath))
            PowerForgeReleaseConfigurationSecretValidator.ValidateJson(File.ReadAllText(configPath));
        PowerForgeReleaseConfigurationSecretValidator.Validate(spec);
        request.LoadedConfigurationSha256 = null;
        string expectedLoadedConfigurationPath = string.IsNullOrWhiteSpace(request.EffectiveConfigurationPath)
            ? configPath
            : Path.GetFullPath(request.EffectiveConfigurationPath!.Trim().Trim('"'));
        if (!AppleReleaseCoordinator.AppleReleasePathsEqual(expectedLoadedConfigurationPath, configPath))
        {
            PowerForgeReleaseConfigurationSecretValidator.ValidateJson(
                File.ReadAllText(expectedLoadedConfigurationPath));
        }
        if (!string.IsNullOrWhiteSpace(request.EffectiveConfigurationPath) &&
            (string.IsNullOrWhiteSpace(spec.LoadedConfigurationPath) ||
             !AppleReleaseCoordinator.AppleReleasePathsEqual(Path.GetFullPath(spec.LoadedConfigurationPath!), expectedLoadedConfigurationPath)))
        {
            throw new InvalidOperationException(
                "Generated configuration attestation must use the exact authorized configuration loaded by the release engine.");
        }
        if (!string.IsNullOrWhiteSpace(spec.LoadedConfigurationPath) &&
            AppleReleaseCoordinator.AppleReleasePathsEqual(Path.GetFullPath(spec.LoadedConfigurationPath!), expectedLoadedConfigurationPath))
        {
            request.LoadedConfigurationSha256 = spec.LoadedConfigurationSha256;
        }
        if (spec.GitHub is { Publish: true } configuredGitHub &&
            request.PublishProjectGitHub != false &&
            ReleaseGitHubPublisher.IsVerifiedGitHubRecoveryRequested(configuredGitHub))
        {
            ReleaseGitHubPublisher.ValidateVerifiedGitHubRecoveryConfiguration(configuredGitHub);
        }
        var registryPublishingSkippedForVerifiedGitHubRecovery =
            ReleaseGitHubPublisher.ApplyVerifiedGitHubRecoveryPublishingOverrides(spec, request);
        AppleReleaseCoordinator.RestoreShipRun(spec.AppleApps, request, configPath);
        AppleReleaseCoordinator.ApplyAppleAction(spec.AppleApps, request);
        var explicitAppleAction = request.AppleAction != PowerForgeAppleReleaseAction.Configured;
        var configDirectory = Path.GetDirectoryName(configPath) ?? Directory.GetCurrentDirectory();
        ValidateReleaseValidationConfiguration(spec.Validation, spec.Outputs, request, configDirectory);
        VirusTotalReleaseMonitor.ValidateVirusTotalConfiguration(spec.VirusTotal);

        context.ConfigPath = configPath;
        context.ExpectedLoadedConfigurationPath = expectedLoadedConfigurationPath;
        context.RegistryPublishingSkippedForVerifiedGitHubRecovery = registryPublishingSkippedForVerifiedGitHubRecovery;
        context.ExplicitAppleAction = explicitAppleAction;
        context.ConfigDirectory = configDirectory;
    }

    /// <summary>Selects the release lanes and resolves the requested targets for each lane.</summary>
    private void ResolveReleaseLanes(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var configPath = context.ConfigPath;
        var expectedLoadedConfigurationPath = context.ExpectedLoadedConfigurationPath;
        var explicitAppleAction = context.ExplicitAppleAction;

        var selectedToolOutputs = ResolveSelectedToolOutputs(request);
        var selectedTargets = NormalizeStrings(request.Targets);
        var runModule = !explicitAppleAction &&
                        !request.AppleOnly &&
                        spec.Module is not null &&
                        (!request.PackagesOnly && !request.ToolsOnly || request.ModuleOnly);
        var runPackages = !explicitAppleAction &&
                          !request.AppleOnly &&
                          spec.Packages is not null &&
                          !request.ModuleOnly &&
                          !request.ToolsOnly;
        var runTools = !explicitAppleAction &&
                       !request.AppleOnly &&
                       spec.Tools is not null &&
                       !request.ModuleOnly &&
                       !request.PackagesOnly;
        var runAppleApps = spec.AppleApps is not null &&
                           !request.SkipAppleApps &&
                           !request.ModuleOnly &&
                           !request.PackagesOnly &&
                           !request.ToolsOnly;
        ApplyExplicitToolOnlyReleaseVersion(request, runModule, runPackages, runTools, runAppleApps);
        var appleTargetMatches = runAppleApps
            ? ResolveAppleTargetMatches(spec.AppleApps!, selectedTargets)
            : Array.Empty<string>();
        var toolTargetMatches = Array.Empty<string>();
        var runWorkspaceValidation = !explicitAppleAction &&
                                     !request.AppleOnly &&
                                     spec.WorkspaceValidation is not null &&
                                     !request.SkipWorkspaceValidation;
        DotNetPublishSpec? dotNetSpecForTools = null;
        string? dotNetSourcePathForTools = null;

        if (runTools)
        {
            if (UsesDotNetToolWorkflow(spec.Tools!))
            {
                ApplyDotNetPublishProfileOverride(spec.Tools!);
                var inlineMatches = ResolveOptionalDotNetToolTargetMatches(spec.Tools!.DotNetPublish, selectedTargets);
                var selectedTargetsAreAppleOnly = runAppleApps &&
                                                  selectedTargets.Length > 0 &&
                                                  appleTargetMatches.Length == selectedTargets.Length &&
                                                  inlineMatches.Length == 0;
                var externalConfigExists = DotNetToolsConfigExists(spec.Tools!, expectedLoadedConfigurationPath);
                var appleTargetsNeedDotNetDisambiguation = selectedTargetsAreAppleOnly &&
                                                           AppleTargetSelectionUsesNameOrScheme(spec.AppleApps!, selectedTargets);
                var shouldLoadDotNetSpec = selectedTargets.Length == 0 ||
                                           inlineMatches.Length > 0 ||
                                           !selectedTargetsAreAppleOnly ||
                                           externalConfigExists && appleTargetsNeedDotNetDisambiguation;
                if (shouldLoadDotNetSpec)
                {
                    var dotNetSource = _tools.LoadConfiguredDotNetToolsSpec(spec.Tools!, expectedLoadedConfigurationPath);
                    dotNetSpecForTools = dotNetSource.Spec;
                    dotNetSourcePathForTools = ResolveDotNetPlanningConfigurationPath(
                        dotNetSource.SourceConfigPath,
                        configPath,
                        spec.Tools!.DotNetPublish is not null,
                        request.GuardedDotNetConfigurationSourcePath);
                    toolTargetMatches = ResolveDotNetToolTargetMatches(dotNetSpecForTools, selectedTargets);
                }
                else
                {
                    toolTargetMatches = inlineMatches;
                }
            }
            else
            {
                toolTargetMatches = ResolveLegacyToolTargetMatches(spec.Tools!, selectedTargets);
            }
        }

        ValidateSelectedTargets(selectedTargets, toolTargetMatches, appleTargetMatches, runTools, runAppleApps);
        var hasTargetAwareSelection = selectedTargets.Length > 0 &&
                                      (toolTargetMatches.Length > 0 || appleTargetMatches.Length > 0);
        if (hasTargetAwareSelection)
        {
            runModule = false;
            runPackages = false;
        }
        else if (runModule &&
                 spec.Module!.IncludesPackages &&
                 (!request.PlanOnly && !request.ValidateOnly || request.ModuleOnly))
        {
            runPackages = false;
        }

        context.SelectedToolOutputs = selectedToolOutputs;
        context.SelectedTargets = selectedTargets;
        context.RunModule = runModule;
        context.RunPackages = runPackages;
        context.RunTools = runTools;
        context.RunAppleApps = runAppleApps;
        context.AppleTargetMatches = appleTargetMatches;
        context.ToolTargetMatches = toolTargetMatches;
        context.RunWorkspaceValidation = runWorkspaceValidation;
        context.DotNetSpecForTools = dotNetSpecForTools;
        context.DotNetSourcePathForTools = dotNetSourcePathForTools;
    }

    /// <summary>Resolves provenance, publication targets, configuration overrides and VirusTotal preflight for the selected lanes.</summary>
    private void ResolveReleasePublicationPreflight(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var configPath = context.ConfigPath;
        var configDirectory = context.ConfigDirectory;
        var explicitAppleAction = context.ExplicitAppleAction;
        var runModule = context.RunModule;
        var runPackages = context.RunPackages;
        var runTools = context.RunTools;
        var runAppleApps = context.RunAppleApps;
        var runWorkspaceValidation = context.RunWorkspaceValidation;
        var selectedTargets = context.SelectedTargets;
        var toolTargetMatches = context.ToolTargetMatches;
        var appleTargetMatches = context.AppleTargetMatches;
        var dotNetSpecForTools = context.DotNetSpecForTools;
        var selectedToolOutputs = context.SelectedToolOutputs;

        request.GeneratedProvenancePaths = ResolveGeneratedModuleProvenancePaths(
            spec.Module,
            configPath,
            request,
            runModule);
        if (request.GuardedReceiptPath is { } receiptPath)
            request.GeneratedProvenancePaths = request.GeneratedProvenancePaths.Append(receiptPath).ToArray();
        var publicReleaseModuleDirectory = ResolveAuthorizedPublicReleaseModuleDirectory(spec, request, configPath);
        var publishUnifiedGitHub = !explicitAppleAction &&
                                   ShouldPublishUnifiedGitHub(spec, request, runModule);

        if (publishUnifiedGitHub)
        {
            PowerForgeWingetReleaseOutputs.ValidateDraftWingetSubmission(spec, request);
            if (UsesStandaloneToolDraft(spec, request) && !request.PlanOnly && !request.ValidateOnly &&
                ReleaseGitHubPublisher.ResolveUnifiedGitHubConfiguration(spec, spec.GitHub!, configDirectory).Error is { } error)
                throw new InvalidOperationException(error.ErrorMessage);
        }

        if ((runPackages || runModule && spec.Module!.IncludesPackages && !request.ModuleOnly) &&
            spec.Packages?.Changelog is not null)
            throw CreateOuterReleaseChangelogError();

        ValidateVersionCoordinationConfiguration(spec, runModule);

        var willRunTools = runTools && ShouldRunSectionForTargets(selectedTargets, toolTargetMatches, runAppleApps, appleTargetMatches);
        var willRunAppleApps = runAppleApps && ShouldRunSectionForTargets(selectedTargets, appleTargetMatches, runTools, toolTargetMatches);
        if (willRunTools)
            PreflightSkipBuildMsiVersioning(dotNetSpecForTools, request, selectedTargets, toolTargetMatches, selectedToolOutputs);
        var hasNonAppleConfigurationConsumer = runWorkspaceValidation || runModule || runPackages || willRunTools;
        var configurationOverride = hasNonAppleConfigurationConsumer
            ? NormalizeConfiguration(request.Configuration)
            : null;
        var appleConfigurationOverride = NormalizeAppleConfiguration(request.Configuration);

        if (willRunTools)
            ApplyToolRequestOverrides(spec.Tools!, request, configurationOverride);

        var publishVirusTotalMonitor = VirusTotalReleaseMonitor.ShouldPublishVirusTotalMonitor(
            spec,
            request,
            explicitAppleAction,
            runModule,
            runPackages,
            willRunTools,
            publishUnifiedGitHub);
        var virusTotalApiKey = VirusTotalReleaseMonitor.ResolveVirusTotalApiKeyForExecution(
            spec.VirusTotal,
            configDirectory,
            planOrValidation: !publishVirusTotalMonitor);
        if (publishVirusTotalMonitor)
        {
            var virusTotalProject = VirusTotalReleaseMonitor.ResolveVirusTotalProjectName(
                spec,
                spec.VirusTotal!,
                configDirectory);
            using (VirusTotalReleaseMonitor.AcquireVirusTotalReceiptLock(spec.VirusTotal!, configDirectory))
                VirusTotalReleaseMonitor.EnsureVirusTotalReceiptWritable(spec.VirusTotal!, configDirectory, virusTotalProject);
        }
        var captureModuleArtifactProvenance =
            !request.PlanOnly && !request.ValidateOnly &&
            (VirusTotalReleaseMonitor.ShouldCaptureVirusTotalModuleArtifactProvenance(spec, request, runModule) ||
             runModule && (spec.Module?.IncludesPackages == true || publishUnifiedGitHub ||
                           !string.IsNullOrWhiteSpace(request.StageRoot ?? spec.Outputs?.Staging?.RootPath)));

        context.PublicReleaseModuleDirectory = publicReleaseModuleDirectory;
        context.PublishUnifiedGitHub = publishUnifiedGitHub;
        context.WillRunTools = willRunTools;
        context.WillRunAppleApps = willRunAppleApps;
        context.ConfigurationOverride = configurationOverride;
        context.AppleConfigurationOverride = appleConfigurationOverride;
        context.PublishVirusTotalMonitor = publishVirusTotalMonitor;
        context.VirusTotalApiKey = virusTotalApiKey;
        context.CaptureModuleArtifactProvenance = captureModuleArtifactProvenance;
    }
}
