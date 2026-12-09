using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PowerForge;

internal sealed partial class ModuleDependencyResolver
{
    private const string PesterMinimumVersion = "5.7.1";
    private const string PowerShellGetMinimumVersion = "2.2.5";

    internal ModuleDependencyInstallResult[] EnsureBuildDependenciesInstalled(ModulePipelinePlan plan)
    {
        if (plan is null) return Array.Empty<ModuleDependencyInstallResult>();

        var dependencySources = plan.DependencySourceResolutions ?? Array.Empty<ModuleDependencySourceResolution>();
        ValidateDependencySourcePolicyConflicts(dependencySources);
        var required = plan.RequiredModules ?? Array.Empty<RequiredModuleReference>();
        var depList = required
            .Where(r => !string.IsNullOrWhiteSpace(r.ModuleName))
            .Select(r => new ModuleDependency(
                name: r.ModuleName.Trim(),
                requiredVersion: r.RequiredVersion,
                minimumVersion: r.ModuleVersion,
                maximumVersion: r.MaximumVersion))
            .ToList();

        if (plan.ExternalModuleDependencies is { Length: > 0 })
        {
            foreach (var name in plan.ExternalModuleDependencies)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var trimmed = name.Trim();
                var source = ResolveDependencySourceByName(dependencySources, trimmed);
                var dependency = new ModuleDependency(
                    trimmed,
                    requiredVersion: source?.RequiredVersion,
                    minimumVersion: source?.MinimumVersion,
                    maximumVersion: null);
                if (HasEquivalentDependencyInstallRequest(depList, dependency)) continue;
                depList.Add(dependency);
            }
        }

        if (plan.EmbeddedModules is { Length: > 0 })
        {
            foreach (var module in plan.EmbeddedModules)
            {
                if (module is null || string.IsNullOrWhiteSpace(module.ModuleName)) continue;
                var name = module.ModuleName.Trim();
                var dependency = new ModuleDependency(
                    name,
                    requiredVersion: module.RequiredVersion,
                    minimumVersion: module.ModuleVersion,
                    maximumVersion: module.MaximumVersion);
                if (HasEquivalentDependencyInstallRequest(depList, dependency)) continue;
                depList.Add(dependency);
            }
        }

        var deps = depList.ToArray();

        if (deps.Length == 0)
        {
            _logger.Info("InstallMissingModules enabled, but no valid module dependencies were resolved.");
            return Array.Empty<ModuleDependencyInstallResult>();
        }

        var results = new List<ModuleDependencyInstallResult>();
        var skippedInstalledOnly = deps
            .Where(dependency =>
                ResolveDependencySource(dependencySources, dependency)?.VersionSource == ModuleDependencyVersionSource.Installed &&
                IsModuleSkipped(plan.ModuleSkip, dependency.Name))
            .ToArray();
        results.AddRange(skippedInstalledOnly.Select(dependency => new ModuleDependencyInstallResult(
            dependency.Name,
            installedVersion: null,
            resolvedVersion: null,
            requestedVersion: dependency.RequiredVersion ?? dependency.MinimumVersion,
            ModuleDependencyInstallStatus.Skipped,
            installer: null,
            message: "Dependency was skipped by ModuleSkip configuration.")));

        var installedOnly = deps
            .Where(dependency =>
                ResolveDependencySource(dependencySources, dependency)?.VersionSource == ModuleDependencyVersionSource.Installed &&
                !IsModuleSkipped(plan.ModuleSkip, dependency.Name))
            .ToArray();
        results.AddRange(ValidateInstalledOnlyDependencies(installedOnly, dependencySources));

        var installable = deps
            .Select(dependency => new
            {
                Dependency = dependency,
                Source = ResolveDependencySource(dependencySources, dependency)
            })
            .Where(item => item.Source?.VersionSource != ModuleDependencyVersionSource.Installed)
            .Select(item => new
            {
                item.Dependency,
                item.Source,
                InstallRequest = CreateRepositoryDependencyInstallRequest(item.Dependency, item.Source)
            })
            .ToArray();
        if (installable.Length == 0)
            return results.ToArray();

        _logger.Info($"Installing missing modules ({installable.Length}): {string.Join(", ", installable.Select(item => item.Dependency.Name))}");

