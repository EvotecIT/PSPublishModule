using System.Text.Json;
using System.Text.RegularExpressions;
using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

/// <summary>
/// Plans and runs the release's executable tool outputs: legacy tool and DotNet publish planning, request and signing
/// overrides, tool output selection, native PowerForge archives and the PowerForge tool lock manifest.
/// </summary>
internal sealed partial class ReleaseToolPlanner
{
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

    private readonly Func<PowerForgeToolReleaseSpec, string, PowerForgeReleaseRequest, PowerForgeToolReleasePlan> _planTools;
    private readonly Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, CancellationToken, PowerForgeToolReleaseResult> _runTools;
    private readonly Func<PowerForgeToolReleaseSpec, string, (DotNetPublishSpec Spec, string SourceConfigPath)> _loadDotNetToolsSpec;
    private readonly Func<DotNetPublishSpec, string, PowerForgeReleaseRequest, ISet<PowerForgeReleaseToolOutputKind>, DotNetPublishPlan> _planDotNetTools;
    private readonly Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, CancellationToken, DotNetPublishResult> _runDotNetTools;

    internal ReleaseToolPlanner(
        Func<PowerForgeToolReleaseSpec, string, PowerForgeReleaseRequest, PowerForgeToolReleasePlan> planTools,
        Func<PowerForgeToolReleasePlan, PowerForgeToolReleaseResult> runTools,
        Func<PowerForgeToolReleaseSpec, string, (DotNetPublishSpec Spec, string SourceConfigPath)> loadDotNetToolsSpec,
        Func<DotNetPublishSpec, string, PowerForgeReleaseRequest, ISet<PowerForgeReleaseToolOutputKind>, DotNetPublishPlan> planDotNetTools,
        Func<DotNetPublishPlan, DotNetPublishResult> runDotNetTools,
        Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, PowerForgeToolReleaseResult>? runToolsWithProgress,
        Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, DotNetPublishResult>? runDotNetToolsWithProgress,
        Func<DotNetPublishPlan, IDotNetPublishProgressReporter?, CancellationToken, DotNetPublishResult>? runDotNetToolsWithProgressAndCancellation,
        Func<PowerForgeToolReleasePlan, IPowerForgeReleaseProgressReporterV2?, CancellationToken, PowerForgeToolReleaseResult>? runToolsWithProgressAndCancellation)
    {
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
    }

    /// <summary>Plans a legacy Tools.Targets release.</summary>
    internal PowerForgeToolReleasePlan PlanTools(
        PowerForgeToolReleaseSpec tools,
        string configPath,
        PowerForgeReleaseRequest request)
        => _planTools(tools, configPath, request);

    /// <summary>Runs a planned legacy tool release.</summary>
    internal PowerForgeToolReleaseResult RunTools(
        PowerForgeToolReleasePlan plan,
        IPowerForgeReleaseProgressReporterV2? progress,
        CancellationToken cancellationToken)
        => _runTools(plan, progress, cancellationToken);

    /// <summary>Loads the DotNet publish specification the tool release uses.</summary>
    internal (DotNetPublishSpec Spec, string SourceConfigPath) LoadConfiguredDotNetToolsSpec(
        PowerForgeToolReleaseSpec tools,
        string releaseConfigPath)
        => _loadDotNetToolsSpec(tools, releaseConfigPath);

    /// <summary>Plans the DotNet publish tool release.</summary>
    internal DotNetPublishPlan PlanConfiguredDotNetTools(
        DotNetPublishSpec spec,
        string configPath,
        PowerForgeReleaseRequest request,
        ISet<PowerForgeReleaseToolOutputKind> selectedOutputs)
        => _planDotNetTools(spec, configPath, request, selectedOutputs);

    /// <summary>Runs a planned DotNet publish tool release.</summary>
    internal DotNetPublishResult RunDotNetTools(
        DotNetPublishPlan plan,
        IDotNetPublishProgressReporter? progress,
        CancellationToken cancellationToken)
        => _runDotNetTools(plan, progress, cancellationToken);

    internal static bool UsesDotNetToolWorkflow(PowerForgeToolReleaseSpec spec)
    {
        return spec.DotNetPublish is not null || !string.IsNullOrWhiteSpace(spec.DotNetPublishConfigPath);
    }

    internal static bool DotNetToolsConfigExists(PowerForgeToolReleaseSpec tools, string releaseConfigPath)
    {
        if (string.IsNullOrWhiteSpace(tools.DotNetPublishConfigPath))
            return false;

        var releaseConfigDirectory = Path.GetDirectoryName(releaseConfigPath) ?? Directory.GetCurrentDirectory();
        var configPath = Path.GetFullPath(Path.IsPathRooted(tools.DotNetPublishConfigPath)
            ? tools.DotNetPublishConfigPath!
            : Path.Combine(releaseConfigDirectory, tools.DotNetPublishConfigPath!));
        return File.Exists(configPath);
    }

    internal static void ApplyDotNetPublishProfileOverride(PowerForgeToolReleaseSpec tools)
    {
        if (tools.DotNetPublish is null || string.IsNullOrWhiteSpace(tools.DotNetPublishProfile))
            return;

        tools.DotNetPublish.Profile = tools.DotNetPublishProfile!.Trim();
    }

    internal static (DotNetPublishSpec Spec, string SourceConfigPath) LoadDotNetToolsSpec(PowerForgeToolReleaseSpec tools, string releaseConfigPath)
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

    internal static string ResolveDotNetPlanningConfigurationPath(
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

    internal static DotNetPublishPlan PlanDotNetTools(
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
}
