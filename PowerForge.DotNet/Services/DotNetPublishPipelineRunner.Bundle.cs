using System.Diagnostics;
using System.Text;
using static PowerForge.DotNetPublishPlanner;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    internal DotNetPublishArtefactResult BuildBundle(
        DotNetPublishPlan plan,
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        DotNetPublishStep step,
        Action<string>? signingProgress = null)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (artefacts is null) throw new ArgumentNullException(nameof(artefacts));
        if (step is null) throw new ArgumentNullException(nameof(step));

        var bundleId = (step.BundleId ?? string.Empty).Trim();
        var target = (step.TargetName ?? string.Empty).Trim();
        var framework = (step.Framework ?? string.Empty).Trim();
        var runtime = (step.Runtime ?? string.Empty).Trim();
        var style = step.Style;

        if (string.IsNullOrWhiteSpace(bundleId))
            throw new InvalidOperationException($"Step '{step.Key}' is missing BundleId.");
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(framework) || string.IsNullOrWhiteSpace(runtime))
            throw new InvalidOperationException($"Step '{step.Key}' is missing target/framework/runtime metadata.");
        if (!style.HasValue)
            throw new InvalidOperationException($"Step '{step.Key}' is missing style metadata.");
        if (string.IsNullOrWhiteSpace(step.BundleOutputPath))
            throw new InvalidOperationException($"Step '{step.Key}' is missing bundle output path.");

        var bundle = (plan.Bundles ?? Array.Empty<DotNetPublishBundlePlan>())
            .FirstOrDefault(b => string.Equals(b.Id, bundleId, StringComparison.OrdinalIgnoreCase));
        if (bundle is null)
            throw new InvalidOperationException($"Bundle '{bundleId}' was not found in the plan.");

        var sourceArtefact = ResolveBundleSourceArtefact(
            artefacts,
            bundle.PrepareFromTarget,
            framework,
            runtime,
            style.Value,
            bundleId: null);

        if (sourceArtefact is null)
        {
            throw new InvalidOperationException(
                $"Bundle step '{step.Key}' could not find matching publish artefact for " +
                $"target='{bundle.PrepareFromTarget}', framework='{framework}', runtime='{runtime}', style='{style.Value}'.");
        }

        var sourceTargetPlan = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .FirstOrDefault(entry => string.Equals(entry.Name, sourceArtefact.Target, StringComparison.OrdinalIgnoreCase));
        DotNetPublishSignOptions? sign = sourceTargetPlan?.Publish?.Sign;
        DotNetPublishStep[] bundleProvenanceSteps = ResolveBundleProvenanceSteps(
            plan,
            artefacts,
            bundle,
            sourceArtefact,
            framework,
            runtime,
            style.Value);

        var outputDir = Path.GetFullPath(step.BundleOutputPath!);
        if (!plan.AllowOutputOutsideProjectRoot)
            DotNetPublishPaths.EnsurePathWithinRoot(plan.ProjectRoot, outputDir, $"Bundle '{bundleId}' output path");

        if (sign?.Enabled == true)
        {
            foreach (DotNetPublishStep provenanceStep in bundleProvenanceSteps)
            {
                _ = ReadPortableInventorySourceProvenance(
                    plan,
                    outputDir,
                    EnumerateBundleGeneratedArtefactPaths(artefacts),
                    provenanceStep);
            }
        }

        string outputBoundary = plan.AllowOutputOutsideProjectRoot
            ? outputDir
            : plan.ProjectRoot;
        DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(outputDir, outputBoundary, $"Bundle '{bundleId}' output path");

        if (bundle.ClearOutput && Directory.Exists(outputDir))
        {
            try { Directory.Delete(outputDir, recursive: true); }
            catch { /* best effort */ }
        }

        Directory.CreateDirectory(outputDir);
        var primaryDestination = string.IsNullOrWhiteSpace(bundle.PrimarySubdirectory)
            ? outputDir
            : DotNetPublishPaths.ResolvePath(outputDir, bundle.PrimarySubdirectory!);
        DotNetPublishPaths.EnsurePathWithinRoot(outputDir, primaryDestination, $"Bundle '{bundleId}' primary destination");
        DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(
            primaryDestination,
            outputDir,
            $"Bundle '{bundleId}' primary destination");
        Directory.CreateDirectory(primaryDestination);
        DotNetPublishPaths.DirectoryCopy(
            sourceArtefact.OutputDir, primaryDestination, outputDir, DotNetServicePackager.InstalledStateFileName);
        RemoveCopiedPortableEvidence(plan, sourceArtefact, primaryDestination);
        var bundleExecutables = new List<(string Runtime, string Path)>();
        AddCopiedBundleExecutable(plan, sourceArtefact, primaryDestination, bundleExecutables);
        string? copiedPrimaryExecutable = bundleExecutables.Select(entry => entry.Path).FirstOrDefault();
        var serviceDestinations = new List<string> { primaryDestination };

        foreach (var include in bundle.Includes ?? Array.Empty<DotNetPublishBundleIncludePlan>())
        {
            var includeFramework = string.IsNullOrWhiteSpace(include.Framework) ? framework : include.Framework!.Trim();
            var includeRuntime = string.IsNullOrWhiteSpace(include.Runtime) ? runtime : include.Runtime!.Trim();
            var includeStyle = include.Style ?? style.Value;

            var includeArtefact = ResolveBundleSourceArtefact(
                artefacts,
                include.Target,
                includeFramework,
                includeRuntime,
                includeStyle,
                bundleId: null);

            if (includeArtefact is null)
            {
                var message =
                    $"Bundle '{bundleId}' include '{include.Target}' has no matching publish artefact for " +
                    $"framework='{includeFramework}', runtime='{includeRuntime}', style='{includeStyle}'.";
                if (include.Required)
                    throw new InvalidOperationException(message);

                _logger.Warn(message);
                continue;
            }

            var includeDestination = string.IsNullOrWhiteSpace(include.Subdirectory)
                ? outputDir
                : DotNetPublishPaths.ResolvePath(outputDir, include.Subdirectory!);
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, includeDestination, $"Bundle '{bundleId}' include destination");
            DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(
                includeDestination,
                outputDir,
                $"Bundle '{bundleId}' include destination");
            Directory.CreateDirectory(includeDestination);
            DotNetPublishPaths.DirectoryCopy(
                includeArtefact.OutputDir, includeDestination, outputDir, DotNetServicePackager.InstalledStateFileName);
            RemoveCopiedPortableEvidence(plan, includeArtefact, includeDestination);
            AddCopiedBundleExecutable(plan, includeArtefact, includeDestination, bundleExecutables);
            serviceDestinations.Add(includeDestination);
        }

        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bundle"] = bundleId,
            ["target"] = target,
            ["rid"] = runtime,
            ["framework"] = framework,
            ["style"] = style.Value.ToString(),
            ["configuration"] = plan.Configuration,
            ["projectRoot"] = plan.ProjectRoot,
            ["output"] = outputDir,
            ["sourceOutput"] = sourceArtefact.OutputDir,
            ["primaryOutput"] = primaryDestination,
            ["zip"] = step.BundleZipPath ?? string.Empty
        };

        tokens["keepSymbols"] = (sourceTargetPlan?.Publish?.KeepSymbols ?? false).ToString();
        tokens["keepDocs"] = (sourceTargetPlan?.Publish?.KeepDocs ?? false).ToString();
        tokens["signEnabled"] = (sourceTargetPlan?.Publish?.Sign?.Enabled ?? false).ToString();

        CopyBundleItems(plan, bundle, outputDir, tokens);
        CopyBundleModules(plan, bundle, outputDir, tokens);
        GenerateBundleScripts(plan, bundle, outputDir, tokens, artefacts, bundleProvenanceSteps, signingProgress);
        RunBundleScripts(plan, bundle, tokens);
        if (bundle.PostProcess is not null)
        {
            _ = new PowerForgeBundlePostProcessService(_logger).Run(new PowerForgeBundlePostProcessRequest
            {
                ProjectRoot = plan.ProjectRoot,
                AllowOutputOutsideProjectRoot = plan.AllowOutputOutsideProjectRoot,
                BundleRoot = outputDir,
                BundleId = bundle.Id,
                TargetName = step.TargetName,
                Runtime = step.Runtime,
                Framework = step.Framework,
                Style = step.Style?.ToString(),
                Configuration = plan.Configuration,
                ZipPath = step.BundleZipPath,
                SourceOutputPath = sourceArtefact.OutputDir,
                PostProcess = bundle.PostProcess
            });

            SignBundlePostProcessFiles(plan, bundle, outputDir, artefacts, bundleProvenanceSteps, signingProgress);
        }

        void RefreshServiceFileLists()
        {
            foreach (var serviceDestination in serviceDestinations.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (DotNetServicePackager.RefreshPackageFileList(serviceDestination) is not null)
                    _logger.Info($"Refreshed the service package file list in '{serviceDestination}' for bundle '{bundleId}'.");
            }
        }

        // Archive evidence hashes the service metadata and is written outside the payload.
        if (bundle.Zip)
            RefreshServiceFileLists();

        string[] signedFilePaths = Array.Empty<string>();
        string[] evidencePaths = Array.Empty<string>();
        string? primaryExecutable = null;
        if (sign?.Enabled == true)
        {
            ValidateBundleSourceBeforeSigning(plan, outputDir, artefacts, bundleProvenanceSteps);
            signedFilePaths = _signer.TrySignOutput(outputDir, sign, signingProgress);
            primaryExecutable = ResolvePublishedProgram(sourceTargetPlan!, outputDir, runtime, recursive: true)
                ?? throw new InvalidOperationException(
                    $"Signed bundle '{bundleId}' does not contain a primary executable matching the configured project identity.");
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(primaryExecutable);
            string executableIdentity = ResolvePortableExecutableIdentity(
                versionInfo.ProductName,
                versionInfo.InternalName,
                versionInfo.OriginalFilename,
                primaryExecutable);
            if (!PortableExecutableIdentityMatches(executableIdentity, sourceTargetPlan!.ExecutableIdentities))
            {
                throw new InvalidOperationException(
                    $"Signed bundle executable identity '{executableIdentity}' does not match the configured " +
                    $"project identity for publish target '{sourceTargetPlan.Name}'.");
            }

            string portableVersion = FirstText(versionInfo.ProductVersion, versionInfo.FileVersion);
            PublishSourceProvenance.SourceProvenance provenance = CombineSourceProvenances(
                bundleProvenanceSteps
                    .Select(provenanceStep => ReadPortableInventorySourceProvenance(
                        plan,
                        outputDir,
                        EnumerateBundleGeneratedArtefactPaths(artefacts),
                        provenanceStep))
                    .ToArray());
            if (bundle.Zip && string.IsNullOrWhiteSpace(step.BundleZipPath))
                throw new InvalidOperationException($"Bundle '{bundle.Id}' ZIP path was not resolved.");
            (string inventoryPath, string signaturePath) = PowerForgePortablePayloadInventoryCms.ResolveEvidencePaths(
                outputDir,
                primaryExecutable,
                bundle.Zip,
                bundle.Zip ? step.BundleZipPath : null);
            if (bundle.Zip)
                Directory.CreateDirectory(Path.GetDirectoryName(inventoryPath)!);
            else
                PowerForgePortablePayloadInventoryCms.EnsureEvidencePathsAvailable(inventoryPath, signaturePath);
            PowerForgePortablePayloadInventory inventory = PowerForgePortablePayloadInventoryCms.Create(
                    outputDir,
                    sourceTargetPlan.Name,
                    runtime,
                    framework,
                    style.Value.ToString(),
                    provenance.Revision ?? string.Empty,
                    ComputePortableConfigurationPolicySha256(
                        sourceTargetPlan.Name,
                        sourceTargetPlan.Kind,
                        bundleId,
                        bundle.Zip,
                        sign),
                    primaryExecutable,
                    executableIdentity,
                    portableVersion,
                    signedFilePaths,
                    bundleId,
                    sourceDirty: provenance.Dirty is not false,
                    includeCompleteOutput: bundle.Zip,
                    excludePayloadFile: DotNetServicePackager.IsInstalledStateFile);
            inventory.BuildInputMode = DescribeBuildInputMode(plan);
            byte[] inventoryBytes = PowerForgePortablePayloadInventoryCms.Serialize(inventory);
            byte[] signatureBytes = _signer.SignPortableInventoryWithProgress(
                inventoryBytes,
                ResolvePortableInventorySigningOptions(signedFilePaths, sign),
                signingProgress, bundle.Id);
            if (bundle.Zip)
                PowerForgePortablePayloadInventoryCms.RewriteEvidenceFiles(inventoryPath, inventoryBytes, signaturePath, signatureBytes);
            else
                PowerForgePortablePayloadInventoryCms.WriteEvidenceFiles(inventoryPath, inventoryBytes, signaturePath, signatureBytes);
            evidencePaths = new[] { inventoryPath, signaturePath };
        }

        // Direct evidence ships beside the executable and hashes the executable only.
        if (!bundle.Zip)
            RefreshServiceFileLists();

        string? zipPath = null;
        if (bundle.Zip)
        {
            zipPath = CreateBundleZip(plan, bundle, outputDir, step.BundleZipPath);
            if (!string.IsNullOrWhiteSpace(zipPath))
            {
                foreach (IGrouping<string, (string Runtime, string Path)> runtimeGroup in
                         bundleExecutables.GroupBy(entry => entry.Runtime, StringComparer.OrdinalIgnoreCase))
                {
                    ZipArchiveUnixPermissionPatcher.ApplyArchiveExecutablePermissions(
                        runtimeGroup.Key,
                        outputDir,
                        zipPath!,
                        runtimeGroup.Select(entry => entry.Path).ToArray());
                }
            }
        }

        var summary = SummarizeDirectory(outputDir, runtime);
        if (primaryExecutable is null && sourceTargetPlan is not null)
        {
            // An included target can have a program with the same name, so prefer the one copied from the primary target.
            primaryExecutable = File.Exists(copiedPrimaryExecutable)
                ? copiedPrimaryExecutable
                : ResolvePublishedProgram(sourceTargetPlan, outputDir, runtime, recursive: true);
        }

        return new DotNetPublishArtefactResult
        {
            Category = DotNetPublishArtefactCategory.Bundle,
            Target = target,
            BundleId = bundleId,
            Kind = sourceArtefact.Kind,
            Runtime = runtime,
            Framework = framework,
            Style = style.Value,
            PublishDir = outputDir,
            OutputDir = outputDir,
            ZipPath = zipPath,
            Files = summary.Files,
            TotalBytes = summary.TotalBytes,
            ExePath = primaryExecutable,
            ExeBytes = primaryExecutable is null ? null : new FileInfo(primaryExecutable).Length,
            SignedFiles = signedFilePaths.Length,
            SignedFilePaths = signedFilePaths,
            EvidencePaths = evidencePaths
        };
    }

    internal static void RemoveCopiedPortableEvidence(
        DotNetPublishPlan plan,
        DotNetPublishArtefactResult sourceArtefact,
        string destinationRoot)
    {
        DotNetPublishTargetPlan? target = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .FirstOrDefault(entry => string.Equals(entry.Name, sourceArtefact.Target, StringComparison.OrdinalIgnoreCase));
        if (target?.Publish?.Sign?.Enabled != true)
            return;

        string[] sourceEvidencePaths = sourceArtefact.EvidencePaths;
        if (sourceEvidencePaths.Length != 2)
            throw new InvalidOperationException(
                $"Signed payload source '{sourceArtefact.Target}' is missing its publisher-owned release-inventory evidence.");
        string sourceRoot = Path.GetFullPath(sourceArtefact.OutputDir);
        foreach (string sourceEvidencePath in sourceEvidencePaths)
        {
            if (!File.Exists(sourceEvidencePath))
                throw new InvalidOperationException(
                    $"Signed bundle source '{sourceArtefact.Target}' is missing release-inventory evidence '{sourceEvidencePath}'.");

            string relativePath = PathNormalization.GetRelativePath(sourceRoot, Path.GetFullPath(sourceEvidencePath));
            // Detached ZIP evidence was never copied into the application payload.
            if (relativePath == ".." || relativePath.StartsWith("../", StringComparison.Ordinal) ||
                relativePath.StartsWith("..\\", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
                continue;
            string copiedPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
            DotNetPublishPaths.EnsurePathWithinRoot(destinationRoot, copiedPath, "Copied portable release-inventory evidence");
            if (!File.Exists(copiedPath) ||
                !string.Equals(
                    SigningEvidence.ComputeSha256(sourceEvidencePath),
                    SigningEvidence.ComputeSha256(copiedPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Copied release-inventory evidence for bundle source '{sourceArtefact.Target}' was not preserved exactly.");
            }

            File.Delete(copiedPath);
        }
    }

    private static IEnumerable<string> EnumerateBundleGeneratedArtefactPaths(
        IEnumerable<DotNetPublishArtefactResult> artefacts)
        => (artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
            .SelectMany(static artefact => new[]
            {
                artefact.PublishDir,
                artefact.OutputDir,
                artefact.ZipPath
            }.Concat(artefact.EvidencePaths))
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => path!);

    internal static void ValidateBundleSourceBeforeSigning(
        DotNetPublishPlan plan,
        string outputDir,
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        IReadOnlyList<DotNetPublishStep> provenanceSteps)
    {
        string[] generatedPaths = EnumerateBundleGeneratedArtefactPaths(artefacts).ToArray();
        foreach (DotNetPublishStep provenanceStep in provenanceSteps)
            _ = ReadPortableInventorySourceProvenance(plan, outputDir, generatedPaths, provenanceStep);
    }

    internal static DotNetPublishStep[] ResolveBundleProvenanceSteps(
        DotNetPublishPlan plan,
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        DotNetPublishBundlePlan bundle,
        DotNetPublishArtefactResult sourceArtefact,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        var steps = new List<DotNetPublishStep>
        {
            CreateBundleProvenanceStep(sourceArtefact)
        };
        foreach (DotNetPublishBundleIncludePlan include in bundle.Includes ?? Array.Empty<DotNetPublishBundleIncludePlan>())
        {
            string includeFramework = string.IsNullOrWhiteSpace(include.Framework) ? framework : include.Framework!.Trim();
            string includeRuntime = string.IsNullOrWhiteSpace(include.Runtime) ? runtime : include.Runtime!.Trim();
            DotNetPublishStyle includeStyle = include.Style ?? style;
            DotNetPublishArtefactResult? includeArtefact = ResolveBundleSourceArtefact(
                artefacts,
                include.Target,
                includeFramework,
                includeRuntime,
                includeStyle,
                bundleId: null);
            if (includeArtefact is null)
            {
                if (include.Required)
                {
                    throw new InvalidOperationException(
                        $"Bundle '{bundle.Id}' include '{include.Target}' has no matching publish artefact for " +
                        $"framework='{includeFramework}', runtime='{includeRuntime}', style='{includeStyle}'.");
                }
                continue;
            }
            steps.Add(CreateBundleProvenanceStep(includeArtefact));
        }

        return steps
            .GroupBy(BuildPublishProvenanceScopeKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }

    private static DotNetPublishStep CreateBundleProvenanceStep(DotNetPublishArtefactResult artefact)
        => new()
        {
            TargetName = artefact.Target,
            Framework = artefact.Framework,
            Runtime = artefact.Runtime,
            Style = artefact.Style
        };

    private static void AddCopiedBundleExecutable(
        DotNetPublishPlan plan,
        DotNetPublishArtefactResult artefact,
        string destinationRoot,
        ICollection<(string Runtime, string Path)> executablePaths)
    {
        DotNetPublishTargetPlan? target = (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .FirstOrDefault(entry => string.Equals(entry.Name, artefact.Target, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return;

        string? sourceExecutable = !string.IsNullOrWhiteSpace(artefact.ExePath) && File.Exists(artefact.ExePath)
            ? Path.GetFullPath(artefact.ExePath)
            : ResolvePublishedProgram(target, artefact.OutputDir, artefact.Runtime);
        if (string.IsNullOrWhiteSpace(sourceExecutable))
            return;

        string relativePath = PathNormalization.GetRelativePath(
            Path.GetFullPath(artefact.OutputDir),
            sourceExecutable!);
        string destinationPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
        if (File.Exists(destinationPath))
            executablePaths.Add((artefact.Runtime, destinationPath));
    }

    private static DotNetPublishArtefactResult? ResolveBundleSourceArtefact(
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        string target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string? bundleId)
    {
        return (artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
            .LastOrDefault(a =>
                string.Equals(a.Target, target, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Framework, framework, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Runtime, runtime, StringComparison.OrdinalIgnoreCase)
                && a.Style == style
                && string.Equals(a.BundleId, bundleId, StringComparison.OrdinalIgnoreCase)
                && (bundleId is null
                    ? a.Category == DotNetPublishArtefactCategory.Publish
                    : a.Category == DotNetPublishArtefactCategory.Bundle));
    }

    private void RunBundleScripts(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var script in bundle.Scripts ?? Array.Empty<DotNetPublishBundleScriptPlan>())
        {
            if (script is null) continue;

            var scriptPath = Path.GetFullPath(script.Path);
            var args = (script.Arguments ?? Array.Empty<string>())
                .Select(arg => ApplyTemplate(arg, tokens))
                .ToArray();
            var workingDirectory = string.IsNullOrWhiteSpace(script.WorkingDirectory)
                ? plan.ProjectRoot
                : DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(script.WorkingDirectory!, tokens));

            try
            {
                _logger.Info($"Bundle script -> {Path.GetFileName(scriptPath)} ({bundle.Id})");
                RunPowerShellScript(
                    scriptPath,
                    args,
                    workingDirectory,
                    TimeSpan.FromSeconds(Math.Max(1, script.TimeoutSeconds)),
                    script.PreferPwsh);
            }
            catch when (!script.Required)
            {
                _logger.Warn($"Bundle script failed but is optional: {scriptPath}");
            }
        }
    }

    private void CopyBundleItems(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        string outputDir,
        IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var item in bundle.CopyItems ?? Array.Empty<DotNetPublishBundleCopyItemPlan>())
        {
            if (item is null) continue;

            var source = DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(item.SourcePath, tokens));
            var destination = DotNetPublishPaths.ResolvePath(outputDir, ApplyTemplate(item.DestinationPath, tokens));
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, destination, $"Bundle '{bundle.Id}' copy destination");

            CopyBundlePath(
                source,
                destination,
                outputDir,
                item.Required,
                item.ClearDestination,
                $"Bundle '{bundle.Id}' copy item");
        }
    }

    private void CopyBundleModules(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        string outputDir,
        IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var module in bundle.ModuleIncludes ?? Array.Empty<DotNetPublishBundleModuleIncludePlan>())
        {
            if (module is null) continue;

            var moduleTokens = tokens.ToDictionary(
                token => token.Key,
                token => token.Value,
                StringComparer.OrdinalIgnoreCase);
            moduleTokens["moduleName"] = module.ModuleName;
            var source = DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(module.SourcePath, moduleTokens));
            var destination = DotNetPublishPaths.ResolvePath(outputDir, ApplyTemplate(module.DestinationPath, moduleTokens));
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, destination, $"Bundle '{bundle.Id}' module include destination");

            CopyBundlePath(
                source,
                destination,
                outputDir,
                module.Required,
                module.ClearDestination,
                $"Bundle '{bundle.Id}' module include '{module.ModuleName}'");
        }
    }

    private void GenerateBundleScripts(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        string outputDir,
        IReadOnlyDictionary<string, string> tokens,
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        IReadOnlyList<DotNetPublishStep> provenanceSteps,
        Action<string>? signingProgress)
    {
        foreach (var script in bundle.GeneratedScripts ?? Array.Empty<DotNetPublishBundleGeneratedScriptPlan>())
        {
            if (script is null) continue;

            var outputPath = DotNetPublishPaths.ResolvePath(outputDir, ApplyTemplate(script.OutputPath, tokens));
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, outputPath, $"Bundle '{bundle.Id}' generated script output path");
            DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(
                outputPath,
                outputDir,
                $"Bundle '{bundle.Id}' generated script output path");
            if (File.Exists(outputPath) && !script.Overwrite)
                throw new IOException($"Generated script already exists and Overwrite=false: {outputPath}");

            var templateName = script.TemplatePath ?? script.OutputPath;
            var template = script.Template;
            if (!string.IsNullOrWhiteSpace(script.TemplatePath))
            {
                var templatePath = DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(script.TemplatePath!, tokens));
                DotNetPublishPaths.EnsurePathWithinRoot(plan.ProjectRoot, templatePath, $"Bundle '{bundle.Id}' generated script template path");
                if (!File.Exists(templatePath))
                    throw new FileNotFoundException($"Generated script template not found for bundle '{bundle.Id}': {templatePath}", templatePath);
                templateName = templatePath;
                template = File.ReadAllText(templatePath, Encoding.UTF8);
            }

            var renderTokens = tokens.ToDictionary(
                token => token.Key,
                token => token.Value,
                StringComparer.OrdinalIgnoreCase);
            foreach (var token in script.Tokens ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                renderTokens[token.Key] = ApplyTemplate(token.Value ?? string.Empty, tokens);

            var rendered = ScriptTemplateRenderer.Render(templateName ?? "bundle generated script", template ?? string.Empty, renderTokens);
            var outputDirectory = Path.GetDirectoryName(outputPath)
                ?? throw new InvalidOperationException($"Cannot determine parent directory for generated script output: {outputPath}");
            Directory.CreateDirectory(outputDirectory);
            File.WriteAllText(outputPath, rendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            _logger.Info($"Generated bundle script -> {PathNormalization.GetRelativePath(outputDir, outputPath)} ({bundle.Id})");
            if (script.Sign is not null && script.Sign.Enabled)
            {
                ValidateBundleSourceBeforeSigning(plan, outputDir, artefacts, provenanceSteps);
                _ = _signer.TrySignFiles(new[] { outputPath }, outputDir, script.Sign, scope: $"bundle '{bundle.Id}' generated scripts", signingProgress);
            }
        }
    }

    private void CopyBundlePath(
        string source,
        string destination,
        string destinationBoundary,
        bool required,
        bool clearDestination,
        string description)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(destination, destinationBoundary, description + " destination");

        if (Directory.Exists(source))
        {
            if (clearDestination && Directory.Exists(destination))
                Directory.Delete(destination, recursive: true);
            else if (clearDestination && File.Exists(destination))
                File.Delete(destination);
            else if (!clearDestination && (Directory.Exists(destination) || File.Exists(destination)))
                throw new IOException($"{description}: destination already exists and ClearDestination=false: {destination}");

            DotNetPublishPaths.DirectoryCopy(
                source, destination, destinationBoundary, DotNetServicePackager.InstalledStateFileName);
            return;
        }

        if (File.Exists(source) && DotNetServicePackager.IsInstalledStateFile(source))
            return;

        if (File.Exists(source))
        {
            var destinationWasDirectory = Directory.Exists(destination);
            var destinationFile = destinationWasDirectory
                ? Path.Combine(destination, Path.GetFileName(source))
                : destination;
            DotNetPublishPaths.EnsureNoReparsePointsInExistingPath(
                destinationFile,
                destinationBoundary,
                description + " destination");

            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            if (clearDestination && destinationWasDirectory)
            {
                Directory.Delete(destination, recursive: true);
                Directory.CreateDirectory(destination);
            }
            if (clearDestination && File.Exists(destinationFile))
                File.Delete(destinationFile);
            if (!clearDestination && File.Exists(destinationFile))
                throw new IOException($"{description}: destination already exists and ClearDestination=false: {destinationFile}");
            File.Copy(source, destinationFile, overwrite: clearDestination);
            return;
        }

        var message = $"{description} source not found: {source}";
        if (required)
            throw new FileNotFoundException(message, source);

        _logger.Warn(message);
    }

    private string? CreateBundleZip(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        string outputDir,
        string? zipPathOverride)
    {
        try
        {
            var zipPath = string.IsNullOrWhiteSpace(zipPathOverride)
                ? null
                : Path.GetFullPath(zipPathOverride!);
            if (string.IsNullOrWhiteSpace(zipPath))
                throw new InvalidOperationException($"Bundle '{bundle.Id}' zip path was not resolved.");

            if (!plan.AllowOutputOutsideProjectRoot)
                DotNetPublishPaths.EnsurePathWithinRoot(plan.ProjectRoot, zipPath!, $"Bundle '{bundle.Id}' zip path");

            Directory.CreateDirectory(Path.GetDirectoryName(zipPath!)!);
            if (File.Exists(zipPath!))
                File.Delete(zipPath!);

            CreateDistributionZip(outputDir, zipPath!);
            return zipPath;
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to create zip for bundle '{bundle.Id}'. Error: {ex.Message}");
            return null;
        }
    }

    private void RunPowerShellScript(
        string scriptPath,
        IReadOnlyList<string> args,
        string workingDirectory,
        TimeSpan timeout,
        bool preferPwsh)
    {
        var runner = new PowerShellRunner();
        var result = runner.Run(new PowerShellRunRequest(
            scriptPath,
            args,
            timeout,
            preferPwsh: preferPwsh,
            workingDirectory: workingDirectory));

        if (result.ExitCode != 0)
        {
            var stderr = (result.StdErr ?? string.Empty).TrimEnd();
            var stdout = (result.StdOut ?? string.Empty).TrimEnd();
            var stderrTail = DotNetPublishProcessExecutor.TailLines(stderr, maxLines: 80, maxChars: 8000);
            var stdoutTail = DotNetPublishProcessExecutor.TailLines(stdout, maxLines: 80, maxChars: 8000);
            var message = ExtractLastNonEmptyLine(!string.IsNullOrWhiteSpace(stderrTail) ? stderrTail : stdoutTail);
            if (string.IsNullOrWhiteSpace(message))
                message = $"PowerShell script failed: {scriptPath}";

            throw new DotNetPublishCommandException(
                message,
                result.Executable,
                string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
                args.Prepend(scriptPath).Prepend("-File").ToArray(),
                result.ExitCode,
                stdout,
                stderr);
        }

        if (_logger.IsVerbose)
        {
            if (!string.IsNullOrWhiteSpace(result.StdOut)) _logger.Verbose(result.StdOut.TrimEnd());
            if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.Verbose(result.StdErr.TrimEnd());
        }
    }

    private void SignBundlePostProcessFiles(
        DotNetPublishPlan plan,
        DotNetPublishBundlePlan bundle,
        string outputDir,
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        IReadOnlyList<DotNetPublishStep> provenanceSteps,
        Action<string>? signingProgress)
    {
        var sign = bundle.PostProcess?.Sign;
        if (sign is null || !sign.Enabled)
            return;

        var patterns = NormalizeBundleSignPatterns(bundle.PostProcess?.SignPatterns, sign);
        var targets = FindBundleSignTargets(outputDir, patterns);
        ValidateBundleSourceBeforeSigning(plan, outputDir, artefacts, provenanceSteps);
        var signed = _signer.TrySignFiles(
            targets,
            outputDir,
            sign,
            scope: $"bundle '{bundle.Id}' files",
            progress: signingProgress);

        _logger.Info($"Bundle sign completed for '{bundle.Id}' -> {signed.Length}/{targets.Length} signed.");
    }

    internal static string[] NormalizeBundleSignPatterns(
        IReadOnlyList<string>? patterns,
        DotNetPublishSignOptions sign)
    {
        var normalized = (patterns ?? Array.Empty<string>())
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim().Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalized.Length > 0)
            return normalized;

        var defaults = new List<string> { "**/*.exe" };
        if (sign.IncludeDlls)
            defaults.Add("**/*.dll");
        return defaults.ToArray();
    }

    internal static string[] FindBundleSignTargets(string bundleRoot, IReadOnlyList<string>? patterns)
    {
        var root = Path.GetFullPath(bundleRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Bundle root was not found: {root}");

        var matches = new List<string>();
        foreach (var pattern in patterns ?? Array.Empty<string>())
        {
            var normalizedPattern = (pattern ?? string.Empty)
                .Trim()
                .Replace('\\', '/');
            if (normalizedPattern.Length == 0)
                continue;

            var exactPath = DotNetPublishPaths.ResolvePath(root, normalizedPattern);
            if (File.Exists(exactPath))
            {
                DotNetPublishPaths.EnsurePathWithinRoot(root, exactPath, "Bundle signing target");
                matches.Add(exactPath);
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var relative = DotNetPublishPaths.GetRelativePath(root, file).Replace('\\', '/');
                if (BundleSignPatternMatches(relative, normalizedPattern))
                    matches.Add(Path.GetFullPath(file));
            }
        }

        return matches
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool BundleSignPatternMatches(string relativePath, string pattern)
    {
        // Match full relative paths, bare basename globs, and rootless **/ globs used by bundle configs.
        if (WildcardMatch(relativePath, pattern))
            return true;

        var fileName = Path.GetFileName(relativePath);
        if (WildcardMatch(fileName, pattern))
            return true;

        if (pattern.StartsWith("**/", StringComparison.Ordinal))
            return WildcardMatch(relativePath, pattern.Substring("**/".Length));

        return false;
    }
}
