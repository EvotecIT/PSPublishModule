using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal sealed partial class ModuleDependencyResolver
{
    internal ModuleDependencyInstallResult[] EnsureFeatureToolDependenciesInstalled(
        ModulePipelinePlan plan,
        IReadOnlyList<RequiredModuleReference>? packagingRequiredModules = null)
    {
        if (plan is null) return Array.Empty<ModuleDependencyInstallResult>();

        var deps = ResolveFeatureToolDependencies(plan, packagingRequiredModules);
        if (deps.Length == 0)
            return Array.Empty<ModuleDependencyInstallResult>();

        return EnsureFeatureToolDependenciesInstalled(
            deps,
            plan.InstallMissingModulesForce,
            repository: null,
            credential: null,
            plan.InstallMissingModulesPrerelease);
    }

    internal ModuleDependencyInstallResult[] EnsureFeatureToolDependenciesInstalled(
        ModuleDependency[] deps,
        bool force,
        string? repository,
        RepositoryCredential? credential,
        bool prerelease)
    {
        if (deps.Length == 0)
            return Array.Empty<ModuleDependencyInstallResult>();

        _logger.Info($"Ensuring build feature tool modules ({deps.Length}): {string.Join(", ", deps.Select(d => d.Name))}");

        var results = new List<ModuleDependencyInstallResult>();
        var repositoryBootstrap = ResolveRepositoryToolBootstrapDependency(deps);
        var remainingDeps = deps;
        if (repositoryBootstrap is not null)
        {
            results.AddRange(_hostedOperations.EnsureDependenciesInstalled(
                dependencies: new[] { repositoryBootstrap },
                force: force,
                repository: repository,
                credential: credential,
                prerelease: prerelease,
                skipModules: null));
            remainingDeps = deps
                .Where(dependency =>
                    !string.Equals(dependency.Name, repositoryBootstrap.Name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (remainingDeps.Length > 0)
        {
            results.AddRange(_hostedOperations.EnsureDependenciesInstalled(
                dependencies: remainingDeps,
                force: force,
                repository: repository,
                credential: credential,
                prerelease: prerelease,
                skipModules: null));
        }

        var failures = results.Where(r => r.Status == ModuleDependencyInstallStatus.Failed).ToArray();
        if (failures.Length > 0)
            throw new InvalidOperationException(DescribeDependencyInstallFailures("Build feature tool dependency installation", failures));

        if (results.Count > 0)
        {
            var installed = results.Count(r => r.Status == ModuleDependencyInstallStatus.Installed);
            var updated = results.Count(r => r.Status == ModuleDependencyInstallStatus.Updated);
            var satisfied = results.Count(r => r.Status == ModuleDependencyInstallStatus.Satisfied);
            var skipped = results.Count(r => r.Status == ModuleDependencyInstallStatus.Skipped);
            _logger.Info($"Build feature tool dependency summary: {installed} installed, {updated} updated, {satisfied} satisfied, {skipped} skipped.");
        }

        return results.ToArray();
    }

    private ModuleDependency[] ResolveFeatureToolDependencies(
        ModulePipelinePlan plan,
        IReadOnlyList<RequiredModuleReference>? packagingRequiredModules)
    {
        var dependencies = new Dictionary<string, ModuleDependency>(StringComparer.OrdinalIgnoreCase);

        if (plan.TestsAfterMerge is { Length: > 0 })
        {
            var pester = new ModuleDependency("Pester", minimumVersion: PesterMinimumVersion);
            AddFeatureDependency(dependencies, pester);
            AddRepositoryToolDependencyIfNeeded(dependencies, new[] { pester });
        }
        if (plan.ValidationSettings?.Tests is { Enable: true, SkipDependencies: false, Severity: not ValidationSeverity.Off } tests)
            AddTestSuiteFeatureDependencies(dependencies, tests.AdditionalModules, tests.SkipModules);
        if (plan.ValidationSettings?.ScriptAnalyzer is { Enable: true, InstallIfUnavailable: true, Severity: not ValidationSeverity.Off })
        {
            var dependency = new ModuleDependency("PSScriptAnalyzer");
            AddFeatureDependency(dependencies, dependency);
            AddRepositoryToolDependencyIfNeeded(dependencies, new[] { dependency });
        }

        foreach (var publish in plan.Publishes ?? Array.Empty<ConfigurationPublishSegment>())
        {
            var cfg = publish.Configuration;
            if (cfg is null || cfg.Destination != PublishDestination.PowerShellGallery)
                continue;

            switch (cfg.Tool)
            {
                case PublishTool.PowerShellGet:
                    AddFeatureDependency(dependencies, new ModuleDependency("PowerShellGet", minimumVersion: PowerShellGetMinimumVersion));
                    break;
                case PublishTool.PSResourceGet:
                    AddFeatureDependency(dependencies, new ModuleDependency("Microsoft.PowerShell.PSResourceGet"));
                    break;
                case PublishTool.ManagedModule:
                    break;
                case PublishTool.Auto:
                    if (!ModulePublisher.ShouldUseManagedModuleForAuto(cfg, plan.ProjectRoot))
                        AddRepositoryToolDependencyForAuto(dependencies);
                    break;
            }
        }

        foreach (var artefact in plan.Artefacts ?? Array.Empty<ConfigurationArtefactSegment>())
        {
            if (!ArtefactRequiresRequiredModuleDownloadTool(
                    artefact,
                    packagingRequiredModules ?? plan.RequiredModulesForPackaging))
            {
                continue;
            }

            switch (artefact.Configuration.RequiredModules.Tool ?? ModuleSaveTool.Auto)
            {
                case ModuleSaveTool.PowerShellGet:
                    AddFeatureDependency(dependencies, new ModuleDependency("PowerShellGet", minimumVersion: PowerShellGetMinimumVersion));
                    break;
                case ModuleSaveTool.PSResourceGet:
                    AddFeatureDependency(dependencies, new ModuleDependency("Microsoft.PowerShell.PSResourceGet"));
                    break;
                case ModuleSaveTool.Auto:
                    AddRepositoryToolDependencyForAuto(dependencies);
                    break;
            }
        }

        return dependencies.Values
            .OrderBy(static dependency => dependency.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void EnsureRequiredModuleOnlineResolutionToolInstalledIfNeeded(
        IReadOnlyList<RequiredModuleDraft> requiredModules,
        IReadOnlyList<RequiredModuleDraft> requiredModulesForPackaging,
        IReadOnlyList<RequiredModuleDraft> embeddedModules,
        IReadOnlyList<RequiredModuleDraft> externalModules,
        IReadOnlyList<RequiredModuleDraft> approvedModules,
        IReadOnlyCollection<string> ignoredModules,
        bool resolveMissingModulesOnline,
        bool warnIfRequiredModulesOutdated,
        DependencyVersionSourceRepository? publishVersionSource,
        bool force,
        string? repository,
        RepositoryCredential? credential,
        bool prerelease)
    {
        requiredModules ??= Array.Empty<RequiredModuleDraft>();
        requiredModulesForPackaging ??= Array.Empty<RequiredModuleDraft>();
        embeddedModules ??= Array.Empty<RequiredModuleDraft>();
        externalModules ??= Array.Empty<RequiredModuleDraft>();
        approvedModules ??= Array.Empty<RequiredModuleDraft>();
        var approvedNeedsRepositoryTool = ApprovedModulesNeedRepositoryTool(
            approvedModules,
            requiredModules.Concat(requiredModulesForPackaging),
            publishVersionSource);
        if (!RequiresRequiredModuleOnlineResolutionTool(
                requiredModules,
                requiredModulesForPackaging,
                embeddedModules,
                externalModules,
                approvedModules,
                ignoredModules,
                resolveMissingModulesOnline,
                warnIfRequiredModulesOutdated,
                publishVersionSource))
        {
            return;
        }

        // Approved repository donors are resolved through PSResourceGetClient directly. PowerShellGet
        // is a valid generic repository tool, but it cannot satisfy this specific path.
        if (approvedNeedsRepositoryTool ? IsPSResourceGetAvailable() : IsRepositoryToolAvailable())
            return;

        EnsureFeatureToolDependenciesInstalled(
            new[] { new ModuleDependency("Microsoft.PowerShell.PSResourceGet") },
            force,
            repository: null,
            credential: null,
            prerelease);
    }

    private ModuleDependencyInstallResult[] EnsureRepositoryToolDependencyInstalledForAuto(ModulePipelinePlan plan)
    {
        if (plan is null || IsRepositoryToolAvailable())
            return Array.Empty<ModuleDependencyInstallResult>();

        return EnsureFeatureToolDependenciesInstalled(
            new[] { new ModuleDependency("Microsoft.PowerShell.PSResourceGet") },
            plan.InstallMissingModulesForce,
            repository: null,
            credential: null,
            plan.InstallMissingModulesPrerelease);
    }

    private bool RequiredModuleInstallNeedsRepositoryTool(ModulePipelinePlan plan, IReadOnlyList<ModuleDependency> dependencies)
    {
        if (plan is null || plan.InstallMissingModulesForce)
            return true;

        var candidates = (dependencies ?? Array.Empty<ModuleDependency>())
            .Where(dependency => dependency is not null &&
                                 !string.IsNullOrWhiteSpace(dependency.Name) &&
                                 !IsModuleSkipped(plan.ModuleSkip, dependency.Name))
            .ToArray();
        if (candidates.Length == 0)
            return false;

        var installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(
            candidates
                .Select(static dependency => dependency.Name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray());
        return candidates.Any(dependency => RequiredModuleInstallNeedsRepositoryTool(dependency, installed));
    }

    private bool FeatureToolDependenciesNeedRepositoryTool(IReadOnlyList<ModuleDependency> dependencies)
    {
        if (dependencies is null || dependencies.Count == 0 || IsRepositoryToolAvailable())
            return false;

        var candidates = dependencies
            .Where(dependency => dependency is not null &&
                                 !string.IsNullOrWhiteSpace(dependency.Name) &&
                                 !IsRepositoryToolDependency(dependency))
            .ToArray();
        if (candidates.Length == 0)
            return false;

        var installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(
            candidates.Select(static dependency => dependency.Name.Trim()).ToArray());
        return candidates.Any(dependency => RequiredModuleInstallNeedsRepositoryTool(dependency, installed));
    }

    private bool RequiredModuleInstallNeedsRepositoryTool(
        ModuleDependency dependency,
        IReadOnlyDictionary<string, InstalledModuleMetadata> installed)
    {
        var name = dependency.Name.Trim();
        var requiredVersion = NormalizeLocatorVersionArgument(dependency.RequiredVersion);
        var minimumVersion = NormalizeLocatorVersionArgument(dependency.MinimumVersion);
        var maximumVersion = NormalizeLocatorVersionArgument(dependency.MaximumVersion);

        if (!installed.TryGetValue(name, out var metadata) || !HasInstalledModuleMetadata(metadata))
            return true;

        if (IsInstalledModuleAvailable(metadata, requiredVersion, minimumVersion, maximumVersion))
            return false;

        if (!string.IsNullOrWhiteSpace(requiredVersion) &&
            HasInstalledRequiredModule(name, requiredVersion, minimumVersion: null, maximumVersion: null))
        {
            return false;
        }

        return true;
    }
}