        if (RequiredModuleInstallNeedsRepositoryTool(plan, installable.Select(item => item.InstallRequest).ToArray()))
            results.AddRange(EnsureRepositoryToolDependencyInstalledForAuto(plan));

        var installGroups = installable
            .GroupBy(item =>
            {
                var source = item.Source;
                var sourceKind = source?.VersionSource ?? ModuleDependencyVersionSource.Auto;
                var sourceRepository = sourceKind == ModuleDependencyVersionSource.PSGallery
                    ? "PSGallery"
                    : source?.Repository ?? plan.InstallMissingModulesRepository;
                var sourceCredential = sourceKind == ModuleDependencyVersionSource.PSGallery
                    ? null
                    : source?.Credential ?? plan.InstallMissingModulesCredential;
                return new DependencyInstallSource(sourceRepository, sourceCredential);
            });

        foreach (var group in installGroups)
        {
            results.AddRange(_hostedOperations.EnsureDependenciesInstalled(
                dependencies: group.Select(item => item.InstallRequest).ToArray(),
                force: plan.InstallMissingModulesForce,
                repository: group.Key.Repository,
                credential: group.Key.Credential,
                prerelease: plan.InstallMissingModulesPrerelease,
                skipModules: plan.ModuleSkip));
        }

        var failures = results.Where(r => r.Status == ModuleDependencyInstallStatus.Failed).ToArray();
        if (failures.Length > 0)
            throw new InvalidOperationException(DescribeDependencyInstallFailures("Dependency installation", failures));

        ValidateRepositoryDependencyGuids(
            installable.Select(item => (item.Dependency, item.InstallRequest, item.Source)).ToArray(),
            plan.ModuleSkip);

        if (results.Count > 0)
        {
            var installed = results.Count(r => r.Status == ModuleDependencyInstallStatus.Installed);
            var updated = results.Count(r => r.Status == ModuleDependencyInstallStatus.Updated);
            var satisfied = results.Count(r => r.Status == ModuleDependencyInstallStatus.Satisfied);
            var skipped = results.Count(r => r.Status == ModuleDependencyInstallStatus.Skipped);
            _logger.Info($"Dependency install summary: {installed} installed, {updated} updated, {satisfied} satisfied, {skipped} skipped.");
        }

