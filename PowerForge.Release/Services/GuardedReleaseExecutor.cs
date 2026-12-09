using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

/// <summary>
/// Runs the guarded public release bound to one exact Git checkout and writes its receipt.
/// </summary>
internal sealed partial class GuardedReleaseExecutor
{
    private readonly PowerForgeReleaseService _service;
    private readonly ILogger _logger;
    private readonly Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> _executePackages;

    internal GuardedReleaseExecutor(
        PowerForgeReleaseService service,
        ILogger logger,
        Func<ProjectBuildHostRequest, ProjectBuildConfiguration, string, ProjectBuildHostExecutionResult> executePackages)
    {
        _service = service;
        _logger = logger;
        _executePackages = executePackages;
    }

    /// <summary>Runs a version of the unified release bound to one exact Git checkout and writes its receipt.</summary>
    internal PowerForgeGuardedReleaseResult ExecuteGuarded(
        PowerForgeGuardedReleaseRequest operation,
        Func<PowerForgeModuleMetadataRequest, ModulePipelineResult>? prepareManifest = null)
    {
        var source = Path.GetFullPath(operation.ConfigPath);
        var root = ResolveGuardedReleaseRoot(source, operation.SourceRepositoryRoot, operation.CancellationToken);
        var version = operation.Version;
        var revision = operation.ExpectedSourceRevision.ToLowerInvariant();
        if (!Enum.IsDefined(typeof(PowerForgeGuardedReleaseOperation), operation.Operation))
            throw new InvalidOperationException("Unknown guarded release operation.");
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant) ||
            !Regex.IsMatch(revision, "^[0-9a-f]{40}$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Guarded release requires an exact x.y.z version and a full 40-character source commit.");
        if (AuthorizedConfigurationFileName.IsMatch(Path.GetFileName(source)))
            throw new InvalidOperationException("ConfigPath must identify a caller-owned source configuration.");

