using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using static PowerForge.ReleaseToolPlanner;

namespace PowerForge;

/// <summary>
/// Orchestrates package and tool release workflows from one unified configuration.
/// </summary>
internal sealed partial class PowerForgeReleaseService
{
    private static readonly Regex AnsiEscapeSequence = new(
        @"\x1B\[[0-?]*[ -/]*[@-~]",
        RegexOptions.Compiled);

    private readonly ILogger _logger;
    private readonly Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> _executePackages;
    private readonly ReleaseToolPlanner _tools;
    private readonly Func<PowerForgeReleaseValidationAction, PowerForgeReleaseValidationContext, string, CancellationToken, PowerForgeReleaseValidationResult> _runReleaseValidation;
    private readonly Func<PowerForgeWingetSubmissionPlan, PowerForgeWingetSubmissionResult> _submitWinget;
    private readonly AppleReleaseCoordinator _apple;
    private readonly VirusTotalReleaseMonitor _virusTotalMonitor;
    private readonly GuardedReleaseExecutor _guardedRelease;
    private readonly ReleaseGitHubPublisher _gitHub;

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
        _tools = new ReleaseToolPlanner(
            planTools,
            runTools,
            loadDotNetToolsSpec,
            planDotNetTools,
            runDotNetTools,
            runToolsWithProgress,
            runDotNetToolsWithProgress,
            runDotNetToolsWithProgressAndCancellation,
            runToolsWithProgressAndCancellation);
        if (publishGitHubRelease is null)
            throw new ArgumentNullException(nameof(publishGitHubRelease));
        _gitHub = new ReleaseGitHubPublisher(
            _logger,
            publishGitHubReleaseWithCancellation
            ?? ((publishRequest, _) => publishGitHubRelease(publishRequest)),
            restorePublishedNuGetAssets,
            restorePublishedModuleAssets,
            probeGitHubReleaseVersion
            ?? GitHubReleaseVersionAvailabilityService.Probe,
            ValidateRecoveredGitHubAssets);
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

        var context = new ReleaseExecutionContext(spec, request, temporaryReleaseDirectory);
        ResolveReleaseExecutionConfiguration(context);
        ResolveReleaseLanes(context);
        ResolveReleasePublicationPreflight(context);

        if (!context.RunModule && !context.RunPackages && !context.RunTools && !context.RunAppleApps && !context.RunWorkspaceValidation)
        {
            return new PowerForgeReleaseResult
            {
                Success = false,
                ConfigPath = context.ConfigPath,
                ErrorMessage = "Release config does not enable any selected WorkspaceValidation, Module, Packages, Tools, or AppleApps sections."
            };
        }

        var result = new PowerForgeReleaseResult
        {
            Success = true,
            ConfigPath = context.ConfigPath,
            RegistryPublishingSkippedForVerifiedGitHubRecovery =
                context.RegistryPublishingSkippedForVerifiedGitHubRecovery
        };
        context.Result = result;

        result.PublishesFromSelectedLanes = PublishesFromSelectedLanes(
            spec, request, context.RunModule, context.RunPackages, context.WillRunTools, context.PublishUnifiedGitHub);

        VerifyReleaseSourceCommits(context);
        if (!RunReleaseWorkspaceValidation(context))
            return result;
        if (!RunCoordinatedVersioning(context))
            return result;
        PrepareNativeToolArchives(context);
        if (!RunReleaseModuleBuild(context))
            return result;

        ValidatePostBuildSourceState(request);

        PrepareEarlyAppleRelease(context);
        if (!RunReleasePackageBuild(context))
            return result;

        var sharedReleaseVersion = request.ResolvedReleaseVersion ?? ResolveSharedReleaseVersion(spec, result);
        request.ResolvedReleaseVersion ??= sharedReleaseVersion;
        context.SharedReleaseVersion = sharedReleaseVersion;

        PrepareReleaseApplePlan(context);
        if (!RunReleaseTools(context))
            return result;
        if (!RunCoordinatedPackageRelease(context))
            return result;
        if (!StartDeferredAppleCheckpoint(context))
            return result;
        if (!RunReleaseApplePlan(context))
            return result;
        if (!StageReleaseOutputs(context))
            return result;
        if (!RunDeferredAppleMutation(context))
            return result;
        if (!PublishValidatedReleasePackages(context))
            return result;
        if (!PublishModuleOwnedPackages(context))
            return result;
        if (!PublishDeferredModule(context))
            return result;
        if (!PublishReleaseTargets(context))
            return result;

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
                    AppleContinue = request.AppleContinue,
                    AppleReplaceReview = request.AppleReplaceReview,
                    AppleConfirmReplacement = request.AppleConfirmReplacement,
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

        if (spec.Tools is not null && !UsesStandaloneToolDraft(spec, request) && (request.PublishToolGitHub ?? spec.Tools.GitHub.Publish))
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
                builtResult.ToolGitHubReleases = _gitHub.PublishDotNetToolGitHubReleases(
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
                builtResult.ToolGitHubReleases = _gitHub.PublishLegacyToolGitHubReleases(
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
            var unified = _gitHub.PublishUnifiedGitHubRelease(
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
        // The framework can also override the built module's matrix (for example net8.0), but PSPublishModule
        // itself only ships net472 and net10.0.
        var moduleImportFramework = string.Equals(effectiveModuleFramework, "net472", StringComparison.OrdinalIgnoreCase)
            ? "net472"
            : "net10.0";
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

    // A standalone tool draft has one tag for all runtimes. Never claim a mixed
    // release's tag, or redirect even a partially configured per-tool destination.
    internal static bool UsesStandaloneToolDraft(PowerForgeReleaseSpec spec, PowerForgeReleaseRequest request)
        => request.ToolsOnly && !request.ModuleOnly && !request.PackagesOnly && !request.AppleOnly &&
           request.PublishToolGitHub == true && request.PublishProjectGitHub is null &&
           !request.ModuleRunMode.HasValue && spec.Module is null && spec.Packages is null && spec.AppleApps is null &&
           spec.GitHub is { IsDraft: true, VersionSource: PowerForgeReleaseVersionSource.Assets } &&
           spec.Tools?.GitHub is
           {
               Publish: false, Owner: null, Repository: null, Token: null, TokenFilePath: null,
               TokenEnvName: null, TagTemplate: null, ReleaseNameTemplate: null,
               IsPreRelease: false, ReplaceExistingAssets: false, GenerateReleaseNotes: true
           };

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
            return UsesStandaloneToolDraft(spec, request);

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
