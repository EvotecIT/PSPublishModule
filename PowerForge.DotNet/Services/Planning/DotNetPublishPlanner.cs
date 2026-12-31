using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private const int DefaultCommandHookTimeoutSeconds = DotNetPublishCommandHook.DefaultTimeoutSeconds;

    private const string DefaultMsiPrepareStagingPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/payload";

    private const string DefaultMsiPrepareManifestPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/prepare.manifest.json";

    private const string DefaultMsiHarvestPathTemplate =
        "Artifacts/DotNetPublish/Msi/{installer}/{target}/{rid}/{framework}/{style}/harvest.wxs";

    private const string DefaultStorePackageOutputPathTemplate =
        "Artifacts/DotNetPublish/Store/{storePackage}/{target}/{rid}/{framework}/{style}";

    /// <summary>
    /// Resolves paths/defaults from <paramref name="spec"/> and produces an ordered execution plan.
    /// </summary>
    /// <param name="logger">Logger for planning diagnostics.</param>
    /// <param name="spec">Publish spec.</param>
    /// <param name="configPath">
    /// Optional path to the JSON config file. When provided, relative paths are resolved against its directory,
    /// unless <see cref="DotNetPublishDotNetOptions.ProjectRoot"/> is set.
    /// </param>
    /// <param name="enforceRequiredEnvironmentVariables">
    /// When true, missing required dotnet environment variables fail planning. Plan-only and validate-only callers
    /// can set this to false so configuration inspection does not require private feed credentials.
    /// </param>
    internal static DotNetPublishPlan Plan(
        ILogger logger,
        DotNetPublishSpec spec,
        string? configPath,
        bool enforceRequiredEnvironmentVariables)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        spec = ResolveProfile(spec);

        if (spec.Targets is null || spec.Targets.Length == 0)
            throw new ArgumentException("Targets must not be empty.", nameof(spec));

        var configDir = string.IsNullOrWhiteSpace(configPath)
            ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? Directory.GetCurrentDirectory();

        var projectRoot = string.IsNullOrWhiteSpace(spec.DotNet.ProjectRoot)
            ? configDir
            : DotNetPublishPaths.ResolvePath(configDir, spec.DotNet.ProjectRoot!);

        if (!Directory.Exists(projectRoot))
            throw new DirectoryNotFoundException($"ProjectRoot not found: {projectRoot}");

        var solutionPath = string.IsNullOrWhiteSpace(spec.DotNet.SolutionPath)
            ? null
            : DotNetPublishPaths.ResolvePath(projectRoot, spec.DotNet.SolutionPath!);

        if (!string.IsNullOrWhiteSpace(solutionPath) && !File.Exists(solutionPath))
            throw new FileNotFoundException($"SolutionPath not found: {solutionPath}");

        var cfg = string.IsNullOrWhiteSpace(spec.DotNet.Configuration) ? "Release" : spec.DotNet.Configuration.Trim();

        var projectCatalog = BuildProjectCatalog(spec.Projects, projectRoot);

        var msbuildProps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (spec.DotNet.MsBuildProperties is not null)
        {
            foreach (var kv in spec.DotNet.MsBuildProperties)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                msbuildProps[kv.Key.Trim()] = kv.Value ?? string.Empty;
            }
        }

        if (msbuildProps.TryGetValue("ArtifactsPath", out var artifactsPath) && !string.IsNullOrWhiteSpace(artifactsPath))
            msbuildProps["ArtifactsPath"] = DotNetPublishPaths.ResolvePath(projectRoot, artifactsPath);

        var targets = new List<DotNetPublishTargetPlan>();
        foreach (var t in spec.Targets)
        {
            if (t is null) continue;
            if (string.IsNullOrWhiteSpace(t.Name))
                throw new ArgumentException("Target.Name is required.", nameof(spec));
            if (t.Publish is null)
                throw new ArgumentException($"Target.Publish is required for '{t.Name}'.", nameof(spec));
            if (t.Publish.RenameTo?.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException(
                    $"Publish.RenameTo for '{t.Name}' must be a file name without folders: '{t.Publish.RenameTo}'.",
                    nameof(spec));
            foreach (string? path in new[] { t.Publish.Components?.ComponentListPath, t.Publish.Components?.LicensesPath })
            {
                if (!string.IsNullOrWhiteSpace(path) && !DotNetPublishComponents.IsInsideOutput(path!))
                    throw new ArgumentException(
                        $"Publish.Components for '{t.Name}' must name paths inside the publish output: '{path}'.",
                        nameof(spec));
            }

            var resolvedProjectPath = ResolveTargetProjectPath(projectRoot, t, projectCatalog);
            if (!File.Exists(resolvedProjectPath))
                throw new FileNotFoundException($"ProjectPath not found for '{t.Name}': {resolvedProjectPath}");

            var combos = ResolveTargetCombinations(t, spec);

            var frameworks = combos
                .Select(c => c.Framework)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var rids = combos
                .Select(c => c.Runtime)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var styles = combos
                .Select(c => c.Style)
                .Distinct()
                .ToArray();

            // Clone publish settings for the plan and force resolved runtimes.
            var publish = new DotNetPublishPublishOptions
            {
                Style = styles[0],
                Styles = styles,
                Framework = frameworks[0],
                Frameworks = frameworks,
                Runtimes = rids,
                OutputPath = t.Publish.OutputPath,
                UseStaging = t.Publish.UseStaging,
                ClearOutput = t.Publish.ClearOutput,
                Slim = t.Publish.Slim,
                KeepSymbols = t.Publish.KeepSymbols,
                KeepDocs = t.Publish.KeepDocs,
                PruneReferences = t.Publish.PruneReferences,
                Zip = t.Publish.Zip,
                ZipPath = t.Publish.ZipPath,
                ZipNameTemplate = t.Publish.ZipNameTemplate,
                RenameTo = t.Publish.RenameTo,
                ExecutableIdentity = t.Publish.ExecutableIdentity,
                ReadyToRun = t.Publish.ReadyToRun,
                MsBuildProperties = t.Publish.MsBuildProperties is null
                    ? null
                    : new Dictionary<string, string>(t.Publish.MsBuildProperties, StringComparer.OrdinalIgnoreCase),
                StyleOverrides = CloneStyleOverrides(t.Publish.StyleOverrides),
                Sign = ResolvePlanSigningOptions(
                    projectRoot,
                    spec.SigningProfiles,
                    t.Publish.SignProfile,
                    t.Publish.Sign,
                    t.Publish.SignOverrides,
                    $"Target '{t.Name.Trim()}'"),
                SignProfile = t.Publish.SignProfile,
                SignOverrides = DotNetPublishSigningProfileResolver.CloneSignPatch(t.Publish.SignOverrides),
                Service = CloneServicePackageOptions(t.Publish.Service),
                State = NormalizeStatePreservationOptions(t.Name.Trim(), t.Publish.State),
                Components = CloneComponentOptions(t.Publish.Components)
            };

            targets.Add(new DotNetPublishTargetPlan
            {
                Name = t.Name.Trim(),
                Kind = t.Kind,
                ProjectPath = resolvedProjectPath,
                Version = CsprojVersionEditor.TryGetVersion(resolvedProjectPath, out var projectVersion)
                    ? projectVersion
                    : null,
                ExecutableIdentities = ResolvePortableExecutableIdentities(
                    resolvedProjectPath,
                    t.Publish.ExecutableIdentity),
                Publish = publish,
                Combinations = combos
            });
        }

        var bundles = BuildBundlePlans(spec.Bundles, targets, projectRoot, spec.SigningProfiles);
        targets = OrderTargetsForBundleIncludes(targets, bundles);
        var installers = BuildInstallerPlans(spec.Installers, bundles, targets, projectCatalog, projectRoot, spec.SigningProfiles);
        var msiVersions = ResolveMsiVersionPlans(
            logger,
            projectRoot,
            spec.DotNet.AllowOutputOutsideProjectRoot,
            cfg,
            installers,
            targets);
        var storePackages = BuildStorePackagePlans(spec.StorePackages, targets, projectCatalog, projectRoot);

        var outputs = new DotNetPublishOutputs
        {
            ManifestJsonPath = string.IsNullOrWhiteSpace(spec.Outputs.ManifestJsonPath)
                ? DotNetPublishPaths.ResolvePath(projectRoot, Path.Combine("Artifacts", "DotNetPublish", "manifest.json"))
                : DotNetPublishPaths.ResolvePath(projectRoot, spec.Outputs.ManifestJsonPath!),
            ManifestTextPath = string.IsNullOrWhiteSpace(spec.Outputs.ManifestTextPath)
                ? DotNetPublishPaths.ResolvePath(projectRoot, Path.Combine("Artifacts", "DotNetPublish", "manifest.txt"))
                : DotNetPublishPaths.ResolvePath(projectRoot, spec.Outputs.ManifestTextPath!),
            ChecksumsPath = string.IsNullOrWhiteSpace(spec.Outputs.ChecksumsPath)
                ? null
                : DotNetPublishPaths.ResolvePath(projectRoot, spec.Outputs.ChecksumsPath!),
            RunReportPath = string.IsNullOrWhiteSpace(spec.Outputs.RunReportPath)
                ? null
                : DotNetPublishPaths.ResolvePath(projectRoot, spec.Outputs.RunReportPath!),
            RunReportMarkdownPath = string.IsNullOrWhiteSpace(spec.Outputs.RunReportMarkdownPath)
                ? null
                : DotNetPublishPaths.ResolvePath(projectRoot, spec.Outputs.RunReportMarkdownPath!)
        };

        var benchmarkGates = BuildBenchmarkGatePlans(spec.BenchmarkGates, projectRoot);
        var hooks = NormalizeCommandHooks(spec.Hooks);

        if (!spec.DotNet.AllowManifestOutsideProjectRoot)
        {
            if (!string.IsNullOrWhiteSpace(outputs.ManifestJsonPath))
                DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputs.ManifestJsonPath!, "ManifestJsonPath");
            if (!string.IsNullOrWhiteSpace(outputs.ManifestTextPath))
                DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputs.ManifestTextPath!, "ManifestTextPath");
            if (!string.IsNullOrWhiteSpace(outputs.ChecksumsPath))
                DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputs.ChecksumsPath!, "ChecksumsPath");
            if (!string.IsNullOrWhiteSpace(outputs.RunReportPath))
                DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputs.RunReportPath!, "RunReportPath");
            if (!string.IsNullOrWhiteSpace(outputs.RunReportMarkdownPath))
                DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputs.RunReportMarkdownPath!, "RunReportMarkdownPath");
        }

        if (!spec.DotNet.AllowOutputOutsideProjectRoot)
        {
            foreach (var target in targets)
            {
                foreach (var combo in target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                {
                    var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["target"] = target.Name,
                        ["rid"] = combo.Runtime,
                        ["framework"] = combo.Framework,
                        ["style"] = combo.Style.ToString(),
                        ["configuration"] = cfg
                    };

                    var outputTemplate = string.IsNullOrWhiteSpace(target.Publish.OutputPath)
                        ? Path.Combine("Artifacts", "DotNetPublish", "{target}", "{rid}", "{framework}", "{style}")
                        : target.Publish.OutputPath!;

                    var outputPath = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(outputTemplate, tokens));
                    DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, outputPath, $"Target '{target.Name}' output path");

                    var zipNameTemplate = string.IsNullOrWhiteSpace(target.Publish.ZipNameTemplate)
                        ? "{target}-{framework}-{rid}-{style}.zip"
                        : target.Publish.ZipNameTemplate!;
                    var zipName = ApplyTemplate(zipNameTemplate, tokens);
                    if (!zipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        zipName += ".zip";

                    var zipPath = string.IsNullOrWhiteSpace(target.Publish.ZipPath)
                        ? Path.Combine(Path.GetDirectoryName(outputPath)!, zipName)
                        : DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(target.Publish.ZipPath!, tokens));
                    DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, zipPath, $"Target '{target.Name}' zip path");
                }
            }

            foreach (var bundle in bundles)
            {
                var sourceTarget = targets.FirstOrDefault(t => string.Equals(t.Name, bundle.PrepareFromTarget, StringComparison.OrdinalIgnoreCase));
                if (sourceTarget is null)
                    continue;

                foreach (var combo in sourceTarget.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                {
                    if (!BundleMatchesCombo(bundle, combo))
                        continue;

                    var bundleStep = CreateBundleStep(projectRoot, cfg, bundle, sourceTarget.Name, combo);
                    DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, bundleStep.BundleOutputPath!, $"Bundle '{bundle.Id}' output path");
                    if (!string.IsNullOrWhiteSpace(bundleStep.BundleZipPath))
                        DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, bundleStep.BundleZipPath!, $"Bundle '{bundle.Id}' zip path");
                }
            }

            foreach (var storePackage in storePackages)
            {
                var sourceTarget = targets.FirstOrDefault(t => string.Equals(t.Name, storePackage.PrepareFromTarget, StringComparison.OrdinalIgnoreCase));
                if (sourceTarget is null)
                    continue;

                foreach (var combo in sourceTarget.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                {
                    if (!StorePackageMatchesCombo(storePackage, combo))
                        continue;

                    var storeStep = CreateStorePackageStep(projectRoot, cfg, storePackage, sourceTarget.Name, combo);
                    DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, storeStep.StorePackageOutputPath!, $"Store package '{storePackage.Id}' output path");
                }
            }
        }

        var steps = new List<DotNetPublishStep>();
        var bundleOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bundleZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var msiStagingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var msiManifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var msiHarvestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installerOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var storeOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var distinctRuntimes = targets
            .SelectMany(t => t.Publish.Runtimes ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (spec.DotNet.Clean)
            steps.Add(new DotNetPublishStep { Key = "clean", Kind = DotNetPublishStepKind.Clean, Title = "Clean" });

        AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.BeforeRestore, cfg, targetName: null, framework: null, runtime: null, style: null, bundleId: null);

        if (spec.DotNet.Restore)
        {
            if (spec.DotNet.NoRestoreInPublish && distinctRuntimes.Length > 0)
            {
                foreach (var rid in distinctRuntimes)
                {
                    steps.Add(new DotNetPublishStep
                    {
                        Key = $"restore:{rid}",
                        Kind = DotNetPublishStepKind.Restore,
                        Title = "Restore",
                        Runtime = rid
                    });
                }
            }
            else
            {
                steps.Add(new DotNetPublishStep { Key = "restore", Kind = DotNetPublishStepKind.Restore, Title = "Restore" });
            }
        }

        AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.BeforeBuild, cfg, targetName: null, framework: null, runtime: null, style: null, bundleId: null);

        var buildPerCombination = spec.DotNet.Build
            && spec.DotNet.NoBuildInPublish
            && distinctRuntimes.Length > 0;

        if (spec.DotNet.Build && !buildPerCombination)
        {
            steps.Add(new DotNetPublishStep { Key = "build", Kind = DotNetPublishStepKind.Build, Title = "Build" });
        }

        foreach (var t in targets)
        {
            foreach (var combo in t.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            {
                if (buildPerCombination && !TargetUsesPublishMsiVersionProperties(
                    installers,
                    msiVersions,
                    t.Name,
                    combo.Framework,
                    combo.Runtime,
                    combo.Style))
                {
                    steps.Add(new DotNetPublishStep
                    {
                        Key = $"build:{t.Name}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
                        Kind = DotNetPublishStepKind.Build,
                        Title = "Build",
                        TargetName = t.Name,
                        Framework = combo.Framework,
                        Runtime = combo.Runtime,
                        Style = combo.Style
                    });
                }

                AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.BeforeTargetPublish, cfg, t.Name, combo.Framework, combo.Runtime, combo.Style, bundleId: null);

                var key = $"publish:{t.Name}:{combo.Framework}:{combo.Runtime}:{combo.Style}";
                steps.Add(new DotNetPublishStep
                {
                    Key = key,
                    Kind = DotNetPublishStepKind.Publish,
                    Title = "Publish",
                    TargetName = t.Name,
                    Framework = combo.Framework,
                    Runtime = combo.Runtime,
                    Style = combo.Style
                });

                AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.AfterTargetPublish, cfg, t.Name, combo.Framework, combo.Runtime, combo.Style, bundleId: null);

                if (t.Publish.Service?.Lifecycle?.Enabled == true
                    && t.Publish.Service.Lifecycle.Mode == DotNetPublishServiceLifecycleMode.Step)
                {
                    steps.Add(new DotNetPublishStep
                    {
                        Key = $"service.lifecycle:{t.Name}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
                        Kind = DotNetPublishStepKind.ServiceLifecycle,
                        Title = "Service lifecycle",
                        TargetName = t.Name,
                        Framework = combo.Framework,
                        Runtime = combo.Runtime,
                        Style = combo.Style
                    });
                }

                foreach (var bundle in bundles.Where(b => string.Equals(b.PrepareFromTarget, t.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!BundleMatchesCombo(bundle, combo))
                        continue;

                    var bundleStep = CreateBundleStep(projectRoot, cfg, bundle, t.Name, combo);
                    if (!spec.DotNet.AllowOutputOutsideProjectRoot)
                    {
                        DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, bundleStep.BundleOutputPath!, $"Bundle '{bundle.Id}' output path");
                        if (!string.IsNullOrWhiteSpace(bundleStep.BundleZipPath))
                            DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, bundleStep.BundleZipPath!, $"Bundle '{bundle.Id}' zip path");
                    }

                    if (!bundleOutputPaths.Add(bundleStep.BundleOutputPath!))
                    {
                        throw new InvalidOperationException(
                            $"Bundle '{bundle.Id}' output path collision detected: {bundleStep.BundleOutputPath}. " +
                            "Use unique bundle IDs or path templates.");
                    }

                    if (!string.IsNullOrWhiteSpace(bundleStep.BundleZipPath) && !bundleZipPaths.Add(bundleStep.BundleZipPath!))
                    {
                        throw new InvalidOperationException(
                            $"Bundle '{bundle.Id}' zip path collision detected: {bundleStep.BundleZipPath}. " +
                            "Use unique bundle IDs or path templates.");
                    }

                    AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.BeforeBundle, cfg, t.Name, combo.Framework, combo.Runtime, combo.Style, bundle.Id);
                    steps.Add(bundleStep);
                    AddCommandHookSteps(steps, hooks, DotNetPublishCommandHookPhase.AfterBundle, cfg, t.Name, combo.Framework, combo.Runtime, combo.Style, bundle.Id);
                }

                foreach (var installer in installers.Where(i => string.Equals(i.PrepareFromTarget, t.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!InstallerMatchesCombo(installer, combo))
                        continue;

                    if (installer.Kind == DotNetPublishInstallerKind.Debian)
                    {
                        var debianStep = CreateDebianPackageStep(projectRoot, cfg, installer, t.Name, combo);
                        if (!spec.DotNet.AllowOutputOutsideProjectRoot)
                            DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, debianStep.InstallerOutputPath!, $"Installer '{installer.Id}' output path");
                        if (!installerOutputPaths.Add(debianStep.InstallerOutputPath!))
                        {
                            throw new InvalidOperationException(
                                $"Installer '{installer.Id}' output path collision detected: {debianStep.InstallerOutputPath}. " +
                                "Use unique installer IDs or path templates.");
                        }

                        steps.Add(debianStep);
                        continue;
                    }

                    if (installer.Kind == DotNetPublishInstallerKind.MacApp)
                    {
                        var macAppStep = CreateMacAppPackageStep(projectRoot, cfg, installer, t.Name, combo);
                        if (!spec.DotNet.AllowOutputOutsideProjectRoot)
                            DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, macAppStep.InstallerOutputPath!, $"Installer '{installer.Id}' output path");
                        if (!installerOutputPaths.Add(macAppStep.InstallerOutputPath!))
                        {
                            throw new InvalidOperationException(
                                $"Installer '{installer.Id}' output path collision detected: {macAppStep.InstallerOutputPath}. " +
                                "Use unique installer IDs or path templates.");
                        }

                        steps.Add(macAppStep);
                        continue;
                    }

                    var msiStep = CreateMsiPrepareStep(projectRoot, cfg, installer, t.Name, combo);
                    if (!spec.DotNet.AllowOutputOutsideProjectRoot)
                    {
                        DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, msiStep.StagingPath!, $"Installer '{installer.Id}' staging path");
                        DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, msiStep.ManifestPath!, $"Installer '{installer.Id}' manifest path");
                        if (!string.IsNullOrWhiteSpace(msiStep.HarvestPath))
                            DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, msiStep.HarvestPath!, $"Installer '{installer.Id}' harvest path");
                    }

                    if (!msiStagingPaths.Add(msiStep.StagingPath!))
                    {
                        throw new InvalidOperationException(
                            $"Installer '{installer.Id}' staging path collision detected: {msiStep.StagingPath}. " +
                            "Use unique installer IDs or path templates.");
                    }

                    if (!msiManifestPaths.Add(msiStep.ManifestPath!))
                    {
                        throw new InvalidOperationException(
                            $"Installer '{installer.Id}' manifest path collision detected: {msiStep.ManifestPath}. " +
                            "Use unique installer IDs or path templates.");
                    }

                    if (!string.IsNullOrWhiteSpace(msiStep.HarvestPath) && !msiHarvestPaths.Add(msiStep.HarvestPath!))
                    {
                        throw new InvalidOperationException(
                            $"Installer '{installer.Id}' harvest path collision detected: {msiStep.HarvestPath}. " +
                            "Use unique installer IDs or path templates.");
                    }

                    steps.Add(msiStep);

                    var msiBuildStep = CreateMsiBuildStep(installer, t.Name, combo);
                    if (msiBuildStep is not null)
                    {
                        steps.Add(msiBuildStep);

                        var msiSignStep = CreateMsiSignStep(installer, t.Name, combo);
                        if (msiSignStep is not null)
                            steps.Add(msiSignStep);
                    }
                }

                foreach (var storePackage in storePackages.Where(i => string.Equals(i.PrepareFromTarget, t.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!StorePackageMatchesCombo(storePackage, combo))
                        continue;

                    var storeStep = CreateStorePackageStep(projectRoot, cfg, storePackage, t.Name, combo);
                    if (!spec.DotNet.AllowOutputOutsideProjectRoot)
                        DotNetPublishPaths.EnsurePathWithinRoot(projectRoot, storeStep.StorePackageOutputPath!, $"Store package '{storePackage.Id}' output path");

                    if (!storeOutputPaths.Add(storeStep.StorePackageOutputPath!))
                    {
                        throw new InvalidOperationException(
                            $"Store package '{storePackage.Id}' output path collision detected: {storeStep.StorePackageOutputPath}. " +
                            "Use unique store package IDs or path templates.");
                    }

                    steps.Add(storeStep);
                }
            }
        }

        foreach (var gate in benchmarkGates.Where(g => g.Enabled))
        {
            steps.Add(new DotNetPublishStep
            {
                Key = $"benchmark.extract:{gate.Id}",
                Kind = DotNetPublishStepKind.BenchmarkExtract,
                Title = "Benchmark extract",
                GateId = gate.Id
            });
            steps.Add(new DotNetPublishStep
            {
                Key = $"benchmark.gate:{gate.Id}",
                Kind = DotNetPublishStepKind.BenchmarkGate,
                Title = "Benchmark gate",
                GateId = gate.Id
            });
        }

        steps.Add(new DotNetPublishStep { Key = "manifest", Kind = DotNetPublishStepKind.Manifest, Title = "Write manifest" });

        string sourceRevision = PublishSourceProvenance.ReadGitText(projectRoot, "rev-parse HEAD")?.Trim()
            ?? Environment.GetEnvironmentVariable("GITHUB_SHA")?.Trim()
            ?? string.Empty;
        if ((sourceRevision.Length != 40 && sourceRevision.Length != 64) ||
            sourceRevision.Any(character => !Uri.IsHexDigit(character)))
            sourceRevision = string.Empty;

        Dictionary<string, DotNetPublishEnvironmentVariable> normalizedEnvironmentVariables =
            CloneEnvironmentVariables(spec.DotNet.EnvironmentVariables) ??
            new Dictionary<string, DotNetPublishEnvironmentVariable>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string?> resolvedEnvironmentVariables = ResolveDotNetEnvironmentVariables(
            normalizedEnvironmentVariables,
            projectRoot,
            enforceRequiredEnvironmentVariables);
        string[] controlledBuildEnvironmentVariableNames =
            normalizedEnvironmentVariables
            .Where(entry =>
                entry.Value?.Secret == false &&
                resolvedEnvironmentVariables.ContainsKey(entry.Key))
            .Select(entry => entry.Key)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var plan = new DotNetPublishPlan
        {
            ProjectRoot = projectRoot,
            ConfigurationInputPaths = !string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath)
                ? new[] { Path.GetFullPath(configPath) }
                : Array.Empty<string>(),
            SourceRevision = sourceRevision,
            AllowOutputOutsideProjectRoot = spec.DotNet.AllowOutputOutsideProjectRoot,
            AllowManifestOutsideProjectRoot = spec.DotNet.AllowManifestOutsideProjectRoot,
            LockedOutputGuard = spec.DotNet.LockedOutputGuard,
            OnLockedOutput = spec.DotNet.OnLockedOutput,
            LockedOutputSampleLimit = spec.DotNet.LockedOutputSampleLimit < 1 ? 1 : spec.DotNet.LockedOutputSampleLimit,
            Configuration = cfg,
            SolutionPath = solutionPath,
            Restore = spec.DotNet.Restore,
            Clean = spec.DotNet.Clean,
            Build = spec.DotNet.Build,
            NoRestoreInPublish = spec.DotNet.NoRestoreInPublish,
            NoBuildInPublish = spec.DotNet.NoBuildInPublish,
            UseControlledSourceProvenance = spec.DotNet.UseControlledSourceProvenance,
            MsBuildProperties = msbuildProps,
            TrustedBuildPackages = NormalizeStrings(spec.DotNet.TrustedBuildPackages),
            EnvironmentVariables = resolvedEnvironmentVariables,
            ControlledBuildEnvironmentVariableNames = controlledBuildEnvironmentVariableNames,
            Targets = targets.ToArray(),
            Bundles = bundles,
            Installers = installers,
            MsiVersions = msiVersions,
            StorePackages = storePackages,
            BenchmarkGates = benchmarkGates,
            Outputs = outputs,
            Steps = steps.ToArray()
        };
        ValidateGeneratedOutputOwnership(plan);
        return plan;
    }

    private static void ValidateGeneratedOutputOwnership(DotNetPublishPlan plan)
    {
        string[] sourceInputs = (plan.ConfigurationInputPaths ?? Array.Empty<string>())
            .Concat((plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>()).Select(target => target.ProjectPath))
            .Concat(string.IsNullOrWhiteSpace(plan.SolutionPath) ? Array.Empty<string>() : new[] { plan.SolutionPath! })
            .Concat(EnumerateBundleSourceInputs(plan))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        var generatedDirectories = new List<(string Path, string Name)>();
        foreach (DotNetPublishTargetPlan target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            foreach (DotNetPublishTargetCombination combination in target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            {
                var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["target"] = target.Name,
                    ["rid"] = combination.Runtime,
                    ["framework"] = combination.Framework,
                    ["style"] = combination.Style.ToString(),
                    ["configuration"] = plan.Configuration
                };
                string outputTemplate = string.IsNullOrWhiteSpace(target.Publish.OutputPath)
                    ? Path.Combine("Artifacts", "DotNetPublish", "{target}", "{rid}", "{framework}", "{style}")
                    : target.Publish.OutputPath!;
                string? releaseVersion = ResolvePublishReleaseVersion(
                    plan,
                    target.Name,
                    combination.Framework,
                    combination.Runtime,
                    combination.Style) ?? target.Version;
                if (outputTemplate.IndexOf("{version}", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (string.IsNullOrWhiteSpace(releaseVersion))
                    {
                        throw new InvalidOperationException(
                            $"Target '{target.Name}' output path uses '{{version}}', but no active publish version plan resolved a value.");
                    }
                    tokens["version"] = releaseVersion!;
                }
                generatedDirectories.Add((
                    DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(outputTemplate, tokens)),
                    $"Target '{target.Name}' output path"));
            }
        }
        foreach (DotNetPublishStep step in plan.Steps ?? Array.Empty<DotNetPublishStep>())
        {
            if (!string.IsNullOrWhiteSpace(step.BundleOutputPath))
                generatedDirectories.Add((step.BundleOutputPath!, $"Bundle '{step.BundleId}' output path"));
            if (!string.IsNullOrWhiteSpace(step.StagingPath))
                generatedDirectories.Add((step.StagingPath!, $"Installer '{step.InstallerId}' staging path"));
            if (!string.IsNullOrWhiteSpace(step.StorePackageOutputPath))
                generatedDirectories.Add((step.StorePackageOutputPath!, $"Store package '{step.StorePackageId}' output path"));
        }

        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach ((string generatedPath, string name) in generatedDirectories)
        {
            string output = PathNormalization.GetFullDirectoryPath(generatedPath);
            string? coveredInput = sourceInputs.FirstOrDefault(input =>
                PathContainment.IsWithin(output, input, comparison: comparison));
            if (coveredInput is not null)
            {
                throw new InvalidOperationException(
                    $"{name} cannot contain source input '{coveredInput}'. Configure a dedicated generated-output directory.");
            }
        }
    }
}