        var summary = new PowerForgeGuardedReleaseResult
        {
            Operation = operation.Operation.ToString(),
            Version = version,
            ReleaseSourceRoot = root,
            ToolCommit = GuardedToolCommit(),
            ReceiptPath = ResolveGuardedReceiptPath(root, operation.ReceiptPath)
        };
        var publish = operation.Operation == PowerForgeGuardedReleaseOperation.Publish;
        var metadata = operation.Operation == PowerForgeGuardedReleaseOperation.PrepareMetadata;
        var started = false;
        var stage = "Preflight";
        var created = new List<string>();
        string? evidence = null;
        object outcome;
        try
        {
            var localChanges = SourceTreeLocalChanges.TryCaptureCheckout(
                    root, new[] { summary.ReceiptPath! }, operation.CancellationToken)
                ?? throw new InvalidOperationException("Unable to read the Git status of the release checkout.");
            summary.SourceDirty = !localChanges.IsEmpty;
            summary.SourceDirtyPaths = localChanges.Paths;
            if (!localChanges.IsEmpty)
                _logger.Warn(SourceTreeLocalChanges.FormatWarning("The release checkout", localChanges.Paths));
            CheckGuardedSource(root, summary.ReceiptPath, new[] { source }, revision, localChanges);
            var raw = ReadCommittedGuardedInput(root, revision, source, operation.CancellationToken);
            var spec = LoadConfigurationContent(raw, source);
            var inputs = new List<string> { source };
            byte[]? dotNetConfiguration = null;
            string? dotNetConfigurationSource = null;
            if (!string.IsNullOrWhiteSpace(spec.Tools?.DotNetPublishConfigPath))
            {
                dotNetConfigurationSource = PathTokenProtection.GetFullPath(Path.GetDirectoryName(source)!, spec.Tools!.DotNetPublishConfigPath!);
                inputs.Add(dotNetConfigurationSource);
                dotNetConfiguration = ReadVerifiedDotNetConfiguration(root, revision, dotNetConfigurationSource, operation.CancellationToken);
            }

            string? moduleConfigurationHash = null;
            var moduleConfig = LoadGuardedModule(spec, source, root, path =>
            {
                var content = ReadCommittedGuardedInput(root, revision, path, operation.CancellationToken);
                moduleConfigurationHash = ModulePipelineConfigurationService.ComputeConfigurationHash(content);
                return content;
            });
            var module = spec.Module!;
            var manifest = module.ManifestPath!;
            inputs.AddRange(new[] { moduleConfig.ConfigPath, manifest });
            if (metadata && ResolveGuardedReadme(moduleConfig) is { } readme)
                inputs.Add(readme);
            CheckGuardedSource(root, summary.ReceiptPath, inputs, revision, localChanges);
            started = true;
            summary.Commit = revision;
            if (!string.IsNullOrWhiteSpace(operation.ExpectedToolRevision) &&
                !string.Equals(summary.ToolCommit, operation.ExpectedToolRevision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Expected PowerForge tool commit '{operation.ExpectedToolRevision}', received '{summary.ToolCommit ?? "unknown"}'.");

            var request = new PowerForgeReleaseRequest
            {
                ConfigPath = source,
                CancellationToken = operation.CancellationToken,
                PlanOnly = operation.Operation == PowerForgeGuardedReleaseOperation.Plan,
                PublishNuget = publish,
                PublishProjectGitHub = publish ? null : false,
                PublishToolGitHub = false,
                SkipAppleApps = true,
                ModuleHostPath = operation.ModuleHostPath,
                ModuleVersion = version,
                ModuleRunMode = publish ? ConfigurationGateMode.Publish : ConfigurationGateMode.Build,
                ModuleSkipInstall = true,
                ModuleSignModule = operation.Operation == PowerForgeGuardedReleaseOperation.Plan ? null : !metadata,
                SourceRepositoryRoot = publish ? root : null,
                ExpectedSourceRevision = publish ? revision : null,
                SourceLocalChangesAtStart = localChanges,
                GuardedReceiptPath = PathIsWithin(summary.ReceiptPath!, root) ? summary.ReceiptPath : null,
                GuardedModuleConfigurationHash = moduleConfigurationHash,
                GuardedDotNetConfigurationSourcePath = dotNetConfigurationSource
            };
            var packageConfig = spec.Packages ?? throw new InvalidOperationException("Guarded release requires a packages section.");
            if (!metadata)
                ValidateGuardedRecoveryConfiguration(spec, moduleConfig, version);
            ApplyGuardedReleaseConfiguration(spec, operation, revision);
            var moduleName = module.ModuleName!;
            if (publish)
                RequireGuardedConfirmation(operation);
            evidence = Path.Combine(Path.GetTempPath(), "PowerForge", "ReleaseEvidence", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(evidence);
            if (!metadata)
            {
                var packages = PlanGuardedPackages(packageConfig, request, evidence);
                var releaseInputs = packages.Select(project => project.CsprojPath).ToArray();
                inputs.AddRange(releaseInputs);
                CheckGuardedSource(root, summary.ReceiptPath, inputs, revision, localChanges);
                AssertCommittedGuardedVersion(manifest, packages, version);
                var packageIds = packages.SelectMany(project =>
                    DotNetRepositoryReleaseService.GetToolRuntimePackageIds(project).Append(project.PackageId)).ToArray();
                ValidateGuardedRegistryIdentifiers(moduleName, packageIds);
                ValidateGuardedSigning(spec, moduleConfig, summary, request.PlanOnly, Path.GetDirectoryName(source)!);
                if (publish)
                {
                    summary.GitHubRecovery = PrepareGuardedRecovery(spec, source, moduleConfig, moduleName, version, revision,
                        packageIds, evidence, operation.CancellationToken);
                    ApplyGuardedNuGetReadback(packageConfig, request, summary.GitHubRecovery, packageIds);
                    WriteGuardedProvenance(manifest, moduleName, version, spec.GitHub!, revision, !localChanges.IsEmpty, created);
                }
            }

            request.SourceInputPaths = inputs.ToArray();
            var effectivePath = Path.Combine(evidence, $".release.authorized.{version}.{revision}.json");
            WriteGuardedEffectiveConfiguration(spec, effectivePath, dotNetConfiguration);
            summary.EffectiveConfigPath = effectivePath;
            summary.EffectiveConfigSha256 = spec.LoadedConfigurationSha256;
            request.EffectiveConfigurationPath = effectivePath;
            stage = "Build";
            if (metadata)
            {
                outcome = PrepareGuardedMetadata(spec, request, moduleConfig, evidence,
                    prepareManifest ?? throw new InvalidOperationException("PrepareMetadata requires a module manifest host."),
                    paths => CheckGuardedSource(root, summary.ReceiptPath, inputs.Concat(paths), revision, localChanges));
                summary.Success = true;
            }
            else
            {
                var result = _service.Execute(spec, request);
                outcome = result;
                summary.Success = result.Success;
                summary.ErrorMessage = result.ErrorMessage;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!started)
                throw;
            summary.ErrorMessage = exception.Message;
            outcome = new JsonObject
            {
                ["Success"] = false,
                ["Status"] = "Failed",
                ["Stage"] = stage,
                ["Operation"] = summary.Operation,
                ["Version"] = version,
                ["ExpectedCommit"] = revision,
                ["ErrorMessage"] = exception.Message
            };
        }
        finally
        {
            foreach (var path in created)
            {
                try { File.Delete(path); }
                catch (IOException exception) { _logger.Warn($"Could not remove release provenance '{path}': {exception.Message}"); }
                catch (UnauthorizedAccessException exception) { _logger.Warn($"Could not remove release provenance '{path}': {exception.Message}"); }
            }
            if (evidence is not null && summary.EffectiveConfigPath is null)
            {
                try { Directory.Delete(evidence, recursive: true); }
                catch (IOException exception) { _logger.Warn($"Could not remove release evidence '{evidence}': {exception.Message}"); }
                catch (UnauthorizedAccessException exception) { _logger.Warn($"Could not remove release evidence '{evidence}': {exception.Message}"); }
            }
        }

        try
        {
            WriteGuardedReceipt(summary, outcome as JsonObject ??
                JsonSerializer.SerializeToNode(outcome, CreateJsonOptions())!.AsObject());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            summary.ReceiptError = $"Release execution reported {(summary.Success ? "success" : "failure")}, but its receipt could not be written to '{summary.ReceiptPath}': {exception.Message}";
        }
        return summary;
    }

    private static string? GuardedToolCommit()
    {
        var version = typeof(PowerForgeReleaseService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        var match = Regex.Match(version, @"\+([0-9a-fA-F]{40})$", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static void RequireGuardedConfirmation(PowerForgeGuardedReleaseRequest operation)
    {
        var suffix = string.IsNullOrWhiteSpace(operation.ExpectedToolRevision)
            ? string.Empty
            : $":tool:{operation.ExpectedToolRevision}";
        var expected = $"publish:{operation.Version}:{operation.ExpectedSourceRevision}{suffix}";
        if (!string.Equals(operation.PublicationConfirmation, expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"Publish confirmation must exactly equal '{expected}'.");
    }

    private DotNetRepositoryProjectResult[] PlanGuardedPackages(
        ProjectBuildConfiguration packages, PowerForgeReleaseRequest request, string evidence)
    {
        var priorPlanOutput = packages.PlanOutputPath;
        try
        {
            packages.PlanOutputPath = Path.Combine(evidence, "package-selection.json");
            var plan = _executePackages(new ProjectBuildHostRequest
            {
                ConfigPath = request.ConfigPath,
                ExecuteBuild = false,
                PlanOnly = true,
                Build = false,
                PublishNuget = false,
                PublishGitHub = false,
                CancellationToken = request.CancellationToken
            }, packages, request.ConfigPath);
            if (!plan.Success)
                throw new InvalidOperationException(plan.ErrorMessage ?? "Unable to resolve guarded package selection.");
            var projects = plan.Result.Release?.Projects.Where(project => project.IsPackable).ToArray()
                ?? Array.Empty<DotNetRepositoryProjectResult>();
            if (projects.Length == 0)
                throw new InvalidOperationException("Guarded publication requires at least one selected package project.");
            return projects;
        }
        finally { packages.PlanOutputPath = priorPlanOutput; }
    }

    private static void AssertCommittedGuardedVersion(
        string manifest, IEnumerable<DotNetRepositoryProjectResult> projects, string version)
    {
        if (!string.Equals(ModuleManifestValueReader.ReadTopLevelString(manifest, "ModuleVersion"), version, StringComparison.Ordinal))
            throw new InvalidOperationException($"Publish requires committed module version '{version}' in '{manifest}'.");
        foreach (var project in projects)
        {
            var versions = XDocument.Load(project.CsprojPath).Descendants()
                .Where(element => element.Name.LocalName == "VersionPrefix" || element.Name.LocalName == "PackageVersion")
                .Select(element => element.Value.Trim()).Where(value => value.Length > 0).Distinct().ToArray();
            if (versions.Length != 1 || !string.Equals(versions[0], version, StringComparison.Ordinal))
                throw new InvalidOperationException($"Publish requires committed project version '{version}' in '{project.CsprojPath}'.");
        }
    }
}
