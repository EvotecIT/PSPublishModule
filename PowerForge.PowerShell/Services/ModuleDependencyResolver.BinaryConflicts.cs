using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

internal sealed partial class ModuleDependencyResolver
{
    internal bool ShouldAnalyzeBinaryConflicts(ImportModulesConfiguration cfg, bool importRequired)
    {
        if (!importRequired)
            return false;

        if (cfg.AnalyzeBinaryConflicts.HasValue)
            return cfg.AnalyzeBinaryConflicts.Value;

        return true;
    }

    internal BuildDiagnostic[] AnalyzeAutomaticBinaryConflicts(ModulePipelinePlan plan, ModuleBuildResult buildResult)
    {
        try
        {
            return CreateAutomaticBinaryConflictDiagnostics(plan, buildResult);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Binary conflict analysis skipped. {ex.Message}");
            if (_logger.IsVerbose)
                _logger.Verbose(ex.ToString());
            return Array.Empty<BuildDiagnostic>();
        }
    }

    internal void LogAutomaticBinaryConflictDiagnostics(IEnumerable<BuildDiagnostic>? diagnostics)
    {
        foreach (var diagnostic in diagnostics ?? Array.Empty<BuildDiagnostic>())
        {
            if (diagnostic is null)
                continue;

            var message = diagnostic.Details;
            if (!string.IsNullOrWhiteSpace(diagnostic.RecommendedAction))
                message = string.IsNullOrWhiteSpace(message)
                    ? diagnostic.RecommendedAction
                    : message + " " + diagnostic.RecommendedAction;
            if (!string.IsNullOrWhiteSpace(diagnostic.SuggestedCommand))
                message += " Suggested command: " + diagnostic.SuggestedCommand;

            if (string.IsNullOrWhiteSpace(message))
                message = diagnostic.Summary;

            _logger.Warn(message);
        }
    }

    private BuildDiagnostic[] CreateAutomaticBinaryConflictDiagnostics(ModulePipelinePlan plan, ModuleBuildResult buildResult)
    {
        var cfg = plan.ImportModules;
        var importRequired = cfg?.RequiredModules == true;
        if (cfg is null || !ShouldAnalyzeBinaryConflicts(cfg, importRequired))
            return Array.Empty<BuildDiagnostic>();

        var requiredModules = plan.RequiredModules ?? Array.Empty<RequiredModuleReference>();
        var installedModules = ResolveInstalledRequiredModuleReferences(requiredModules);
        if (installedModules.Length == 0)
            return Array.Empty<BuildDiagnostic>();

        var diagnostics = new List<BuildDiagnostic>();
        var editions = GetBinaryConflictEditions(plan.CompatiblePSEditions);
        var strictAnalysis = cfg.AnalyzeBinaryConflicts == true;
        diagnostics.AddRange(CreateRequiredModuleOrderDiagnostics(
            requiredModules,
            installedModules,
            editions,
            preferConflictOrder: cfg.PreferBinaryConflictOrder == true,
            strictAnalysis: strictAnalysis));
        diagnostics.AddRange(CreateRequiredModuleBinaryConflictDiagnostics(installedModules, editions, strictAnalysis));

        if (cfg.Self == true)
            diagnostics.AddRange(CreateBuiltModuleBinaryConflictDiagnostics(plan, buildResult, installedModules, editions, strictAnalysis));

        return diagnostics.ToArray();
    }

    internal RequiredModuleReference[] ReorderRequiredModulesForBinaryConflicts(
        RequiredModuleReference[] requiredModules,
        IReadOnlyList<string>? compatiblePSEditions)
    {
        var modules = requiredModules ?? Array.Empty<RequiredModuleReference>();
        if (modules.Length < 2)
            return modules;

        var installedModules = ResolveInstalledRequiredModuleReferences(modules);
        if (installedModules.Length < 2)
            return modules;

        var preferredNames = BuildPreferredRequiredModuleOrder(
            modules.Select(static module => module.ModuleName).ToArray(),
            installedModules,
            GetBinaryConflictEditions(compatiblePSEditions));
        var byName = modules.ToDictionary(static module => module.ModuleName, StringComparer.OrdinalIgnoreCase);
        var reordered = preferredNames.Select(name => byName[name]).ToArray();

        if (!modules.Select(static m => m.ModuleName).SequenceEqual(reordered.Select(static m => m.ModuleName), StringComparer.OrdinalIgnoreCase))
        {
            var declared = string.Join(", ", modules.Select(static m => m.ModuleName).Where(static name => !string.IsNullOrWhiteSpace(name)));
            var preferred = string.Join(", ", reordered.Select(static m => m.ModuleName).Where(static name => !string.IsNullOrWhiteSpace(name)));
            _logger.Info($"PreferBinaryConflictOrder reordered RequiredModules from '{declared}' to '{preferred}'.");
        }

        return reordered;
    }

