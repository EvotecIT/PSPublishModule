using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Orchestrates package and tool release workflows from one unified configuration.
/// </summary>
internal sealed partial class PowerForgeReleaseService
{
    private static readonly Regex AnsiEscapeSequence = new(
        @"\x1B\[[0-?]*[ -/]*[@-~]",
        RegexOptions.Compiled);

    private const string DefaultDotNetTargetOutputTemplate =
        "Artifacts/DotNetPublish/{target}/{rid}/{framework}/{style}";

    private const string DefaultDotNetBundleOutputTemplate =
        "Artifacts/DotNetPublish/Bundles/{bundle}/{rid}/{framework}/{style}";

    private const string DefaultDotNetManifestJsonTemplate =
        "Artifacts/DotNetPublish/manifest.json";

    private const string DefaultDotNetManifestTextTemplate =
        "Artifacts/DotNetPublish/manifest.txt";

    private const string DefaultDotNetChecksumsTemplate =
        "Artifacts/DotNetPublish/SHA256SUMS.txt";

    private const string DefaultDotNetRunReportTemplate =
        "Artifacts/DotNetPublish/run-report.json";

    private const string DefaultDotNetRunReportMarkdownTemplate =
        "Artifacts/DotNetPublish/run-report.md";

    private const string DefaultMsiPrepareStagingPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/payload";

    private const string DefaultMsiPrepareManifestPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/prepare.manifest.json";

    private const string DefaultMsiHarvestPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/harvest.wxs";

    private const string DefaultStorePackageOutputTemplate =
        "Artifacts/DotNetPublish/Store/{storePackage}/{target}/{rid}/{framework}/{style}";

    private readonly ILogger _logger;
    private readonly Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> _executePackages;
    private readonly Func<PowerForgeToolReleaseSpec, string, PowerForgeReleaseRequest, PowerForgeToolReleasePlan> _planTools;
    private readonly Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, CancellationToken, PowerForgeToolReleaseResult> _runTools;
    private readonly Func<PowerForgeToolReleaseSpec, string, (DotNetPublishSpec Spec, string SourceConfigPath)> _loadDotNetToolsSpec;
    private readonly Func<DotNetPublishSpec, string, PowerForgeReleaseRequest, ISet<PowerForgeReleaseToolOutputKind>, DotNetPublishPlan> _planDotNetTools;
    private readonly Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, CancellationToken, DotNetPublishResult> _runDotNetTools;
    private readonly Func<PowerForgeReleaseValidationAction, PowerForgeReleaseValidationContext, string, CancellationToken, PowerForgeReleaseValidationResult> _runReleaseValidation;
    private readonly Func<GitHubReleasePublishRequest, CancellationToken, GitHubReleasePublishResult> _publishGitHubRelease;
    private readonly Func<string, string, IEnumerable<string>, CancellationToken, string[]>? _restorePublishedNuGetAssets;
    private readonly Func<string, string, string, IEnumerable<string>, CancellationToken, string[]>? _restorePublishedModuleAssets;
    private readonly Func<string, string, string, string, GitHubReleaseVersionOccupancy> _probeGitHubReleaseVersion;
    private readonly Func<PowerForgeWingetSubmissionPlan, PowerForgeWingetSubmissionResult> _submitWinget;
    private readonly AppleReleaseCoordinator _apple;
    private readonly VirusTotalReleaseMonitor _virusTotalMonitor;
    private readonly GuardedReleaseExecutor _guardedRelease;

    /// <summary>
    /// Creates a new unified release service.
    /// </summary>
    public PowerForgeReleaseService(ILogger logger, string? appleAppStateRoot = null)
        : this(logger, signAssemblies: null, validateAssemblySigning: null, appleAppStateRoot: appleAppStateRoot)
    {
    }

    /// <summary>
    /// Creates a new unified release service with optional package assembly signing callbacks.
    /// </summary>
    public PowerForgeReleaseService(
        ILogger logger,
        Action<DotNetReleaseBuildAssemblySigningRequest>? signAssemblies,
        Action<DotNetReleaseBuildAssemblySigningPreflightRequest>? validateAssemblySigning,
        string? appleAppStateRoot = null)
        : this(
            logger,
            (request, config, configPath) => new ProjectBuildHostService(logger, signAssemblies, validateAssemblySigning).Execute(request, config, configPath),
            (spec, configPath, request) => new PowerForgeToolReleaseService(logger).Plan(spec, configPath, request),
            plan => new PowerForgeToolReleaseService(logger).Run(plan),
            LoadDotNetToolsSpec,
            (spec, configPath, request, selectedOutputs) => PlanDotNetTools(logger, spec, configPath, request, selectedOutputs),
            plan => new DotNetPublishPipelineRunner(logger).Run(plan, progress: null),
            publishRequest => new GitHubReleasePublisher(logger).PublishRelease(publishRequest),
            plan => new WingetSubmissionService(logger).Run(plan),
            request => new AppleAppArchiveService().CreateArchiveAsync(request).GetAwaiter().GetResult(),
            request => new AppleAppArchiveService().UploadArchiveAsync(request).GetAwaiter().GetResult(),
            null,
            runToolsWithProgress: (plan, progress) =>
                new PowerForgeToolReleaseService(logger).Run(plan, progress),
            runToolsWithProgressAndCancellation: (plan, progress, cancellationToken) =>
                new PowerForgeToolReleaseService(logger).Run(plan, progress, cancellationToken),
            runDotNetToolsWithProgressAndCancellation: (plan, progress, cancellationToken) =>
                new DotNetPublishPipelineRunner(logger).Run(plan, progress, cancellationToken),
            publishGitHubReleaseWithCancellation: (publishRequest, cancellationToken) =>
                new GitHubReleasePublisher(logger).PublishRelease(publishRequest, cancellationToken),
            appleAppStateRoot: appleAppStateRoot)
    {
    }

    internal PowerForgeReleaseService(
        ILogger logger,
        Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> executePackages,
        Func<PowerForgeToolReleaseSpec, string, PowerForgeReleaseRequest, PowerForgeToolReleasePlan> planTools,
        Func<PowerForgeToolReleasePlan, PowerForgeToolReleaseResult> runTools,
        Func<GitHubReleasePublishRequest, GitHubReleasePublishResult> publishGitHubRelease,
        Func<string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedNuGetAssets = null,
        Func<string, string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedModuleAssets = null,
        string? appleAppStateRoot = null)
        : this(
            logger,
            executePackages,
            planTools,
            runTools,
            LoadDotNetToolsSpec,
            (spec, configPath, request, selectedOutputs) => PlanDotNetTools(logger, spec, configPath, request, selectedOutputs),
            plan => new DotNetPublishPipelineRunner(logger).Run(plan, progress: null),
            publishGitHubRelease,
            plan => new WingetSubmissionService(logger).Run(plan),
            request => new AppleAppArchiveService().CreateArchiveAsync(request).GetAwaiter().GetResult(),
            request => new AppleAppArchiveService().UploadArchiveAsync(request).GetAwaiter().GetResult(),
            null,
            restorePublishedNuGetAssets: restorePublishedNuGetAssets,
            restorePublishedModuleAssets: restorePublishedModuleAssets,
            appleAppStateRoot: appleAppStateRoot)
    {
    }

    internal PowerForgeReleaseService(
        ILogger logger,
        Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> executePackages,
        Func<PowerForgeToolReleaseSpec, string, PowerForgeReleaseRequest, PowerForgeToolReleasePlan> planTools,
        Func<PowerForgeToolReleasePlan, PowerForgeToolReleaseResult> runTools,
        Func<PowerForgeToolReleaseSpec, string, (DotNetPublishSpec Spec, string SourceConfigPath)> loadDotNetToolsSpec,
        Func<DotNetPublishSpec, string, PowerForgeReleaseRequest, ISet<PowerForgeReleaseToolOutputKind>, DotNetPublishPlan> planDotNetTools,
        Func<DotNetPublishPlan, DotNetPublishResult> runDotNetTools,
        Func<GitHubReleasePublishRequest, GitHubReleasePublishResult> publishGitHubRelease,
        Func<PowerForgeWingetSubmissionPlan, PowerForgeWingetSubmissionResult>? submitWinget = null,
        Func<AppleAppArchiveRequest, AppleAppArchiveResult>? archiveAppleApp = null,
        Func<AppleAppArchiveUploadRequest, AppleAppArchiveUploadResult>? uploadAppleApp = null,
        Func<AppStoreConnectReleasePreparationRequest, AppStoreConnectReleasePreparationResult>? prepareAppleDistribution = null,
        Func<AppStoreConnectTestFlightDistributionRequest, AppStoreConnectTestFlightDistributionResult>? distributeTestFlight = null,
        Func<AppStoreConnectBetaAppReviewSubmissionRequest, AppStoreConnectBetaAppReviewSubmissionResult>? submitTestFlightBetaReview = null,
        Func<AppStoreConnectReviewSubmissionRequest, AppStoreConnectReviewSubmissionResult>? submitAppleReview = null,
        Func<AppStoreConnectVersionReleaseRequest, AppStoreConnectVersionReleaseResult>? releaseAppleVersion = null,
        Func<AppStoreConnectReleaseStateRequest, AppStoreConnectReleaseStateResult>? getAppleReleaseState = null,
        Func<AppStoreConnectApiCredential, string, AppStoreConnectBuildUploadInfo?>? getAppleBuildUpload = null,
        Func<PowerForgeAppleAppReleaseTargetPlan, bool>? generateAppleProject = null,
        Action<TimeSpan>? delay = null,
        AppleReleaseArtifactService? appleArtifactService = null,
        AppleReleaseReceiptStore? appleReceiptStore = null,
        Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, PowerForgeToolReleaseResult>? runToolsWithProgress = null,
        Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, DotNetPublishResult>? runDotNetToolsWithProgress = null,
        Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, CancellationToken, DotNetPublishResult>? runDotNetToolsWithProgressAndCancellation = null,
        Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, CancellationToken, PowerForgeToolReleaseResult>? runToolsWithProgressAndCancellation = null,
        Func<ModuleBuildHostBuildRequest, CancellationToken, ModuleBuildHostExecutionResult>? executeModuleBuild = null,
        Func<GitHubReleasePublishRequest, CancellationToken, GitHubReleasePublishResult>? publishGitHubReleaseWithCancellation = null,
        Func<string, string, string, string, GitHubReleaseVersionOccupancy>? probeGitHubReleaseVersion = null,
        Func<AppStoreConnectApiCredential, string, ApplePlatform, long>? getHighestAppleBuildNumber = null,
        Func<AppStoreConnectApiCredential, string, ApplePlatform, PowerForgeAppleRemoteVersionInventory>? getAppleVersionInventory = null,
        Func<AppStoreConnectApiCredential, string, AppStoreConnectAppInfo[]>? findAppleApps = null,
        Func<AppleNotarizationRequest, AppleNotarizationResult>? notarizeAppleArtifact = null,
        Func<AppStoreConnectApiCredential, AppStoreConnectGovernanceSpec, AppStoreConnectGovernancePlan>? planAppleGovernance = null,
        Func<AppStoreConnectApiCredential, AppStoreConnectReleaseReadinessRequest, AppStoreConnectReleaseReadinessResult>? checkAppleReleaseReadiness = null,
        Func<string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedNuGetAssets = null,
        Func<string, string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedModuleAssets = null,
        Func<VirusTotalMonitorPublishRequest, CancellationToken, VirusTotalMonitorPublishResult>? publishVirusTotalMonitor = null,
        Func<PowerForgeReleaseValidationAction, PowerForgeReleaseValidationContext, string, CancellationToken, PowerForgeReleaseValidationResult>? runReleaseValidation = null,
        string? appleAppStateRoot = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _executePackages = executePackages ?? throw new ArgumentNullException(nameof(executePackages));
        _planTools = planTools ?? throw new ArgumentNullException(nameof(planTools));
        if (runTools is null)
            throw new ArgumentNullException(nameof(runTools));
        _runTools = runToolsWithProgressAndCancellation
            ?? (runToolsWithProgress is not null
                ? (plan, progress, _) => runToolsWithProgress(plan, progress)
                : (plan, _, _) => runTools(plan));
        _loadDotNetToolsSpec = loadDotNetToolsSpec ?? throw new ArgumentNullException(nameof(loadDotNetToolsSpec));
        _planDotNetTools = planDotNetTools ?? throw new ArgumentNullException(nameof(planDotNetTools));
        if (runDotNetTools is null)
            throw new ArgumentNullException(nameof(runDotNetTools));
        _runDotNetTools = runDotNetToolsWithProgressAndCancellation
            ?? (runDotNetToolsWithProgress is not null
                ? (plan, progress, _) => runDotNetToolsWithProgress(plan, progress)
                : (plan, _, _) => runDotNetTools(plan));
        if (publishGitHubRelease is null)
            throw new ArgumentNullException(nameof(publishGitHubRelease));
        _publishGitHubRelease = publishGitHubReleaseWithCancellation
            ?? ((publishRequest, _) => publishGitHubRelease(publishRequest));
        _restorePublishedNuGetAssets = restorePublishedNuGetAssets;
        _restorePublishedModuleAssets = restorePublishedModuleAssets;
        _probeGitHubReleaseVersion = probeGitHubReleaseVersion
            ?? GitHubReleaseVersionAvailabilityService.Probe;
        _submitWinget = submitWinget ?? (plan => new WingetSubmissionService(logger).Run(plan));
        _apple = new AppleReleaseCoordinator(
            archiveAppleApp,
            uploadAppleApp,
            prepareAppleDistribution,
            distributeTestFlight,
            submitTestFlightBetaReview,
            submitAppleReview,
            checkAppleReleaseReadiness,
            releaseAppleVersion,
            getAppleReleaseState,
            getAppleBuildUpload,
            getHighestAppleBuildNumber,
            getAppleVersionInventory,
            findAppleApps,
            planAppleGovernance,
            notarizeAppleArtifact,
            generateAppleProject,
            delay,
            appleAppStateRoot,
            appleArtifactService,
            appleReceiptStore);
        _executeModuleBuild = executeModuleBuild
            ?? ((moduleRequest, cancellationToken) => new ModuleBuildHostService(new PowerShellRunner(), _logger)
                .ExecuteBuildAsync(moduleRequest, cancellationToken)
                .GetAwaiter()
                .GetResult());
        _virusTotalMonitor = new VirusTotalReleaseMonitor(
            _logger,
            publishVirusTotalMonitor
            ?? ((publishRequest, cancellationToken) => new VirusTotalMonitorPublisher()
                .PublishAsync(publishRequest, cancellationToken)
                .GetAwaiter()
                .GetResult()));
        _runReleaseValidation = runReleaseValidation
            ?? ((action, context, configurationDirectory, cancellationToken) =>
                new PowerForgeReleaseValidationService(_logger).Run(
                    action,
                    context,
                    configurationDirectory,
                    cancellationToken));
        _guardedRelease = new GuardedReleaseExecutor(this, _logger, _executePackages);
    }

    /// <summary>Runs a version of the unified release bound to one exact Git checkout and writes its receipt.</summary>
    internal PowerForgeGuardedReleaseResult ExecuteGuarded(
        PowerForgeGuardedReleaseRequest operation,
        Func<PowerForgeModuleMetadataRequest, ModulePipelineResult>? prepareManifest = null)
        => _guardedRelease.ExecuteGuarded(operation, prepareManifest);

    internal object PrepareReleaseMetadata(string sourcePath, string? effectivePath, string version,
        Func<PowerForgeModuleMetadataRequest, ModulePipelineResult> prepareManifest)
        => _guardedRelease.PrepareReleaseMetadata(sourcePath, effectivePath, version, prepareManifest);

    /// <summary>Validates the local Apple release evidence for one configuration and source commit.</summary>
    internal AppleReleaseLocalEvidence ValidateLocalAppleEvidence(string configPath, string sourceCommit)
        => _apple.ValidateLocalAppleEvidence(configPath, sourceCommit);

