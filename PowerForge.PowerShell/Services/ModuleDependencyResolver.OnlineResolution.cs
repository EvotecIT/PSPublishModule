using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal sealed partial class ModuleDependencyResolver
{
    private static bool IsModuleSkipped(ModuleSkipConfiguration? skip, string moduleName)
        => skip?.IgnoreModuleName?.Any(skipName =>
            !string.IsNullOrWhiteSpace(skipName) &&
            string.Equals(skipName.Trim(), moduleName.Trim(), StringComparison.OrdinalIgnoreCase)) == true;

    private bool RequiresRequiredModuleOnlineResolutionTool(
        IReadOnlyList<RequiredModuleDraft> requiredModules,
        IReadOnlyList<RequiredModuleDraft> requiredModulesForPackaging,
        IReadOnlyList<RequiredModuleDraft> embeddedModules,
        IReadOnlyList<RequiredModuleDraft> externalModules,
        IReadOnlyList<RequiredModuleDraft> approvedModules,
        IReadOnlyCollection<string> ignoredModules,
        bool resolveMissingModulesOnline,
        bool warnIfRequiredModulesOutdated,
        DependencyVersionSourceRepository? publishVersionSource)
    {
        var declaredRequiredDrafts = (requiredModules ?? Array.Empty<RequiredModuleDraft>())
            .Concat(requiredModulesForPackaging ?? Array.Empty<RequiredModuleDraft>())
            .ToArray();
        var drafts = declaredRequiredDrafts
            .Concat(embeddedModules ?? Array.Empty<RequiredModuleDraft>())
            .Concat(externalModules ?? Array.Empty<RequiredModuleDraft>())
            .Where(static draft => draft is not null && !string.IsNullOrWhiteSpace(draft.ModuleName))
            .ToArray();
        if (drafts.Length == 0)
            return ApprovedModulesNeedRepositoryTool(approvedModules, declaredRequiredDrafts, publishVersionSource);

        if (ApprovedModulesNeedRepositoryTool(approvedModules, declaredRequiredDrafts, publishVersionSource))
            return true;

        if (warnIfRequiredModulesOutdated ||
            HasRepositoryPreferredOnlineRequiredModules(drafts, publishVersionSource))
        {
            return true;
        }

        if (HasRepositoryPreferredTransitiveRequiredModules(drafts, ignoredModules, publishVersionSource))
            return true;

        return resolveMissingModulesOnline && HasOnlineResolvableAutoRequiredModules(drafts);
    }

    private bool ApprovedModulesNeedRepositoryTool(
        IEnumerable<RequiredModuleDraft> approvedModules,
        IEnumerable<RequiredModuleDraft> requiredModules,
        DependencyVersionSourceRepository? publishVersionSource)
    {
        var requiredByName = BuildRequiredModuleDraftMap(requiredModules ?? Array.Empty<RequiredModuleDraft>());
        foreach (var draft in approvedModules ?? Array.Empty<RequiredModuleDraft>())
        {
            if (draft is null || string.IsNullOrWhiteSpace(draft.ModuleName))
                continue;

            var effective = draft;
            if (!HasApprovedModuleConstraint(draft) && requiredByName.TryGetValue(draft.ModuleName, out var required))
            {
                effective = new RequiredModuleDraft(
                    draft.ModuleName,
                    required.ModuleVersion,
                    required.MinimumVersion,
                    required.RequiredVersion,
                    required.Guid,
                    draft.VersionSource);
            }

            if (effective.VersionSource == ModuleDependencyVersionSource.PSGallery)
                return true;
            if (effective.VersionSource == ModuleDependencyVersionSource.PublishRepository)
            {
                _ = ResolveDependencyVersionSource(effective.VersionSource, publishVersionSource);
                return true;
            }
            if (effective.VersionSource == ModuleDependencyVersionSource.Installed)
                continue;

            var reference = new RequiredModuleReference(
                effective.ModuleName.Trim(),
                NormalizeLocatorVersionArgument(string.IsNullOrWhiteSpace(effective.MinimumVersion) ? effective.ModuleVersion : effective.MinimumVersion),
                NormalizeLocatorVersionArgument(effective.RequiredVersion),
                maximumVersion: null,
                effective.Guid);
            var installedReference = new ModuleInstalledReference(
                reference,
                HasAutoOrLatestConstraint(effective));
            IReadOnlyDictionary<string, InstalledModuleMetadata> installed =
                _moduleDependencyMetadataProvider is IModuleDependencyVersionedMetadataProvider versionedProvider
                    ? versionedProvider.GetInstalledModules(new RequiredModuleReference[] { installedReference })
                    : _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[] { reference.ModuleName });
            if (!installed.TryGetValue(reference.ModuleName, out var metadata) ||
                !IsInstalledModuleAvailable(metadata, installedReference))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRepositoryPreferredOnlineRequiredModules(
        IEnumerable<RequiredModuleDraft> drafts,
        DependencyVersionSourceRepository? publishVersionSource)
        => HasAutoRequiredModules((drafts ?? Array.Empty<RequiredModuleDraft>())
            .Where(draft => draft is not null &&
                            ResolveDependencyVersionSource(draft.VersionSource, publishVersionSource).PreferOnlineMetadata));

    private bool HasRepositoryPreferredTransitiveRequiredModules(
        IEnumerable<RequiredModuleDraft> drafts,
        IReadOnlyCollection<string> ignoredModules,
        DependencyVersionSourceRepository? publishVersionSource)
    {
        var sourceDrafts = BuildRequiredModuleDraftMap(drafts ?? Array.Empty<RequiredModuleDraft>());
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>(NormalizeStringArray(ignoredModules), StringComparer.OrdinalIgnoreCase);

        foreach (var draft in sourceDrafts.Values)
        {
            if (draft is null || string.IsNullOrWhiteSpace(draft.ModuleName))
                continue;

            var source = ResolveDependencyVersionSource(draft.VersionSource, publishVersionSource);
            if (!source.PreferOnlineMetadata)
                continue;

            if (HasRepositoryPreferredTransitiveRequiredModules(
                    draft.ModuleName,
                    draft.VersionSource,
                    sourceDrafts,
                    ignored,
                    publishVersionSource,
                    visited))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasRepositoryPreferredTransitiveRequiredModules(
        string moduleName,
        ModuleDependencyVersionSource inheritedVersionSource,
        IReadOnlyDictionary<string, RequiredModuleDraft> sourceDrafts,
        IReadOnlyCollection<string> ignoredModules,
        DependencyVersionSourceRepository? publishVersionSource,
        HashSet<string> visited)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || !visited.Add(moduleName.Trim()))
            return false;

        var source = ResolveDependencyVersionSource(inheritedVersionSource, publishVersionSource);
        if (!source.PreferOnlineMetadata)
            return false;

        var required = GetRequiredModulesForInstalledModule(new RequiredModuleReference(moduleName.Trim()));
        foreach (var dep in required ?? Array.Empty<RequiredModuleReference>())
        {
            if (dep is null || string.IsNullOrWhiteSpace(dep.ModuleName))
                continue;

            var depName = dep.ModuleName.Trim();
            if (ignoredModules.Contains(depName))
                continue;
            if (ModulePipelinePlanningHelpers.ShouldSkipTransitiveRequiredDependencyModule(depName))
                continue;

            var childVersionSource = ResolveInheritedDependencyVersionSource(depName, sourceDrafts, inheritedVersionSource);
            if (ShouldPreferTransitiveDependencySourceMetadata(childVersionSource, publishVersionSource) &&
                !HasExplicitDependencyConstraint(dep))
            {
                return true;
            }

            if (HasRepositoryPreferredTransitiveRequiredModules(
                    depName,
                    childVersionSource,
                    sourceDrafts,
                    ignoredModules,
                    publishVersionSource,
                    visited))
            {
                return true;
            }
        }

        return false;
    }

    internal bool ShouldRefreshPrecomputedPlanAfterOnlineRequiredModulePreflight(
        ModulePipelineSpec spec,
        ModulePipelinePlan plan)
    {
        if (plan is null || plan.BuildSpec.RefreshManifestOnly)
            return false;

        if (HasOnlineResolvableRequiredModuleReferences(plan.RequiredModules) ||
            HasOnlineResolvableRequiredModuleReferences(plan.RequiredModulesForPackaging) ||
            HasOnlineResolvableRequiredModuleReferences(plan.EmbeddedModules))
        {
            return true;
        }

        var input = CollectRequiredModulePreflightInput(spec);
        return RequiresRequiredModuleOnlineResolutionTool(
            input.RequiredModules,
            input.RequiredModulesForPackaging,
            input.EmbeddedModules,
            input.ExternalModules,
            input.ApprovedModules,
            input.IgnoredModules,
            input.ResolveMissingModulesOnline,
            input.WarnIfRequiredModulesOutdated,
            input.PublishVersionSource);
    }

    private static bool HasOnlineResolvableRequiredModuleReferences(IEnumerable<RequiredModuleReference> modules)
        => (modules ?? Array.Empty<RequiredModuleReference>())
            .Any(static module => module is not null &&
                                  !string.IsNullOrWhiteSpace(module.ModuleName) &&
                                  (IsAutoOrLatestVersionValue(module.ModuleVersion) ||
                                   IsAutoOrLatestVersionValue(module.RequiredVersion) ||
                                   IsAutoGuid(module.Guid)));

    private static bool IsAutoOrLatestVersionValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value!.Trim();
        return trimmed.Equals("Auto", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Latest", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAutoGuid(string? value)
        => !string.IsNullOrWhiteSpace(value) &&
           value!.Trim().Equals("Auto", StringComparison.OrdinalIgnoreCase);

    private bool ArtefactRequiresRequiredModuleDownloadTool(
        ConfigurationArtefactSegment artefact,
        IReadOnlyList<RequiredModuleReference> requiredModulesForPackaging)
    {
        var cfg = artefact.Configuration;
        if (cfg?.Enabled != true || cfg.RequiredModules.Enabled != true)
            return false;

        var source = cfg.RequiredModules.Source ?? RequiredModulesSource.Installed;
        if (source == RequiredModulesSource.Installed)
            return false;

        var excluded = new HashSet<string>(
            (cfg.RequiredModules.ExcludeModuleName ?? Array.Empty<string>())
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var modules = (requiredModulesForPackaging ?? Array.Empty<RequiredModuleReference>())
            .Where(module => module is not null &&
                             !string.IsNullOrWhiteSpace(module.ModuleName) &&
                             !excluded.Contains(module.ModuleName!))
            .ToArray();
        if (modules.Length == 0)
            return false;

        return source == RequiredModulesSource.Download ||
               modules.Any(RequiredModuleNeedsDownload);
    }

    private bool RequiredModuleNeedsDownload(RequiredModuleReference requiredModule)
    {
        if (requiredModule is null || string.IsNullOrWhiteSpace(requiredModule.ModuleName))
            return false;

        var name = requiredModule.ModuleName.Trim();
        var requiredVersion = NormalizeLocatorVersionArgument(requiredModule.RequiredVersion);
        var minimumVersion = NormalizeLocatorVersionArgument(requiredModule.ModuleVersion);
        var maximumVersion = NormalizeLocatorVersionArgument(requiredModule.MaximumVersion);
        var installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[] { name });
        if (!installed.TryGetValue(name, out var metadata) || !HasInstalledModuleMetadata(metadata))
            return true;

        if (IsInstalledModuleAvailable(metadata, requiredVersion, minimumVersion, maximumVersion))
        {
            return false;
        }

        return !HasInstalledRequiredModule(name, requiredVersion, minimumVersion, maximumVersion);
    }

    private static bool HasInstalledModuleMetadata(InstalledModuleMetadata metadata)
        => metadata is not null &&
           (!string.IsNullOrWhiteSpace(metadata.Version) ||
            !string.IsNullOrWhiteSpace(metadata.ModuleBasePath));

    private bool HasInstalledRequiredModule(
        string moduleName,
        string? requiredVersion,
        string? minimumVersion,
        string? maximumVersion)
    {
        if (string.IsNullOrWhiteSpace(moduleName) ||
            (string.IsNullOrWhiteSpace(requiredVersion) &&
             string.IsNullOrWhiteSpace(minimumVersion) &&
             string.IsNullOrWhiteSpace(maximumVersion)))
        {
            return false;
        }

        var script = EmbeddedScripts.Load("Scripts/ModuleLocator/Find-InstalledModule.ps1");
        var args = new[]
        {
            moduleName.Trim(),
            requiredVersion ?? string.Empty,
            minimumVersion ?? string.Empty,
            maximumVersion ?? string.Empty
        };
        var result = ModulePipelinePaths.RunScript(_powerShellRunner, script, args, TimeSpan.FromMinutes(2));
        if (result.ExitCode != 0)
        {
            if (_logger.IsVerbose && !string.IsNullOrWhiteSpace(result.StdOut)) _logger.Verbose(result.StdOut.Trim());
            if (_logger.IsVerbose && !string.IsNullOrWhiteSpace(result.StdErr)) _logger.Verbose(result.StdErr.Trim());
            return false;
        }

        return ModulePipelinePaths.SplitLines(result.StdOut)
            .Any(static line => line.StartsWith("PFMODLOC::FOUND::", StringComparison.Ordinal));
    }

    private static string? NormalizeLocatorVersionArgument(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value!.Trim();
        return IsAutoVersion(trimmed) ? null : trimmed;
    }

    private static bool IsInstalledModuleAvailable(
        InstalledModuleMetadata metadata,
        string? requiredVersion,
        string? minimumVersion,
        string? maximumVersion)
    {
        if (metadata is null || string.IsNullOrWhiteSpace(metadata.ModuleBasePath))
            return false;

        if (string.IsNullOrWhiteSpace(requiredVersion) &&
            string.IsNullOrWhiteSpace(minimumVersion) &&
            string.IsNullOrWhiteSpace(maximumVersion))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(metadata.Version) ||
            !TryParseVersion(metadata.Version, out var installedVersion))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(requiredVersion))
            return TryParseVersion(requiredVersion, out var required) &&
                   installedVersion.CompareTo(required) == 0;

        if (!string.IsNullOrWhiteSpace(minimumVersion) &&
            (!TryParseVersion(minimumVersion, out var minimum) ||
             installedVersion.CompareTo(minimum) < 0))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(maximumVersion) &&
            (!TryParseVersion(maximumVersion, out var maximum) ||
             installedVersion.CompareTo(maximum) > 0))
        {
            return false;
        }

        return true;
    }

    private static bool IsInstalledModuleAvailable(
        InstalledModuleMetadata metadata,
        RequiredModuleReference reference)
    {
        if (metadata is null || string.IsNullOrWhiteSpace(metadata.ModuleBasePath))
            return false;

        if (!string.IsNullOrWhiteSpace(reference.Guid) &&
            !reference.Guid!.Trim().Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
            !ModuleGuidMatches(metadata.Guid, reference.Guid))
        {
            return false;
        }

        var resolvedVersion = reference is ResolvedRequiredModuleReference resolvedReference
            ? resolvedReference.ResolvedVersion
            : reference is ModuleInstalledReference installedReference ? installedReference.ResolvedVersion : null;
        var resolvedMinimumVersion = reference is ResolvedRequiredModuleReference resolvedMinimumReference
            ? resolvedMinimumReference.ResolvedMinimumVersion
            : reference is ModuleInstalledReference installedMinimumReference ? installedMinimumReference.ResolvedMinimumVersion : null;
        var versionRange = !string.IsNullOrWhiteSpace(resolvedVersion)
            ? $"[{resolvedVersion}]"
            : !string.IsNullOrWhiteSpace(resolvedMinimumVersion)
                ? $"[{resolvedMinimumVersion},)"
                : RequiredModuleRepositoryPublisher.BuildPSResourceGetVersionRange(reference);
        if (string.IsNullOrWhiteSpace(versionRange))
            return true;
        if (string.IsNullOrWhiteSpace(metadata.Version))
            return false;

        try
        {
            var candidateVersion = string.IsNullOrWhiteSpace(resolvedVersion) &&
                                   string.IsNullOrWhiteSpace(resolvedMinimumVersion) &&
                                   reference is ModuleInstalledReference baseMatchingReference &&
                                   baseMatchingReference.MatchPrereleaseByBaseVersion
                ? metadata.Version!.Split(new[] { '-' }, 2)[0]
                : metadata.Version!;
            return ManagedModuleVersionSelector.IsMatch(candidateVersion, versionRange);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