    private BuildDiagnostic[] CreateRequiredModuleOrderDiagnostics(
        RequiredModuleReference[] requiredModules,
        InstalledModuleMetadata[] installedModules,
        string[] editions,
        bool preferConflictOrder,
        bool strictAnalysis)
    {
        if (installedModules.Length < 2)
            return Array.Empty<BuildDiagnostic>();

        if (!strictAnalysis &&
            editions.Length > 0 &&
            editions.All(static edition => string.Equals(edition, "Core", StringComparison.OrdinalIgnoreCase)) &&
            installedModules.All(module => BinaryConflictMitigationClassifier.ModuleHasAssemblyLoadContextIsolation(module.ModuleBasePath)))
        {
            if (_logger.IsVerbose)
                _logger.Verbose("Suppressed RequiredModules import-order advisory; every required module appears to use AssemblyLoadContext isolation on PowerShell Core.");
            return Array.Empty<BuildDiagnostic>();
        }

        var declaredOrder = requiredModules
            .Where(static module => !string.IsNullOrWhiteSpace(module.ModuleName))
            .Select(static module => module.ModuleName!.Trim())
            .ToArray();
        var preferredOrder = BuildPreferredRequiredModuleOrder(declaredOrder, installedModules, editions);
        if (preferredOrder.Length < 2 ||
            declaredOrder.SequenceEqual(preferredOrder, StringComparer.OrdinalIgnoreCase) ||
            preferConflictOrder)
        {
            return Array.Empty<BuildDiagnostic>();
        }

        return new[]
        {
            new BuildDiagnostic(
                ruleId: "BUILD-BINARY-CONFLICT-ORDER",
                area: BuildDiagnosticArea.Build,
                severity: BuildDiagnosticSeverity.Info,
                scope: BuildDiagnosticScope.BuildConfig,
                owner: BuildDiagnosticOwner.ModuleAuthor,
                remediationKind: BuildDiagnosticRemediationKind.ConfigChange,
                canAutoFix: false,
                summary: "Review RequiredModules import order",
                details: $"Declared RequiredModules order '{string.Join(", ", declaredOrder)}' may load shared assemblies in a suboptimal order. Suggested order: '{string.Join(", ", preferredOrder)}'.",
                recommendedAction: "If shared dependencies are backward compatible, reorder RequiredModules or enable PreferBinaryConflictOrder in New-ConfigurationImportModule.",
                suggestedCommand: "New-ConfigurationImportModule -ImportRequiredModules -PreferBinaryConflictOrder")
        };
    }