    /// <summary>Validates the local Apple release evidence recorded for an already prepared plan.</summary>
    internal AppleReleaseLocalEvidence ValidateLocalAppleEvidence(PowerForgeAppleReleasePlan plan)
        => _apple.ValidateLocalAppleEvidence(plan);

    /// <summary>
    /// Executes the unified release workflow without the version commit step.
    /// </summary>
    private PowerForgeReleaseResult ExecuteRelease(PowerForgeReleaseSpec spec, PowerForgeReleaseRequest request)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (request.AppleResolveTargetIdentities && (!request.ValidateOnly || !request.AppleSummaryOnly))
        {
            throw new InvalidOperationException(
                "Apple target identity resolution requires an explicit validation-only summary run.");
        }

        using var temporaryReleaseDirectory = new TemporaryReleaseDirectory(_logger);
        request.CancellationToken.ThrowIfCancellationRequested();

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
            IsVerifiedGitHubRecoveryRequested(configuredGitHub))
        {
            ValidateVerifiedGitHubRecoveryConfiguration(configuredGitHub);
        }
        var registryPublishingSkippedForVerifiedGitHubRecovery =
            ApplyVerifiedGitHubRecoveryPublishingOverrides(spec, request);
        AppleReleaseCoordinator.ApplyAppleAction(spec.AppleApps, request);
        var explicitAppleAction = request.AppleAction != PowerForgeAppleReleaseAction.Configured;
        var configDirectory = Path.GetDirectoryName(configPath) ?? Directory.GetCurrentDirectory();
        ValidateReleaseValidationConfiguration(spec.Validation, spec.Outputs, request, configDirectory);
        VirusTotalReleaseMonitor.ValidateVirusTotalConfiguration(spec.VirusTotal);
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
                    var dotNetSource = _loadDotNetToolsSpec(spec.Tools!, expectedLoadedConfigurationPath);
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
            PowerForgeWingetReleaseOutputs.ValidateDraftWingetSubmission(spec, request);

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

        if (!runModule && !runPackages && !runTools && !runAppleApps && !runWorkspaceValidation)
        {
            return new PowerForgeReleaseResult
            {
                Success = false,
                ConfigPath = configPath,
                ErrorMessage = "Release config does not enable any selected WorkspaceValidation, Module, Packages, Tools, or AppleApps sections."
            };
        }

        var result = new PowerForgeReleaseResult
        {
            Success = true,
            ConfigPath = configPath,
            RegistryPublishingSkippedForVerifiedGitHubRecovery =
                registryPublishingSkippedForVerifiedGitHubRecovery
        };

        result.PublishesFromSelectedLanes = PublishesFromSelectedLanes(
            spec, request, runModule, runPackages, willRunTools, publishUnifiedGitHub);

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
            var toolPlan = WithRequestTargets(request, targets, () => _planTools(spec.Tools!, configPath, request));
            if (IsStandalonePowerForgeToolSelected(toolPlan))
            {
                string? verified = VerifySharedReleaseSourceCommit(toolPlan.ProjectRoot, configuredCommit,
                    expectedLoadedConfigurationPath, publicReleaseModuleDirectory, request.GuardedReceiptPath, _logger);
                BindToolReleaseSourceGuard(request, toolPlan.ProjectRoot, verified);
            }
        }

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
                    return result;
                }
            }
        }

        var coordinateModuleAndPackageVersions = ShouldCoordinateModuleAndPackageVersions(spec, runModule, runPackages);
        ModuleBuildHostBuildRequest? deferredModulePublishRequest = null;
        IReadOnlyDictionary<string, ModuleArtifactSnapshot>? moduleArtifactBaseline = null;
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
                return result;
            }

            request.ResolvedReleaseVersion = coordination.Version;
            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Versioning,
                $"Shared version {request.ResolvedReleaseVersion}");
        }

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
            var plan = WithRequestTargets(request, legacyTargets, () => _planTools(spec.Tools!, configPath, request));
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
            result.ModulePlan = module.Plan;
            result.ModuleAssets = module.ArtifactPaths;
            if (captureModuleArtifactProvenance)
                moduleArtifactBaseline = CaptureModuleArtifactBaseline(result.ModuleAssets, result.ModulePlan);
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
                deferredModulePublishRequest = module.Request;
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
                    return result;
                }

                if (result.ModulePlan is not null && moduleResult.ArtefactOutputs.Length > 0)
                    result.ModulePlan.ArtefactOutputs = moduleResult.ArtefactOutputs;

                var resolvedVersionEvidence = result.ModuleAssets;
                if (captureModuleArtifactProvenance)
                {
                    result.ModuleProducedAssets = ResolveProducedModuleArtifacts(
                        result.ModuleAssets,
                        moduleArtifactBaseline,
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

                if (deferredModulePublishRequest is not null && result.ModulePlan is not null)
                {
                    deferredModulePublishRequest.ModuleVersion = result.ModulePlan.ModuleVersion;
                    deferredModulePublishRequest.PreReleaseTag = result.ModulePlan.PreReleaseTag;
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

        ValidatePostBuildSourceState(request);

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
                deferPublishing: HasAfterStagingValidation(spec, result));
            result.Packages = packages;
            if (!packages.Success)
            {
                request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Packages, packages.ErrorMessage);
                result.Success = false;
                result.ErrorMessage = packages.ErrorMessage ?? "Package release workflow failed.";
                return result;
            }
            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Packages,
                string.IsNullOrWhiteSpace(ResolveSharedReleaseVersion(spec, result))
                    ? "Package lane complete"
                    : $"Version {ResolveSharedReleaseVersion(spec, result)}");
        }

        var sharedReleaseVersion = request.ResolvedReleaseVersion ?? ResolveSharedReleaseVersion(spec, result);
        request.ResolvedReleaseVersion ??= sharedReleaseVersion;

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
                        () => _planDotNetTools(dotNetSpecForTools, dotNetSourcePathForTools, request, selectedToolOutputs));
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
                        var dotNetTools = _runDotNetTools(dotNetPlan, toolProgress, request.CancellationToken);
                        request.CancellationToken.ThrowIfCancellationRequested();
                        FilterDotNetToolResult(dotNetTools, selectedToolOutputs);
                        result.DotNetTools = dotNetTools;
                        if (!dotNetTools.Succeeded)
                        {
                            request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Tools, dotNetTools.ErrorMessage);
                            result.Success = false;
                            result.ErrorMessage = dotNetTools.ErrorMessage ?? "DotNet tool release workflow failed.";
                            return result;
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
                        () => _planTools(spec.Tools!, configPath, request));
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
                        var tools = _runTools(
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
                            return result;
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
                deferPublishing: HasAfterStagingValidation(spec, result));
            result.Packages = packages;
            if (!packages.Success)
            {
                request.Progress?.PhaseFailed(PowerForgeReleaseProgressPhase.Packages, packages.ErrorMessage);
                result.Success = false;
                result.ErrorMessage = packages.ErrorMessage ?? "Package release workflow failed.";
                return result;
            }

            request.Progress?.PhaseCompleted(
                PowerForgeReleaseProgressPhase.Packages,
                $"Version {request.ResolvedReleaseVersion}");
        }
        var deferConfiguredAppleMutation = applePlan is not null &&
                                           !request.PlanOnly &&
                                           !request.ValidateOnly &&
                                           !request.CheckpointAppleApps &&
                                           !explicitAppleAction &&
                                           HasAfterStagingValidation(spec, result) &&
                                           AppleReleaseCoordinator.HasConfiguredAppleRemoteMutation(applePlan);
        PowerForgeAppleAppReleaseResult[]? deferredAppleCheckpointResults = null;
        string? deferredApplePlanSha256 = null;
        var deferredAppleCheckpointStarted = false;
        if (deferConfiguredAppleMutation && applePlan!.Archive)
        {
            deferredAppleCheckpointStarted = true;
            if (!_apple.BeginDeferredAppleArchiveCheckpoint(applePlan, request, result))
                return result;

            deferredAppleCheckpointResults = result.AppleApps;
            deferredApplePlanSha256 = result.AppleReceipt?.PlanSha256 ?? throw new InvalidOperationException(
                "The deferred Apple archive checkpoint did not produce an exact approved plan SHA-256.");
        }
        if (applePlan is not null &&
            !request.PlanOnly &&
            !request.ValidateOnly &&
            (!request.CheckpointAppleApps || applePlan.Archive) &&
            !deferConfiguredAppleMutation &&
            !_apple.ExecuteAppleReleasePlan(
                applePlan,
                request,
                result,
                checkpointAppleApps: request.CheckpointAppleApps || deferConfiguredAppleMutation))
        {
            return result;
        }

        if (!request.PlanOnly && !request.ValidateOnly && !explicitAppleAction)
        {
            ValidatePostBuildSourceState(request);
            PopulateReleaseOutputs(spec, request, configDirectory, result, sharedReleaseVersion, nativeArchives);
            result.ToolGitHubReleasePlans = PowerForgeWingetReleaseOutputs.BuildToolGitHubReleasePlans(spec, result);
            GenerateWingetOutputs(spec, request, configDirectory, result);
            PowerForgeWingetReleaseOutputs.IncludeWingetOutputsInReleaseAssets(result);
            PowerForgeReleaseManifestWriter.RewriteReleaseSummaryFiles(result);
            if (!request.DeferAfterStagingValidation &&
                !ExecuteAfterStagingValidations(
                    spec,
                    request,
                    configDirectory,
                    result,
                    sharedReleaseVersion,
                    moduleSelected: runModule,
                    packagesSelected: runPackages || result.ModulePlan?.IncludesProjectPackages == true,
                    toolsSelected: willRunTools,
                    includePublishOnly: result.PublishesFromSelectedLanes))
            {
                if (deferredAppleCheckpointStarted)
                {
                    request.Progress?.PhaseFailed(
                        PowerForgeReleaseProgressPhase.AppleApps,
                        "Remote Apple mutation was blocked because staged-release validation failed.");
                }
                return result;
            }
        }

        if (deferConfiguredAppleMutation)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.AppleApps) ||
                !_apple.ExecuteAppleReleasePlan(
                    applePlan!,
                    request,
                    result,
                    checkpointAppleApps: false,
                    expectedPlanSha256: deferredApplePlanSha256,
                    checkpointResults: deferredAppleCheckpointResults,
                    startProgress: !deferredAppleCheckpointStarted))
            {
                return result;
            }
        }

        if (runPackages && HasAfterStagingValidation(spec, result) && !request.PlanOnly && !request.ValidateOnly)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.Packages) ||
                !PublishValidatedPackageCheckpoint(spec, request, configPath, result))
            {
                return result;
            }
        }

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
                return result;
            }

            if (result.ModulePackagePlans.Length == 0)
            {
                result.Success = false;
                result.ErrorMessage =
                    "Deferred publication of module-owned packages requires Module.ConfigPath so PowerForge can publish the exact validated package checkpoint without rebuilding it.";
                return result;
            }

            request.Progress?.PhaseStarted(
                PowerForgeReleaseProgressPhase.Packages,
                result.ModulePackagePlans.Length,
                "Publishing validated module-owned NuGet packages");
            try
            {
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
                            ValidateReleaseValidationIntegrity(result, request.CancellationToken);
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
                return result;
            }
        }

        if (deferredModulePublishRequest is not null &&
            !request.PlanOnly &&
            !request.ValidateOnly)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.Module))
            {
                return result;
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
                return result;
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
            return result;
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
                    return result;
                }

                ValidatePostBuildSourceState(request);
                request.Progress?.PhaseStarted(
                    PowerForgeReleaseProgressPhase.GitHub,
                    result.ReleaseAssets.Length,
                    $"Uploading {result.ReleaseAssets.Length} release asset(s)");
                var unifiedGitHubRelease = PublishUnifiedGitHubRelease(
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
                    return result;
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
                return result;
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
                    return result;
                }

                ValidatePostBuildSourceState(request);
                if (!_virusTotalMonitor.TryPublishVirusTotalMonitor(spec, request, configDirectory, result, sharedReleaseVersion, virusTotalApiKey))
                    return result;
            }
        }

        return result;
    }

    private static ReleasePreflightException CreateOuterReleaseChangelogError()
        => new("The outer release manifest cannot finalize Packages.Changelog.",
            "Configure Changelog in the synchronized Build-Module publish pipeline or in a standalone project.build.json.");

    private static void ApplyExplicitToolOnlyReleaseVersion(
        PowerForgeReleaseRequest request,
        bool runModule,
        bool runPackages,
        bool runTools,
        bool runAppleApps)
    {
        if (string.IsNullOrWhiteSpace(request.ReleaseVersion))
            return;

        if (!request.ToolsOnly || !runTools || runModule || runPackages || runAppleApps)
        {
            throw new InvalidOperationException(
                "ReleaseVersion is supported only for an explicitly tool-only release. Use ToolsOnly to keep module, package, and Apple lanes out of the publication.");
        }

        var version = request.ReleaseVersion!.Trim();
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant))
            throw new ArgumentException("ReleaseVersion must use exact x.y.z format.", nameof(request));

        request.ResolvedReleaseVersion = version;
    }

    internal static PowerForgeReleaseSpec LoadConfiguration(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            throw new ArgumentException("ConfigPath is required.", nameof(configPath));

        var fullPath = Path.GetFullPath(configPath.Trim().Trim('"'));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Unified release config was not found: {fullPath}", fullPath);

        var bytes = File.ReadAllBytes(fullPath);
        string content;
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            content = reader.ReadToEnd();

        var spec = LoadConfigurationContent(content, fullPath);
        spec.LoadedConfigurationPath = fullPath;
        spec.LoadedConfigurationSha256 = ComputeConfigurationSha256(bytes);
        return spec;
    }

    internal static PowerForgeReleaseSpec LoadConfigurationContent(string content, string sourcePath)
    {
        if (content is null)
            throw new ArgumentNullException(nameof(content));
        PowerForgeReleaseConfigurationSecretValidator.ValidateJson(content);
        var spec = JsonSerializer.Deserialize<PowerForgeReleaseSpec>(content, PowerForgeJson.ConfigRead);
        return spec ?? throw new InvalidOperationException($"Unable to deserialize unified release config: {sourcePath}");
    }

    internal static string ComputeConfigurationSha256(byte[] bytes)
    {
        using var algorithm = SHA256.Create();
        return BitConverter.ToString(algorithm.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }

    private PowerForgeReleaseResult PublishBuiltReleaseOutputsCore(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        PowerForgeReleaseResult builtResult)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (builtResult is null)
            throw new ArgumentNullException(nameof(builtResult));
        if (string.IsNullOrWhiteSpace(request.ConfigPath))
            throw new ArgumentException("ConfigPath is required.", nameof(request));

        request.CancellationToken.ThrowIfCancellationRequested();

        var configPath = Path.GetFullPath(request.ConfigPath.Trim().Trim('"'));
        if (File.Exists(configPath))
            PowerForgeReleaseConfigurationSecretValidator.ValidateJson(File.ReadAllText(configPath));
        if (!string.IsNullOrWhiteSpace(request.EffectiveConfigurationPath))
        {
            string effectiveConfigurationPath = Path.GetFullPath(
                request.EffectiveConfigurationPath!.Trim().Trim('"'));
            if (!AppleReleaseCoordinator.AppleReleasePathsEqual(effectiveConfigurationPath, configPath))
            {
                PowerForgeReleaseConfigurationSecretValidator.ValidateJson(
                    File.ReadAllText(effectiveConfigurationPath));
            }
        }
        var configDirectory = Path.GetDirectoryName(configPath) ?? Directory.GetCurrentDirectory();
        if (spec.Packages?.Changelog is not null && (builtResult.Packages is not null ||
            spec.Module?.IncludesPackages == true && builtResult.Module is not null && !request.ModuleOnly))
            throw CreateOuterReleaseChangelogError();
        if (ShouldPublishUnifiedGitHub(spec, request,
                spec.Module is not null && !request.PackagesOnly && !request.ToolsOnly))
            PowerForgeWingetReleaseOutputs.ValidateDraftWingetSubmission(spec, request);
        BindBuiltDotNetSourceCommit(
            spec, builtResult, request.EffectiveConfigurationPath ?? configPath,
            ResolveAuthorizedPublicReleaseModuleDirectory(spec, request, configPath), request.GuardedReceiptPath);
        var publishVirusTotalMonitor = VirusTotalReleaseMonitor.ShouldPublishVirusTotalMonitorFromCheckpoint(
            spec,
            builtResult,
            request.ModulePublisherActive);
        var virusTotalApiKey = VirusTotalReleaseMonitor.PrepareVirusTotalPublishPreflight(
            spec,
            configPath,
            builtResult,
            request.ModulePublisherActive);
        var sharedReleaseVersion = request.ResolvedReleaseVersion ?? ResolveSharedReleaseVersion(spec, builtResult);

        if (!ValidateBuiltReleaseOutputs(spec, request, builtResult, configDirectory, sharedReleaseVersion))
            return builtResult;

        if (spec.AppleApps is not null)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    builtResult,
                    PowerForgeReleaseProgressPhase.AppleApps))
            {
                return builtResult;
            }
            request.CancellationToken.ThrowIfCancellationRequested();
            var appleResult = Execute(
                spec,
                new PowerForgeReleaseRequest {
                    ConfigPath = configPath,
                    AppleOnly = true,
                    AppleAction = request.AppleAction,
                    AppleMarketingVersion = request.AppleMarketingVersion,
                    AppleSourceCommit = request.AppleSourceCommit,
                    RequireImmutableAppleSourceSnapshot =
                        request.RequireImmutableAppleSourceSnapshot ||
                        !string.IsNullOrWhiteSpace(request.AppleSourceCommit),
                    AppleExpectedPlanSha256 = request.AppleExpectedPlanSha256,
                    AppleExpectedArchiveSha256ByTarget = new Dictionary<string, string>(
                        request.AppleExpectedArchiveSha256ByTarget,
                        StringComparer.OrdinalIgnoreCase),
                    AppleActionConfirmed = request.AppleActionConfirmed,
                    AppleAdoptExistingBuild = request.AppleAdoptExistingBuild,
                    AppleShipTestFlightTargets = request.AppleShipTestFlightTargets.ToArray(),
                    AppleShipAppStoreTargets = request.AppleShipAppStoreTargets.ToArray(),
                    AppleShipReuseRemoteScreenshots = request.AppleShipReuseRemoteScreenshots,
                    AppleShipSubmitBetaReview = request.AppleShipSubmitBetaReview,
                    AppleResume = request.AppleResume,
                    AppleWaitForProcessing = request.AppleWaitForProcessing,
                    AppleProcessingTimeoutSeconds = request.AppleProcessingTimeoutSeconds,
                    ApplePollIntervalSeconds = request.ApplePollIntervalSeconds,
                    Configuration = request.Configuration,
                    ModuleRunMode = ConfigurationGateMode.Publish,
                    PublishProjectGitHub = false,
                    PublishToolGitHub = false,
                    SubmitWinget = false,
                    DeferAfterStagingValidation = true,
                    ResolvedReleaseVersion = sharedReleaseVersion,
                    CancellationToken = request.CancellationToken
                });
            builtResult.AppleAppPlan = appleResult.AppleAppPlan;
            builtResult.AppleApps = appleResult.AppleApps;
            builtResult.AppleReceipt = appleResult.AppleReceipt;
            if (!appleResult.Success)
            {
                builtResult.Success = false;
                builtResult.ErrorMessage = appleResult.ErrorMessage ?? "Apple application release failed.";
                return builtResult;
            }
        }

        if (spec.Tools is not null && (request.PublishToolGitHub ?? spec.Tools.GitHub.Publish))
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    builtResult,
                    PowerForgeReleaseProgressPhase.Tools))
            {
                return builtResult;
            }
            ValidatePostBuildSourceState(request);
            request.CancellationToken.ThrowIfCancellationRequested();
            if (builtResult.DotNetToolPlan is not null && builtResult.DotNetTools is not null)
            {
                builtResult.ToolGitHubReleases = PublishDotNetToolGitHubReleases(
                    spec,
                    configDirectory,
                    builtResult.DotNetToolPlan,
                    builtResult.DotNetTools,
                    sharedReleaseVersion,
                    ResolveBuiltToolSourceCommit(builtResult),
                    request);
            }
            else if (builtResult.Tools is not null)
            {
                builtResult.ToolGitHubReleases = PublishLegacyToolGitHubReleases(
                    spec,
                    configDirectory,
                    builtResult.Tools,
                    builtResult.ToolSourceCommitSha,
                    request.CancellationToken);
            }

            var toolFailure = builtResult.ToolGitHubReleases.FirstOrDefault(static release => !release.Success);
            if (toolFailure is not null)
            {
                builtResult.Success = false;
                builtResult.ErrorMessage = toolFailure.ErrorMessage ?? "Tool GitHub release publishing failed.";
                return builtResult;
            }
        }

        var moduleSelected = spec.Module is not null && !request.PackagesOnly && !request.ToolsOnly;
        if (ShouldPublishUnifiedGitHub(spec, request, moduleSelected))
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    builtResult,
                    PowerForgeReleaseProgressPhase.GitHub))
            {
                return builtResult;
            }
            ValidatePostBuildSourceState(request);
            request.CancellationToken.ThrowIfCancellationRequested();
            var unified = PublishUnifiedGitHubRelease(
                spec,
                configDirectory,
                builtResult,
                sharedReleaseVersion,
                request);
            builtResult.UnifiedGitHubRelease = unified;
            if (!unified.Success)
            {
                builtResult.Success = false;
                builtResult.ErrorMessage = unified.ErrorMessage ?? "Unified GitHub release publishing failed.";
                return builtResult;
            }
        }

        if (!ValidateReleaseValidationIntegrityBeforePublication(
                request,
                builtResult,
                PowerForgeReleaseProgressPhase.Tools))
        {
            return builtResult;
        }
        ValidatePostBuildSourceState(request);
        request.CancellationToken.ThrowIfCancellationRequested();
        SubmitWingetOutputs(spec, request, configDirectory, builtResult);
        request.CancellationToken.ThrowIfCancellationRequested();
        if (!builtResult.Success)
            return builtResult;

        if (publishVirusTotalMonitor)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    builtResult,
                    PowerForgeReleaseProgressPhase.VirusTotal))
            {
                return builtResult;
            }
            ValidatePostBuildSourceState(request);
            if (!_virusTotalMonitor.TryPublishVirusTotalMonitor(
                    spec,
                    request,
                    configDirectory,
                    builtResult,
                    sharedReleaseVersion,
                    virusTotalApiKey))
            {
                return builtResult;
            }
        }

        builtResult.Success = true;
        builtResult.ErrorMessage = null;
        return builtResult;
    }

    private static TResult WithRequestTargets<TResult>(PowerForgeReleaseRequest request, string[] targets, Func<TResult> action)
    {
        var originalTargets = request.Targets;
        request.Targets = targets;
        try
        {
            return action();
        }
        finally
        {
            request.Targets = originalTargets;
        }
    }

    private static bool ShouldRunSectionForTargets(
        string[] selectedTargets,
        string[] sectionTargetMatches,
        bool hasOtherTargetSection,
        string[] otherSectionTargetMatches)
    {
        if (selectedTargets.Length == 0 || sectionTargetMatches.Length > 0)
            return true;

        return !hasOtherTargetSection || otherSectionTargetMatches.Length == 0;
    }

    private static string[] GetSectionSelectedTargets(
        string[] selectedTargets,
        string[] sectionTargetMatches,
        bool hasOtherTargetSection,
        string[] otherSectionTargetMatches)
    {
        if (selectedTargets.Length == 0)
            return Array.Empty<string>();

        if (sectionTargetMatches.Length > 0)
            return sectionTargetMatches;

        return hasOtherTargetSection && otherSectionTargetMatches.Length > 0
            ? Array.Empty<string>()
            : selectedTargets;
    }

    private static string[] ResolveLegacyToolTargetMatches(PowerForgeToolReleaseSpec tools, string[] selectedTargets)
    {
        if (selectedTargets.Length == 0)
            return Array.Empty<string>();

        return selectedTargets
            .Where(selected => (tools.Targets ?? Array.Empty<PowerForgeToolReleaseTarget>())
                .Any(target => string.Equals(target.Name?.Trim(), selected, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    private static string[] ResolveDotNetToolTargetMatches(DotNetPublishSpec spec, string[] selectedTargets)
    {
        if (selectedTargets.Length == 0)
            return Array.Empty<string>();

        var activeTargets = ResolveDotNetProfileTargetNames(spec);
        return selectedTargets
            .Where(selected => activeTargets.Contains(selected))
            .ToArray();
    }

    private static string[] ResolveOptionalDotNetToolTargetMatches(DotNetPublishSpec? spec, string[] selectedTargets)
    {
        return spec is null ? Array.Empty<string>() : ResolveDotNetToolTargetMatches(spec, selectedTargets);
    }

    private static HashSet<string> ResolveDotNetProfileTargetNames(DotNetPublishSpec spec)
    {
        var targetNames = (spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            .Where(target => target is not null && !string.IsNullOrWhiteSpace(target.Name))
            .Select(target => target.Name!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var profiles = (spec.Profiles ?? Array.Empty<DotNetPublishProfile>())
            .Where(profile => profile is not null && !string.IsNullOrWhiteSpace(profile.Name))
            .ToArray();
        if (profiles.Length == 0)
            return targetNames;

        var profileName = !string.IsNullOrWhiteSpace(spec.Profile)
            ? spec.Profile!.Trim()
            : profiles.FirstOrDefault(profile => profile.Default)?.Name;
        if (string.IsNullOrWhiteSpace(profileName))
            return targetNames;

        var profile = profiles.FirstOrDefault(profile => profile.Name!.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        var profileTargets = profile?.Targets ?? Array.Empty<string>();
        if (profile is null || profileTargets.Length == 0)
            return targetNames;

        return profileTargets
            .Where(target => !string.IsNullOrWhiteSpace(target))
            .Select(target => target.Trim())
            .Where(targetNames.Contains)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string[] ResolveAppleTargetMatches(PowerForgeAppleReleaseOptions options, string[] selectedTargets)
    {
        if (selectedTargets.Length == 0)
            return Array.Empty<string>();

        var apps = (options.Apps ?? Array.Empty<AppleAppConfiguration>())
            .Where(app => app.Enabled)
            .ToArray();

        return selectedTargets
            .Where(selected => apps.Any(app => AppleReleaseCoordinator.AppleAppMatchesTarget(app, selected)))
            .ToArray();
    }

    private static bool AppleTargetSelectionUsesNameOrScheme(PowerForgeAppleReleaseOptions options, string[] selectedTargets)
    {
        if (selectedTargets.Length == 0)
            return false;

        var apps = (options.Apps ?? Array.Empty<AppleAppConfiguration>())
            .Where(app => app.Enabled)
            .ToArray();

        return selectedTargets.Any(selected =>
            apps.Any(app => AppleReleaseCoordinator.AppleAppNameOrSchemeMatchesTarget(app, selected)));
    }

    private static void ValidateSelectedTargets(
        string[] selectedTargets,
        string[] toolTargetMatches,
        string[] appleTargetMatches,
        bool runTools,
        bool runAppleApps)
    {
        if ((!runTools && !runAppleApps) || selectedTargets.Length == 0)
            return;

        var knownTargets = toolTargetMatches
            .Concat(appleTargetMatches)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = selectedTargets
            .Where(selected => !knownTargets.Contains(selected))
            .ToArray();
        if (missing.Length > 0)
            throw new ArgumentException($"Unknown release target(s): {string.Join(", ", missing)}", nameof(PowerForgeReleaseRequest.Targets));
    }

    private static (WorkspaceValidationService Service, WorkspaceValidationSpec Spec, string ConfigPath, WorkspaceValidationRequest Request, WorkspaceValidationPlan Plan) PrepareWorkspaceValidation(
        PowerForgeWorkspaceValidationOptions options,
        string releaseConfigPath,
        PowerForgeReleaseRequest request,
        string? configurationOverride)
    {
        var (spec, workspaceConfigPath) = LoadWorkspaceValidationSpec(options, releaseConfigPath, request);
        var service = new WorkspaceValidationService();
        var workspaceRequest = new WorkspaceValidationRequest
        {
            ProfileName = request.WorkspaceProfile ?? options.Profile ?? "default",
            Configuration = configurationOverride ?? "Release",
            TestimoXRoot = request.WorkspaceTestimoXRoot,
            EnabledFeatures = (request.WorkspaceEnableFeatures?.Length > 0 ? request.WorkspaceEnableFeatures : options.EnableFeatures) ?? Array.Empty<string>(),
            DisabledFeatures = (request.WorkspaceDisableFeatures?.Length > 0 ? request.WorkspaceDisableFeatures : options.DisableFeatures) ?? Array.Empty<string>(),
            CaptureOutput = false,
            CaptureError = false
        };

        var plan = service.Plan(spec, workspaceConfigPath, workspaceRequest);
        return (service, spec, workspaceConfigPath, workspaceRequest, plan);
    }

    private static (
        ModuleBuildHostBuildRequest Request,
        PowerForgeModuleReleasePlanSummary Plan,
        string[] ArtifactPaths,
        ModulePipelineConfigurationContext? ConfigurationContext) PrepareModuleRelease(
        PowerForgeModuleReleaseOptions options,
        string releaseConfigPath,
        PowerForgeReleaseRequest request,
        string? configurationOverride,
        bool packagePublishingRequested,
        bool publishUnifiedGitHub)
    {
        var configDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var repositoryRoot = Path.GetFullPath(Path.IsPathRooted(options.RepositoryRoot)
            ? options.RepositoryRoot!
            : Path.Combine(configDirectory, string.IsNullOrWhiteSpace(options.RepositoryRoot) ? "." : options.RepositoryRoot!));
        var hasConfigPath = !string.IsNullOrWhiteSpace(options.ConfigPath);
        var hasScriptPath = !string.IsNullOrWhiteSpace(options.ScriptPath);
        if (hasConfigPath && hasScriptPath)
            throw new InvalidOperationException("Module.ConfigPath and Module.ScriptPath are mutually exclusive.");

        var configPath = hasConfigPath
            ? Path.GetFullPath(Path.IsPathRooted(options.ConfigPath)
                ? options.ConfigPath!
                : Path.Combine(repositoryRoot, options.ConfigPath!))
            : null;
        var scriptPath = hasConfigPath
            ? null
            : Path.GetFullPath(Path.IsPathRooted(options.ScriptPath)
                ? options.ScriptPath!
                : Path.Combine(repositoryRoot, string.IsNullOrWhiteSpace(options.ScriptPath) ? Path.Combine("Module", "Build", "Build-Module.ps1") : options.ScriptPath!));
        var effectiveConfiguration = configurationOverride ?? "Release";
        // JSON-backed module builds need an explicit modern host selection. Legacy
        // script entry points historically left Framework unset so they could run
        // under Windows PowerShell or older compatible PowerShell Core hosts.
        var effectiveModuleFramework = request.ModuleFramework
            ?? options.Framework
            ?? (hasConfigPath ? "auto" : null);
        var moduleImportFramework = string.Equals(effectiveModuleFramework, "auto", StringComparison.OrdinalIgnoreCase)
            ? "net8.0"
            : effectiveModuleFramework ?? "net8.0";
        var requestedModulePath = request.ModuleHostPath ?? options.ModulePath;
        var configuredModulePath = ExpandModulePath(requestedModulePath, effectiveConfiguration, moduleImportFramework);
        var modulePath = string.IsNullOrWhiteSpace(requestedModulePath)
            ? "PSPublishModule"
            : Path.IsPathRooted(configuredModulePath)
                ? configuredModulePath
                : Path.Combine(repositoryRoot, configuredModulePath);
        var manifestPath = string.IsNullOrWhiteSpace(options.ManifestPath)
            ? null
            : Path.GetFullPath(Path.IsPathRooted(options.ManifestPath)
                ? options.ManifestPath!
                : Path.Combine(repositoryRoot, options.ManifestPath!));

        if (configPath is not null && !File.Exists(configPath))
            throw new FileNotFoundException($"Module build config was not found: {configPath}", configPath);
        var moduleConfig = configPath is null
            ? null
            : new ModulePipelineConfigurationService().Load(configPath, request.GuardedModuleConfigurationHash);
        if (moduleConfig is not null)
        {
            request.SourceRootPaths = request.SourceRootPaths
                .Concat(new[] { moduleConfig.ProjectRoot })
                .Distinct(Path.DirectorySeparatorChar == '\\'
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
                .ToArray();
        }
        if (scriptPath is not null && !File.Exists(scriptPath))
            throw new FileNotFoundException($"Module build script was not found: {scriptPath}", scriptPath);
        if (!request.PlanOnly &&
            !request.ValidateOnly &&
            !string.IsNullOrWhiteSpace(requestedModulePath) &&
            !File.Exists(modulePath))
            throw new FileNotFoundException($"Configured module assembly was not found: {modulePath}", modulePath);
        if (!string.IsNullOrWhiteSpace(manifestPath) && !File.Exists(manifestPath))
            throw new FileNotFoundException($"Module manifest was not found: {manifestPath}", manifestPath);

        var artifactPaths = (options.ArtifactPaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => PathTokenProtection.GetFullPath(repositoryRoot, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var timeoutSeconds = request.ModuleTimeoutSeconds ?? options.TimeoutSeconds;
        if (timeoutSeconds <= 0)
            throw new InvalidOperationException("Module TimeoutSeconds must be greater than zero.");
        var includeProjectPackages = options.IncludesPackages && !request.ModuleOnly;
        var noDotnetBuildOverride = request.ModuleNoDotnetBuild ?? options.NoDotnetBuild;
        var signModuleOverride = request.ModuleSignModule ?? options.SignModule;
        var moduleName = string.IsNullOrWhiteSpace(options.ModuleName)
            ? moduleConfig?.Spec.Build.Name
            : options.ModuleName;

        var releaseCheckpoint = HasPostBuildSourceStateGuard(request);
        var includeModulePublishing = request.ModuleIncludePublishing ?? true;
        var moduleRunMode = ResolveModuleRunMode(options, request, packagePublishingRequested);
        // Verified GitHub recovery still needs module archives when Gallery publishing is skipped.
        if (publishUnifiedGitHub && releaseCheckpoint && !includeModulePublishing && moduleRunMode == ConfigurationGateMode.Publish)
            moduleRunMode = ConfigurationGateMode.Build;

        var buildRequest = new ModuleBuildHostBuildRequest
        {
            RepositoryRoot = repositoryRoot,
            ConfigPath = configPath,
            ExpectedConfigurationHash = request.GuardedModuleConfigurationHash,
            ScriptPath = scriptPath,
            ModulePath = modulePath,
            Configuration = configurationOverride,
            Framework = effectiveModuleFramework,
            RunMode = moduleRunMode,
            PowerForgeReleaseStage = true,
            ReleaseCheckpoint = releaseCheckpoint,
            UnifiedGitHubRelease = publishUnifiedGitHub,
            NoDotnetBuild = noDotnetBuildOverride ?? false,
            NoDotnetBuildWasSpecified = noDotnetBuildOverride.HasValue,
            ModuleVersion = string.IsNullOrWhiteSpace(request.ResolvedReleaseVersion)
                ? request.ModuleVersion ?? options.ModuleVersion ?? moduleConfig?.Spec.Build.Version
                : PackageVersionUtility.GetNumericVersion(request.ResolvedReleaseVersion!),
            PreReleaseTag = string.IsNullOrWhiteSpace(request.ResolvedReleaseVersion)
                ? request.ModulePreReleaseTag ?? options.PreReleaseTag
                : PackageVersionUtility.GetPrereleaseVersion(request.ResolvedReleaseVersion!) ?? string.Empty,
            StagingPath = request.ModuleStagingPath,
            NoSign = request.ModuleNoSign ?? options.NoSign ?? false,
            SkipInstall = request.ModuleSkipInstall ?? false,
            SignModule = signModuleOverride ?? false,
            SignModuleWasSpecified = signModuleOverride.HasValue,
            IncludeProjectPackages = includeProjectPackages,
            IncludeModulePublishing = includeModulePublishing,
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
            CertificateThumbprint = request.ModuleCertificateThumbprint,
            SignIncludeBinaries = request.ModuleSignIncludeBinaries,
            SignIncludeInternals = request.ModuleSignIncludeInternals,
            SignIncludeExe = request.ModuleSignIncludeExe,
            DiagnosticsBaselinePath = request.ModuleDiagnosticsBaselinePath,
            GenerateDiagnosticsBaseline = request.ModuleGenerateDiagnosticsBaseline,
            UpdateDiagnosticsBaseline = request.ModuleUpdateDiagnosticsBaseline,
            FailOnNewDiagnostics = request.ModuleFailOnNewDiagnostics,
            FailOnDiagnosticsSeverity = request.ModuleFailOnDiagnosticsSeverity
        };
        buildRequest.Progress = request.Progress as IPowerForgeReleaseProgressReporterV2;

        var plan = new PowerForgeModuleReleasePlanSummary
        {
            ModuleName = moduleName,
            RepositoryRoot = repositoryRoot,
            ConfigPath = configPath,
            ScriptPath = scriptPath,
            ModulePath = modulePath,
            ManifestPath = manifestPath,
            Configuration = buildRequest.Configuration,
            Framework = buildRequest.Framework,
            RunMode = buildRequest.RunMode ?? ConfigurationGateMode.Build,
            IncludesPackages = options.IncludesPackages,
            IncludesProjectPackages = includeProjectPackages,
            TimeoutSeconds = timeoutSeconds,
            NoDotnetBuild = buildRequest.NoDotnetBuild,
            ModuleVersion = buildRequest.ModuleVersion,
            PreReleaseTag = NullIfEmpty(buildRequest.PreReleaseTag ?? string.Empty),
            StagingPath = buildRequest.StagingPath,
            PackedModuleRoots = ResolvePackedModuleRoots(
                moduleConfig,
                moduleName,
                buildRequest.ModuleVersion,
                buildRequest.PreReleaseTag),
            ArtefactOutputs = ResolveModuleArtefactOutputs(
                moduleConfig,
                moduleName,
                buildRequest.ModuleVersion ?? moduleConfig?.Spec.Build.Version,
                buildRequest.PreReleaseTag),
            DeferredPublicationInputPaths = ResolveDeferredModulePublicationInputPaths(moduleConfig),
            NoSign = buildRequest.NoSign,
            SkipInstall = buildRequest.SkipInstall,
            SignModule = buildRequest.SignModule,
            PowerForgeReleaseStage = buildRequest.PowerForgeReleaseStage,
            UnifiedGitHubRelease = buildRequest.UnifiedGitHubRelease,
            ArtifactPaths = artifactPaths
        };

        return (buildRequest, plan, artifactPaths, moduleConfig);
    }

    private static string ExpandModulePath(string? path, string configuration, string framework)
        => string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : ReplaceModulePathToken(
                ReplaceModulePathToken(path!, "{Configuration}", configuration),
                "{Framework}",
                framework);

    private static string ReplaceModulePathToken(string path, string token, string value)
        => System.Text.RegularExpressions.Regex.Replace(
            path,
            System.Text.RegularExpressions.Regex.Escape(token),
            _ => value,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    internal static string[] ExpandModuleArtifactPaths(
        IEnumerable<string>? artifactPaths,
        string? moduleName,
        string? moduleVersion,
        string? preReleaseTag)
    {
        if (string.IsNullOrWhiteSpace(moduleName) ||
            string.IsNullOrWhiteSpace(NormalizeReleaseVersion(moduleVersion)))
        {
            return (artifactPaths ?? Array.Empty<string>()).ToArray();
        }

        return (artifactPaths ?? Array.Empty<string>())
            .Select(path => ModulePathTokenFormatter.ReplacePathTokens(
                path,
                moduleName!,
                moduleVersion!,
                preReleaseTag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static ConfigurationGateMode ResolveModuleRunMode(
        PowerForgeModuleReleaseOptions options,
        PowerForgeReleaseRequest request,
        bool packagePublishingRequested)
    {
        if (request.ModuleRunMode.HasValue)
            return request.ModuleRunMode.Value;

        return options.IncludesPackages && packagePublishingRequested
            ? ConfigurationGateMode.Publish
            : ConfigurationGateMode.Build;
    }

    internal static string[] NormalizeStrings(IEnumerable<string>? values)
        => (values ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static (WorkspaceValidationSpec Spec, string ConfigPath) LoadWorkspaceValidationSpec(
        PowerForgeWorkspaceValidationOptions options,
        string releaseConfigPath,
        PowerForgeReleaseRequest request)
    {
        var configDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var configuredPath = request.WorkspaceConfigPath ?? options.ConfigPath;
        if (string.IsNullOrWhiteSpace(configuredPath))
            throw new InvalidOperationException("WorkspaceValidation.ConfigPath is required when the unified release workflow enables workspace validation.");

        var fullPath = ResolveOutputPath(configDirectory, configuredPath!);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Workspace validation config not found: {fullPath}", fullPath);

        var json = File.ReadAllText(fullPath);
        var spec = JsonSerializer.Deserialize<WorkspaceValidationSpec>(json, PowerForgeJson.ConfigRead);
        if (spec is null)
            throw new InvalidOperationException($"Unable to deserialize workspace validation config: {fullPath}");

        return (spec, fullPath);
    }

    internal static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string? ResolveSharedReleaseVersion(PowerForgeReleaseSpec spec, PowerForgeReleaseResult result)
    {
        var release = result.Packages?.Result.Release;
        if (release is null)
            return null;

        var primaryProject = string.IsNullOrWhiteSpace(spec.Packages?.GitHubPrimaryProject)
            ? null
            : spec.Packages!.GitHubPrimaryProject!.Trim();
        if (!string.IsNullOrWhiteSpace(primaryProject))
        {
            if (release.ResolvedVersionsByProject.TryGetValue(primaryProject!, out var primaryVersion)
                && !string.IsNullOrWhiteSpace(primaryVersion))
            {
                return primaryVersion;
            }
        }

        if (!string.IsNullOrWhiteSpace(release.ResolvedVersion))
            return release.ResolvedVersion;

        var distinctVersions = release.ResolvedVersionsByProject.Values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return distinctVersions.Length == 1 ? distinctVersions[0] : null;
    }

    private static string? ResolveAppleSharedReleaseVersion(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        PowerForgeReleaseResult result)
    {
        var sharedReleaseVersion = ResolveSharedReleaseVersion(spec, result);
        if (!string.IsNullOrWhiteSpace(sharedReleaseVersion))
            return sharedReleaseVersion;

        var moduleVersion = result.ModulePlan?.ModuleVersion
            ?? request.ModuleVersion
            ?? spec.Module?.ModuleVersion;
        return string.IsNullOrWhiteSpace(moduleVersion) ? null : moduleVersion;
    }

    private static Dictionary<string, string> BuildSharedReleaseVersionProperties(
        string sharedReleaseVersion,
        string? sourceCommit)
    {
        var trimmedSourceCommit = sourceCommit?.Trim();
        var exactSourceCommit = !string.IsNullOrWhiteSpace(trimmedSourceCommit) &&
                                Regex.IsMatch(trimmedSourceCommit!, "^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant)
            ? trimmedSourceCommit!.ToLowerInvariant()
            : null;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Version"] = sharedReleaseVersion,
            ["PackageVersion"] = sharedReleaseVersion,
            ["InformationalVersion"] = exactSourceCommit is null
                ? sharedReleaseVersion
                : sharedReleaseVersion + "+" + exactSourceCommit
        };
        if (exactSourceCommit is not null)
            properties["IncludeSourceRevisionInInformationalVersion"] = "false";

        var numericVersion = NormalizeSharedReleaseAssemblyVersion(sharedReleaseVersion);
        if (!string.IsNullOrWhiteSpace(numericVersion))
        {
            properties["VersionPrefix"] = numericVersion!;
            properties["AssemblyVersion"] = numericVersion!;
            properties["FileVersion"] = numericVersion!;
        }

        return properties;
    }

    private static string? NormalizeSharedReleaseAssemblyVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;

        var core = version.Trim();
        var separatorIndex = core.IndexOfAny(new[] { '-', '+' });
        if (separatorIndex >= 0)
            core = core.Substring(0, separatorIndex);

        if (string.IsNullOrWhiteSpace(core))
            return null;

        var segments = core.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment.Trim())
            .ToArray();
        if (segments.Length == 0 || segments.Length > 4)
            return null;

        if (segments.Any(segment => !int.TryParse(segment, out _)))
            return null;

        return string.Join(".", segments);
    }

    private void PopulateReleaseOutputs(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        string configDirectory,
        PowerForgeReleaseResult result,
        string? sharedReleaseVersion,
        IReadOnlyCollection<PowerForgeReleaseAssetEntry> nativeArchives)
    {
        var standaloneToolsSelected = ResolveSelectedToolOutputs(request).Contains(PowerForgeReleaseToolOutputKind.Tool);
        var nativeRuntimes = new HashSet<string?>(nativeArchives.Select(archive => archive.Runtime), StringComparer.OrdinalIgnoreCase);
        var producedAssetEntries = PowerForgeReleaseManifestWriter.CollectReleaseAssetEntries(result, result.DotNetToolPlan, sharedReleaseVersion)
            .Where(entry => !IsStandalonePowerForgeArchive(entry) || !nativeRuntimes.Contains(entry.Runtime))
            .Concat(nativeArchives)
            .GroupBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        var additionalAssetPaths = ResolveAdditionalReleaseAssetPaths(
            spec,
            request,
            configDirectory,
            result,
            sharedReleaseVersion,
            producedAssetEntries,
            standaloneToolsSelected);
        var assetEntries = producedAssetEntries.Concat(additionalAssetPaths.Select(path => new PowerForgeReleaseAssetEntry
            {
                Path = path,
                Category = PowerForgeReleaseAssetCategory.Metadata,
                Source = "ReleaseOutputs"
            }))
            .GroupBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

        var outputs = new PowerForgeReleaseOutputsOptions
        {
            ManifestJsonPath = request.ManifestJsonPath ?? spec.Outputs?.ManifestJsonPath,
            ChecksumsPath = request.SkipReleaseChecksums ? null : request.ChecksumsPath ?? spec.Outputs?.ChecksumsPath,
            Staging = spec.Outputs?.Staging
        };
        var stageRootTemplate = request.StageRoot ?? outputs.Staging?.RootPath;
        if (!string.IsNullOrWhiteSpace(request.StageRoot))
        {
            if (string.IsNullOrWhiteSpace(request.ManifestJsonPath))
                outputs.ManifestJsonPath = Path.Combine(request.StageRoot!, "release-manifest.json");
            if (!request.SkipReleaseChecksums && string.IsNullOrWhiteSpace(request.ChecksumsPath))
                outputs.ChecksumsPath = Path.Combine(request.StageRoot!, "SHA256SUMS.txt");
        }
        else if (!string.IsNullOrWhiteSpace(stageRootTemplate))
        {
            if (string.IsNullOrWhiteSpace(outputs.ManifestJsonPath))
                outputs.ManifestJsonPath = Path.Combine(stageRootTemplate!, "release-manifest.json");
            if (!request.SkipReleaseChecksums && string.IsNullOrWhiteSpace(outputs.ChecksumsPath))
                outputs.ChecksumsPath = Path.Combine(stageRootTemplate!, "SHA256SUMS.txt");
        }

        if (string.IsNullOrWhiteSpace(outputs.ManifestJsonPath)
            && string.IsNullOrWhiteSpace(outputs.ChecksumsPath)
            && string.IsNullOrWhiteSpace(stageRootTemplate))
        {
            result.ReleaseAssetEntries = assetEntries;
            result.ReleaseAssets = assetEntries
                .Select(entry => entry.Path)
                .ToArray();
            return;
        }

        var manifestPathTemplate = outputs.ManifestJsonPath;
        var checksumsPathTemplate = outputs.ChecksumsPath;
        if (!string.IsNullOrWhiteSpace(request.OutputRoot))
        {
            if (!string.IsNullOrWhiteSpace(manifestPathTemplate))
                manifestPathTemplate = CombineOutputRoot(request.OutputRoot!, manifestPathTemplate!);
            if (!string.IsNullOrWhiteSpace(checksumsPathTemplate))
                checksumsPathTemplate = CombineOutputRoot(request.OutputRoot!, checksumsPathTemplate!);
        }

        var manifestPath = string.IsNullOrWhiteSpace(manifestPathTemplate)
            ? null
            : ResolveOutputPath(configDirectory, manifestPathTemplate!);
        var checksumsPath = string.IsNullOrWhiteSpace(checksumsPathTemplate)
            ? null
            : ResolveOutputPath(configDirectory, checksumsPathTemplate!);

        if (!string.IsNullOrWhiteSpace(stageRootTemplate))
        {
            var stageRoot = ResolveOutputPath(configDirectory, stageRootTemplate!);
            assetEntries = PowerForgeReleaseManifestWriter.StageReleaseAssets(
                assetEntries,
                stageRoot,
                outputs.Staging,
                manifestPath,
                checksumsPath).ToArray();
        }
        else
        {
            PowerForgeReleaseManifestWriter.ValidateReleaseOutputDestinations(assetEntries, manifestPath, checksumsPath);
        }

        result.ReleaseAssetEntries = assetEntries;
        result.ReleaseAssets = assetEntries
            .Select(entry => entry.StagedPath ?? entry.Path)
            .ToArray();

        if (!string.IsNullOrWhiteSpace(manifestPath))
        {
            result.ReleaseManifestPath = manifestPath!;
            PowerForgeReleaseManifestWriter.WriteReleaseManifest(result, manifestPath!);
        }

        if (!string.IsNullOrWhiteSpace(checksumsPath))
        {
            result.ReleaseChecksumsPath = checksumsPath!;
            PowerForgeReleaseManifestWriter.WriteReleaseChecksums(result, checksumsPath!);
        }
        string[] writtenFiles = assetEntries.Where(static entry => entry.StagedPath is not null).Select(static entry => entry.StagedPath!)
            .Concat(new[] { result.ReleaseManifestPath ?? string.Empty, result.ReleaseChecksumsPath ?? string.Empty }).ToArray();
        IncludeReleaseOutputsInSourceGuard(request, configDirectory, writtenFiles, writtenFiles);
    }

    internal static bool ShouldPublishUnifiedGitHub(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        bool moduleSelected)
    {
        if (request.ModuleRunMode.HasValue &&
            request.ModuleRunMode.Value != ConfigurationGateMode.Publish)
        {
            return false;
        }

        if (request.ToolsOnly)
            return false;

        if (request.PackagesOnly && request.PublishProjectGitHub == true)
            return false;

        if (moduleSelected && spec.Module is not null)
        {
            var packagePublishingRequested =
                !request.ModuleOnly &&
                ((request.PublishNuget ?? spec.Packages?.PublishNuget) == true ||
                 (request.PublishProjectGitHub ?? spec.Packages?.PublishGitHub) == true);
            if (ResolveModuleRunMode(spec.Module!, request, packagePublishingRequested) != ConfigurationGateMode.Publish)
                return false;
        }

        return spec.GitHub is not null && (request.PublishProjectGitHub ?? spec.GitHub.Publish);
    }

    private static string? ResolveConfiguredStageRoot(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        string configDirectory)
    {
        var stageRootTemplate = request.StageRoot ?? spec.Outputs?.Staging?.RootPath;
        if (string.IsNullOrWhiteSpace(stageRootTemplate))
            return null;

        return ResolveOutputPath(configDirectory, stageRootTemplate!);
    }

    private void GenerateWingetOutputs(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        string configDirectory,
        PowerForgeReleaseResult result)
    {
        var winget = spec.Winget;
        if (winget is null || !winget.Enabled || winget.Packages.Length == 0)
            return;

        var stageRoot = ResolveConfiguredStageRoot(spec, request, configDirectory);
        var outputPath = PowerForgeWingetReleaseOutputs.ResolveWingetOutputPath(winget, configDirectory, stageRoot);
        Directory.CreateDirectory(outputPath);

        var manifestPaths = new List<string>();
        var manifestArtifacts = new List<PowerForgeWingetManifestArtifact>();
        var packageIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in winget.Packages)
        {
            if (string.IsNullOrWhiteSpace(package.PackageIdentifier))
                throw new InvalidOperationException("Winget package PackageIdentifier is required.");
            if (!PowerForgeWingetReleaseOutputs.IsValidWingetPackageIdentifier(package.PackageIdentifier))
                throw new InvalidOperationException($"Winget package identifier '{package.PackageIdentifier}' cannot be used as a manifest directory name.");
            if (!packageIdentifiers.Add(package.PackageIdentifier))
                throw new InvalidOperationException($"Winget manifest already written for '{package.PackageIdentifier}'. PackageIdentifier values must be unique within a release config.");
            if (string.IsNullOrWhiteSpace(package.Publisher))
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' is missing Publisher.");
            if (string.IsNullOrWhiteSpace(package.PackageName))
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' is missing PackageName.");
            if (string.IsNullOrWhiteSpace(package.License))
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' is missing License.");
            if (string.IsNullOrWhiteSpace(package.ShortDescription))
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' is missing ShortDescription.");

            var installerEntries = package.Installers
                .Select(installer => PowerForgeWingetReleaseOutputs.ResolveWingetInstallerEntry(
                    installer,
                    winget,
                    package,
                    result.ReleaseAssetEntries,
                    result.ToolGitHubReleases.Concat(result.ToolGitHubReleasePlans).ToArray()))
                .ToArray();
            if (installerEntries.Length == 0)
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' did not resolve any installers.");

            var packageVersion = PowerForgeWingetReleaseOutputs.ResolveWingetPackageVersion(package, installerEntries);
            var packageLocale = string.IsNullOrWhiteSpace(package.PackageLocale) ? (winget.PackageLocale ?? "en-US") : package.PackageLocale!;
            if (!PowerForgeWingetReleaseOutputs.IsSafeWingetManifestPathSegment(packageVersion!)
                || !Regex.IsMatch(packageLocale, @"^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant))
                throw new InvalidOperationException($"Winget package '{package.PackageIdentifier}' has a version or locale that cannot be used as a manifest path.");

            var manifestDirectory = Path.Combine(outputPath, package.PackageIdentifier, packageVersion!);
            var manifestPath = Path.Combine(manifestDirectory, $"{package.PackageIdentifier}.installer.yaml");
            if (Directory.Exists(manifestDirectory))
                throw new InvalidOperationException($"Winget manifest already written for '{package.PackageIdentifier}'. PackageIdentifier values must be unique within a release config.");
            Directory.CreateDirectory(manifestDirectory);
            var manifestVersionPath = Path.Combine(manifestDirectory, $"{package.PackageIdentifier}.yaml");
            var manifestLocalePath = Path.Combine(manifestDirectory, $"{package.PackageIdentifier}.locale.{packageLocale}.yaml");
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(manifestPath, WingetManifestWriter.Build(winget, package, packageVersion!, installerEntries), utf8);
            File.WriteAllText(manifestVersionPath, WingetManifestWriter.BuildVersion(winget, package, packageVersion!), utf8);
            File.WriteAllText(manifestLocalePath, WingetManifestWriter.BuildDefaultLocale(winget, package, packageVersion!), utf8);
            manifestPaths.AddRange(new[] { manifestPath, manifestVersionPath, manifestLocalePath });
            manifestArtifacts.Add(new PowerForgeWingetManifestArtifact
            {
                PackageIdentifier = package.PackageIdentifier,
                PackageVersion = packageVersion!,
                ManifestPath = manifestPath,
                ManifestDirectory = manifestDirectory,
                InstallerUrls = installerEntries
                    .Select(entry => entry.InstallerUrl)
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            });
        }

        result.WingetManifestPaths = manifestPaths.ToArray();
        result.WingetManifests = manifestArtifacts.ToArray();
    }

    private void SubmitWingetOutputs(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request,
        string configDirectory,
        PowerForgeReleaseResult result)
    {
        var winget = spec.Winget;
        if (winget is null)
        {
            if (request.SubmitWinget == true)
                throw new InvalidOperationException("Winget submission was requested, but the release config does not define a Winget section.");
            return;
        }

        var service = new WingetSubmissionService(_logger);
        var plan = service.Plan(winget, result.WingetManifests, configDirectory, request);
        result.WingetSubmissionPlan = plan;
        if (!plan.Enabled)
            return;

        var submission = _submitWinget(plan);
        result.WingetSubmission = submission;
        if (!submission.Succeeded)
        {
            result.Success = false;
            result.ErrorMessage = submission.ErrorMessage ?? "Winget submission failed.";
        }
    }

    private PowerForgeUnifiedGitHubReleaseResult PublishUnifiedGitHubRelease(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        PowerForgeReleaseResult result,
        string? sharedReleaseVersion,
        PowerForgeReleaseRequest request)
    {
        var cancellationToken = request.CancellationToken;
        var gitHub = spec.GitHub ?? throw new InvalidOperationException("Unified GitHub release options were not configured.");
        var recoveryConfigurationError = IsVerifiedGitHubRecoveryRequested(gitHub)
            ? GetVerifiedGitHubRecoveryConfigurationError(gitHub)
            : null;
        if (recoveryConfigurationError is not null)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = recoveryConfigurationError
            };
        }
        var version = ResolveUnifiedReleaseVersion(gitHub, result, sharedReleaseVersion);
        if (string.IsNullOrWhiteSpace(version))
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Unable to resolve a shared release version for unified GitHub publishing."
            };
        }

        var resolved = ResolveUnifiedGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return resolved.Error;

        var recoveryError = RestorePublishedNuGetAssetsForGitHubRecovery(
            spec,
            gitHub,
            result,
            resolved.Owner ?? string.Empty,
            resolved.Repository ?? string.Empty,
            version!,
            cancellationToken,
            out var recoveredPublishedNuGetAssets,
            out var recoveredPublishedPackageReleaseZips);
        if (recoveryError is not null)
            return recoveryError;

        recoveryError = RestorePublishedModuleAssetsForGitHubRecovery(
            gitHub,
            result,
            resolved.Owner ?? string.Empty,
            resolved.Repository ?? string.Empty,
            version!,
            cancellationToken,
            out var recoveredPublishedModuleAssets);
        if (recoveryError is not null)
            return recoveryError;
        if (recoveredPublishedNuGetAssets.Length > 0 ||
            recoveredPublishedPackageReleaseZips.Length > 0 ||
            recoveredPublishedModuleAssets.Length > 0)
        {
            try
            {
                var restoredPaths = recoveredPublishedNuGetAssets.Concat(recoveredPublishedPackageReleaseZips)
                    .Concat(recoveredPublishedModuleAssets);
                if (!ValidateRecoveredGitHubAssets(spec, request, result, configDirectory, sharedReleaseVersion, restoredPaths))
                {
                    return new PowerForgeUnifiedGitHubReleaseResult { Success = false, ErrorMessage = result.ErrorMessage };
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                return new PowerForgeUnifiedGitHubReleaseResult { Success = false, ErrorMessage = exception.Message };
            }
        }

        var expectedAssets = result.ReleaseAssets
            .Concat(new[]
            {
                result.ReleaseManifestPath,
                result.ReleaseChecksumsPath
            })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => path!)
            .ToArray();
        var missingAssets = expectedAssets
            .Where(static path => !File.Exists(path))
            .ToArray();
        if (missingAssets.Length > 0)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "Checkpointed unified GitHub release assets are missing: " +
                               string.Join(", ", missingAssets)
            };
        }

        var duplicateAssetNames = expectedAssets
            .GroupBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .ToArray();
        if (duplicateAssetNames.Length > 0)
        {
            var collisions = duplicateAssetNames
                .Select(group => $"{group.Key}: {string.Join(", ", group)}");
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "Unified GitHub release assets must have unique file names: " +
                               string.Join("; ", collisions)
            };
        }

        var assets = expectedAssets;
        if (assets.Length == 0)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "No staged release assets were available for unified GitHub publishing."
            };
        }

        var tagTemplate = string.IsNullOrWhiteSpace(gitHub.TagTemplate)
            ? "v{Version}"
            : gitHub.TagTemplate!;
        var releaseNameTemplate = string.IsNullOrWhiteSpace(gitHub.ReleaseNameTemplate)
            ? "{Repository} {Version}"
            : gitHub.ReleaseNameTemplate!;
        var tagName = ApplyUnifiedGitHubTemplate(tagTemplate, resolved.Repository!, version!);
        var releaseName = ApplyUnifiedGitHubTemplate(releaseNameTemplate, resolved.Repository!, version!);

        try
        {
            if (string.Equals(gitHub.Commitish, "HEAD", StringComparison.Ordinal))
                throw new InvalidOperationException("GitHub.Commitish HEAD requires a verified DotNet publish source checkout before publishing.");
            var commitish = ResolveBuiltReleaseCommitish(gitHub, result);
            var publishResult = _publishGitHubRelease(
                new GitHubReleasePublishRequest
                {
                    Owner = resolved.Owner!,
                    Repository = resolved.Repository!,
                    Token = resolved.Token!,
                    TagName = tagName,
                    ReleaseName = releaseName,
                    Commitish = commitish,
                    ExpectedTagCommitSha = GitObjectId.IsFull(commitish) ? commitish : null,
                    GenerateReleaseNotes = gitHub.GenerateReleaseNotes,
                    IsDraft = gitHub.IsDraft,
                    IsPreRelease = gitHub.IsPreRelease,
                    ReuseExistingReleaseOnConflict = gitHub.ReuseExistingRelease,
                    RequireExpectedExistingRelease = gitHub.RequireExpectedExistingRelease,
                    ExpectedExistingReleaseId = gitHub.ExpectedExistingReleaseId,
                    RequirePublishedStableRelease = gitHub.RequirePublishedStableRelease,
                    ReplaceExistingAssets = gitHub.ReuseExistingRelease && gitHub.ReplaceExistingAssets,
                    AssetFilePaths = assets,
                    Progress = request.Progress is IPowerForgeReleaseProgressReporterV2 detailedProgress
                        ? new GitHubReleaseProgressAdapter(detailedProgress)
                        : null
                },
                cancellationToken);

            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner!,
                Repository = resolved.Repository!,
                Version = version!,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = publishResult.Succeeded,
                ReleaseUrl = publishResult.HtmlUrl,
                ReusedExistingRelease = publishResult.ReusedExistingRelease,
                ErrorMessage = publishResult.Succeeded ? null : "Unified GitHub release publish failed.",
                SkippedExistingAssets = publishResult.SkippedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                ReplacedExistingAssets = publishResult.ReplacedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                UploadedAssets = publishResult.UploadedAssets?.ToArray() ?? Array.Empty<string>(),
                RecoveredPublishedNuGetAssets = recoveredPublishedNuGetAssets,
                RecoveredPublishedPackageReleaseZips = recoveredPublishedPackageReleaseZips,
                RecoveredPublishedModuleAssets = recoveredPublishedModuleAssets
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    private PowerForgeToolGitHubReleaseResult[] PublishLegacyToolGitHubReleases(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        PowerForgeToolReleaseResult result,
        string? sourceCommit,
        CancellationToken cancellationToken)
    {
        var gitHub = spec.Tools?.GitHub ?? new PowerForgeToolReleaseGitHubOptions();
        var resolved = ResolveGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return new[] { resolved.Error };

        var artefactGroups = result.Artefacts
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ZipPath))
            .GroupBy(entry => (Target: entry.Target, Version: entry.Version))
            .ToArray();

        if (artefactGroups.Length == 0)
        {
            return new[]
            {
                new PowerForgeToolGitHubReleaseResult
                {
                    Success = false,
                    ErrorMessage = "Tool GitHub publishing requires zip assets, but no ZipPath values were produced."
                }
            };
        }

        var results = new List<PowerForgeToolGitHubReleaseResult>();
        foreach (var group in artefactGroups)
        {
            var assets = group
                .Select(entry => entry.ZipPath!)
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (assets.Length == 0)
            {
                results.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = group.Key.Target,
                    Version = group.Key.Version,
                    Success = false,
                    ErrorMessage = $"No zip assets found on disk for tool target '{group.Key.Target}'."
                });
                continue;
            }

            results.Add(PublishGitHubRelease(
                resolved.Owner!,
                resolved.Repository!,
                resolved.Token!,
                gitHub,
                group.Key.Target,
                group.Key.Version,
                assets,
                ResolveToolReleaseCommitish(spec, sourceCommit),
                cancellationToken));
        }

        return results.ToArray();
    }

    private PowerForgeToolGitHubReleaseResult[] PublishDotNetToolGitHubReleases(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        DotNetPublishPlan plan,
        DotNetPublishResult result,
        string? sharedReleaseVersion,
        string? sourceCommit,
        PowerForgeReleaseRequest request)
    {
        CancellationToken cancellationToken = request.CancellationToken;
        var gitHub = spec.Tools?.GitHub ?? new PowerForgeToolReleaseGitHubOptions();
        var resolved = ResolveGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return new[] { resolved.Error };

        var globalAssets = new[]
        {
            result.ManifestJsonPath,
            result.ManifestTextPath,
            result.RunReportPath,
            result.RunReportMarkdownPath
        };

        var releases = new List<PowerForgeToolGitHubReleaseResult>();
        foreach (var target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            var version = ResolveDotNetTargetVersion(target.Name, plan, sharedReleaseVersion);
            if (string.IsNullOrWhiteSpace(version))
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Success = false,
                    ErrorMessage = $"Unable to resolve version for DotNet publish target '{target.Name}'."
                });
                continue;
            }

            var assets = new List<string>();
            if (!TryBuildDotNetGitHubRunnableAssets(
                    plan,
                    target,
                    result,
                    out List<string> runnableAssets,
                    out string checksumDirectory,
                    out string safeTarget,
                    out string? artefactError))
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Version = version ?? string.Empty,
                    Success = false,
                    ErrorMessage = artefactError ?? $"No runnable release artifact was produced for DotNet publish target '{target.Name}'."
                });
                continue;
            }
            assets.AddRange(runnableAssets);

            assets.AddRange(
                globalAssets
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Select(path => path!));

            string[] configurationAssets = GetDotNetGitHubConfigurationAssets(
                plan, Path.Combine(checksumDirectory, safeTarget + ".configuration-assets")).ToArray();
            assets.AddRange(configurationAssets);

            var uniqueAssets = assets
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (uniqueAssets.Length == 0)
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Version = version ?? string.Empty,
                    Success = false,
                    ErrorMessage = $"No GitHub-uploadable assets were produced for DotNet publish target '{target.Name}'."
                });
                continue;
            }

            string releaseChecksumsPath = ModulePublisher.WriteGitHubChecksumCatalog(
                Path.Combine(checksumDirectory, safeTarget + ".SHA256SUMS.txt"),
                uniqueAssets);
            string[] releaseAssets = uniqueAssets
                .Concat(new[] { releaseChecksumsPath })
                .ToArray();
            IncludeReleaseOutputsInSourceGuard(request, plan.ProjectRoot,
                configurationAssets.Append(releaseChecksumsPath), configurationAssets.Append(releaseChecksumsPath));
            ValidatePostBuildSourceState(request);

            releases.Add(PublishGitHubRelease(
                resolved.Owner!,
                resolved.Repository!,
                resolved.Token!,
                gitHub,
                target.Name,
                version!,
                releaseAssets,
                ResolveToolReleaseCommitish(spec, sourceCommit),
                cancellationToken));
        }

        return releases.ToArray();
    }

    private PowerForgeToolGitHubReleaseResult PublishGitHubRelease(
        string owner,
        string repository,
        string token,
        PowerForgeToolReleaseGitHubOptions gitHub,
        string target,
        string version,
        string[] assets,
        string? commitish,
        CancellationToken cancellationToken)
    {
        var tagTemplate = string.IsNullOrWhiteSpace(gitHub.TagTemplate)
            ? "{Target}-v{Version}"
            : gitHub.TagTemplate!;
        var releaseNameTemplate = string.IsNullOrWhiteSpace(gitHub.ReleaseNameTemplate)
            ? "{Target} {Version}"
            : gitHub.ReleaseNameTemplate!;

        var tagName = ApplyGitHubTemplate(tagTemplate, target, version, repository);
        var releaseName = ApplyGitHubTemplate(releaseNameTemplate, target, version, repository);

        try
        {
            var publishResult = _publishGitHubRelease(
                new GitHubReleasePublishRequest
                {
                    Owner = owner,
                    Repository = repository,
                    Token = token,
                    TagName = tagName,
                    ReleaseName = releaseName,
                    Commitish = commitish,
                    ExpectedTagCommitSha = GitObjectId.IsFull(commitish) ? commitish : null,
                    GenerateReleaseNotes = gitHub.GenerateReleaseNotes,
                    IsPreRelease = gitHub.IsPreRelease,
                    ReuseExistingReleaseOnConflict = true,
                    ReplaceExistingAssets = gitHub.ReplaceExistingAssets,
                    AssetFilePaths = assets
                },
                cancellationToken);

            return new PowerForgeToolGitHubReleaseResult
            {
                Owner = owner,
                Repository = repository,
                Target = target,
                Version = version,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = publishResult.Succeeded,
                ReleaseUrl = publishResult.HtmlUrl,
                ReusedExistingRelease = publishResult.ReusedExistingRelease,
                ErrorMessage = publishResult.Succeeded ? null : "GitHub release publish failed.",
                SkippedExistingAssets = publishResult.SkippedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                ReplacedExistingAssets = publishResult.ReplacedExistingAssets?.ToArray() ?? Array.Empty<string>()
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PowerForgeToolGitHubReleaseResult
            {
                Owner = owner,
                Repository = repository,
                Target = target,
                Version = version,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    private static (string? Owner, string? Repository, string? Token, PowerForgeToolGitHubReleaseResult? Error) ResolveGitHubConfiguration(
        PowerForgeReleaseSpec spec,
        PowerForgeToolReleaseGitHubOptions gitHub,
        string configDirectory)
    {
        var owner = string.IsNullOrWhiteSpace(gitHub.Owner)
            ? spec.Packages?.GitHubUsername
            : gitHub.Owner!.Trim();
        var repository = string.IsNullOrWhiteSpace(gitHub.Repository)
            ? spec.Packages?.GitHubRepositoryName
            : gitHub.Repository!.Trim();
        var token = ProjectBuildConfigurationLoader.ResolveSecret(
            gitHub.Token,
            gitHub.TokenFilePath,
            gitHub.TokenEnvName,
            configDirectory);

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repository))
        {
            return (null, null, null, new PowerForgeToolGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Tool GitHub publishing requires Owner and Repository."
            });
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return (null, null, null, new PowerForgeToolGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Tool GitHub publishing requires a token."
            });
        }

        return (owner, repository, token, null);
    }

    private static bool UsesDotNetToolWorkflow(PowerForgeToolReleaseSpec spec)
    {
        return spec.DotNetPublish is not null || !string.IsNullOrWhiteSpace(spec.DotNetPublishConfigPath);
    }

    private static bool DotNetToolsConfigExists(PowerForgeToolReleaseSpec tools, string releaseConfigPath)
    {
        if (string.IsNullOrWhiteSpace(tools.DotNetPublishConfigPath))
            return false;

        var releaseConfigDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var configPath = Path.GetFullPath(Path.IsPathRooted(tools.DotNetPublishConfigPath)
            ? tools.DotNetPublishConfigPath!
            : Path.Combine(releaseConfigDirectory, tools.DotNetPublishConfigPath!));
        return File.Exists(configPath);
    }

    private static void ApplyDotNetPublishProfileOverride(PowerForgeToolReleaseSpec tools)
    {
        if (tools.DotNetPublish is null || string.IsNullOrWhiteSpace(tools.DotNetPublishProfile))
            return;

        tools.DotNetPublish.Profile = tools.DotNetPublishProfile!.Trim();
    }

    private static (DotNetPublishSpec Spec, string SourceConfigPath) LoadDotNetToolsSpec(PowerForgeToolReleaseSpec tools, string releaseConfigPath)
    {
        if (tools.DotNetPublish is not null && !string.IsNullOrWhiteSpace(tools.DotNetPublishConfigPath))
            throw new InvalidOperationException("Tools.DotNetPublish and Tools.DotNetPublishConfigPath are mutually exclusive.");

        if (tools.DotNetPublish is not null)
        {
            ApplyDotNetPublishProfileOverride(tools);
            PowerForgeReleaseConfigurationSecretValidator.Validate(tools.DotNetPublish);

            return (tools.DotNetPublish, releaseConfigPath);
        }

        if (string.IsNullOrWhiteSpace(tools.DotNetPublishConfigPath))
            throw new InvalidOperationException("DotNet publish tool workflow requires Tools.DotNetPublish or Tools.DotNetPublishConfigPath.");

        var releaseConfigDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var configPath = Path.GetFullPath(Path.IsPathRooted(tools.DotNetPublishConfigPath)
            ? tools.DotNetPublishConfigPath!
            : Path.Combine(releaseConfigDirectory, tools.DotNetPublishConfigPath!));

        if (!File.Exists(configPath))
        {
            if (StagedDotNetPublishConfigurationFileName.IsMatch(Path.GetFileName(configPath)))
            {
                throw new InvalidOperationException(
                    $"Authorized DotNet publish configuration evidence was not found: {configPath}");
            }
            throw new FileNotFoundException($"DotNet publish config not found: {configPath}", configPath);
        }

        var json = File.ReadAllText(configPath);
        PowerForgeReleaseConfigurationSecretValidator.ValidateJson(json);
        var spec = JsonSerializer.Deserialize<DotNetPublishSpec>(json, PowerForgeJson.ConfigRead)
            ?? throw new InvalidOperationException($"DotNet publish config could not be deserialized: {configPath}");

        if (!string.IsNullOrWhiteSpace(tools.DotNetPublishProfile))
            spec.Profile = tools.DotNetPublishProfile!.Trim();

        PowerForgeReleaseConfigurationSecretValidator.Validate(spec);

        return (spec, configPath);
    }

    private static string ResolveDotNetPlanningConfigurationPath(
        string loadedConfigurationPath,
        string sourceReleaseConfigurationPath,
        bool inlineConfiguration,
        string? guardedSourcePath)
    {
        if (inlineConfiguration)
            return Path.GetFullPath(sourceReleaseConfigurationPath);

        string loadedPath = Path.GetFullPath(loadedConfigurationPath);
        Match stagedMatch = StagedDotNetPublishConfigurationFileName.Match(Path.GetFileName(loadedPath));
        if (!stagedMatch.Success)
            return loadedPath;

        string? sourcePath = guardedSourcePath;
        if (sourcePath is null)
        {
            string? sourceReference = LoadConfiguration(sourceReleaseConfigurationPath).Tools?.DotNetPublishConfigPath;
            if (string.IsNullOrWhiteSpace(sourceReference))
                throw new InvalidOperationException(
                    "The source release configuration no longer identifies the staged DotNet publish configuration.");
            string sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourceReleaseConfigurationPath))
                ?? Directory.GetCurrentDirectory();
            sourcePath = PathTokenProtection.GetFullPath(sourceDirectory, sourceReference!);
        }
        if (!File.Exists(sourcePath) || !string.Equals(
                AppleNotarizationService.ComputeFileSha256(sourcePath),
                stagedMatch.Groups["sha256"].Value,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The staged DotNet publish configuration does not match the caller-owned source configuration.");
        }

        return sourcePath;
    }

    private static DotNetPublishPlan PlanDotNetTools(
        ILogger logger,
        DotNetPublishSpec spec,
        string configPath,
        PowerForgeReleaseRequest request,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
    {
        if (request.Flavors is { Length: > 0 })
        {
            throw new InvalidOperationException(
                "Release --flavor overrides are only supported by legacy Tools.Targets workflows. " +
                "Use DotNet publish Styles in config when Tools uses DotNetPublish.");
        }

        DotNetPublishPipelineRunner runner = new(logger);
        DotNetPublishPlan? configuredRuntimePlan = request.Runtimes is { Length: > 0 }
            ? runner.Plan(spec, configPath)
            : null;
        ApplyDotNetRequestOverrides(spec, request);
        ApplyDotNetToolOutputSelection(spec, selectedOutputs);
        DotNetPublishPlan plan = runner.Plan(spec, configPath);
        RetainConfiguredRestoreCombinations(plan, configuredRuntimePlan);
        string releaseConfigPath = Path.GetFullPath(request.ConfigPath.Trim().Trim('"'));
        plan.ConfigurationInputPaths = plan.ConfigurationInputPaths
            .Concat(new[] { releaseConfigPath })
            .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        BindGeneratedConfigurationInput(plan, request);
        request.DotNetPublishPlan = plan;
        return plan;
    }

    internal static void RetainConfiguredRestoreCombinations(
        DotNetPublishPlan plan,
        DotNetPublishPlan? configuredPlan)
    {
        if (configuredPlan is null)
            return;

        foreach (DotNetPublishTargetPlan target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            DotNetPublishTargetPlan? configuredTarget = (configuredPlan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
                .FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, target.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(candidate.ProjectPath, target.ProjectPath, StringComparison.OrdinalIgnoreCase));
            if (configuredTarget is null)
                continue;

            DotNetPublishTargetCombination[] selected = target.Combinations
                ?? Array.Empty<DotNetPublishTargetCombination>();
            var restoreCombinations = (configuredTarget.Combinations
                    ?? Array.Empty<DotNetPublishTargetCombination>())
                .Where(configured => selected.Any(executed =>
                    string.Equals(executed.Framework, configured.Framework, StringComparison.OrdinalIgnoreCase)
                    && executed.Style == configured.Style))
                .ToList();
            foreach (DotNetPublishTargetCombination executed in selected)
            {
                if (restoreCombinations.Any(configured =>
                        string.Equals(executed.Framework, configured.Framework, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(executed.Runtime, configured.Runtime, StringComparison.OrdinalIgnoreCase)
                        && executed.Style == configured.Style))
                {
                    continue;
                }

                restoreCombinations.Add(executed);
            }
            target.RestoreCombinations = restoreCombinations.ToArray();
        }
    }

    private static void ApplyDotNetRequestOverrides(DotNetPublishSpec spec, PowerForgeReleaseRequest request)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        if (!string.IsNullOrWhiteSpace(request.Configuration))
        {
            spec.DotNet ??= new DotNetPublishDotNetOptions();
            spec.DotNet.Configuration = request.Configuration!.Trim();
        }

        if (request.AllowOutputOutsideProjectRoot || request.AllowManifestOutsideProjectRoot)
        {
            spec.DotNet ??= new DotNetPublishDotNetOptions();

            if (request.AllowOutputOutsideProjectRoot)
                spec.DotNet.AllowOutputOutsideProjectRoot = true;

            if (request.AllowManifestOutsideProjectRoot)
                spec.DotNet.AllowManifestOutsideProjectRoot = true;
        }

        if (!string.IsNullOrWhiteSpace(request.OutputRoot))
            ApplyDotNetOutputRootOverride(spec, request.OutputRoot!);

        var explicitlySelectedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (request.Targets is { Length: > 0 })
        {
            var selected = new HashSet<string>(
                request.Targets.Where(value => !string.IsNullOrWhiteSpace(value)),
                StringComparer.OrdinalIgnoreCase);
            explicitlySelectedTargets = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);

            var targets = (spec.Targets ?? Array.Empty<DotNetPublishTarget>())
                .Where(target => target is not null)
                .ToArray();

            var allTargetNames = new HashSet<string>(
                targets.Where(target => !string.IsNullOrWhiteSpace(target.Name)).Select(target => target.Name.Trim()),
                StringComparer.OrdinalIgnoreCase);
            DotNetPublishPipelineRunner.ValidateAdditionalPublishTargetNames(
                spec.Installers,
                allTargetNames,
                nameof(request));

            var missing = selected
                .Where(name => targets.All(target => !string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (missing.Length > 0)
                throw new ArgumentException($"Unknown DotNet publish target(s): {string.Join(", ", missing)}", nameof(request));

            var effectiveTargets = ExpandDotNetSelectedTargets(spec, selected);

            spec.Targets = targets
                .Where(target => effectiveTargets.Contains(target.Name))
                .ToArray();

            if (spec.Bundles is { Length: > 0 })
            {
                spec.Bundles = spec.Bundles
                    .Where(bundle =>
                        bundle is not null
                        && (!string.IsNullOrWhiteSpace(bundle.PrepareFromTarget)
                            ? selected.Contains(bundle.PrepareFromTarget)
                            : true))
                    .ToArray();
            }

            if (spec.Installers is { Length: > 0 })
            {
                spec.Installers = spec.Installers
                    .Where(installer =>
                        installer is not null
                        && (!string.IsNullOrWhiteSpace(installer.PrepareFromTarget)
                            ? selected.Contains(installer.PrepareFromTarget)
                            : true))
                    .ToArray();
                foreach (DotNetPublishInstaller installer in spec.Installers)
                    DotNetPublishPipelineRunner.RetainSelectedAdditionalPublishTargets(
                        installer.Versioning,
                        effectiveTargets);
            }

            if (spec.StorePackages is { Length: > 0 })
            {
                spec.StorePackages = spec.StorePackages
                    .Where(storePackage =>
                        storePackage is not null
                        && (!string.IsNullOrWhiteSpace(storePackage.PrepareFromTarget)
                            ? selected.Contains(storePackage.PrepareFromTarget)
                            : true))
                    .ToArray();
            }
        }

        if (request.Runtimes is { Length: > 0 })
        {
            var runtimes = request.Runtimes
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            {
                target.Publish ??= new DotNetPublishPublishOptions();
                target.Publish.Runtimes = runtimes;
            }
        }

        if (request.Frameworks is { Length: > 0 })
        {
            var frameworks = request.Frameworks
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (frameworks.Length == 0)
                throw new ArgumentException("Framework overrides must not be empty.", nameof(request));

            foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            {
                if (target is null || !explicitlySelectedTargets.Contains(target.Name))
                    continue;

                target.Publish ??= new DotNetPublishPublishOptions();
                target.Publish.Framework = frameworks[0];
                target.Publish.Frameworks = frameworks;
            }
        }

        if (request.Styles is { Length: > 0 })
        {
            var styles = request.Styles
                .Distinct()
                .ToArray();

            if (styles.Length == 0)
                throw new ArgumentException("Style overrides must not be empty.", nameof(request));

            foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            {
                target.Publish ??= new DotNetPublishPublishOptions();
                target.Publish.Style = styles[0];
                target.Publish.Styles = styles;
            }
        }

        if (request.KeepSymbols.HasValue)
        {
            foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            {
                target.Publish ??= new DotNetPublishPublishOptions();
                target.Publish.KeepSymbols = request.KeepSymbols.Value;
            }
        }

        if (request.InstallerMsBuildProperties.Count > 0)
        {
            foreach (var installer in spec.Installers ?? Array.Empty<DotNetPublishInstaller>())
            {
                installer.MsBuildProperties ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in request.InstallerMsBuildProperties)
                    installer.MsBuildProperties[entry.Key] = entry.Value;
            }
        }

        if (HasSigningOverrides(request))
        {
            foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
            {
                target.Publish ??= new DotNetPublishPublishOptions();
                var hasRequestedSignProfile = !string.IsNullOrWhiteSpace(request.SignProfile);
                var baseSign = DotNetPublishSigningProfileResolver.ResolveConfiguredSignOptions(
                    spec.SigningProfiles,
                    hasRequestedSignProfile ? request.SignProfile : target.Publish.SignProfile,
                    hasRequestedSignProfile ? null : target.Publish.Sign,
                    target.Publish.SignOverrides,
                    $"Target '{target.Name}'");
                target.Publish.Sign = ApplySigningOverrides(baseSign, request);
                if (!string.IsNullOrWhiteSpace(request.SignProfile))
                {
                    target.Publish.SignProfile = null;
                    target.Publish.SignOverrides = null;
                }
            }

            foreach (var installer in spec.Installers ?? Array.Empty<DotNetPublishInstaller>())
            {
                var hasRequestedSignProfile = !string.IsNullOrWhiteSpace(request.SignProfile);
                var baseSign = DotNetPublishSigningProfileResolver.ResolveConfiguredSignOptions(
                    spec.SigningProfiles,
                    hasRequestedSignProfile ? request.SignProfile : installer.SignProfile,
                    hasRequestedSignProfile ? null : installer.Sign,
                    installer.SignOverrides,
                    $"Installer '{installer.Id}'");
                installer.Sign = ApplySigningOverrides(baseSign, request);
                if (!string.IsNullOrWhiteSpace(request.SignProfile))
                {
                    installer.SignProfile = null;
                    installer.SignOverrides = null;
                }
            }
        }
    }

    internal static HashSet<PowerForgeReleaseToolOutputKind> ResolveSelectedToolOutputs(PowerForgeReleaseRequest request)
    {
        var requestedOutputs = request.ToolOutputs ?? Array.Empty<PowerForgeReleaseToolOutputKind>();
        var skippedOutputs = request.SkipToolOutputs ?? Array.Empty<PowerForgeReleaseToolOutputKind>();

        var selected = requestedOutputs.Length > 0
            ? new HashSet<PowerForgeReleaseToolOutputKind>(requestedOutputs, EqualityComparer<PowerForgeReleaseToolOutputKind>.Default)
            : new HashSet<PowerForgeReleaseToolOutputKind>(
                ((PowerForgeReleaseToolOutputKind[])Enum.GetValues(typeof(PowerForgeReleaseToolOutputKind))),
                EqualityComparer<PowerForgeReleaseToolOutputKind>.Default);

        foreach (var skipped in skippedOutputs)
            selected.Remove(skipped);

        return selected;
    }

    internal static void ApplyDotNetToolOutputSelection(
        DotNetPublishSpec spec,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));

        var includeTool = selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Tool);
        var includePortable = selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Portable);
        var includeInstaller = selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Installer);
        var includeStore = selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Store);

        foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
        {
            target.Publish ??= new DotNetPublishPublishOptions();
            if (!includeTool)
            {
                target.Publish.Zip = false;
                target.Publish.ZipPath = null;
                target.Publish.ZipNameTemplate = null;
            }
        }

        if (!includeInstaller)
            spec.Installers = Array.Empty<DotNetPublishInstaller>();

        if (!includeStore)
            spec.StorePackages = Array.Empty<DotNetPublishStorePackage>();

        if (spec.Bundles is not { Length: > 0 } || includePortable)
            return;

        var requiredBundleIds = includeInstaller
            ? new HashSet<string>(
                (spec.Installers ?? Array.Empty<DotNetPublishInstaller>())
                    .Where(installer => !string.IsNullOrWhiteSpace(installer.PrepareFromBundleId))
                    .Select(installer => installer.PrepareFromBundleId!.Trim()),
                StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        spec.Bundles = spec.Bundles
            .Where(bundle => bundle is not null && requiredBundleIds.Contains(bundle.Id))
            .ToArray();

        foreach (var bundle in spec.Bundles)
        {
            bundle.Zip = false;
            bundle.ZipPath = null;
            bundle.ZipNameTemplate = null;
        }
    }

    internal static void FilterDotNetToolResult(
        DotNetPublishResult result,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
    {
        if (result is null)
            throw new ArgumentNullException(nameof(result));

        result.Artefacts = (result.Artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
            .Where(artifact => IsSelectedDotNetArtefact(artifact, selectedOutputs))
            .ToArray();

        if (!selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Installer))
            result.MsiBuilds = Array.Empty<DotNetPublishMsiBuildResult>();

        if (!selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Store))
            result.StorePackages = Array.Empty<DotNetPublishStorePackageResult>();
    }

    internal static bool IsSelectedDotNetArtefact(
        DotNetPublishArtefactResult artifact,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
    {
        var outputKind = artifact.Category switch
        {
            DotNetPublishArtefactCategory.Bundle => PowerForgeReleaseToolOutputKind.Portable,
            DotNetPublishArtefactCategory.Installer => PowerForgeReleaseToolOutputKind.Installer,
            _ => PowerForgeReleaseToolOutputKind.Tool
        };
        return selectedOutputs.Contains(outputKind);
    }

    private static void ApplyDotNetOutputRootOverride(DotNetPublishSpec spec, string outputRoot)
    {
        if (spec is null)
            throw new ArgumentNullException(nameof(spec));

        var normalizedRoot = (outputRoot ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(normalizedRoot))
            return;

        foreach (var target in spec.Targets ?? Array.Empty<DotNetPublishTarget>())
        {
            if (target?.Publish is null)
                continue;

            target.Publish.OutputPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(target.Publish.OutputPath)
                    ? DefaultDotNetTargetOutputTemplate
                    : target.Publish.OutputPath!);

            if (!string.IsNullOrWhiteSpace(target.Publish.ZipPath))
                target.Publish.ZipPath = CombineOutputRoot(normalizedRoot, target.Publish.ZipPath!);
        }

        foreach (var bundle in spec.Bundles ?? Array.Empty<DotNetPublishBundle>())
        {
            if (bundle is null)
                continue;

            bundle.OutputPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(bundle.OutputPath)
                    ? DefaultDotNetBundleOutputTemplate
                    : bundle.OutputPath!);

            if (!string.IsNullOrWhiteSpace(bundle.ZipPath))
                bundle.ZipPath = CombineOutputRoot(normalizedRoot, bundle.ZipPath!);
        }

        foreach (var installer in spec.Installers ?? Array.Empty<DotNetPublishInstaller>())
        {
            if (installer is null)
                continue;

            installer.StagingPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(installer.StagingPath)
                    ? DefaultMsiPrepareStagingPathTemplate
                    : installer.StagingPath!);
            installer.ManifestPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(installer.ManifestPath)
                    ? DefaultMsiPrepareManifestPathTemplate
                    : installer.ManifestPath!);
            installer.HarvestPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(installer.HarvestPath)
                    ? DefaultMsiHarvestPathTemplate
                    : installer.HarvestPath!);
        }

        foreach (var storePackage in spec.StorePackages ?? Array.Empty<DotNetPublishStorePackage>())
        {
            if (storePackage is null)
                continue;

            storePackage.OutputPath = CombineOutputRoot(
                normalizedRoot,
                string.IsNullOrWhiteSpace(storePackage.OutputPath)
                    ? DefaultStorePackageOutputTemplate
                    : storePackage.OutputPath!);
        }

        spec.Outputs ??= new DotNetPublishOutputs();
        spec.Outputs.ManifestJsonPath = CombineOutputRoot(
            normalizedRoot,
            string.IsNullOrWhiteSpace(spec.Outputs.ManifestJsonPath)
                ? DefaultDotNetManifestJsonTemplate
                : spec.Outputs.ManifestJsonPath!);
        spec.Outputs.ManifestTextPath = CombineOutputRoot(
            normalizedRoot,
            string.IsNullOrWhiteSpace(spec.Outputs.ManifestTextPath)
                ? DefaultDotNetManifestTextTemplate
                : spec.Outputs.ManifestTextPath!);
        spec.Outputs.ChecksumsPath = CombineOutputRoot(
            normalizedRoot,
            string.IsNullOrWhiteSpace(spec.Outputs.ChecksumsPath)
                ? DefaultDotNetChecksumsTemplate
                : spec.Outputs.ChecksumsPath!);
        spec.Outputs.RunReportPath = CombineOutputRoot(
            normalizedRoot,
            string.IsNullOrWhiteSpace(spec.Outputs.RunReportPath)
                ? DefaultDotNetRunReportTemplate
                : spec.Outputs.RunReportPath!);
        spec.Outputs.RunReportMarkdownPath = CombineOutputRoot(
            normalizedRoot,
            string.IsNullOrWhiteSpace(spec.Outputs.RunReportMarkdownPath)
                ? DefaultDotNetRunReportMarkdownTemplate
                : spec.Outputs.RunReportMarkdownPath!);
    }

    private static string CombineOutputRoot(string outputRoot, string path)
    {
        var root = (outputRoot ?? string.Empty).Trim().Trim('"');
        var child = (path ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(root))
            return child;
        if (string.IsNullOrWhiteSpace(child))
            return root;
        if (Path.IsPathRooted(child))
            return child;

        return Path.Combine(root, child);
    }

    private static HashSet<string> ExpandDotNetSelectedTargets(
        DotNetPublishSpec spec,
        HashSet<string> selected)
    {
        var effectiveTargets = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);

        foreach (var bundle in spec.Bundles ?? Array.Empty<DotNetPublishBundle>())
        {
            if (bundle is null || string.IsNullOrWhiteSpace(bundle.PrepareFromTarget))
                continue;
            if (!selected.Contains(bundle.PrepareFromTarget))
                continue;

            foreach (var include in bundle.Includes ?? Array.Empty<DotNetPublishBundleInclude>())
            {
                if (include is null || string.IsNullOrWhiteSpace(include.Target))
                    continue;

                effectiveTargets.Add(include.Target);
            }
        }

        return effectiveTargets;
    }

    internal static string ApplyGitHubTemplate(string template, string target, string version, string repository)
    {
        var now = DateTime.Now;
        var utcNow = DateTime.UtcNow;
        return template
            .Replace("{Target}", target)
            .Replace("{Project}", target)
            .Replace("{Version}", version)
            .Replace("{Repo}", repository)
            .Replace("{Repository}", repository)
            .Replace("{Date}", now.ToString("yyyy.MM.dd"))
            .Replace("{UtcDate}", utcNow.ToString("yyyy.MM.dd"))
            .Replace("{DateTime}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcDateTime}", utcNow.ToString("yyyyMMddHHmmss"))
            .Replace("{Timestamp}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcTimestamp}", utcNow.ToString("yyyyMMddHHmmss"));
    }

    internal static string ApplyUnifiedGitHubTemplate(string template, string repository, string version)
    {
        var now = DateTime.Now;
        var utcNow = DateTime.UtcNow;
        return template
            .Replace("{Target}", string.Empty)
            .Replace("{Project}", string.Empty)
            .Replace("{Version}", version)
            .Replace("{Repo}", repository)
            .Replace("{Repository}", repository)
            .Replace("{Date}", now.ToString("yyyy.MM.dd"))
            .Replace("{UtcDate}", utcNow.ToString("yyyy.MM.dd"))
            .Replace("{DateTime}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcDateTime}", utcNow.ToString("yyyyMMddHHmmss"))
            .Replace("{Timestamp}", now.ToString("yyyyMMddHHmmss"))
            .Replace("{UtcTimestamp}", utcNow.ToString("yyyyMMddHHmmss"));
    }

    internal static (string? Owner, string? Repository, string? Token, PowerForgeUnifiedGitHubReleaseResult? Error) ResolveUnifiedGitHubConfiguration(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseGitHubOptions gitHub,
        string configDirectory)
    {
        var owner = FirstNonEmpty(gitHub.Owner, spec.Packages?.GitHubUsername)?.Trim();
        var repository = FirstNonEmpty(gitHub.Repository, spec.Packages?.GitHubRepositoryName)?.Trim();
        var token = ResolveSecret(FirstNonEmpty(gitHub.Token, spec.Packages?.GitHubAccessToken), FirstNonEmpty(gitHub.TokenFilePath, spec.Packages?.GitHubAccessTokenFilePath), FirstNonEmpty(gitHub.TokenEnvName, spec.Packages?.GitHubAccessTokenEnvName), configDirectory);

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repository))
        {
            return (owner, repository, token, new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = owner ?? string.Empty,
                Repository = repository ?? string.Empty,
                Success = false,
                ErrorMessage = "Unified GitHub release publishing requires Owner and Repository (or package GitHub defaults)."
            });
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return (owner, repository, token, new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = owner!,
                Repository = repository!,
                Success = false,
                ErrorMessage = "Unified GitHub release publishing requires a GitHub token (direct value, file, or environment variable)."
            });
        }

        return (owner, repository, token, null);
    }

    internal static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    internal static string? ResolveSecret(string? directValue, string? filePath, string? envName, string configDirectory)
    {
        if (!string.IsNullOrWhiteSpace(directValue))
            return directValue!.Trim();

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var resolvedPath = ResolveOutputPath(configDirectory, filePath!);
            if (File.Exists(resolvedPath))
            {
                var fileValue = File.ReadAllText(resolvedPath).Trim();
                if (!string.IsNullOrWhiteSpace(fileValue))
                    return fileValue;
            }
        }

        if (!string.IsNullOrWhiteSpace(envName))
        {
            var envValue = Environment.GetEnvironmentVariable(envName!.Trim());
            if (!string.IsNullOrWhiteSpace(envValue))
                return envValue.Trim();
        }

        return null;
    }

    internal static string? ResolveDotNetArtefactVersion(DotNetPublishArtefactResult artifact, DotNetPublishPlan? plan, string? sharedReleaseVersion)
        => ResolveDotNetCombinationVersion(
            artifact.Target, artifact.Framework, artifact.Runtime, artifact.Style, plan, sharedReleaseVersion);

    internal static string? ResolveDotNetCombinationVersion(
        string targetName,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        DotNetPublishPlan? plan,
        string? sharedReleaseVersion)
    {
        if (!string.IsNullOrWhiteSpace(sharedReleaseVersion))
            return sharedReleaseVersion;
        if (plan is null)
            return null;

        return DotNetPublishPipelineRunner.ResolvePublishReleaseVersion(plan, targetName, framework, runtime, style)
               ?? (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>()).FirstOrDefault(candidate =>
                   string.Equals(candidate.Name, targetName, StringComparison.OrdinalIgnoreCase))?.Version;
    }

    internal static string? ResolveDotNetTargetVersion(string targetName, DotNetPublishPlan? plan, string? sharedReleaseVersion)
    {
        if (!string.IsNullOrWhiteSpace(sharedReleaseVersion))
            return sharedReleaseVersion;

        if (plan?.Targets is null)
            return null;

        var target = plan.Targets.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, targetName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return null;

        var publishVersions = target.Combinations
            .Select(combo => ResolveDotNetCombinationVersion(
                target.Name, combo.Framework, combo.Runtime, combo.Style, plan, null)?.Trim() ?? string.Empty)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (publishVersions.Length > 1)
            throw new InvalidOperationException($"DotNet publish target '{target.Name}' resolved multiple effective release versions across its publish combinations.");
        if (publishVersions.Length == 1)
            return publishVersions[0];

        return string.IsNullOrWhiteSpace(target.Version)
            ? null
            : target.Version;
    }

    internal static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = GetRelativePathCompat(sourceDirectory, directory);
            Directory.CreateDirectory(Path.Combine(destinationDirectory, relativePath));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = GetRelativePathCompat(sourceDirectory, file);
            var destinationPath = Path.Combine(destinationDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            File.Copy(file, destinationPath, overwrite: true);
        }
    }

    internal static string ResolveOutputPath(string configDirectory, string path)
    {
        return Path.GetFullPath(Path.IsPathRooted(path)
            ? path
            : Path.Combine(configDirectory, path));
    }

    private static string? NormalizeConfiguration(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration))
            return null;

        var normalized = configuration!.Trim();
        if (!string.Equals(normalized, "Release", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(normalized, "Debug", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Unsupported release configuration override: {configuration}. Expected Release or Debug.", nameof(configuration));
        }

        return normalized;
    }

    internal static string? NormalizeAppleConfiguration(string? configuration)
    {
        return string.IsNullOrWhiteSpace(configuration) ? null : configuration!.Trim();
    }

    private static void ApplyPackageRequestOverrides(
        ProjectBuildConfiguration packages,
        PowerForgeReleaseRequest request,
        string? configurationOverride)
    {
        if (packages is null)
            throw new ArgumentNullException(nameof(packages));
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        if (!string.IsNullOrWhiteSpace(configurationOverride))
            packages.Configuration = configurationOverride;
        if (!string.IsNullOrWhiteSpace(request.PackageSignThumbprint))
            packages.CertificateThumbprint = request.PackageSignThumbprint!.Trim();
        if (!string.IsNullOrWhiteSpace(request.PackageSignStore))
            packages.CertificateStore = request.PackageSignStore!.Trim();
        if (!string.IsNullOrWhiteSpace(request.PackageSignTimestampUrl))
            packages.TimeStampServer = request.PackageSignTimestampUrl!.Trim();
        if (request.EnableSigning == false)
        {
            packages.SignAssemblies = false;
            packages.SignPackages = false;
        }
    }

    private static void ApplyToolRequestOverrides(PowerForgeToolReleaseSpec tools, PowerForgeReleaseRequest request, string? configurationOverride)
    {
        if (tools is null)
            throw new ArgumentNullException(nameof(tools));
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        if (!string.IsNullOrWhiteSpace(configurationOverride))
            tools.Configuration = configurationOverride!;

        if (request.KeepSymbols.HasValue)
        {
            foreach (var target in tools.Targets ?? Array.Empty<PowerForgeToolReleaseTarget>())
                target.KeepSymbols = request.KeepSymbols.Value;
        }
    }

    private static void ApplyDotNetPublishSkipFlags(DotNetPublishPlan plan, bool skipRestore, bool skipBuild)
    {
        if (plan is null)
            throw new ArgumentNullException(nameof(plan));

        var steps = plan.Steps ?? Array.Empty<DotNetPublishStep>();
        if (skipRestore)
        {
            plan.Restore = false;
            plan.NoRestoreInPublish = true;
            plan.SkipRestoreRequested = true;
            steps = steps.Where(step => step.Kind != DotNetPublishStepKind.Restore).ToArray();
        }

        if (skipBuild)
        {
            plan.Build = false;
            plan.NoBuildInPublish = true;
            plan.SkipBuildRequested = true;
            steps = steps.Where(step => step.Kind != DotNetPublishStepKind.Build).ToArray();
        }

        plan.Steps = steps;
        DotNetPublishPipelineRunner.ValidateRequestedBuildModes(plan);
    }

    private static void PreflightSkipBuildMsiVersioning(
        DotNetPublishSpec? spec,
        PowerForgeReleaseRequest request,
        string[] selectedTargets,
        string[] toolTargetMatches,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
    {
        if (!request.SkipBuild || spec is null || !selectedOutputs.Contains(PowerForgeReleaseToolOutputKind.Installer))
            return;

        var profiled = DotNetPublishPipelineRunner.ResolveProfile(spec);
        var targets = DotNetPublishPipelineRunner.CloneTargets(profiled.Targets ?? Array.Empty<DotNetPublishTarget>());
        var matrixSpec = new DotNetPublishSpec { DotNet = profiled.DotNet, Matrix = profiled.Matrix };
        var activeProfile = (profiled.Profiles ?? Array.Empty<DotNetPublishProfile>())
            .FirstOrDefault(profile => profile is not null &&
                string.Equals(profile.Name, profiled.Profile, StringComparison.OrdinalIgnoreCase));
        foreach (var installer in profiled.Installers ?? Array.Empty<DotNetPublishInstaller>())
        {
            if (installer.Versioning is not { Enabled: true, ApplyToPublish: true })
                continue;
            if (selectedTargets.Length > 0 &&
                !toolTargetMatches.Contains(installer.PrepareFromTarget, StringComparer.OrdinalIgnoreCase))
                continue;

            var target = targets.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, installer.PrepareFromTarget, StringComparison.OrdinalIgnoreCase));
            if (target is null) continue;

            // The real planner applies request overrides before ResolveProfile;
            // profile dimensions therefore take precedence over request dimensions.
            if (request.Runtimes is { Length: > 0 } && activeProfile?.Runtimes.Length is not > 0)
                target.Publish.Runtimes = request.Runtimes;
            if (request.Frameworks is { Length: > 0 } && selectedTargets.Length > 0 &&
                activeProfile?.Frameworks.Length is not > 0)
            {
                target.Publish.Framework = request.Frameworks[0];
                target.Publish.Frameworks = request.Frameworks;
            }
            if (request.Styles is { Length: > 0 } && activeProfile?.Style is null)
            {
                target.Publish.Style = request.Styles[0];
                target.Publish.Styles = request.Styles;
            }

            var matchesSelectedCombination = DotNetPublishPipelineRunner.ResolveTargetCombinations(target, matrixSpec)
                .Any(combo => DotNetPublishPipelineRunner.InstallerMatchesCombo(
                    installer.Runtimes, installer.Frameworks, installer.Styles, combo));
            if (!matchesSelectedCombination) continue;

            throw new InvalidOperationException(
                $"SkipBuild cannot be combined with MSI versioning ApplyToPublish for target '{installer.PrepareFromTarget}': " +
                "the versioned publish must compile the MSI payload.");
        }
    }

    private static bool HasSigningOverrides(PowerForgeReleaseRequest request)
    {
        return request.EnableSigning.HasValue
            || !string.IsNullOrWhiteSpace(request.SignProfile)
            || HasExplicitSigningValueOverrides(request);
    }

    private static bool HasExplicitSigningValueOverrides(PowerForgeReleaseRequest request)
    {
        return !string.IsNullOrWhiteSpace(request.SignToolPath)
            || !string.IsNullOrWhiteSpace(request.SignThumbprint)
            || !string.IsNullOrWhiteSpace(request.SignSubjectName)
            || request.SignTimeoutSeconds > 0
            || !string.IsNullOrWhiteSpace(request.SignTimestampUrl)
            || !string.IsNullOrWhiteSpace(request.SignDescription)
            || !string.IsNullOrWhiteSpace(request.SignUrl)
            || !string.IsNullOrWhiteSpace(request.SignCsp)
            || !string.IsNullOrWhiteSpace(request.SignKeyContainer);
    }

    /// <summary>Applies shared signing precedence for both simple and DotNet publish tool targets.</summary>
    internal static DotNetPublishSignOptions ApplySigningOverrides(
        DotNetPublishSignOptions? existing,
        PowerForgeReleaseRequest request)
    {
        var sign = existing is null
            ? new DotNetPublishSignOptions()
            : DotNetPublishSigningProfileResolver.CloneSignOptions(existing)!;

        if (request.EnableSigning.HasValue)
            sign.Enabled = request.EnableSigning.Value;
        else if (HasExplicitSigningValueOverrides(request))
            sign.Enabled = true;

        if (!string.IsNullOrWhiteSpace(request.SignToolPath))
            sign.ToolPath = request.SignToolPath!.Trim();
        if (!string.IsNullOrWhiteSpace(request.SignThumbprint))
            sign.Thumbprint = request.SignThumbprint!.Trim();
        else if (!string.IsNullOrWhiteSpace(request.SignSubjectName))
            sign.Thumbprint = null;
        if (!string.IsNullOrWhiteSpace(request.SignSubjectName))
            sign.SubjectName = request.SignSubjectName!.Trim();
        if (request.SignOnMissingTool.HasValue)
            sign.OnMissingTool = request.SignOnMissingTool.Value;
        if (request.SignOnFailure.HasValue)
            sign.OnSignFailure = request.SignOnFailure.Value;
        if (request.SignTimeoutSeconds > 0)
            sign.TimeoutSeconds = request.SignTimeoutSeconds.Value;
        if (!string.IsNullOrWhiteSpace(request.SignTimestampUrl))
            sign.TimestampUrl = request.SignTimestampUrl!.Trim();
        if (!string.IsNullOrWhiteSpace(request.SignDescription))
            sign.Description = request.SignDescription!.Trim();
        if (!string.IsNullOrWhiteSpace(request.SignUrl))
            sign.Url = request.SignUrl!.Trim();
        if (!string.IsNullOrWhiteSpace(request.SignCsp))
            sign.Csp = request.SignCsp!.Trim();
        if (!string.IsNullOrWhiteSpace(request.SignKeyContainer))
            sign.KeyContainer = request.SignKeyContainer!.Trim();

        return sign;
    }

    internal static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(stream);
        var builder = new StringBuilder(hash.Length * 2);
        foreach (var value in hash)
            builder.Append(value.ToString("x2"));

        return builder.ToString();
    }

    private static string GetRelativePathCompat(string relativeTo, string path)
    {
#if NET472
        var baseUri = new Uri(AppendDirectorySeparator(relativeTo), UriKind.Absolute);
        var targetUri = new Uri(Path.GetFullPath(path), UriKind.Absolute);
        var relativeUri = baseUri.MakeRelativeUri(targetUri);
        return Uri.UnescapeDataString(relativeUri.ToString()).Replace('/', Path.DirectorySeparatorChar);
#else
        return Path.GetRelativePath(relativeTo, path);
#endif
    }

    private static string AppendDirectorySeparator(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
            fullPath.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            return fullPath;
        }

        return fullPath + Path.DirectorySeparatorChar;
    }

    internal static string BuildModuleFailureMessage(string scriptPath, ModuleBuildHostExecutionResult result)
    {
        var heading = $"Module release workflow failed while executing '{scriptPath}' (exit code {result.ExitCode}).";
        var detail = result.FailureMessage is string structuredFailure &&
                     !string.IsNullOrWhiteSpace(structuredFailure)
            ? structuredFailure
            : !string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardError
                : NormalizeModuleFailureOutput(result.StandardOutput);

        if (string.IsNullOrWhiteSpace(detail))
            return heading + " See the captured module log for details.";

        return heading + Environment.NewLine + detail!.Trim();
    }

    private static string? NormalizeModuleFailureOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var plain = AnsiEscapeSequence
            .Replace(output, string.Empty)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n');
        var normalized = string.Join(
            Environment.NewLine,
            plain.Split('\n')
                .Select(static line => line.Trim())
                .Where(static line => line.Length > 0));

        if (normalized.Length == 0)
            return null;

        const int maxCharacters = 4_000;
        if (normalized.Length <= maxCharacters)
            return normalized;

        return "…" + normalized.Substring(normalized.Length - (maxCharacters - 1));
    }
}
