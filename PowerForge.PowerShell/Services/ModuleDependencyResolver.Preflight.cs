using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal sealed partial class ModuleDependencyResolver
{
    internal void EnsureRequiredModuleOnlineResolutionToolInstalledIfNeededForRun(ModulePipelineSpec spec)
    {
        if (spec is null) return;

        var input = CollectRequiredModulePreflightInput(spec);
        if (input.RefreshPsd1Only)
            return;

        EnsureRequiredModuleOnlineResolutionToolInstalledIfNeeded(
            input.RequiredModules,
            input.RequiredModulesForPackaging,
            input.EmbeddedModules,
            input.ExternalModules,
            input.ApprovedModules,
            input.IgnoredModules,
            input.ResolveMissingModulesOnline,
            input.WarnIfRequiredModulesOutdated,
            input.PublishVersionSource,
            input.InstallMissingModulesForce,
            input.InstallMissingModulesRepository,
            input.InstallMissingModulesCredential,
            input.InstallMissingModulesPrerelease);
    }

    private RequiredModulePreflightInput CollectRequiredModulePreflightInput(ModulePipelineSpec spec)
    {
        if (spec is null)
            return RequiredModulePreflightInput.Empty;

        var requiredModulesDraft = new List<RequiredModuleDraft>();
        var requiredIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var requiredModulesDraftForPackaging = new List<RequiredModuleDraft>();
        var requiredPackagingIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var embeddedModulesDraft = new List<RequiredModuleDraft>();
        var embeddedIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var externalModulesDraft = new List<RequiredModuleDraft>();
        var externalIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var approvedModulesDraft = new List<RequiredModuleDraft>();
        var approvedIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ignoredModules = new List<string>();
        var publishes = new List<ConfigurationPublishSegment>();
        var resolveMissingModulesOnline = false;
        var resolveMissingModulesOnlineSet = false;
        var warnIfRequiredModulesOutdated = false;
        var refreshPsd1Only = false;
        var installMissingModulesForce = false;
        var installMissingModulesPrerelease = false;
        ConfigurationGateMode? gateMode = null;
        string? installMissingModulesRepository = null;
        RepositoryCredential? installMissingModulesCredential = null;

        foreach (var segment in spec.Segments ?? Array.Empty<IConfigurationSegment>())
        {
            switch (segment)
            {
                case ConfigurationGateSegment gate:
                    gateMode = gate.Configuration.Mode;
                    break;
                case ConfigurationBuildSegment build:
                {
                    var cfg = build.BuildModule;
                    if (cfg.ResolveMissingModulesOnline.HasValue)
                    {
                        resolveMissingModulesOnline = cfg.ResolveMissingModulesOnline.Value;
                        resolveMissingModulesOnlineSet = true;
                    }

                    if (cfg.WarnIfRequiredModulesOutdated.HasValue)
                        warnIfRequiredModulesOutdated = cfg.WarnIfRequiredModulesOutdated.Value;
                    if (cfg.RefreshPSD1Only.HasValue)
                        refreshPsd1Only = cfg.RefreshPSD1Only.Value;
                    if (cfg.InstallMissingModulesForce.HasValue)
                        installMissingModulesForce = cfg.InstallMissingModulesForce.Value;
                    if (cfg.InstallMissingModulesPrerelease.HasValue)
                        installMissingModulesPrerelease = cfg.InstallMissingModulesPrerelease.Value;
                    if (!string.IsNullOrWhiteSpace(cfg.InstallMissingModulesRepository))
                        installMissingModulesRepository = cfg.InstallMissingModulesRepository;
                    if (cfg.InstallMissingModulesCredential is not null)
                        installMissingModulesCredential = cfg.InstallMissingModulesCredential;
                    break;
                }
                case ConfigurationModuleSegment moduleSeg:
                {
                    var cfg = moduleSeg.Configuration;
                    if ((moduleSeg.Kind != ModuleDependencyKind.RequiredModule &&
                         moduleSeg.Kind != ModuleDependencyKind.EmbeddedModule &&
                         moduleSeg.Kind != ModuleDependencyKind.ExternalModule &&
                         moduleSeg.Kind != ModuleDependencyKind.ApprovedModule) ||
                        cfg is null ||
                        string.IsNullOrWhiteSpace(cfg.ModuleName) ||
                        ModulePipelinePlanningHelpers.ShouldSkipManifestDependencyModule(cfg.ModuleName))
                    {
                        break;
                    }

                    var draft = new RequiredModuleDraft(
                        moduleName: cfg.ModuleName.Trim(),
                        moduleVersion: cfg.ModuleVersion,
                        minimumVersion: cfg.MinimumVersion,
                        requiredVersion: cfg.RequiredVersion,
                        guid: cfg.Guid,
                        versionSource: cfg.VersionSource);
                    if (moduleSeg.Kind == ModuleDependencyKind.EmbeddedModule && !cfg.HelpersOnly)
                    {
                        AddOrReplaceRequiredModuleDraft(embeddedModulesDraft, embeddedIndex, draft);
                    }
                    else if (moduleSeg.Kind == ModuleDependencyKind.ExternalModule)
                    {
                        AddOrReplaceRequiredModuleDraft(externalModulesDraft, externalIndex, draft);
                    }
                    else if (moduleSeg.Kind == ModuleDependencyKind.ApprovedModule || cfg.HelpersOnly)
                    {
                        AddOrReplaceRequiredModuleDraft(approvedModulesDraft, approvedIndex, draft);
                    }
                    else
                    {
                        AddOrReplaceRequiredModuleDraft(requiredModulesDraft, requiredIndex, draft);
                        AddOrReplaceRequiredModuleDraft(requiredModulesDraftForPackaging, requiredPackagingIndex, draft);
                    }
                    break;
                }
                case ConfigurationModuleSkipSegment skip:
                    ignoredModules.AddRange(skip.Configuration?.IgnoreModuleName ?? Array.Empty<string>());
                    break;
                case ConfigurationPublishSegment publish:
                    publishes.Add(publish);
                    break;
            }
        }

        switch (gateMode)
        {
            case ConfigurationGateMode.Manifest:
                refreshPsd1Only = true;
                break;
            case ConfigurationGateMode.Documentation:
            case ConfigurationGateMode.Build:
            case ConfigurationGateMode.Publish:
                refreshPsd1Only = false;
                break;
        }

        if (!resolveMissingModulesOnlineSet && HasOnlineResolvableAutoRequiredModules(
                requiredModulesDraft.Concat(embeddedModulesDraft).Concat(externalModulesDraft).Concat(approvedModulesDraft)))
            resolveMissingModulesOnline = true;

        var dependencyVersionSourceRepository = ResolvePublishDependencyVersionSource(
            ResolveDependencyVersionSourcePublishes(gateMode, publishes));

        return new RequiredModulePreflightInput(
            resolveMissingModulesOnline,
            warnIfRequiredModulesOutdated,
            dependencyVersionSourceRepository,
            installMissingModulesForce,
            installMissingModulesRepository,
            installMissingModulesCredential,
            installMissingModulesPrerelease,
            refreshPsd1Only,
            requiredModulesDraft.ToArray(),
            requiredModulesDraftForPackaging.ToArray(),
            embeddedModulesDraft.ToArray(),
            externalModulesDraft.ToArray(),
            approvedModulesDraft.ToArray(),
            NormalizeStringArray(ignoredModules));
    }

    private static void AddOrReplaceRequiredModuleDraft(
        List<RequiredModuleDraft> drafts,
        Dictionary<string, int> index,
        RequiredModuleDraft draft)
    {
        if (draft is null || string.IsNullOrWhiteSpace(draft.ModuleName))
            return;

        if (index.TryGetValue(draft.ModuleName, out var existingIndex))
        {
            drafts[existingIndex] = draft;
            return;
        }

        index[draft.ModuleName] = drafts.Count;
        drafts.Add(draft);
    }

    private sealed class RequiredModulePreflightInput
    {
        public static RequiredModulePreflightInput Empty { get; } = new(
            resolveMissingModulesOnline: false,
            warnIfRequiredModulesOutdated: false,
            publishVersionSource: null,
            installMissingModulesForce: false,
            installMissingModulesRepository: null,
            installMissingModulesCredential: null,
            installMissingModulesPrerelease: false,
            refreshPsd1Only: false,
            requiredModules: Array.Empty<RequiredModuleDraft>(),
            requiredModulesForPackaging: Array.Empty<RequiredModuleDraft>(),
            embeddedModules: Array.Empty<RequiredModuleDraft>(),
            externalModules: Array.Empty<RequiredModuleDraft>(),
            approvedModules: Array.Empty<RequiredModuleDraft>(),
            ignoredModules: Array.Empty<string>());

        public bool ResolveMissingModulesOnline { get; }
        public bool WarnIfRequiredModulesOutdated { get; }
        public DependencyVersionSourceRepository? PublishVersionSource { get; }
        public bool InstallMissingModulesForce { get; }
        public string? InstallMissingModulesRepository { get; }
        public RepositoryCredential? InstallMissingModulesCredential { get; }
        public bool InstallMissingModulesPrerelease { get; }
        public bool RefreshPsd1Only { get; }
        public RequiredModuleDraft[] RequiredModules { get; }
        public RequiredModuleDraft[] RequiredModulesForPackaging { get; }
        public RequiredModuleDraft[] EmbeddedModules { get; }
        public RequiredModuleDraft[] ExternalModules { get; }
        public RequiredModuleDraft[] ApprovedModules { get; }
        public string[] IgnoredModules { get; }

        public RequiredModulePreflightInput(
            bool resolveMissingModulesOnline,
            bool warnIfRequiredModulesOutdated,
            DependencyVersionSourceRepository? publishVersionSource,
            bool installMissingModulesForce,
            string? installMissingModulesRepository,
            RepositoryCredential? installMissingModulesCredential,
            bool installMissingModulesPrerelease,
            bool refreshPsd1Only,
            RequiredModuleDraft[] requiredModules,
            RequiredModuleDraft[] requiredModulesForPackaging,
            RequiredModuleDraft[] embeddedModules,
            RequiredModuleDraft[] externalModules,
            RequiredModuleDraft[] approvedModules,
            string[] ignoredModules)
        {
            ResolveMissingModulesOnline = resolveMissingModulesOnline;
            WarnIfRequiredModulesOutdated = warnIfRequiredModulesOutdated;
            PublishVersionSource = publishVersionSource;
            InstallMissingModulesForce = installMissingModulesForce;
            InstallMissingModulesRepository = installMissingModulesRepository;
            InstallMissingModulesCredential = installMissingModulesCredential;
            InstallMissingModulesPrerelease = installMissingModulesPrerelease;
            RefreshPsd1Only = refreshPsd1Only;
            RequiredModules = requiredModules ?? Array.Empty<RequiredModuleDraft>();
            RequiredModulesForPackaging = requiredModulesForPackaging ?? Array.Empty<RequiredModuleDraft>();
            EmbeddedModules = embeddedModules ?? Array.Empty<RequiredModuleDraft>();
            ExternalModules = externalModules ?? Array.Empty<RequiredModuleDraft>();
            ApprovedModules = approvedModules ?? Array.Empty<RequiredModuleDraft>();
            IgnoredModules = ignoredModules ?? Array.Empty<string>();
        }
    }

    private void AddRepositoryToolDependencyForAuto(IDictionary<string, ModuleDependency> dependencies)
    {
        if (!IsRepositoryToolAvailable() &&
            !dependencies.ContainsKey("Microsoft.PowerShell.PSResourceGet") &&
            !dependencies.ContainsKey("PowerShellGet"))
        {
            AddFeatureDependency(dependencies, new ModuleDependency("Microsoft.PowerShell.PSResourceGet"));
        }
    }

    private void AddRepositoryToolDependencyIfNeeded(
        IDictionary<string, ModuleDependency> dependencies,
        IReadOnlyList<ModuleDependency> candidates)
    {
        if (FeatureToolDependenciesNeedRepositoryTool(candidates))
            AddRepositoryToolDependencyForAuto(dependencies);
    }

    private void AddTestSuiteFeatureDependencies(
        IDictionary<string, ModuleDependency> dependencies,
        IEnumerable<string>? additionalModules,
        IEnumerable<string>? skipModules)
    {
        var skip = new HashSet<string>(
            (skipModules ?? Array.Empty<string>())
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var before = dependencies.Count;
        var added = new List<ModuleDependency>();
        foreach (var name in additionalModules ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var moduleName = name.Trim();
            if (skip.Contains(moduleName))
                continue;

            var dependency = moduleName.Equals("Pester", StringComparison.OrdinalIgnoreCase)
                ? new ModuleDependency(moduleName, minimumVersion: PesterMinimumVersion)
                : new ModuleDependency(moduleName);
            AddFeatureDependency(dependencies, dependency);
            added.Add(dependency);
        }

        if (dependencies.Count > before)
            AddRepositoryToolDependencyIfNeeded(dependencies, added);
    }

    private ModuleDependency? ResolveRepositoryToolBootstrapDependency(IReadOnlyList<ModuleDependency> dependencies)
    {
        if (dependencies is not { Count: > 0 } || IsRepositoryToolAvailable())
            return null;

        var psResourceGet = dependencies.FirstOrDefault(IsPSResourceGetDependency);
        if (psResourceGet is not null && dependencies.Count > 1)
            return psResourceGet;

        return dependencies.Any(IsPowerShellGetDependency)
            ? new ModuleDependency("Microsoft.PowerShell.PSResourceGet")
            : null;
    }

    private static bool IsRepositoryToolDependency(ModuleDependency dependency)
        => dependency is not null &&
           (IsPSResourceGetDependency(dependency) || IsPowerShellGetDependency(dependency));

    private static bool IsPSResourceGetDependency(ModuleDependency dependency)
        => dependency is not null &&
           string.Equals(dependency.Name, "Microsoft.PowerShell.PSResourceGet", StringComparison.OrdinalIgnoreCase);

    private static bool IsPowerShellGetDependency(ModuleDependency dependency)
        => dependency is not null &&
           string.Equals(dependency.Name, "PowerShellGet", StringComparison.OrdinalIgnoreCase);

    private bool IsRepositoryToolAvailable()
    {
        var installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[]
        {
            "Microsoft.PowerShell.PSResourceGet",
            "PowerShellGet"
        });

        return IsInstalledModuleAvailable(installed, "Microsoft.PowerShell.PSResourceGet") ||
               IsInstalledModuleAvailable(installed, "PowerShellGet", PowerShellGetMinimumVersion);
    }

    private bool IsPSResourceGetAvailable()
    {
        var installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[]
        {
            "Microsoft.PowerShell.PSResourceGet"
        });
        return IsInstalledModuleAvailable(installed, "Microsoft.PowerShell.PSResourceGet");
    }

    private static bool IsInstalledModuleAvailable(
        IReadOnlyDictionary<string, InstalledModuleMetadata> installed,
        string moduleName,
        string? minimumVersion = null)
    {
        if (!installed.TryGetValue(moduleName, out var metadata))
            return false;

        if (string.IsNullOrWhiteSpace(metadata.Version) &&
            string.IsNullOrWhiteSpace(metadata.ModuleBasePath))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(minimumVersion))
            return true;

        return !string.IsNullOrWhiteSpace(metadata.Version) &&
               TryParseVersion(metadata.Version, out var installedVersion) &&
               TryParseVersion(minimumVersion, out var requiredVersion) &&
               installedVersion.CompareTo(requiredVersion) >= 0;
    }

    private static bool TryParseVersion(string? value, out Version version)
    {
        var parsed = Version.TryParse(value, out var result);
        version = result ?? new Version(0, 0);
        return parsed;
    }

    private static void AddFeatureDependency(IDictionary<string, ModuleDependency> dependencies, ModuleDependency dependency)
    {
        if (!dependencies.TryGetValue(dependency.Name, out var existing))
        {
            dependencies[dependency.Name] = dependency;
            return;
        }

        if (HasStrongerVersionConstraint(dependency, existing))
            dependencies[dependency.Name] = dependency;
    }

    private static bool HasStrongerVersionConstraint(ModuleDependency candidate, ModuleDependency existing)
    {
        if (!string.IsNullOrWhiteSpace(candidate.RequiredVersion) &&
            !string.Equals(candidate.RequiredVersion, existing.RequiredVersion, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(existing.RequiredVersion) &&
            string.IsNullOrWhiteSpace(existing.MinimumVersion) &&
            !string.IsNullOrWhiteSpace(candidate.MinimumVersion))
        {
            return true;
        }

        return false;
    }
}