    private BuildDiagnostic[] CreateRequiredModuleBinaryConflictDiagnostics(
        InstalledModuleMetadata[] installedModules,
        string[] editions,
        bool strictAnalysis)
    {
        if (installedModules.Length < 2)
            return Array.Empty<BuildDiagnostic>();

        var detector = new BinaryConflictDetectionService(_logger);
        var diagnostics = new List<BuildDiagnostic>();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var isolationCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var suppressed = 0;

        foreach (var module in installedModules)
        {
            var otherModules = installedModules
                .Where(other => !string.Equals(other.Name, module.Name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var otherModulePaths = otherModules
                .Select(static other => other.ModuleBasePath!)
                .ToArray();
            if (otherModulePaths.Length == 0)
                continue;

            foreach (var edition in editions)
            {
                var result = detector.Analyze(
                    module.ModuleBasePath!,
                    edition,
                    currentModuleName: module.Name,
                    searchModulePaths: otherModulePaths);

                foreach (var issue in result.Issues)
                {
                    var otherModule = FindInstalledModule(otherModules, issue);
                    if (BinaryConflictMitigationClassifier.IsRequiredModuleConflictMitigatedByAlc(
                            module,
                            otherModule,
                            issue.PowerShellEdition,
                            strictAnalysis,
                            isolationCache))
                    {
                        suppressed++;
                        continue;
                    }

                    var preferredFirst = issue.VersionComparison >= 0 ? module.Name : issue.InstalledModuleName;
                    var preferredSecond = issue.VersionComparison >= 0 ? issue.InstalledModuleName : module.Name;
                    var preferredVersion = issue.VersionComparison >= 0 ? issue.PayloadAssemblyVersion : issue.InstalledAssemblyVersion;
                    var otherVersion = issue.VersionComparison >= 0 ? issue.InstalledAssemblyVersion : issue.PayloadAssemblyVersion;
                    var key = string.Join("|", issue.PowerShellEdition, issue.AssemblyName, preferredFirst, preferredVersion, preferredSecond, otherVersion);
                    if (!emitted.Add(key))
                        continue;

                    diagnostics.Add(new BuildDiagnostic(
                        ruleId: "BUILD-BINARY-CONFLICT-REQUIRED",
                        area: BuildDiagnosticArea.Build,
                        severity: BuildDiagnosticSeverity.Info,
                        scope: BuildDiagnosticScope.BuildConfig,
                        owner: BuildDiagnosticOwner.ModuleAuthor,
                        remediationKind: BuildDiagnosticRemediationKind.ManualFix,
                        canAutoFix: false,
                        summary: $"Review RequiredModules sharing {issue.AssemblyName}",
                        details: $"{issue.PowerShellEdition}: RequiredModules '{preferredFirst}' ({preferredVersion}) and '{preferredSecond}' ({otherVersion}) both ship '{issue.AssemblyName}'. Import order likely determines which version wins.",
                        recommendedAction: $"Prefer importing '{preferredFirst}' before '{preferredSecond}' if the newer dependency is backward compatible, or align the shared dependency versions."));
                }
            }
        }

        if (suppressed > 0 && _logger.IsVerbose)
            _logger.Verbose($"Suppressed {suppressed} RequiredModules binary conflict advisory item(s); at least one side appears to use AssemblyLoadContext isolation on PowerShell Core.");

        return diagnostics.ToArray();
    }

    private BuildDiagnostic[] CreateBuiltModuleBinaryConflictDiagnostics(
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        InstalledModuleMetadata[] installedModules,
        string[] editions,
        bool strictAnalysis)
    {
        var detector = new BinaryConflictDetectionService(_logger);
        var diagnostics = new List<BuildDiagnostic>();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var suppressed = 0;
        var isolationCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var hasGeneratedAssemblyLoadContext = BinaryConflictMitigationClassifier.ModuleHasAssemblyLoadContextIsolation(
            buildResult.StagingPath,
            isolationCache);
        var modulePaths = installedModules
            .Select(module => module.ModuleBasePath!)
            .ToArray();

        foreach (var edition in editions)
        {
            var result = detector.Analyze(
                buildResult.StagingPath,
                edition,
                currentModuleName: plan.ModuleName,
                searchModulePaths: modulePaths);

            foreach (var issue in result.Issues)
            {
                if (BinaryConflictMitigationClassifier.IsCurrentModuleConflictMitigatedByAlc(
                        plan.BuildSpec.UseAssemblyLoadContext || hasGeneratedAssemblyLoadContext,
                        issue.PowerShellEdition,
                        strictAnalysis,
                        buildResult.StagingPath,
                        isolationCache))
                {
                    suppressed++;
                    continue;
                }

                var moduleLabel = string.IsNullOrWhiteSpace(issue.InstalledModuleVersion)
                    ? issue.InstalledModuleName
                    : issue.InstalledModuleName + " " + issue.InstalledModuleVersion;
                var key = string.Join("|", issue.PowerShellEdition, issue.AssemblyName, moduleLabel, issue.InstalledAssemblyVersion, issue.PayloadAssemblyVersion);
                if (!emitted.Add(key))
                    continue;

                diagnostics.Add(new BuildDiagnostic(
                    ruleId: "BUILD-BINARY-CONFLICT-SELF",
                    area: BuildDiagnosticArea.Build,
                    severity: BuildDiagnosticSeverity.Info,
                    scope: BuildDiagnosticScope.Staging,
                    owner: BuildDiagnosticOwner.ModuleAuthor,
                    remediationKind: BuildDiagnosticRemediationKind.ManualFix,
                    canAutoFix: false,
                    summary: $"Review shared assembly {issue.AssemblyName} in required modules",
                    details: $"{issue.PowerShellEdition}: RequiredModule '{moduleLabel}' ships '{issue.AssemblyName}' {issue.InstalledAssemblyVersion}, while the module under build ships {issue.PayloadAssemblyVersion}. RequiredModules load before the module under build.",
                    recommendedAction: "Align the shared dependency version, enable PreferBinaryConflictOrder for dependency ordering, or preload the dependency in the module bootstrapper when that is known to be safe."));
            }
        }

        if (suppressed > 0 && _logger.IsVerbose)
            _logger.Verbose($"Suppressed {suppressed} built-module binary conflict advisory item(s); UseAssemblyLoadContext isolates the module payload on PowerShell Core.");

        return diagnostics.ToArray();
    }

    private static InstalledModuleMetadata? FindInstalledModule(
        IEnumerable<InstalledModuleMetadata> modules,
        BinaryConflictDetectionIssue issue)
    {
        foreach (var module in modules ?? Array.Empty<InstalledModuleMetadata>())
        {
            if (!string.Equals(module.Name, issue.InstalledModuleName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(issue.InstalledModuleVersion) ||
                string.Equals(module.Version, issue.InstalledModuleVersion, StringComparison.OrdinalIgnoreCase))
            {
                return module;
            }
        }

        return null;
    }

    private string[] BuildPreferredRequiredModuleOrder(
        IReadOnlyList<string> declaredOrder,
        InstalledModuleMetadata[] installedModules,
        string[] editions)
    {
        if (declaredOrder is null || declaredOrder.Count == 0)
            return Array.Empty<string>();

        var scores = ScoreRequiredModuleConflictOrder(installedModules, editions);
        var originalIndex = declaredOrder
            .Select((name, index) => new { name, index })
            .Where(static item => !string.IsNullOrWhiteSpace(item.name))
            .ToDictionary(static item => item.name, static item => item.index, StringComparer.OrdinalIgnoreCase);

        var preferred = declaredOrder
            .OrderByDescending(name => scores.TryGetValue(name, out var score) ? score : 0)
            .ThenBy(name => originalIndex.TryGetValue(name, out var index) ? index : int.MaxValue)
            .ToArray();
        var sources = installedModules.Select(static module => new ApprovedModuleSource(
            module.Name, module.Version, module.ModuleBasePath!, module.Guid)).ToArray();
        var graph = new ModuleDependencyImportGraphReader(_moduleDependencyMetadataProvider, _logger).Read(sources);
        return ModuleDependencyImportOrder.Resolve(preferred, graph);
    }

    private Dictionary<string, int> ScoreRequiredModuleConflictOrder(
        InstalledModuleMetadata[] installedModules,
        string[] editions)
    {
        var modules = installedModules ?? Array.Empty<InstalledModuleMetadata>();
        var detector = new BinaryConflictDetectionService(_logger);
        var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var module in modules)
            scores[module.Name] = 0;

        foreach (var module in modules)
        {
            var otherModulePaths = modules
                .Where(other => !string.Equals(other.Name, module.Name, StringComparison.OrdinalIgnoreCase))
                .Select(other => other.ModuleBasePath!)
                .ToArray();
            if (otherModulePaths.Length == 0)
                continue;

            foreach (var edition in editions)
            {
                var result = detector.Analyze(
                    module.ModuleBasePath!,
                    edition,
                    currentModuleName: module.Name,
                    searchModulePaths: otherModulePaths);

                foreach (var issue in result.Issues)
                    scores[module.Name] += Math.Sign(issue.VersionComparison);
            }
        }

        return scores;
    }

    private InstalledModuleMetadata[] ResolveInstalledRequiredModuleReferences(IReadOnlyList<RequiredModuleReference> requiredModules)
    {
        var names = (requiredModules ?? Array.Empty<RequiredModuleReference>())
            .Where(static module => !string.IsNullOrWhiteSpace(module.ModuleName))
            .Select(static module => module.ModuleName!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (names.Length == 0)
            return Array.Empty<InstalledModuleMetadata>();

        // Inspect the same selected identities that will be imported. A newer unrelated
        // installation can carry different assemblies and reverse the preferred order.
        var installed = _moduleDependencyMetadataProvider is IModuleDependencyVersionedMetadataProvider versionedProvider
            ? versionedProvider.GetInstalledModules(requiredModules ?? Array.Empty<RequiredModuleReference>())
            : _moduleDependencyMetadataProvider.GetLatestInstalledModules(names);
        var resolved = new List<InstalledModuleMetadata>(names.Length);
        var missing = new List<string>();
        foreach (var name in names)
        {
            if (!installed.TryGetValue(name, out var module) ||
                string.IsNullOrWhiteSpace(module.ModuleBasePath) ||
                !Directory.Exists(module.ModuleBasePath))
            {
                missing.Add(name);
                continue;
            }

            resolved.Add(module);
        }

        if (missing.Count > 0)
            _logger.Info($"Binary conflict analysis skipped for required modules that are not installed locally: {string.Join(", ", missing.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase))}.");

        return resolved.ToArray();
    }

    private static string[] GetBinaryConflictEditions(IReadOnlyList<string>? compatiblePSEditions)
    {
        var editions = (compatiblePSEditions ?? Array.Empty<string>())
            .Where(static edition => !string.IsNullOrWhiteSpace(edition))
            .Select(static edition => string.Equals(edition.Trim(), "Desktop", StringComparison.OrdinalIgnoreCase) ? "Desktop" : "Core")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return editions.Length == 0 ? new[] { "Core" } : editions;
    }
}
