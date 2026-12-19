using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Text;
using System.Text.Json;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{
    private MissingFunctionAnalysisResult? AnalyzeMissingFunctions(string? filePath, string? code, ModulePipelinePlan plan, string[] binaryCommands)
    {
        if (string.IsNullOrWhiteSpace(filePath) && string.IsNullOrWhiteSpace(code))
            return null;

        var approved = plan.ApprovedModules ?? Array.Empty<string>();
        using var sources = DependencyResolver.ResolveApprovedModuleSources(plan);
        var runtimeSources = ResolveRuntimeRequiredModuleSources(plan);
        try
        {
            var options = new MissingFunctionsOptions(
                knownFunctions: ResolveConsumerModuleFunctionNames(filePath, code)
                    .Concat(binaryCommands)
                    .Where(static name => !string.IsNullOrWhiteSpace(name) && !WildcardPattern.ContainsWildcardCharacters(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                approvedModules: approved,
                ignoreFunctions: Array.Empty<string>(),
                includeFunctionsRecursively: true,
                approvedModuleSources: sources.Sources,
                requireApprovedModuleSources: true,
                runtimeModuleSources: runtimeSources)
            {
                HelperModules = plan.HelperModules,
                ApprovedModuleVariable = plan.ModuleSkip?.ApprovedModuleVariable,
                ExternalCommandCallback = plan.ModuleSkip?.ExternalCommandCallback
            };
            return _missingFunctionAnalysisService.Analyze(filePath, code, options);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Missing function analysis failed. {ex.Message}");
            if (_logger.IsVerbose) _logger.Verbose(ex.ToString());
            return null;
        }
    }

    private ApprovedModuleSource[] ResolveRuntimeRequiredModuleSources(ModulePipelinePlan plan)
    {
        var approved = new HashSet<string>(plan.ApprovedModules ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var required = (plan.RequiredModules ?? Array.Empty<RequiredModuleReference>())
            .Where(static module => module is not null && !string.IsNullOrWhiteSpace(module.ModuleName))
            .Where(module => !approved.Contains(module.ModuleName))
            .GroupBy(static module => module.ModuleName, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToArray();
        if (required.Length == 0)
            return Array.Empty<ApprovedModuleSource>();

        IReadOnlyDictionary<string, InstalledModuleMetadata> installed;
        if (_moduleDependencyMetadataProvider is IModuleDependencyVersionedMetadataProvider versionedProvider)
        {
            installed = versionedProvider.GetInstalledModules(required);
        }
        else
        {
            installed = _moduleDependencyMetadataProvider.GetLatestInstalledModules(
                required.Select(static module => module.ModuleName).ToArray());
        }

        return required
            .Where(module => installed.TryGetValue(module.ModuleName, out var metadata) &&
                             !string.IsNullOrWhiteSpace(metadata.ModuleBasePath))
            .Select(module =>
            {
                var metadata = installed[module.ModuleName];
                return new ApprovedModuleSource(
                    module.ModuleName,
                    metadata.Version,
                    Path.GetFullPath(metadata.ModuleBasePath!),
                    metadata.Guid);
            })
            .ToArray();
    }

    private static string[] ResolveConsumerModuleFunctionNames(string? filePath, string? code)
    {
        try
        {
            Token[] tokens;
            ParseError[] errors;
            var ast = !string.IsNullOrWhiteSpace(filePath)
                ? Parser.ParseFile(Path.GetFullPath(filePath!.Trim().Trim('"')), out tokens, out errors)
                : Parser.ParseInput(code ?? string.Empty, out tokens, out errors);

            return ast.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)
                .Cast<FunctionDefinitionAst>()
                .Where(static function => !string.IsNullOrWhiteSpace(function.Name))
                // A private-scoped function is deliberately unavailable to child scopes and must remain
                // visible to the lexical analyzer. Ordinary module-level functions are shared consumer code.
                .Where(static function => !function.Name.StartsWith("private:", StringComparison.OrdinalIgnoreCase))
                .Select(static function => NestedFunctionVisibilityAnalyzer.NormalizeDeclaredFunctionName(function.Name))
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string[] GetRequiredModuleNames(ModulePipelinePlan plan)
    {
        if (plan is null) return Array.Empty<string>();
        return (plan.RequiredModules ?? Array.Empty<RequiredModuleReference>())
            .Select(m => m.ModuleName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ValidateApprovedDonorMerge(
        ModulePipelinePlan plan, MissingFunctionAnalysisResult? report, string[] approvedModules)
    {
        if (approvedModules.Length == 0)
            return;
        if (report is null)
            throw new InvalidOperationException(
                $"Cannot verify approved module calls for '{plan.ModuleName}': {string.Join(", ", approvedModules)}. Missing function analysis did not complete.");
        if (report.ApprovedModuleMergeErrors.Length > 0)
            throw new InvalidOperationException(
                $"Cannot merge approved modules for '{plan.ModuleName}'. {string.Join(" ", report.ApprovedModuleMergeErrors)} Declare dependencies requiring their original context only as RequiredModule.");
        if (!plan.MergeMissing)
        {
            var approved = new HashSet<string>(approvedModules, StringComparer.OrdinalIgnoreCase);
            var needed = report.Summary.Where(command => approved.Contains(command.Source)).ToArray();
            if (needed.Length > 0)
                throw new InvalidOperationException(
                    $"Cannot omit approved module commands without merging: {string.Join(", ", needed.Select(command => $"'{command.Source}\\{command.Name}'"))}. Enable MergeFunctionsFromApprovedModules.");
        }
    }

    private void ValidateMissingFunctions(
        MissingFunctionAnalysisResult report,
        ModulePipelinePlan plan,
        IReadOnlyCollection<string>? dependentModules)
    {
        if (report is null) return;

        var requiredModules = GetRequiredModuleNames(plan);

        var required = new HashSet<string>(requiredModules, StringComparer.OrdinalIgnoreCase);
        var approved = new HashSet<string>(plan.ApprovedModules ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var external = new HashSet<string>(plan.ExternalModuleDependencies ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var alias in report.Summary.Where(command => command.IsAlias && approved.Contains(command.Source) &&
                     (!plan.MergeMissing || !string.IsNullOrWhiteSpace(command.Error))))
        {
            string detail = plan.MergeMissing ? alias.Error : $"'{alias.Name}' requires MergeFunctionsFromApprovedModules.";
            throw new InvalidOperationException(
                $"Cannot merge an approved module alias. {detail} Enable function merging and use an unqualified script function, or declare the module only as a runtime dependency.");
        }
        var embedded = new HashSet<string>(
            (plan.EmbeddedModules ?? Array.Empty<RequiredModuleReference>())
                .Where(static module => module is not null && !string.IsNullOrWhiteSpace(module.ModuleName))
                .Select(static module => module.ModuleName.Trim()),
            StringComparer.OrdinalIgnoreCase);
        var dependentRequiredModules = dependentModules ?? ResolveDependentRequiredModules(
            requiredModules,
            approved,
            plan.ModuleSkip?.IgnoreModuleName ?? Array.Empty<string>());
        var dependent = new HashSet<string>(dependentRequiredModules, StringComparer.OrdinalIgnoreCase);
        var ignoreModules = new HashSet<string>(plan.ModuleSkip?.IgnoreModuleName ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var ignoreFunctions = new HashSet<string>(plan.ModuleSkip?.IgnoreFunctionName ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var commandModuleHints = BuildCommandModuleHintMap(plan.CommandModuleDependencies);
        var force = plan.ModuleSkip?.Force == true;

        var apps = report.Summary
            .Where(c => string.Equals(c.CommandType, "Application", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Source)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (apps.Length > 0)
            _logger.Warn($"Applications used by module: {string.Join(", ", apps)}");

        var failures = new List<string>();

        var moduleCommands = report.Summary
            .Where(c => !string.IsNullOrWhiteSpace(c.CommandType))
            .Where(c => !string.Equals(c.CommandType, "Application", StringComparison.OrdinalIgnoreCase))
            .Where(c => !string.IsNullOrWhiteSpace(c.Source))
            .GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase);

        foreach (var group in moduleCommands)
        {
            var moduleName = group.Key ?? string.Empty;
            if (string.IsNullOrWhiteSpace(moduleName))
                continue;
            if (string.Equals(moduleName, plan.ModuleName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsBuiltInModule(moduleName))
                continue;
            if (IsDeclaredDependencyModule(moduleName, required, approved, dependent, external, embedded))
                continue;

            var allIgnored = group.All(c => ignoreFunctions.Contains(c.Name));
            if (force || ignoreModules.Contains(moduleName) || allIgnored)
            {
                var hint = TryGetInstallHintForModule(moduleName);
                _logger.Warn($"Missing module '{moduleName}' ignored by configuration.{(string.IsNullOrWhiteSpace(hint) ? string.Empty : " " + hint)}");
                continue;
            }

            failures.Add(moduleName);
            foreach (var cmd in group)
            {
                var hint = TryGetInstallHintForModule(moduleName);
                _logger.Error($"Missing module '{moduleName}' provides '{cmd.Name}' (CommandType: {cmd.CommandType}).{(string.IsNullOrWhiteSpace(hint) ? string.Empty : " " + hint)}");
            }
        }

        var unresolved = report.Summary
            .Where(c => string.IsNullOrWhiteSpace(c.CommandType))
            .ToArray();

        foreach (var cmd in unresolved)
        {
            var name = cmd.Name;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (!LooksLikeCommandName(name))
            {
                _logger.Verbose($"Ignoring unresolved non-command token '{name}'.");
                continue;
            }
            if (name.StartsWith("$", StringComparison.Ordinal))
                continue;
            if (IsBuiltInCommand(name))
                continue;
            if (!string.IsNullOrWhiteSpace(cmd.Error))
                _logger.Verbose($"Command resolution failed for '{name}': {cmd.Error}");
            if (ignoreFunctions.Contains(name))
            {
                _logger.Warn($"Unresolved command '{name}' ignored by configuration.");
                continue;
            }

            if (force)
            {
                _logger.Warn($"Unresolved command '{name}' (ignored by Force).");
                continue;
            }

            if (TryInferModuleForCommand(name, commandModuleHints, out var inferredModule, out var inferenceSource))
            {
                if (ignoreModules.Contains(inferredModule))
                {
                    _logger.Warn($"Unresolved command '{name}' likely maps to module '{inferredModule}' (ignored by configuration).");
                    continue;
                }

                if (IsDeclaredDependencyModule(inferredModule, required, approved, dependent, external, embedded))
                {
                    _logger.Verbose($"Unresolved command '{name}' likely maps to declared module '{inferredModule}' via {inferenceSource}.");
                    continue;
                }

                failures.Add(name);
                var hint = TryGetInstallHintForModule(inferredModule);
                _logger.Error($"Unresolved command '{name}' (likely module '{inferredModule}' via {inferenceSource}).{(string.IsNullOrWhiteSpace(hint) ? string.Empty : " " + hint)}");
                continue;
            }

            failures.Add(name);
            _logger.Error($"Unresolved command '{name}' (no module source).");
        }

        if (failures.Count > 0 && !force)
        {
            var unique = failures.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            throw new InvalidOperationException(
                $"Missing commands detected during merge. Resolve dependencies or configure ModuleSkip. Missing: {string.Join(", ", unique)}.");
        }
    }

    private static bool IsDeclaredDependencyModule(
        string moduleName,
        HashSet<string> required,
        HashSet<string> approved,
        HashSet<string> dependent,
        HashSet<string> external,
        HashSet<string> embedded)
        => required.Contains(moduleName) ||
           approved.Contains(moduleName) ||
           dependent.Contains(moduleName) ||
           external.Contains(moduleName) ||
           embedded.Contains(moduleName);

    private static Dictionary<string, string[]> BuildCommandModuleHintMap(IReadOnlyDictionary<string, string[]> commandModuleDependencies)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (commandModuleDependencies is null || commandModuleDependencies.Count == 0)
            return new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in commandModuleDependencies)
        {
            var moduleName = kvp.Key;
            if (string.IsNullOrWhiteSpace(moduleName))
                continue;

            foreach (var cmd in kvp.Value ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(cmd))
                    continue;
                var commandName = cmd.Trim();
                if (!map.TryGetValue(commandName, out var modules))
                {
                    modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    map[commandName] = modules;
                }

                modules.Add(moduleName.Trim());
            }
        }

        return map.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryInferModuleForCommand(
        string commandName,
        IReadOnlyDictionary<string, string[]> commandModuleHints,
        out string moduleName,
        out string source)
    {
        moduleName = string.Empty;
        source = string.Empty;

        if (string.IsNullOrWhiteSpace(commandName))
            return false;

        var name = commandName.Trim();

        if (commandModuleHints is not null &&
            commandModuleHints.TryGetValue(name, out var mappedModules) &&
            mappedModules is { Length: > 0 })
        {
            moduleName = mappedModules[0];
            source = "CommandModuleDependencies";
            return true;
        }

        var dash = name.IndexOf("-", StringComparison.Ordinal);
        if (dash > 0 && dash < name.Length - 1)
        {
            var noun = name.Substring(dash + 1);
            if (noun.StartsWith("AD", StringComparison.OrdinalIgnoreCase))
            {
                moduleName = "ActiveDirectory";
                source = "command pattern";
                return true;
            }

            if (noun.StartsWith("DnsServer", StringComparison.OrdinalIgnoreCase))
            {
                moduleName = "DnsServer";
                source = "command pattern";
                return true;
            }

            if (noun.StartsWith("DhcpServer", StringComparison.OrdinalIgnoreCase))
            {
                moduleName = "DhcpServer";
                source = "command pattern";
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeCommandName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var value = name.Trim();
        if (value.Length == 0) return false;
        if (value.IndexOfAny(new[] { '{', '}', '(', ')', ';', '|', '"', '\'' }) >= 0) return false;
        if (value.Any(char.IsWhiteSpace)) return false;
        return true;
    }

    private static string? TryGetInstallHintForModule(string moduleName)
    {
        if (string.IsNullOrWhiteSpace(moduleName)) return null;
        if (string.Equals(moduleName, "ActiveDirectory", StringComparison.OrdinalIgnoreCase))
            return "Hint: install RSAT Active Directory PowerShell module (e.g. Windows feature RSAT-AD-PowerShell).";
        if (string.Equals(moduleName, "DnsServer", StringComparison.OrdinalIgnoreCase))
            return "Hint: install RSAT DNS Server tools (DnsServer module).";
        if (string.Equals(moduleName, "DhcpServer", StringComparison.OrdinalIgnoreCase))
            return "Hint: install RSAT DHCP Server tools (DhcpServer module).";
        return null;
    }

    private void LogMergeSummary(
        ModulePipelinePlan plan,
        ModuleMergeSources mergeInfo,
        MissingFunctionAnalysisResult? missingReport,
        IReadOnlyCollection<string>? dependentModules)
    {
        if (plan is null) return;

        var requiredModules = plan.RequiredModules ?? Array.Empty<RequiredModuleReference>();
        var approvedModules = plan.ApprovedModules ?? Array.Empty<string>();
        var dependent = dependentModules ?? Array.Empty<string>();

        _logger.Info($"Merge/dependency summary (required {requiredModules.Length}, approved {approvedModules.Length}, dependent {dependent.Count}).");
        if (requiredModules.Length > 0)
        {
            var formatted = requiredModules
                .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.ModuleName))
                .OrderBy(m => m.ModuleName, StringComparer.OrdinalIgnoreCase)
                .Select(FormatRequiredModule)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .ToArray();

            if (formatted.Length > 0)
            {
                _logger.Info($"  Required modules ({formatted.Length}):");
                foreach (var module in formatted)
                    _logger.Info($"    - {module}");
            }
        }

        if (approvedModules.Length > 0)
        {
            var ordered = approvedModules
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (ordered.Length > 0)
            {
                _logger.Info($"  Approved modules ({ordered.Length}):");
                foreach (var module in ordered)
                    _logger.Info($"    - {module}");
            }
        }

        if (dependent.Count > 0)
        {
            var ordered = dependent
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (ordered.Length > 0)
            {
                _logger.Info($"  Dependent modules ({ordered.Length}):");
                foreach (var module in ordered)
                    _logger.Info($"    - {module}");
            }
        }

        if (plan.MergeModule)
        {
            if (mergeInfo.HasScripts)
                _logger.Info($"MergeModule: {mergeInfo.ScriptFiles.Length} script file(s) found for merge.");
            else if (File.Exists(mergeInfo.Psm1Path))
                _logger.Info("MergeModule: using existing PSM1 (no script sources).");
        }

        if (plan.MergeMissing)
        {
            if (missingReport is null)
            {
                _logger.Warn("MergeMissing: missing function analysis failed; no functions inlined.");
            }
            else
            {
                foreach (var summary in missingReport.HelperSummaries)
                    _logger.Info(summary);
                var topLevel = missingReport.FunctionsTopLevelOnly?.Length ?? 0;
                var total = missingReport.Functions?.Length ?? 0;
                _logger.Info($"MergeMissing: {topLevel} top-level function(s) inlined (total {total} including dependencies).");
            }
        }
    }

    private static string FormatRequiredModule(RequiredModuleReference module)
    {
        if (module is null || string.IsNullOrWhiteSpace(module.ModuleName))
            return string.Empty;

        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(module.RequiredVersion))
            parts.Add($"required {module.RequiredVersion}");
        if (!string.IsNullOrWhiteSpace(module.ModuleVersion))
            parts.Add($"minimum {module.ModuleVersion}");
        if (!string.IsNullOrWhiteSpace(module.MaximumVersion))
            parts.Add($"maximum {module.MaximumVersion}");
        if (!string.IsNullOrWhiteSpace(module.Guid))
            parts.Add($"guid {module.Guid}");

        return parts.Count == 0
            ? module.ModuleName
            : $"{module.ModuleName} ({string.Join(", ", parts)})";
    }

    private string[] ResolveDependentRequiredModules(
        IEnumerable<string> requiredModules,
        IReadOnlyCollection<string> approvedModules,
        IReadOnlyCollection<string> ignoredModules)
    {
        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>(ignoredModules ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        foreach (var module in requiredModules ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(module))
                continue;
            if (approvedModules is not null && approvedModules.Contains(module))
                continue;

            CollectModuleDependencies(module, ignored, visited, deps);
        }

        return deps.ToArray();
    }

    private void CollectModuleDependencies(
        string moduleName,
        IReadOnlyCollection<string> ignoredModules,
        HashSet<string> visited,
        HashSet<string> output)
    {
        if (string.IsNullOrWhiteSpace(moduleName))
            return;
        if (!visited.Add(moduleName))
            return;

        var required = _moduleDependencyMetadataProvider.GetRequiredModulesForInstalledModule(moduleName);
        foreach (var dep in required)
        {
            var depName = dep?.ModuleName;
            if (string.IsNullOrWhiteSpace(depName))
                continue;
            var normalizedDepName = depName!.Trim();
            if (ignoredModules.Contains(normalizedDepName))
                continue;
            if (output.Add(normalizedDepName))
                CollectModuleDependencies(normalizedDepName, ignoredModules, visited, output);
        }
    }

    private static bool IsBuiltInModule(string moduleName)
        => moduleName.StartsWith("Microsoft.PowerShell.", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> BuiltInCommandNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Add-Content",
            "Add-Type",
            "Clear-Variable",
            "ConvertFrom-Json",
            "ConvertTo-Json",
            "Copy-Item",
            "Export-ModuleMember",
            "ForEach-Object",
            "Format-List",
            "Format-Table",
            "Get-ChildItem",
            "Get-Command",
            "Get-Content",
            "Get-Date",
            "Get-Item",
            "Get-ItemProperty",
            "Get-Location",
            "Get-Member",
            "Get-Variable",
            "Import-Module",
            "Join-Path",
            "Measure-Object",
            "Move-Item",
            "New-Item",
            "New-Object",
            "Out-File",
            "Pop-Location",
            "Push-Location",
            "Remove-Item",
            "Remove-Variable",
            "Resolve-Path",
            "Select-Object",
            "Set-Content",
            "Set-Item",
            "Set-ItemProperty",
            "Set-Location",
            "Set-Variable",
            "Sort-Object",
            "Split-Path",
            "Start-Process",
            "Start-Sleep",
            "Test-Path",
            "Where-Object",
            "Write-Debug",
            "Write-Error",
            "Write-Host",
            "Write-Information",
            "Write-Output",
            "Write-Progress",
            "Write-Verbose",
            "Write-Warning"
        };

    private static readonly HashSet<string> DefaultPowerShellCommandNames = CreateDefaultPowerShellCommandNames();

    private static HashSet<string> CreateDefaultPowerShellCommandNames()
    {
        var initialSessionState = InitialSessionState.CreateDefault();
        return new HashSet<string>(
            initialSessionState.Commands
                .Where(static command => !string.IsNullOrWhiteSpace(command.Name))
                .Select(static command => command.Name),
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsBuiltInCommand(string name)
        => BuiltInCommandNames.Contains(name) || DefaultPowerShellCommandNames.Contains(name);

    internal sealed class MergeExecutionResult
    {
        internal static readonly MergeExecutionResult None = new(
            mergedModule: false,
            usedExistingPsm1: false,
            requiredModules: Array.Empty<RequiredModuleReference>(),
            approvedModules: Array.Empty<string>(),
            dependentModules: Array.Empty<string>(),
            topLevelInlinedFunctions: 0,
            totalInlinedFunctions: 0,
            scriptFilesDetected: 0,
            hasBinaryOutputs: false,
            hasScriptSources: false,
            mergedScriptFiles: Array.Empty<string>());

        internal bool MergedModule { get; }
        internal bool UsedExistingPsm1 { get; }
        internal RequiredModuleReference[] RequiredModules { get; }
        internal string[] ApprovedModules { get; }
        internal string[] DependentModules { get; }
        internal int TopLevelInlinedFunctions { get; }
        internal int TotalInlinedFunctions { get; }
        internal int ScriptFilesDetected { get; }
        internal bool HasBinaryOutputs { get; }
        internal bool HasScriptSources { get; }
        internal string[] MergedScriptFiles { get; }

        internal MergeExecutionResult(
            bool mergedModule,
            bool usedExistingPsm1,
            RequiredModuleReference[] requiredModules,
            string[] approvedModules,
            string[] dependentModules,
            int topLevelInlinedFunctions,
            int totalInlinedFunctions,
            int scriptFilesDetected,
            bool hasBinaryOutputs,
            bool hasScriptSources,
            string[] mergedScriptFiles)
        {
            MergedModule = mergedModule;
            UsedExistingPsm1 = usedExistingPsm1;
            RequiredModules = requiredModules ?? Array.Empty<RequiredModuleReference>();
            ApprovedModules = approvedModules ?? Array.Empty<string>();
            DependentModules = dependentModules ?? Array.Empty<string>();
            TopLevelInlinedFunctions = topLevelInlinedFunctions;
            TotalInlinedFunctions = totalInlinedFunctions;
            ScriptFilesDetected = scriptFilesDetected;
            HasBinaryOutputs = hasBinaryOutputs;
            HasScriptSources = hasScriptSources;
            MergedScriptFiles = mergedScriptFiles ?? Array.Empty<string>();
        }
    }

}
