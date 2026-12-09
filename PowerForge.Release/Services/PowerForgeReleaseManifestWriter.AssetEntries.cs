namespace PowerForge;

internal static partial class PowerForgeReleaseManifestWriter
{
    internal static PowerForgeReleaseAssetEntry[] CollectReleaseAssetEntries(
        PowerForgeReleaseResult result,
        DotNetPublishPlan? dotNetPlan,
        string? sharedReleaseVersion)
    {
        var assets = new List<PowerForgeReleaseAssetEntry>();

        assets.AddRange(
            (result.ModuleAssets ?? Array.Empty<string>())
            .Where(path => !IsScriptArtefactSourceReplacedByReleaseArchive(path, result.ModulePlan))
            .SelectMany(path => CreateModuleAssetEntries(
                path,
                result.ModulePlan,
                result.ModuleProducedAssets)));

        assets.AddRange(
            (result.ModulePlan?.ArtefactOutputs ?? Array.Empty<PowerForgeModuleArtefactOutputSummary>())
            .Where(static output => output is not null &&
                                    output.Type == ArtefactType.Script &&
                                    !string.IsNullOrWhiteSpace(output.ReleaseAssetPath))
            .Select(static output => output.ReleaseAssetPath!)
            .Where(path => File.Exists(path) &&
                           ContainsProducedModuleArtifact(result.ModuleProducedAssets, path))
            .Select(path => CreateModuleProducedAssetEntry(
                Path.GetFullPath(path),
                result.ModulePlan,
                result.ModuleProducedAssets)));

        assets.AddRange(
            (result.Packages?.Result.Release?.Projects ?? new List<DotNetRepositoryProjectResult>())
            .SelectMany(project => CreatePackageAssetEntries(project)));

        assets.AddRange(
            (result.Tools?.Artefacts ?? Array.Empty<PowerForgeToolReleaseArtifactResult>())
            .SelectMany(artifact => CreateLegacyToolAssetEntries(artifact)));

        assets.AddRange(
            (result.DotNetTools?.Artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
            .SelectMany(artifact => CreateDotNetArtefactEntries(artifact, dotNetPlan, sharedReleaseVersion)));

        assets.AddRange(
            (result.DotNetTools?.MsiBuilds ?? Array.Empty<DotNetPublishMsiBuildResult>())
            .SelectMany(build => (build.OutputFiles ?? Array.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Select(path => new { Path = path!, Build = build }))
            .Select(item => new PowerForgeReleaseAssetEntry
            {
                Path = item.Path,
                Category = PowerForgeReleaseAssetCategory.Installer,
                Source = "DotNetPublish",
                Target = item.Build.Target,
                Version = item.Build.Version,
                Runtime = item.Build.Runtime,
                Framework = item.Build.Framework,
                Style = item.Build.Style.ToString(),
                IsFinalPackageOutput = true
            }));

        assets.AddRange(
            (result.DotNetTools?.StorePackages ?? Array.Empty<DotNetPublishStorePackageResult>())
            .SelectMany(storePackage => CreateDotNetStorePackageEntries(
                storePackage,
                dotNetPlan,
                sharedReleaseVersion)));

        assets.AddRange(
            new[]
            {
                result.DotNetTools?.ManifestJsonPath,
                result.DotNetTools?.ManifestTextPath,
                result.DotNetTools?.ChecksumsPath,
                result.DotNetTools?.RunReportPath,
                result.DotNetTools?.RunReportMarkdownPath
            }
            .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .Select(path => new PowerForgeReleaseAssetEntry
            {
                Path = path!,
                Category = PowerForgeReleaseAssetCategory.Metadata,
                Source = "DotNetPublish"
            }));

        assets.AddRange(CreateConfigurationAssetEntries(
            dotNetPlan,
            result.DotNetTools?.ChecksumsPath));

        return assets.ToArray();
    }

    internal static IEnumerable<PowerForgeReleaseAssetEntry> CreatePackageAssetEntries(DotNetRepositoryProjectResult project)
    {
        foreach (var package in project.Packages.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)))
        {
            yield return new PowerForgeReleaseAssetEntry
            {
                Path = package,
                Category = PowerForgeReleaseAssetCategory.Package,
                Source = "Packages",
                Target = project.ProjectName,
                PackageId = project.PackageId,
                Version = project.NewVersion,
                IsFinalPackageOutput = true
            };
        }

        foreach (var symbolPackage in project.SymbolPackages.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)))
        {
            yield return new PowerForgeReleaseAssetEntry
            {
                Path = symbolPackage,
                Category = PowerForgeReleaseAssetCategory.Package,
                Source = "Packages",
                Target = project.ProjectName,
                PackageId = project.PackageId,
                Version = project.NewVersion,
                IsFinalPackageOutput = false
            };
        }

        if (!string.IsNullOrWhiteSpace(project.ReleaseZipPath) && File.Exists(project.ReleaseZipPath))
        {
            yield return new PowerForgeReleaseAssetEntry
            {
                Path = project.ReleaseZipPath!,
                Category = PowerForgeReleaseAssetCategory.Package,
                Source = "Packages",
                Target = project.ProjectName,
                PackageId = project.PackageId,
                Version = project.NewVersion,
                IsFinalPackageOutput = true
            };
        }
    }

    internal static IEnumerable<PowerForgeReleaseAssetEntry> CreateModuleAssetEntries(
        string path,
        PowerForgeModuleReleasePlanSummary? plan = null,
        IReadOnlyCollection<string>? producedArtifactPaths = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            yield break;

        var produced = producedArtifactPaths?
            .Where(static candidate => !string.IsNullOrWhiteSpace(candidate))
            .Select(Path.GetFullPath)
            .ToArray();

        if (File.Exists(path))
        {
            var fullPath = Path.GetFullPath(path);
            yield return CreateModuleProducedAssetEntry(fullPath, plan, produced);
            yield break;
        }

        if (!Directory.Exists(path))
            yield break;

        StringComparer candidateComparer =
            PathComparison.ForPath(path) == StringComparison.OrdinalIgnoreCase
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
        IEnumerable<string> candidateFiles = Directory
            .EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly);
        if (produced is not null)
        {
            string fullDirectory = PathNormalization.GetFullDirectoryPath(path);
            candidateFiles = candidateFiles.Concat(produced.Where(file =>
                File.Exists(file) &&
                PathContainment.IsWithin(
                    fullDirectory,
                    file,
                    PathRootMatch.ExcludeRoot,
                    ResolvePathComparison(Path.GetFullPath(file), fullDirectory))));
        }

        foreach (var file in candidateFiles
            .Distinct(candidateComparer)
            .Where(file => produced is not null
                ? ContainsProducedModuleArtifact(produced, file) &&
                  IsProducedModuleArtifactForResolvedVersion(file, plan)
                : PowerForgeReleaseService.IsModuleArtifactForResolvedVersion(file, plan))
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase))
        {
            var fullPath = Path.GetFullPath(file);
            yield return CreateModuleProducedAssetEntry(fullPath, plan, produced);
        }
    }

    internal static IEnumerable<PowerForgeReleaseAssetEntry> CreateConfigurationAssetEntries(
        DotNetPublishPlan? plan,
        string? checksumsPath)
    {
        DotNetPublishPipelineRunner.ValidateGeneratedConfigurationInputs(plan);
        if (plan is null)
            yield break;

        string stagingDirectory = !string.IsNullOrWhiteSpace(checksumsPath)
            ? Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(checksumsPath!))!,
                "release.configuration-assets")
            : Path.Combine(
                Path.GetTempPath(),
                "PowerForge.ReleaseConfigurationAssets",
                Guid.NewGuid().ToString("N"));
        foreach (string path in PowerForgeReleaseService.GetDotNetGitHubConfigurationAssets(plan, stagingDirectory))
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            yield return new PowerForgeReleaseAssetEntry
            {
                Path = Path.GetFullPath(path),
                Category = PowerForgeReleaseAssetCategory.Metadata,
                Source = "AuthorizedConfiguration"
            };
        }
    }
}
