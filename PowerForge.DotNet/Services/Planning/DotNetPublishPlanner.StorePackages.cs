namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishStorePackagePlan[] BuildStorePackagePlans(
        IEnumerable<DotNetPublishStorePackage>? storePackages,
        IEnumerable<DotNetPublishTargetPlan>? targets,
        IReadOnlyDictionary<string, string> projectCatalog,
        string projectRoot)
    {
        var targetPlans = (targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
            .ToArray();
        var targetNames = new HashSet<string>(
            targetPlans.Select(t => t.Name),
            StringComparer.OrdinalIgnoreCase);
        var targetMap = targetPlans.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        var plans = new List<DotNetPublishStorePackagePlan>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var storePackage in storePackages ?? Array.Empty<DotNetPublishStorePackage>())
        {
            if (storePackage is null) continue;
            var id = (storePackage.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("StorePackages[].Id is required.");
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate store package ID detected: {id}");

            var sourceTarget = (storePackage.PrepareFromTarget ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(sourceTarget))
                throw new ArgumentException($"StorePackages['{id}'].PrepareFromTarget is required.");
            if (!targetNames.Contains(sourceTarget))
                throw new ArgumentException($"Store package '{id}' references unknown PrepareFromTarget '{sourceTarget}'.");

            var runtimes = NormalizeStrings(storePackage.Runtimes);
            var frameworks = NormalizeStrings(storePackage.Frameworks);
            var styles = NormalizeStyles(storePackage.Styles);
            var sourceTargetPlan = targetMap[sourceTarget];
            var matchingCombinations = (sourceTargetPlan.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                .Where(combo => StorePackageMatchesCombo(runtimes, frameworks, styles, combo))
                .ToArray();

            if (matchingCombinations.Length == 0)
            {
                throw new ArgumentException(
                    $"Store package '{id}' does not match any publish combination for target '{sourceTarget}'. " +
                    $"{BuildInstallerFilterSummary(runtimes, frameworks, styles)}");
            }

            plans.Add(new DotNetPublishStorePackagePlan
            {
                Id = id,
                PrepareFromTarget = sourceTarget,
                Runtimes = runtimes,
                Frameworks = frameworks,
                Styles = styles,
                PackagingProjectId = storePackage.PackagingProjectId,
                PackagingProjectPath = ResolveStorePackagingProjectPath(id, storePackage, projectCatalog, projectRoot),
                OutputPath = storePackage.OutputPath,
                ClearOutput = storePackage.ClearOutput,
                BuildMode = storePackage.BuildMode,
                Bundle = storePackage.Bundle,
                GenerateAppInstaller = storePackage.GenerateAppInstaller,
                AppInstaller = NormalizeAppInstallerOptions(id, storePackage.AppInstaller),
                MsBuildProperties = storePackage.MsBuildProperties is null
                    ? null
                    : new Dictionary<string, string>(storePackage.MsBuildProperties, StringComparer.OrdinalIgnoreCase)
            });
        }

        return plans.ToArray();
    }

    private static DotNetPublishAppInstallerOptions? NormalizeAppInstallerOptions(
        string storePackageId,
        DotNetPublishAppInstallerOptions? options)
    {
        var clone = CloneAppInstallerOptions(options);
        if (clone is null)
            return null;
        if (!clone.Enabled)
            return clone;

        clone.Uri = string.IsNullOrWhiteSpace(clone.Uri) ? null : clone.Uri!.Trim();
        clone.SchemaVersion = string.IsNullOrWhiteSpace(clone.SchemaVersion) ? "2021" : clone.SchemaVersion.Trim();
        clone.UpdateUris = NormalizeUriStrings(clone.UpdateUris);

        if (!IsSupportedAppInstallerSchemaVersion(clone.SchemaVersion))
        {
            throw new ArgumentException(
                $"Store package '{storePackageId}' AppInstaller.SchemaVersion must be 2021 or 2017/2.");
        }

        if (clone.HoursBetweenUpdateChecks is < 0 or > 255)
        {
            throw new ArgumentException(
                $"Store package '{storePackageId}' AppInstaller.HoursBetweenUpdateChecks must be between 0 and 255.");
        }

        if (clone.UpdateBlocksActivation == true && clone.ShowPrompt != true)
        {
            throw new ArgumentException(
                $"Store package '{storePackageId}' AppInstaller.UpdateBlocksActivation requires ShowPrompt=true.");
        }

        var requires2021 = clone.ShowPrompt.HasValue ||
                           clone.UpdateBlocksActivation.HasValue ||
                           clone.UpdateUris.Length > 0;
        if (requires2021 && !string.Equals(clone.SchemaVersion, "2021", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Store package '{storePackageId}' AppInstaller.SchemaVersion must be 2021 when ShowPrompt, UpdateBlocksActivation, or UpdateUris are configured.");
        }

        return clone;
    }

    private static bool IsSupportedAppInstallerSchemaVersion(string schemaVersion)
        => string.Equals(schemaVersion, "2021", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(schemaVersion, "2017/2", StringComparison.OrdinalIgnoreCase);

    private static string ResolveStorePackagingProjectPath(
        string storePackageId,
        DotNetPublishStorePackage storePackage,
        IReadOnlyDictionary<string, string> projectCatalog,
        string projectRoot)
    {
        var hasProjectPath = !string.IsNullOrWhiteSpace(storePackage.PackagingProjectPath);
        var hasProjectId = !string.IsNullOrWhiteSpace(storePackage.PackagingProjectId);

        if (!hasProjectPath && !hasProjectId)
            throw new ArgumentException($"Store package '{storePackageId}' requires PackagingProjectPath or PackagingProjectId.");

        if (hasProjectPath)
        {
            var resolvedPath = DotNetPublishPaths.ResolvePath(projectRoot, storePackage.PackagingProjectPath!);
            if (!File.Exists(resolvedPath))
            {
                throw new FileNotFoundException(
                    $"Store packaging project path not found for store package '{storePackageId}': {resolvedPath}",
                    resolvedPath);
            }

            return resolvedPath;
        }

        var id = storePackage.PackagingProjectId!.Trim();
        if (!projectCatalog.TryGetValue(id, out var path) || string.IsNullOrWhiteSpace(path))
            throw new ArgumentException($"Store package '{storePackageId}' references unknown PackagingProjectId '{id}'.");

        var catalogResolvedPath = path;
        if (!File.Exists(catalogResolvedPath))
        {
            throw new FileNotFoundException(
                $"Store packaging project path not found for store package '{storePackageId}': {catalogResolvedPath}",
                catalogResolvedPath);
        }

        return catalogResolvedPath;
    }

    private static bool StorePackageMatchesCombo(
        DotNetPublishStorePackagePlan storePackage,
        DotNetPublishTargetCombination combo)
    {
        return StorePackageMatchesCombo(
            storePackage.Runtimes ?? Array.Empty<string>(),
            storePackage.Frameworks ?? Array.Empty<string>(),
            storePackage.Styles ?? Array.Empty<DotNetPublishStyle>(),
            combo);
    }

    private static bool StorePackageMatchesCombo(
        string[] runtimes,
        string[] frameworks,
        DotNetPublishStyle[] styles,
        DotNetPublishTargetCombination combo)
    {
        return InstallerMatchesCombo(runtimes, frameworks, styles, combo);
    }
}
