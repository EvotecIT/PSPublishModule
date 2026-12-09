using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private void RefreshManifestFromPlan(
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        RequiredModuleReference[] manifestRequiredModules,
        string[] manifestExternalModuleDependencies)
    {
        RefreshManifestPathFromPlan(
            plan,
            buildResult.ManifestPath,
            manifestRequiredModules,
            manifestExternalModuleDependencies,
            preserveCompiledRootModule: IsReusingCompiledPowerShellModule(plan));

    }

    private void RefreshProjectManifestFromPlan(
        ModulePipelinePlan plan,
        string manifestPath)
    {
        RefreshManifestPathFromPlan(
            plan,
            manifestPath,
            ResolveProjectRequiredModules(plan, manifestPath),
            plan.ExternalModuleDependencies ?? Array.Empty<string>(),
            preserveCompiledRootModule: false);
    }

    private static RequiredModuleReference[] ResolveProjectRequiredModules(
        ModulePipelinePlan plan,
        string manifestPath)
    {
        // Source loaders still call donor functions before they are merged into a release.
        // Preserve explicitly declared source dependencies only while they remain approved donors.
        var approvedNames = new HashSet<string>(plan.ApprovedModules, StringComparer.OrdinalIgnoreCase);
        var resolutions = plan.ApprovedModuleResolutions
            .ToDictionary(static resolution => resolution.Name, StringComparer.OrdinalIgnoreCase);
        var sourceDonors = ModuleManifestValueReader.ReadRequiredModules(manifestPath)
            .Where(module => approvedNames.Contains(module.ModuleName))
            .Select(module => resolutions.TryGetValue(module.ModuleName, out var resolution)
                ? MergeSourceDonorConstraint(module, resolution.Constraint)
                : module);

        // A runtime declaration owns the source dependency when it also names an approved donor.
        return (plan.RequiredModules ?? Array.Empty<RequiredModuleReference>())
            .Concat(sourceDonors)
            .GroupBy(static module => module.ModuleName, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToArray();
    }

    private static RequiredModuleReference MergeSourceDonorConstraint(
        RequiredModuleReference source,
        RequiredModuleReference approved)
    {
        var hasApprovedVersion = !string.IsNullOrWhiteSpace(approved.ModuleVersion) ||
                                 !string.IsNullOrWhiteSpace(approved.RequiredVersion) ||
                                 !string.IsNullOrWhiteSpace(approved.MaximumVersion);
        return new RequiredModuleReference(
            source.ModuleName,
            moduleVersion: hasApprovedVersion ? approved.ModuleVersion : source.ModuleVersion,
            requiredVersion: hasApprovedVersion ? approved.RequiredVersion : source.RequiredVersion,
            maximumVersion: hasApprovedVersion ? approved.MaximumVersion : source.MaximumVersion,
            guid: string.IsNullOrWhiteSpace(approved.Guid) ? source.Guid : approved.Guid);
    }

    private void RefreshManifestPathFromPlan(
        ModulePipelinePlan plan,
        string manifestPath,
        RequiredModuleReference[] manifestRequiredModules,
        string[] manifestExternalModuleDependencies,
        bool preserveCompiledRootModule)
    {
        var manifest = plan.Manifest;
        var hasManifestSegment = manifest is not null;

        _manifestMutator.TrySetTopLevelModuleVersion(manifestPath, plan.BuildSpec.Version);
        if (!preserveCompiledRootModule)
            _manifestMutator.TrySetTopLevelString(manifestPath, "RootModule", $"{plan.ModuleName}.psm1");

        if (hasManifestSegment)
        {
            SetOrRemoveTopLevelString(manifestPath, "GUID", manifest!.Guid, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "Author", manifest.Author, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "CompanyName", manifest.CompanyName, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "Copyright", manifest.Copyright, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "Description", manifest.Description, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "PowerShellVersion", manifest.PowerShellVersion, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "ProcessorArchitecture", manifest.ProcessorArchitecture, removeWhenEmpty: true);
            SetOrRemoveTopLevelString(manifestPath, "DotNetFrameworkVersion", manifest.DotNetFrameworkVersion, removeWhenEmpty: true);
            SetOrRemovePsDataString(manifestPath, "Prerelease", plan.PreRelease, removeWhenEmpty: true);

            if (manifest.CompatiblePSEditions is not null)
                _manifestMutator.TrySetTopLevelStringArray(manifestPath, "CompatiblePSEditions", NormalizeStringArray(manifest.CompatiblePSEditions));
            else
                _manifestMutator.TryRemoveTopLevelKey(manifestPath, "CompatiblePSEditions");

            if (manifest.FormatsToProcess is not null)
                _manifestMutator.TrySetTopLevelStringArray(manifestPath, "FormatsToProcess", NormalizeStringArray(manifest.FormatsToProcess));
            else
                _manifestMutator.TryRemoveTopLevelKey(manifestPath, "FormatsToProcess");

            if (manifest.FunctionsToExport is not null ||
                manifest.CmdletsToExport is not null ||
                manifest.AliasesToExport is not null)
            {
                _manifestMutator.TrySetManifestExports(
                    manifestPath,
                    functions: manifest.FunctionsToExport is null ? null : NormalizeStringArray(manifest.FunctionsToExport),
                    cmdlets: manifest.CmdletsToExport is null ? null : NormalizeStringArray(manifest.CmdletsToExport),
                    aliases: manifest.AliasesToExport is null ? null : NormalizeStringArray(manifest.AliasesToExport));
            }

            if (manifest.Tags is null)
                _manifestMutator.TryRemovePsDataKey(manifestPath, "Tags");
            else
                _manifestMutator.TrySetPsDataStringArray(manifestPath, "Tags", NormalizeStringArray(manifest.Tags));

            SetOrRemovePsDataString(manifestPath, "IconUri", manifest.IconUri, removeWhenEmpty: true);
            SetOrRemovePsDataString(manifestPath, "ProjectUri", manifest.ProjectUri, removeWhenEmpty: true);
            SetOrRemovePsDataString(manifestPath, "LicenseUri", manifest.LicenseUri, removeWhenEmpty: true);
            _manifestMutator.TrySetPsDataBool(manifestPath, "RequireLicenseAcceptance", manifest.RequireLicenseAcceptance);
        }
        else
        {
            if (plan.CompatiblePSEditions is { Length: > 0 })
                _manifestMutator.TrySetTopLevelStringArray(manifestPath, "CompatiblePSEditions", NormalizeStringArray(plan.CompatiblePSEditions));

            SetOrRemoveTopLevelString(manifestPath, "Author", plan.BuildSpec.Author, removeWhenEmpty: false);
            SetOrRemoveTopLevelString(manifestPath, "CompanyName", plan.BuildSpec.CompanyName, removeWhenEmpty: false);
            SetOrRemoveTopLevelString(manifestPath, "Description", plan.BuildSpec.Description, removeWhenEmpty: false);

            if (plan.BuildSpec.Tags is { Length: > 0 })
                _manifestMutator.TrySetPsDataStringArray(manifestPath, "Tags", NormalizeStringArray(plan.BuildSpec.Tags));
            SetOrRemovePsDataString(manifestPath, "IconUri", plan.BuildSpec.IconUri, removeWhenEmpty: false);
            SetOrRemovePsDataString(manifestPath, "ProjectUri", plan.BuildSpec.ProjectUri, removeWhenEmpty: false);

            SetOrRemovePsDataString(manifestPath, "Prerelease", plan.PreRelease, removeWhenEmpty: true);
        }

        // Prerelease belongs under PrivateData.PSData. Remove any stale top-level key left by older builds.
        _manifestMutator.TryRemoveTopLevelKey(manifestPath, "Prerelease");

        // Keep dependency fields deterministic and avoid stale values from source PSD1.
        var normalizedExternalModules = NormalizeExternalModuleDependencies(manifestExternalModuleDependencies);
        var normalizedRequiredModules = NormalizeRequiredModulesForManifest(
            manifestRequiredModules,
            normalizedExternalModules);
        _manifestMutator.TrySetRequiredModules(manifestPath, normalizedRequiredModules);
        _manifestMutator.TrySetPsDataStringArray(manifestPath, "ExternalModuleDependencies", normalizedExternalModules);

        var scriptsToProcess = ModuleManifestValueReader.ReadTopLevelStringOrArray(manifestPath, "ScriptsToProcess");

        // Normalize ScriptsToProcess layout by rewriting the key once using the current value.
        // This cleans up historical insertion formatting artifacts (extra blank line before the key).
        _manifestMutator.TryRemoveTopLevelKey(manifestPath, "ScriptsToProcess");
        if (scriptsToProcess.Length > 0)
            _manifestMutator.TrySetTopLevelStringArray(manifestPath, "ScriptsToProcess", scriptsToProcess);

        // Keep command/module hints in the in-memory plan only.
        // Persisting them into the PSD1 breaks downstream Import-Module consumers such as the documentation engine.
        _manifestMutator.TryRemoveTopLevelKey(manifestPath, "CommandModuleDependencies");
    }

    internal static string? ResolveManifestScriptPath(string stagingPath, string path)
    {
        var normalized = (path ?? string.Empty)
            .Trim()
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        if (normalized.Length == 0)
            return null;

        try
        {
            return Path.GetFullPath(Path.IsPathRooted(normalized)
                ? normalized
                : Path.Combine(stagingPath, normalized));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private void SetOrRemoveTopLevelString(string manifestPath, string key, string? value, bool removeWhenEmpty)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var normalized = value!.Trim();
            _manifestMutator.TrySetTopLevelString(manifestPath, key, normalized);
            return;
        }

        if (removeWhenEmpty)
            _manifestMutator.TryRemoveTopLevelKey(manifestPath, key);
    }

    private void SetOrRemovePsDataString(string manifestPath, string key, string? value, bool removeWhenEmpty)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var normalized = value!.Trim();
            _manifestMutator.TrySetPsDataString(manifestPath, key, normalized);
            return;
        }

        if (removeWhenEmpty)
            _manifestMutator.TryRemovePsDataKey(manifestPath, key);
    }

    internal static string[] NormalizeStringArray(IEnumerable<string>? values)
    {
        return (values ?? Array.Empty<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] NormalizeExternalModuleDependencies(IEnumerable<string>? values)
    {
        return NormalizeStringArray(values)
            .Where(name => !ModulePipelinePlanningHelpers.ShouldSkipManifestDependencyModule(name))
            .ToArray();
    }

    private static RequiredModuleReference[] NormalizeRequiredModulesForManifest(
        IEnumerable<RequiredModuleReference>? modules,
        IReadOnlyCollection<string> externalModuleDependencies)
    {
        return (modules ?? Array.Empty<RequiredModuleReference>())
            .Where(module =>
                module is not null &&
                !string.IsNullOrWhiteSpace(module.ModuleName) &&
                !ModulePipelinePlanningHelpers.ShouldSkipManifestDependencyModule(module.ModuleName))
            .ToArray();
    }
}