        return results.ToArray();
    }

    private static ModuleDependency CreateRepositoryDependencyInstallRequest(
        ModuleDependency dependency,
        ModuleDependencySourceResolution? source)
    {
        if (source is null ||
            (string.IsNullOrWhiteSpace(source.ResolvedVersion) &&
             string.IsNullOrWhiteSpace(source.ResolvedMinimumVersion)))
        {
            return dependency;
        }

        return new ModuleDependency(
            dependency.Name,
            requiredVersion: source.ResolvedVersion,
            minimumVersion: source.ResolvedVersion is null ? source.ResolvedMinimumVersion : null,
            maximumVersion: null,
            installScope: dependency.InstallScope,
            minimumVersionInclusive: dependency.MinimumVersionInclusive,
            maximumVersionInclusive: dependency.MaximumVersionInclusive);
    }

    private static void ValidateDependencySourcePolicyConflicts(
        IReadOnlyList<ModuleDependencySourceResolution> sources)
    {
        var sourceList = sources ?? Array.Empty<ModuleDependencySourceResolution>();
        var policyConflicts = sourceList
            .GroupBy(
                static source => $"{source.Name}|{source.RequiredVersion}|{source.MinimumVersion}",
                StringComparer.OrdinalIgnoreCase)
            .Where(group => group
                .Select(static source => new DependencySourcePolicy(source))
                .Distinct()
                .Skip(1)
                .Any())
            .Select(static group => group.First().Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var conflicts = policyConflicts
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (conflicts.Length > 0)
        {
            throw new InvalidOperationException(
                $"Conflicting dependency source policies were declared for: {string.Join(", ", conflicts)}. Give each dependency identity one explicit source policy instead of assigning different repositories or installed/repository policies to equivalent declarations.");
        }
    }

    private void ValidateRepositoryDependencyGuids(
        IReadOnlyList<(ModuleDependency Dependency, ModuleDependency InstallRequest, ModuleDependencySourceResolution? Source)> dependencies,
        ModuleSkipConfiguration? skipModules)
    {
        var constrained = (dependencies ?? Array.Empty<(ModuleDependency Dependency, ModuleDependency InstallRequest, ModuleDependencySourceResolution? Source)>())
            .Where(item => item.Source is not null &&
                           item.Source.VersionSource != ModuleDependencyVersionSource.Installed &&
                           !string.IsNullOrWhiteSpace(item.Source.Guid) &&
                           !item.Source.Guid!.Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
                           !IsModuleSkipped(skipModules, item.Dependency.Name))
            .ToArray();
        if (constrained.Length == 0)
            return;

        var mismatched = new List<string>();
        foreach (var item in constrained)
        {
            var reference = new RequiredModuleReference(
                item.Dependency.Name,
                item.InstallRequest.MinimumVersion,
                item.InstallRequest.RequiredVersion,
                item.InstallRequest.MaximumVersion,
                item.Source!.Guid);
            IReadOnlyDictionary<string, InstalledModuleMetadata> installed =
                _moduleDependencyMetadataProvider is IModuleDependencyVersionedMetadataProvider versionedProvider
                    ? versionedProvider.GetInstalledModules(new[] { reference })
                    : _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[] { item.Dependency.Name });

            if (!installed.TryGetValue(item.Dependency.Name, out var metadata) ||
                !IsInstalledModuleAvailable(metadata, reference))
            {
                mismatched.Add(item.Dependency.Name);
            }
        }

        if (mismatched.Count > 0)
        {
            throw new InvalidOperationException(
                $"Repository dependency installation did not produce a module matching the declared GUID for: {string.Join(", ", mismatched.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase))}.");
        }
    }

    private static ModuleDependencySourceResolution? ResolveDependencySource(
        IReadOnlyList<ModuleDependencySourceResolution> sources,
        ModuleDependency dependency)
    {
        var exact = (sources ?? Array.Empty<ModuleDependencySourceResolution>())
            .LastOrDefault(source => source.Matches(dependency));
        if (exact is not null)
            return exact;

        var sameName = (sources ?? Array.Empty<ModuleDependencySourceResolution>())
            .Where(source => string.Equals(source.Name, dependency.Name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return sameName.Length == 1 ? sameName[0] : null;
    }

    private static ModuleDependencySourceResolution? ResolveDependencySourceByName(
        IReadOnlyList<ModuleDependencySourceResolution> sources,
        string moduleName)
        => (sources ?? Array.Empty<ModuleDependencySourceResolution>())
            .LastOrDefault(source => string.Equals(source.Name, moduleName, StringComparison.OrdinalIgnoreCase));

    private ModuleDependencyInstallResult[] ValidateInstalledOnlyDependencies(
        IReadOnlyList<ModuleDependency> dependencies,
        IReadOnlyList<ModuleDependencySourceResolution> sources)
    {
        if (dependencies is null || dependencies.Count == 0)
            return Array.Empty<ModuleDependencyInstallResult>();

        var satisfied = new List<(ModuleDependency Dependency, InstalledModuleMetadata Metadata)>();
        var missing = new List<string>();
        foreach (var dependency in dependencies)
        {
            var source = ResolveDependencySource(sources, dependency);
            RequiredModuleReference reference = source is not null &&
                                                (!string.IsNullOrWhiteSpace(source.ResolvedVersion) ||
                                                 !string.IsNullOrWhiteSpace(source.ResolvedMinimumVersion))
                ? new ResolvedRequiredModuleReference(
                    dependency.Name,
                    dependency.MinimumVersion,
                    dependency.RequiredVersion,
                    dependency.MaximumVersion,
                    source.Guid,
                    source.ResolvedVersion,
                    source.ResolvedMinimumVersion,
                    source.MatchPrereleaseByBaseVersion)
                : new RequiredModuleReference(
                    dependency.Name,
                    dependency.MinimumVersion,
                    dependency.RequiredVersion,
                    dependency.MaximumVersion,
                    source?.Guid);
            if (source?.MatchPrereleaseByBaseVersion == true)
                reference = new ModuleInstalledReference(reference, matchPrereleaseByBaseVersion: true);
            IReadOnlyDictionary<string, InstalledModuleMetadata> installed =
                _moduleDependencyMetadataProvider is IModuleDependencyVersionedMetadataProvider versionedProvider
                    ? versionedProvider.GetInstalledModules(new[] { reference })
                    : _moduleDependencyMetadataProvider.GetLatestInstalledModules(new[] { dependency.Name });

            if (!installed.TryGetValue(dependency.Name, out var metadata) ||
                !IsInstalledModuleAvailable(metadata, reference))
            {
                missing.Add(dependency.Name);
                continue;
            }

            satisfied.Add((dependency, metadata));
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Installed dependency source was selected, but no installed version satisfies the declared constraint for: {string.Join(", ", missing.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase))}. Install the module locally or explicitly select VersionSource PSGallery, PublishRepository, or Auto.");
        }

        return satisfied
            .Select(item => new ModuleDependencyInstallResult(
                    item.Dependency.Name,
                    item.Metadata.Version,
                    item.Metadata.Version,
                    item.Dependency.RequiredVersion ?? item.Dependency.MinimumVersion,
                    ModuleDependencyInstallStatus.Satisfied,
                    installer: null,
                    message: "Using the explicitly selected installed dependency source."))
            .ToArray();
    }

    private readonly struct DependencyInstallSource : IEquatable<DependencyInstallSource>
    {
        internal string? Repository { get; }
        internal RepositoryCredential? Credential { get; }

        internal DependencyInstallSource(string? repository, RepositoryCredential? credential)
        {
            Repository = string.IsNullOrWhiteSpace(repository) ? null : repository!.Trim();
            Credential = credential;
        }

        public bool Equals(DependencyInstallSource other)
            => string.Equals(Repository, other.Repository, StringComparison.OrdinalIgnoreCase) &&
               ReferenceEquals(Credential, other.Credential);

        public override bool Equals(object? obj) => obj is DependencyInstallSource other && Equals(other);

        public override int GetHashCode()
            => (StringComparer.OrdinalIgnoreCase.GetHashCode(Repository ?? string.Empty) * 397) ^
               (Credential?.GetHashCode() ?? 0);
    }

    private readonly struct DependencySourcePolicy : IEquatable<DependencySourcePolicy>
    {
        private readonly ModuleDependencyVersionSource _versionSource;
        private readonly string _repository;
        private readonly RepositoryCredential? _credential;
        private readonly string _guid;
        private readonly bool _matchPrereleaseByBaseVersion;
        private readonly string _resolvedVersion;
        private readonly string _resolvedMinimumVersion;

        internal DependencySourcePolicy(ModuleDependencySourceResolution source)
        {
            _versionSource = source.VersionSource;
            _repository = source.Repository ?? string.Empty;
            _credential = source.Credential;
            _guid = source.Guid ?? string.Empty;
            _matchPrereleaseByBaseVersion = source.MatchPrereleaseByBaseVersion;
            _resolvedVersion = source.ResolvedVersion ?? string.Empty;
            _resolvedMinimumVersion = source.ResolvedMinimumVersion ?? string.Empty;
        }

        public bool Equals(DependencySourcePolicy other)
            => _versionSource == other._versionSource &&
               string.Equals(_repository, other._repository, StringComparison.OrdinalIgnoreCase) &&
               ReferenceEquals(_credential, other._credential) &&
               string.Equals(_guid, other._guid, StringComparison.OrdinalIgnoreCase) &&
               _matchPrereleaseByBaseVersion == other._matchPrereleaseByBaseVersion &&
               string.Equals(_resolvedVersion, other._resolvedVersion, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(_resolvedMinimumVersion, other._resolvedMinimumVersion, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) => obj is DependencySourcePolicy other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)_versionSource;
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(_repository);
                hash = (hash * 397) ^ (_credential?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(_guid);
                hash = (hash * 397) ^ _matchPrereleaseByBaseVersion.GetHashCode();
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(_resolvedVersion);
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(_resolvedMinimumVersion);
                return hash;
            }
        }
    }

    private static bool HasEquivalentDependencyInstallRequest(
        IEnumerable<ModuleDependency> dependencies,
        ModuleDependency candidate)
        => (dependencies ?? Array.Empty<ModuleDependency>())
            .Any(existing =>
                existing is not null &&
                candidate is not null &&
                string.Equals(existing.Name?.Trim(), candidate.Name?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.RequiredVersion?.Trim(), candidate.RequiredVersion?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.MinimumVersion?.Trim(), candidate.MinimumVersion?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.MaximumVersion?.Trim(), candidate.MaximumVersion?.Trim(), StringComparison.OrdinalIgnoreCase));
}
