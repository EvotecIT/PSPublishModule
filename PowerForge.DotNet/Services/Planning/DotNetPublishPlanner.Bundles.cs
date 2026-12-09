using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishBundlePlan[] BuildBundlePlans(
        IEnumerable<DotNetPublishBundle>? bundles,
        IEnumerable<DotNetPublishTargetPlan>? targets,
        string projectRoot,
        IReadOnlyDictionary<string, DotNetPublishSignOptions>? signingProfiles)
    {
        var targetPlans = (targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
            .ToArray();
        var targetMap = targetPlans.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        var plans = new List<DotNetPublishBundlePlan>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var bundle in bundles ?? Array.Empty<DotNetPublishBundle>())
        {
            if (bundle is null) continue;
            var id = (bundle.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Bundles[].Id is required.");
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate bundle ID detected: {id}");

            var sourceTarget = (bundle.PrepareFromTarget ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(sourceTarget))
                throw new ArgumentException($"Bundles['{id}'].PrepareFromTarget is required.");
            if (!targetMap.TryGetValue(sourceTarget, out var sourceTargetPlan))
                throw new ArgumentException($"Bundle '{id}' references unknown PrepareFromTarget '{sourceTarget}'.");

            var runtimes = NormalizeStrings(bundle.Runtimes);
            var frameworks = NormalizeStrings(bundle.Frameworks);
            var styles = NormalizeStyles(bundle.Styles);
            var matchingCombinations = (sourceTargetPlan.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                .Where(combo => InstallerMatchesCombo(runtimes, frameworks, styles, combo))
                .ToArray();
            if (matchingCombinations.Length == 0)
            {
                throw new ArgumentException(
                    $"Bundle '{id}' does not match any publish combination for target '{sourceTarget}'. " +
                    $"{BuildInstallerFilterSummary(runtimes, frameworks, styles)}");
            }

            var includePlans = new List<DotNetPublishBundleIncludePlan>();
            foreach (var include in bundle.Includes ?? Array.Empty<DotNetPublishBundleInclude>())
            {
                if (include is null) continue;
                var includeTarget = (include.Target ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(includeTarget))
                    throw new ArgumentException($"Bundle '{id}' include Target is required.");
                if (!targetMap.ContainsKey(includeTarget))
                    throw new ArgumentException($"Bundle '{id}' references unknown include target '{includeTarget}'.");

                includePlans.Add(new DotNetPublishBundleIncludePlan
                {
                    Target = includeTarget,
                    Subdirectory = string.IsNullOrWhiteSpace(include.Subdirectory) ? null : include.Subdirectory!.Trim(),
                    Framework = string.IsNullOrWhiteSpace(include.Framework) ? null : include.Framework!.Trim(),
                    Runtime = string.IsNullOrWhiteSpace(include.Runtime) ? null : include.Runtime!.Trim(),
                    Style = include.Style,
                    Required = include.Required
                });
            }

            var copyItemPlans = new List<DotNetPublishBundleCopyItemPlan>();
            foreach (var item in bundle.CopyItems ?? Array.Empty<DotNetPublishBundleCopyItem>())
            {
                if (item is null) continue;
                if (string.IsNullOrWhiteSpace(item.SourcePath))
                    throw new ArgumentException($"Bundle '{id}' CopyItems[] requires SourcePath.");
                if (string.IsNullOrWhiteSpace(item.DestinationPath))
                    throw new ArgumentException($"Bundle '{id}' CopyItems[] requires DestinationPath.");

                copyItemPlans.Add(new DotNetPublishBundleCopyItemPlan
                {
                    SourcePath = item.SourcePath.Trim(),
                    DestinationPath = item.DestinationPath.Trim(),
                    Required = item.Required,
                    ClearDestination = item.ClearDestination
                });
            }

            var moduleIncludePlans = new List<DotNetPublishBundleModuleIncludePlan>();
            foreach (var module in bundle.ModuleIncludes ?? Array.Empty<DotNetPublishBundleModuleInclude>())
            {
                if (module is null) continue;
                var moduleName = (module.ModuleName ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(moduleName))
                    throw new ArgumentException($"Bundle '{id}' ModuleIncludes[] requires ModuleName.");
                if (string.IsNullOrWhiteSpace(module.SourcePath))
                    throw new ArgumentException($"Bundle '{id}' ModuleIncludes['{moduleName}'] requires SourcePath.");

                moduleIncludePlans.Add(new DotNetPublishBundleModuleIncludePlan
                {
                    ModuleName = moduleName,
                    SourcePath = module.SourcePath.Trim(),
                    DestinationPath = string.IsNullOrWhiteSpace(module.DestinationPath)
                        ? $"Modules/{{moduleName}}"
                        : module.DestinationPath!.Trim(),
                    Required = module.Required,
                    ClearDestination = module.ClearDestination
                });
            }

            var generatedScriptPlans = new List<DotNetPublishBundleGeneratedScriptPlan>();
            foreach (var generated in bundle.GeneratedScripts ?? Array.Empty<DotNetPublishBundleGeneratedScript>())
            {
                if (generated is null) continue;
                if (string.IsNullOrWhiteSpace(generated.OutputPath))
                    throw new ArgumentException($"Bundle '{id}' GeneratedScripts[] requires OutputPath.");
                if (string.IsNullOrWhiteSpace(generated.TemplatePath) && string.IsNullOrWhiteSpace(generated.Template))
                    throw new ArgumentException($"Bundle '{id}' GeneratedScripts['{generated.OutputPath}'] requires TemplatePath or Template.");

                generatedScriptPlans.Add(new DotNetPublishBundleGeneratedScriptPlan
                {
                    TemplatePath = string.IsNullOrWhiteSpace(generated.TemplatePath)
                        ? null
                        : generated.TemplatePath!.Trim(),
                    Template = generated.Template,
                    OutputPath = generated.OutputPath.Trim(),
                    Tokens = CloneDictionary(generated.Tokens) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    Overwrite = generated.Overwrite,
                    Sign = ResolvePlanSigningOptions(
                        projectRoot,
                        signingProfiles,
                        generated.SignProfile,
                        generated.Sign,
                        generated.SignOverrides,
                        $"Bundle '{id}' generated script '{generated.OutputPath}'")
                });
            }

            var scriptPlans = new List<DotNetPublishBundleScriptPlan>();
            foreach (var script in bundle.Scripts ?? Array.Empty<DotNetPublishBundleScript>())
            {
                if (script is null) continue;
                var scriptPath = DotNetPublishPaths.ResolvePath(projectRoot, script.Path ?? string.Empty);
                if (string.IsNullOrWhiteSpace(script.Path))
                    throw new ArgumentException($"Bundle '{id}' script Path is required.");
                if (!File.Exists(scriptPath))
                    throw new FileNotFoundException($"Bundle script path not found for '{id}': {scriptPath}", scriptPath);

                scriptPlans.Add(new DotNetPublishBundleScriptPlan
                {
                    Path = scriptPath,
                    Arguments = NormalizeStrings(script.Arguments),
                    WorkingDirectory = string.IsNullOrWhiteSpace(script.WorkingDirectory)
                        ? null
                        : script.WorkingDirectory!.Trim(),
                    TimeoutSeconds = Math.Max(1, script.TimeoutSeconds),
                    PreferPwsh = script.PreferPwsh,
                    Required = script.Required
                });
            }

            plans.Add(new DotNetPublishBundlePlan
            {
                Id = id,
                PrepareFromTarget = sourceTarget,
                Runtimes = runtimes,
                Frameworks = frameworks,
                Styles = styles,
                OutputPath = bundle.OutputPath,
                PrimarySubdirectory = string.IsNullOrWhiteSpace(bundle.PrimarySubdirectory)
                    ? null
                    : bundle.PrimarySubdirectory!.Trim(),
                ClearOutput = bundle.ClearOutput,
                Zip = bundle.Zip,
                ZipPath = bundle.ZipPath,
                ZipNameTemplate = bundle.ZipNameTemplate,
                Includes = includePlans.ToArray(),
                CopyItems = copyItemPlans.ToArray(),
                ModuleIncludes = moduleIncludePlans.ToArray(),
                GeneratedScripts = generatedScriptPlans.ToArray(),
                Scripts = scriptPlans.ToArray(),
                PostProcess = NormalizeBundlePostProcess(projectRoot, id, bundle.PostProcess, signingProfiles)
            });
        }

        return plans.ToArray();
    }

    private static List<DotNetPublishTargetPlan> OrderTargetsForBundleIncludes(
        List<DotNetPublishTargetPlan> targets,
        IReadOnlyList<DotNetPublishBundlePlan> bundles)
    {
        if (targets is null || targets.Count < 2 || bundles is null || bundles.Count == 0)
            return targets ?? new List<DotNetPublishTargetPlan>();

        var targetMap = targets
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
            .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var dependencies = targetMap.Keys.ToDictionary(
            name => name,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        foreach (var bundle in bundles)
        {
            if (bundle is null || string.IsNullOrWhiteSpace(bundle.PrepareFromTarget))
                continue;
            if (!dependencies.TryGetValue(bundle.PrepareFromTarget, out var sourceDependencies))
                continue;

            foreach (var include in bundle.Includes ?? Array.Empty<DotNetPublishBundleIncludePlan>())
            {
                if (include is null || string.IsNullOrWhiteSpace(include.Target))
                    continue;
                if (targetMap.ContainsKey(include.Target))
                    sourceDependencies.Add(include.Target);
            }
        }

        if (dependencies.Values.All(set => set.Count == 0))
            return targets;

        var ordered = new List<DotNetPublishTargetPlan>(targets.Count);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string targetName)
        {
            if (visited.Contains(targetName))
                return;
            if (!visiting.Add(targetName))
                throw new ArgumentException($"Bundle include target dependency cycle detected at '{targetName}'.");

            if (dependencies.TryGetValue(targetName, out var deps))
            {
                foreach (var dependency in deps)
                {
                    if (targetMap.ContainsKey(dependency))
                        Visit(dependency);
                }
            }

            visiting.Remove(targetName);
            visited.Add(targetName);
            ordered.Add(targetMap[targetName]);
        }

        foreach (var target in targets)
            Visit(target.Name);

        return ordered;
    }

    private static DotNetPublishStep CreateBundleStep(
        string projectRoot,
        string configuration,
        DotNetPublishBundlePlan bundle,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bundle"] = bundle.Id,
            ["target"] = targetName,
            ["rid"] = combo.Runtime,
            ["framework"] = combo.Framework,
            ["style"] = combo.Style.ToString(),
            ["configuration"] = configuration
        };

        var outputTemplate = string.IsNullOrWhiteSpace(bundle.OutputPath)
            ? Path.Combine("Artifacts", "DotNetPublish", "Bundles", "{bundle}", "{rid}", "{framework}", "{style}")
            : bundle.OutputPath!;
        var outputPath = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(outputTemplate, tokens));

        string? zipPath = null;
        if (bundle.Zip)
        {
            var zipNameTemplate = string.IsNullOrWhiteSpace(bundle.ZipNameTemplate)
                ? "{bundle}-{framework}-{rid}-{style}.zip"
                : bundle.ZipNameTemplate!;
            var zipName = ApplyTemplate(zipNameTemplate, tokens);
            if (!zipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                zipName += ".zip";

            zipPath = string.IsNullOrWhiteSpace(bundle.ZipPath)
                ? Path.Combine(Path.GetDirectoryName(outputPath)!, zipName)
                : DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(bundle.ZipPath!, tokens));
        }

        return new DotNetPublishStep
        {
            Key = $"bundle:{bundle.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.Bundle,
            Title = "Bundle",
            BundleId = bundle.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            BundleOutputPath = outputPath,
            BundleZipPath = zipPath
        };
    }

    internal static bool BundleMatchesCombo(
        DotNetPublishBundlePlan bundle,
        DotNetPublishTargetCombination combo)
    {
        return InstallerMatchesCombo(
            bundle.Runtimes ?? Array.Empty<string>(),
            bundle.Frameworks ?? Array.Empty<string>(),
            bundle.Styles ?? Array.Empty<DotNetPublishStyle>(),
            combo);
    }

    private static DotNetPublishBundlePostProcessOptions? NormalizeBundlePostProcess(
        string projectRoot,
        string bundleId,
        DotNetPublishBundlePostProcessOptions? options,
        IReadOnlyDictionary<string, DotNetPublishSignOptions>? signingProfiles)
    {
        var clone = CloneBundlePostProcessOptions(options);
        if (clone is null)
            return null;

        clone.ArchiveDirectories = (clone.ArchiveDirectories ?? Array.Empty<DotNetPublishBundleArchiveRule>())
            .Where(rule => rule is not null)
            .Select(rule => new DotNetPublishBundleArchiveRule
            {
                Path = string.IsNullOrWhiteSpace(rule.Path)
                    ? throw new ArgumentException($"Bundle '{bundleId}' ArchiveDirectories[] requires Path.")
                    : rule.Path.Trim(),
                Mode = rule.Mode,
                ArchiveNameTemplate = string.IsNullOrWhiteSpace(rule.ArchiveNameTemplate)
                    ? null
                    : rule.ArchiveNameTemplate!.Trim(),
                DeleteSource = rule.DeleteSource
            })
            .ToArray();

        clone.DeletePatterns = NormalizeStrings(clone.DeletePatterns);
        clone.SignPatterns = NormalizeStrings(clone.SignPatterns);
        clone.Sign = ResolvePlanSigningOptions(
            projectRoot,
            signingProfiles,
            clone.SignProfile,
            clone.Sign,
            clone.SignOverrides,
            $"Bundle '{bundleId}' post-process signing");
        clone.SignProfile = null;
        clone.SignOverrides = null;

        if (clone.Metadata is not null)
        {
            clone.Metadata = new DotNetPublishBundleMetadataOptions
            {
                Path = string.IsNullOrWhiteSpace(clone.Metadata.Path)
                    ? throw new ArgumentException($"Bundle '{bundleId}' PostProcess.Metadata.Path is required.")
                    : clone.Metadata.Path.Trim(),
                IncludeStandardProperties = clone.Metadata.IncludeStandardProperties,
                Properties = clone.Metadata.Properties is null
                    ? null
                    : clone.Metadata.Properties
                        .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                        .ToDictionary(
                            kv => kv.Key.Trim(),
                            kv => kv.Value ?? string.Empty,
                            StringComparer.OrdinalIgnoreCase)
            };
        }

        return clone;
    }

    private static DotNetPublishBundlePostProcessOptions? CloneBundlePostProcessOptions(
        DotNetPublishBundlePostProcessOptions? options)
    {
        if (options is null)
            return null;

        return new DotNetPublishBundlePostProcessOptions
        {
            ArchiveDirectories = (options.ArchiveDirectories ?? Array.Empty<DotNetPublishBundleArchiveRule>())
                .Where(rule => rule is not null)
                .Select(rule => new DotNetPublishBundleArchiveRule
                {
                    Path = rule.Path,
                    Mode = rule.Mode,
                    ArchiveNameTemplate = rule.ArchiveNameTemplate,
                    DeleteSource = rule.DeleteSource
                })
                .ToArray(),
            DeletePatterns = NormalizeStrings(options.DeletePatterns),
            SignPatterns = NormalizeStrings(options.SignPatterns),
            SignProfile = options.SignProfile,
            Sign = DotNetPublishSigningProfileResolver.CloneSignOptions(options.Sign),
            SignOverrides = DotNetPublishSigningProfileResolver.CloneSignPatch(options.SignOverrides),
            Metadata = options.Metadata is null
                ? null
                : new DotNetPublishBundleMetadataOptions
                {
                    Path = options.Metadata.Path,
                    IncludeStandardProperties = options.Metadata.IncludeStandardProperties,
                    Properties = options.Metadata.Properties is null
                        ? null
                        : new Dictionary<string, string>(options.Metadata.Properties, StringComparer.OrdinalIgnoreCase)
                }
        };
    }
}
