using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;

namespace PowerForge;

/// <summary>
/// Analyzes a PowerShell script (file or code) and reports referenced commands that are not declared locally,
/// optionally returning inlineable helper function definitions sourced from approved modules.
/// </summary>
public sealed partial class MissingFunctionsAnalyzer
{
    private const string SelectedModuleFailureKey = "PowerForge.SelectedModule";
    private static readonly object ModulePathImportLock = new();

    private readonly Dictionary<string, CommandInfo?> _currentSessionCommandCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, CommandInfo?> _moduleScopeCommandCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, ModuleScopeSession> _moduleScopeSessions =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Analyzes a script file or code and returns a typed report with resolved command references and
    /// inlineable helper definitions.
    /// </summary>
    /// <param name="filePath">Path to a script file to analyze.</param>
    /// <param name="code">PowerShell code to analyze (used when <paramref name="filePath"/> is not provided).</param>
    /// <param name="options">Options controlling analysis behavior.</param>
    public MissingFunctionsReport Analyze(string? filePath, string? code, MissingFunctionsOptions? options = null)
    {
        options ??= new MissingFunctionsOptions();

        var approved = new HashSet<string>(
            (options.ApprovedModules ?? Array.Empty<string>())
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var approvedSourceCandidates = (options.ApprovedModuleSources ?? Array.Empty<ApprovedModuleSource>())
            .Where(static source => source is not null &&
                                    !string.IsNullOrWhiteSpace(source.Name) &&
                                    !string.IsNullOrWhiteSpace(source.ModuleBasePath))
            .ToArray();
        var approvedSources = approvedSourceCandidates
            .GroupBy(static source => source.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var approvedSourceOrder = approvedSourceCandidates
            .Select(static source => source.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => approvedSources[name])
            .ToArray();

        var runtimeSourceCandidates = (options.RuntimeModuleSources ?? Array.Empty<ApprovedModuleSource>())
            .Where(static source => source is not null &&
                                    !string.IsNullOrWhiteSpace(source.Name) &&
                                    !string.IsNullOrWhiteSpace(source.ModuleBasePath))
            .ToArray();
        var runtimeSources = runtimeSourceCandidates
            .GroupBy(static source => source.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var runtimeSourceOrder = runtimeSourceCandidates
            .Select(static source => source.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => runtimeSources[name])
            .ToArray();

        var ignore = new HashSet<string>(
            (options.IgnoreFunctions ?? Array.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var known = new HashSet<string>(
            (options.KnownFunctions ?? Array.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

        try
        {
            InitializeSelectedRuntimeScope(runtimeSourceOrder);
            var data = new DonorData(options);
            var report = AnalyzeInternal(
                filePath: filePath,
                code: code,
                knownFunctions: known,
                approvedModules: approved,
                approvedModuleSources: approvedSources,
                approvedModuleSourceOrder: approvedSourceOrder,
                runtimeModuleSources: runtimeSources,
                runtimeModuleSourceOrder: runtimeSourceOrder,
                requireApprovedModuleSources: options.RequireApprovedModuleSources,
                ignoreFunctions: ignore,
                includeFunctionsRecursively: options.IncludeFunctionsRecursively,
                data: data);
            report = PreserveNonFunctionRuntimeSurfaces(report, approved, approvedSources);
            if (report.AnalysisComplete)
                report.HelperSummaries = data.DescribeHelpers(report.Summary, approved);
            return report;
        }
        finally
        {
            DisposeModuleScopeSessions();
        }
    }

    private MissingFunctionsReport AnalyzeInternal(
        string? filePath,
        string? code,
        HashSet<string> knownFunctions,
        HashSet<string> approvedModules,
        IReadOnlyDictionary<string, ApprovedModuleSource> approvedModuleSources,
        IReadOnlyList<ApprovedModuleSource> approvedModuleSourceOrder,
        IReadOnlyDictionary<string, ApprovedModuleSource> runtimeModuleSources,
        IReadOnlyList<ApprovedModuleSource> runtimeModuleSourceOrder,
        bool requireApprovedModuleSources,
        HashSet<string> ignoreFunctions,
        bool includeFunctionsRecursively,
        ApprovedModuleSource? preferredApprovedModuleSource = null,
        List<ApprovedInvocationScope>? invocationScopes = null,
        HashSet<(string Source, string Name, bool Alias)>? emittedCommands = null,
        DonorData? data = null)
    {
        var parsed = ParseInput(filePath, code, approvedModules, approvedModuleSources,
            includeDonorAliasTargets: preferredApprovedModuleSource is not null);
        bool isRootAnalysis = invocationScopes is null;
        invocationScopes ??= new List<ApprovedInvocationScope>();
        emittedCommands ??= new HashSet<(string, string, bool)>();
        if (approvedModuleSources.Count > 0)
            invocationScopes.Add(new ApprovedInvocationScope(preferredApprovedModuleSource, parsed));

        var consumerFunctionsForNestedAnalysis = new HashSet<string>(knownFunctions, StringComparer.OrdinalIgnoreCase);
        foreach (var functionName in parsed.FunctionNames)
            consumerFunctionsForNestedAnalysis.Add(functionName);

        var commandNames = parsed.CommandNames.Where(n => !ignoreFunctions.Contains(n)).ToArray();
        var filteredNames = commandNames
            .Where(n => !knownFunctions.Contains(n) || ApprovedDonorDefinesCommand(
                n,
                approvedModuleSources,
                approvedModuleSourceOrder,
                preferredApprovedModuleSource))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var listCommands = new List<MissingFunctionCommand>();
        foreach (var name in filteredNames)
        {
            var info = ResolveInvocation(name, preferredApprovedModuleSource);
            // A consumer's own command wins over an optional helper with the same name.
            // Calls made inside helpers still resolve against their original module.
            if (isRootAnalysis && approvedModules.Contains(info.Source) && !info.IsAlias &&
                GetModuleQualifier(name) is null && parsed.FunctionNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            if (string.Equals(info.Source, "Microsoft.PowerShell.Core", StringComparison.OrdinalIgnoreCase))
                continue;

            listCommands.Add(info);
        }

        // Deduplicate the actual emitted command, after looking up every call in its originating scope.
        // A caller and a donor can use the same text to refer to different commands.
        var toEmit = listCommands.Where(command =>
            command.ScriptBlock is not null && approvedModules.Contains(command.Source) &&
            emittedCommands.Add((command.Source.ToUpperInvariant(), command.Name.ToUpperInvariant(), command.IsAlias)))
            .ToArray();
        var functionsTop = BuildInlineFunctions(toEmit, approvedModules);
        var combinedSummary = new List<MissingFunctionCommand>(listCommands);
        var combinedSummaryFiltered = new List<MissingFunctionCommand>(listCommands);
        var combinedFunctions = new List<string>(functionsTop);
        var unresolved = parsed.UnresolvedInvocation;
        var analysisComplete = unresolved == null &&
            !listCommands.Any(c => parsed.RequiredTargets.Contains(c.Name) && !string.IsNullOrEmpty(c.Error));
        var nonInlineableApprovedModules = new HashSet<string>(
            parsed.NonInlineableApprovedModules,
            StringComparer.OrdinalIgnoreCase);

        if (functionsTop.Count > 0)
        {
            // Follow each copied definition from the donor in which it was authored.
            var inlineableCommands = toEmit.GroupBy(command => command.Source, StringComparer.OrdinalIgnoreCase);
            foreach (var donorGroup in inlineableCommands)
            {
                approvedModuleSources.TryGetValue(donorGroup.Key, out var donorSource);
                var donorFunctions = BuildInlineFunctions(donorGroup, approvedModules);
                var nested = AnalyzeInternal(
                    filePath: null,
                    code: string.Join(Environment.NewLine, donorFunctions),
                    // Inlined donor functions execute in the completed consumer module, so references to
                    // consumer-local functions are already satisfied even though those declarations are not
                    // repeated in this recursive analysis fragment.
                    knownFunctions: consumerFunctionsForNestedAnalysis,
                    approvedModules: approvedModules,
                    approvedModuleSources: approvedModuleSources,
                    approvedModuleSourceOrder: approvedModuleSourceOrder,
                    runtimeModuleSources: runtimeModuleSources,
                    runtimeModuleSourceOrder: runtimeModuleSourceOrder,
                    requireApprovedModuleSources: requireApprovedModuleSources,
                    ignoreFunctions: ignoreFunctions,
                    includeFunctionsRecursively: includeFunctionsRecursively,
                    preferredApprovedModuleSource: donorSource,
                    invocationScopes: invocationScopes,
                    emittedCommands: emittedCommands, data: data);

                combinedSummary.AddRange(nested.Summary);
                combinedSummaryFiltered.AddRange(nested.SummaryFiltered);
                analysisComplete &= nested.AnalysisComplete;
                unresolved ??= nested.UnresolvedInvocation;
                nonInlineableApprovedModules.UnionWith(nested.NonInlineableApprovedModules);

                if (includeFunctionsRecursively)
                    combinedFunctions.AddRange(nested.Functions);
            }
        }

        if (isRootAnalysis &&
            RejectUnsafeApprovedBindings(combinedSummary, approvedModules, approvedModuleSources, consumerFunctionsForNestedAnalysis, parsed,
                invocationScopes, ResolveInvocation, data!))
        {
            // None of the collected definitions are safe to emit into the shared module scope.
            analysisComplete = false;
            combinedFunctions.Clear();
            functionsTop.Clear();
        }
        else if (isRootAnalysis && data is not null)
        {
            if (data.HasRenames)
            {
                combinedFunctions = BuildInlineFunctions(includeFunctionsRecursively ? combinedSummary : listCommands, approvedModules, data);
                functionsTop = BuildInlineFunctions(listCommands, approvedModules, data);
            }
            data.RewriteHelpers(combinedFunctions);
            data.RewriteHelpers(functionsTop);
            combinedFunctions.InsertRange(0, data.Initializers);
        }

        return new MissingFunctionsReport(
            summary: DistinctResolvedCommands(combinedSummary),
            summaryFiltered: DistinctResolvedCommands(combinedSummaryFiltered),
            functions: combinedFunctions.ToArray(),
            functionsTopLevelOnly: functionsTop.ToArray(),
            analysisComplete: analysisComplete,
            nonInlineableApprovedModules: nonInlineableApprovedModules
                .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray()) { UnresolvedInvocation = unresolved };

        MissingFunctionCommand ResolveInvocation(string name, ApprovedModuleSource? donor)
            => ResolveCommand(name, approvedModules, approvedModuleSources, approvedModuleSourceOrder,
                runtimeModuleSources, runtimeModuleSourceOrder, requireApprovedModuleSources, donor);
    }

    private static List<string> BuildInlineFunctions(IEnumerable<MissingFunctionCommand> commands, HashSet<string> approvedModules, DonorData? data = null)
    {
        var output = new List<string>();
        if (approvedModules.Count == 0)
            return output;
        var functionIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var aliasNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in commands)
        {
            var name = c.Name;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var source = c.Source;
            if (string.IsNullOrWhiteSpace(source))
                continue;
            source = source.Trim();
            if (source.Length == 0)
                continue;
            if (!approvedModules.Contains(source))
                continue;

            var sb = c.ScriptBlock;
            if (sb is null)
                continue;

            string functionName = c.InlineFunctionName ?? name;
            string functionKey = source + "\\" + functionName;
            if (!functionIndexes.TryGetValue(functionKey, out int index))
            {
                index = output.Count;
                functionIndexes.Add(functionKey, index);
                string declaration = c.InlineFunctionIsFilter || c.CommandType == nameof(CommandTypes.Filter) ? "filter" : "function";
                string definition = $"{declaration} {functionName} {{ {sb} }}";
                output.Add(data?.RewritePrivateCommands(c, definition) ?? definition);
            }
            if (c.InlineFunctionName is not null && aliasNames.Add(name))
                output[index] += Environment.NewLine +
                    $"Microsoft.PowerShell.Utility\\Set-Alias -Name '{name.Replace("'", "''")}' -Value '{functionName.Replace("'", "''")}' -Scope Script";
        }

        return output;
    }

    private ParsedInput ParseInput(
        string? filePath,
        string? code,
        ISet<string> approvedModules,
        IReadOnlyDictionary<string, ApprovedModuleSource> approvedModuleSources,
        bool includeDonorAliasTargets)
    {
        string? effectiveFilePath = null;
        ScriptBlockAst ast;
        Token[] tokens;
        ParseError[] errors;

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            effectiveFilePath = Path.GetFullPath(filePath!.Trim().Trim('"'));
            ast = Parser.ParseFile(effectiveFilePath, out tokens, out errors);
        }
        else
        {
            var text = code ?? string.Empty;
            ast = Parser.ParseInput(text, out tokens, out errors);
        }

        var rootFunctions = ast.FindAll(a => a is FunctionDefinitionAst, searchNestedScriptBlocks: false)
            .Cast<FunctionDefinitionAst>()
            .ToArray();
        var declaredFunctions = rootFunctions
            .Select(f => NestedFunctionVisibilityAnalyzer.NormalizeDeclaredFunctionName(f.Name))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var visibilityAnalyzer = NestedFunctionVisibilityAnalyzer.Create(ast);
        var allCommands = ast.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true)
            .Cast<CommandAst>()
            .ToArray();
        var localFunctionCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commandNames = ExtractCommandNames(allCommands, visibilityAnalyzer, localFunctionCalls, includeDonorAliasTargets).ToArray();
        if (includeDonorAliasTargets)
        {
            commandNames = commandNames.Concat(ReadLocalAliasTargets(ast, allCommands, visibilityAnalyzer))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        var callbacks = new ScriptBlockCallbackAnalysis(!includeDonorAliasTargets, approvedModules);
        Ast? unresolved = allCommands.FirstOrDefault(command =>
            (string.IsNullOrWhiteSpace(command.GetCommandName()) &&
             (command.CommandElements.Count == 0 || command.CommandElements[0] is not StringConstantExpressionAst) &&
             !(command.InvocationOperator == TokenKind.Ampersand && command.CommandElements.FirstOrDefault() is ScriptBlockExpressionAst) &&
             !callbacks.IsKnownCallback(command)) ||
            string.Equals(command.GetCommandName(), "Invoke-Expression", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command.GetCommandName(), "iex", StringComparison.OrdinalIgnoreCase));
        unresolved ??= ast.Find(node =>
            node is InvokeMemberExpressionAst invocation && IsRuntimeCodeInvocation(invocation) &&
            !callbacks.IsKnownInvocation(invocation), searchNestedScriptBlocks: true);

        commandNames = commandNames.Concat(callbacks.RequiredTargets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new ParsedInput(ast,
            effectiveFilePath,
            declaredFunctions,
            commandNames,
            localFunctionCalls,
            ReadRootAliases(ast, rootFunctions),
            DescribeInvocation(unresolved),
            callbacks.RequiredTargets,
            ApprovedModuleRuntimeReferenceAnalyzer.Find(
                ast,
                commandNames,
                approvedModules,
                approvedModuleSources,
                TypeBelongsToApprovedModuleInScope, callbacks));
    }

    private static bool IsRuntimeCodeInvocation(InvokeMemberExpressionAst invocation)
    {
        var memberName = invocation.Member?.Extent?.Text?.Trim(' ', '\'', '"');
        return string.Equals(memberName, "Invoke", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(memberName, "InvokeReturnAsIs", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(memberName, "InvokeWithContext", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(memberName, "InvokeScript", StringComparison.OrdinalIgnoreCase) ||
               (string.Equals(memberName, "Create", StringComparison.OrdinalIgnoreCase) &&
                 invocation.Expression?.Extent?.Text?.IndexOf("scriptblock", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private static string? GetModuleQualifier(string commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName))
            return null;

        var separator = commandName.IndexOf('\\');
        return separator > 0 ? commandName.Substring(0, separator).Trim() : null;
    }

    private static string GetUnqualifiedCommandName(string commandName)
    {
        var separator = commandName.IndexOf('\\');
        return separator >= 0 && separator < commandName.Length - 1
            ? commandName.Substring(separator + 1)
            : commandName;
    }

    private static IEnumerable<string> ExtractCommandNames(
        IEnumerable<CommandAst> allCommands,
        NestedFunctionVisibilityAnalyzer visibilityAnalyzer,
        HashSet<string> localFunctionCalls,
        bool includeDonorAliasTargets)
    {
        var adCmdlets = new HashSet<string>(new[]
        {
            "Get-ADComputer", "Get-ADUser", "Get-ADObject", "Get-ADDomainController", "Get-ADReplicationSubnet"
        }, StringComparer.OrdinalIgnoreCase);

        var reserved = new HashSet<string>(new[]
        {
            "if", "elseif", "else", "switch", "for", "foreach", "while", "do", "until",
            "try", "catch", "finally", "throw", "trap", "break", "continue", "return",
            "function", "filter", "workflow", "configuration", "class", "enum", "data",
            "param", "begin", "process", "end", "in", "using"
        }, StringComparer.OrdinalIgnoreCase);

        var redirection = new HashSet<string>(new[] { ">", ">>", "2>", "2>>", "|" }, StringComparer.OrdinalIgnoreCase);

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cmd in allCommands)
        {
            var excludedByParent = false;
            for (Ast? node = cmd.Parent; node != null; node = node.Parent)
            {
                if (node is not CommandAst parentCmd)
                    continue;
                var parentName = parentCmd.GetCommandName();
                if (!string.IsNullOrWhiteSpace(parentName) && adCmdlets.Contains(parentName))
                {
                    excludedByParent = true;
                    break;
                }
            }
            if (excludedByParent)
                continue;

            var name = cmd.GetCommandName();
            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    if (cmd.CommandElements.Count > 0 && cmd.CommandElements[0] is StringConstantExpressionAst s)
                        name = s.Value;
                }
                catch
                {
                    name = null;
                }
            }

            if (name is null)
                continue;

            name = name.Trim();
            if (name.Length == 0)
                continue;
            if (name.StartsWith("$", StringComparison.Ordinal))
                continue;
            if (reserved.Contains(name) || redirection.Contains(name))
                continue;
            if (!LooksLikeCommandName(name))
                continue;
            if (includeDonorAliasTargets && visibilityAnalyzer.HasEstablishedLocalAlias(cmd, name))
                continue;
            if (visibilityAnalyzer.IsDeclaredInVisibleScope(cmd, name))
            {
                localFunctionCalls.Add(name);
                continue;
            }

            set.Add(name);
        }

        return set.OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
    }

    private MissingFunctionCommand ResolveCommand(
        string name,
        HashSet<string> approvedModules,
        IReadOnlyDictionary<string, ApprovedModuleSource> approvedModuleSources,
        IReadOnlyList<ApprovedModuleSource> approvedModuleSourceOrder,
        IReadOnlyDictionary<string, ApprovedModuleSource> runtimeModuleSources,
        IReadOnlyList<ApprovedModuleSource> runtimeModuleSourceOrder,
        bool requireApprovedModuleSources,
        ApprovedModuleSource? preferredApprovedModuleSource)
    {
        var isAlias = false;
        var qualifier = GetModuleQualifier(name);
        var lookupName = GetUnqualifiedCommandName(name);
        string? unboundCommandSource = null;

        try
        {
            if (qualifier is not null && runtimeModuleSources.TryGetValue(qualifier, out var qualifiedRuntimeSource))
            {
                var qualifiedRuntimeCommand = GetCommandFromModuleScopeCached(
                    qualifiedRuntimeSource,
                    lookupName,
                    includePrivate: false);
                if (qualifiedRuntimeCommand is null)
                {
                    throw new CommandNotFoundException(
                        $"The command '{name}' was not exported by the selected runtime module '{qualifiedRuntimeSource.Name}' {qualifiedRuntimeSource.Version ?? "(version unknown)"} at '{qualifiedRuntimeSource.ModuleBasePath}'.");
                }

                return CreateRuntimeResolution(qualifiedRuntimeCommand);
            }

            if (qualifier is not null && approvedModuleSources.TryGetValue(qualifier, out var qualifiedSource))
            {
                var qualifiedCommand = GetCommandFromModuleScopeCached(qualifiedSource, lookupName, includePrivate: false);
                if (qualifiedCommand is null)
                {
                    throw new CommandNotFoundException(
                        $"The command '{name}' was not found in the selected module '{qualifiedSource.Name}' {qualifiedSource.Version ?? "(version unknown)"} at '{qualifiedSource.ModuleBasePath}'.");
                }

                return CreateApprovedResolution(qualifiedSource, qualifiedCommand, qualified: true);
            }

            if (qualifier is null && preferredApprovedModuleSource is not null)
            {
                var preferredCommand = GetCommandFromModuleScopeCached(
                    preferredApprovedModuleSource,
                    lookupName,
                    includePrivate: true,
                    requireOwnership: false);
                if (preferredCommand is not null)
                {
                    if (CommandBelongsToModule(preferredCommand, preferredApprovedModuleSource.Name))
                        return CreateApprovedResolution(preferredApprovedModuleSource, preferredCommand);
                    if (approvedModuleSources.TryGetValue(preferredCommand.Source ?? string.Empty, out var importedDonor))
                    {
                        var selectedModule = GetOrCreateModuleScopeSession(importedDonor).Module;
                        if (!MatchesObservedModuleIdentity(preferredCommand.Module, selectedModule))
                        {
                            string observed = preferredCommand.Module is { } observedModule
                                ? $"'{observedModule.Name}' {FormatImportedModuleVersion(observedModule)} ({observedModule.Guid}) at '{observedModule.ModuleBase}'"
                                : "an unidentified module";
                            return new MissingFunctionCommand(name, importedDonor.Name, preferredCommand.CommandType.ToString(),
                                isAlias: preferredCommand is AliasInfo, isPrivate: false,
                                error: $"Command '{name}' in donor '{preferredApprovedModuleSource.Name}' resolves to {observed}, but the approved source is '{selectedModule.Name}' {FormatImportedModuleVersion(selectedModule)} ({selectedModule.Guid}) at '{selectedModule.ModuleBase}'.",
                                scriptBlock: null);
                        }
                        return CreateApprovedResolution(importedDonor, preferredCommand);
                    }
                    return CreateRuntimeResolution(preferredCommand);
                }
            }

            if (qualifier is null && runtimeModuleSources.Count > 0)
            {
                foreach (var source in runtimeModuleSourceOrder)
                {
                    var runtimeCommand = GetCommandFromModuleScopeCached(source, lookupName, includePrivate: false);
                    if (runtimeCommand is not null)
                        return CreateRuntimeResolution(runtimeCommand);
                }
            }

            if (qualifier is null && approvedModuleSources.Count > 0)
            {
                foreach (var source in EnumerateApprovedModuleSources(
                              approvedModuleSourceOrder,
                              preferredApprovedModuleSource))
                {
                    var donorCommand = GetCommandFromModuleScopeCached(source, lookupName, includePrivate: false);
                    if (donorCommand is null)
                        continue;

                    return CreateApprovedResolution(source, donorCommand);
                }
            }

            var cmd = GetCommandFromCurrentSessionCached(name);
            if (cmd is null)
                throw new CommandNotFoundException($"The term '{name}' is not recognized as a name of a cmdlet, function, script file, or executable program.");

            if (string.Equals(cmd.Source, "PSPublishModule", StringComparison.OrdinalIgnoreCase) &&
                !approvedModules.Contains(cmd.Source))
            {
                throw new InvalidOperationException("Command comes from PSPublishModule which is not an approved module.");
            }

            if (cmd is AliasInfo alias)
            {
                isAlias = true;
                var def = alias.Definition;
                var resolved = GetCommandFromCurrentSessionCached(def);
                if (resolved != null)
                    cmd = resolved;
            }

            if (requireApprovedModuleSources &&
                !string.IsNullOrWhiteSpace(cmd.Source) &&
                approvedModules.Contains(cmd.Source) &&
                !approvedModuleSources.ContainsKey(cmd.Source))
            {
                unboundCommandSource = cmd.Source;
                throw new InvalidOperationException(
                    $"Approved module '{cmd.Source}' has no concrete source binding for deterministic helper analysis.");
            }

            if (!string.IsNullOrWhiteSpace(cmd.Source) &&
                approvedModuleSources.TryGetValue(cmd.Source, out var selectedSource))
            {
                var selectedCommand = GetCommandFromModuleScopeCached(selectedSource, name, includePrivate: false);
                if (selectedCommand is null)
                {
                    throw new CommandNotFoundException(
                        $"The command '{name}' was not found in the selected module '{selectedSource.Name}' {selectedSource.Version ?? "(version unknown)"} at '{selectedSource.ModuleBasePath}'.");
                }

                return CreateApprovedResolution(selectedSource, selectedCommand, qualified: qualifier is not null, isPrivate: false);
            }

            return CreateResolution(cmd, isAlias, isPrivate: false);
        }
        catch (Exception ex)
        {
            var failedSelectedSource = ex.Data[SelectedModuleFailureKey] as string;
            var resolution = new MissingFunctionCommand(
                name: name,
                source: failedSelectedSource ?? unboundCommandSource ?? string.Empty,
                commandType: string.Empty,
                isAlias: isAlias,
                isPrivate: false,
                error: ex.Message,
                scriptBlock: null);

            if (approvedModules.Count == 0 || failedSelectedSource is not null || unboundCommandSource is not null)
                return resolution;

            if (qualifier is null)
            {
                foreach (var source in EnumerateApprovedModuleSources(
                             approvedModuleSourceOrder,
                             preferredApprovedModuleSource))
                {
                    if (!approvedModules.Contains(source.Name))
                        continue;

                    try
                    {
                        // Private donor helpers are eligible only after exported-donor and ambient
                        // command resolution failed. Iterate the selected source order so this
                        // fallback remains deterministic when more than one donor defines a helper.
                        var privateCommand = GetCommandFromModuleScopeCached(source, lookupName, includePrivate: true);
                        if (privateCommand is null)
                            continue;

                        return CreateApprovedResolution(source, privateCommand);
                    }
                    catch (Exception moduleScopeException)
                    {
                        resolution = new MissingFunctionCommand(
                            name: name,
                            source: source.Name,
                            commandType: string.Empty,
                            isAlias: isAlias,
                            isPrivate: true,
                            error: moduleScopeException.Message,
                            scriptBlock: null);
                    }
                }
            }

            foreach (var modName in approvedModules)
            {
                if (approvedModuleSources.ContainsKey(modName))
                    continue;

                // An unavailable donor does not establish ownership of an unknown command.
                // Qualified calls and observed exports still require the selected source.
                if (requireApprovedModuleSources)
                {
                    if (!modName.Equals(qualifier, StringComparison.OrdinalIgnoreCase))
                        continue;
                    resolution = new MissingFunctionCommand(
                        name: name,
                        source: modName,
                        commandType: string.Empty,
                        isAlias: isAlias,
                        isPrivate: true,
                        error: $"Approved module '{modName}' has no concrete source binding for deterministic helper analysis.",
                        scriptBlock: null);
                    continue;
                }

                try
                {
                    var source = new ApprovedModuleSource(modName, version: null, moduleBasePath: string.Empty);
                    // Approved donors may intentionally contribute unexported helpers to the merged
                    // consumer, but only after normal ambient/exported resolution has failed. This
                    // preserves the merge contract without letting a donor-private command shadow a
                    // real consumer command such as Get-Date.
                    var cmd = GetCommandFromModuleScopeCached(source, name, includePrivate: qualifier is null);
                    if (cmd is null)
                        continue;

                    resolution = new MissingFunctionCommand(
                        name: cmd.Name,
                        source: cmd.Source ?? string.Empty,
                        commandType: cmd.CommandType == 0 ? string.Empty : cmd.CommandType.ToString(),
                        isAlias: isAlias,
                        isPrivate: true,
                        error: string.Empty,
                        scriptBlock: (cmd as FunctionInfo)?.ScriptBlock);
                    break;
                }
                catch (Exception moduleScopeException)
                {
                    resolution = new MissingFunctionCommand(
                        name: name,
                        source: modName,
                        commandType: string.Empty,
                        isAlias: isAlias,
                        isPrivate: true,
                        error: moduleScopeException.Message,
                        scriptBlock: null);
                }
            }

            return resolution;
        }
    }

    private bool ApprovedDonorDefinesCommand(
        string name,
        IReadOnlyDictionary<string, ApprovedModuleSource> approvedModuleSources,
        IReadOnlyList<ApprovedModuleSource> approvedModuleSourceOrder,
        ApprovedModuleSource? preferredApprovedModuleSource)
    {
        var qualifier = GetModuleQualifier(name);
        var lookupName = GetUnqualifiedCommandName(name);
        if (qualifier is not null)
        {
            return approvedModuleSources.TryGetValue(qualifier, out var qualifiedSource) &&
                   GetCommandFromModuleScopeCached(qualifiedSource, lookupName, includePrivate: false) is not null;
        }

        if (preferredApprovedModuleSource is not null &&
            GetCommandFromModuleScopeCached(preferredApprovedModuleSource, lookupName, includePrivate: true) is not null)
        {
            return true;
        }

        return EnumerateApprovedModuleSources(approvedModuleSourceOrder, preferredApprovedModuleSource).Any(source =>
            GetCommandFromModuleScopeCached(source, lookupName, includePrivate: false) is not null);
    }

    private static IEnumerable<ApprovedModuleSource> EnumerateApprovedModuleSources(
        IReadOnlyList<ApprovedModuleSource> sources,
        ApprovedModuleSource? preferred)
    {
        if (preferred is not null)
            yield return preferred;

        foreach (var source in sources ?? Array.Empty<ApprovedModuleSource>())
        {
            if (preferred is not null &&
                string.Equals(source.Name, preferred.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(source.ModuleBasePath, preferred.ModuleBasePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return source;
        }
    }

    private static MissingFunctionCommand CreateResolution(CommandInfo command, bool isAlias, bool isPrivate)
        => new(
            name: command.Name,
            source: command.Source ?? string.Empty,
            commandType: command.CommandType == 0 ? string.Empty : command.CommandType.ToString(),
            isAlias: isAlias,
            isPrivate: isPrivate,
            error: string.Empty,
            scriptBlock: (command as FunctionInfo)?.ScriptBlock);

    private static MissingFunctionCommand CreateRuntimeResolution(CommandInfo command)
        => new(
            name: command.Name,
            source: command.Source ?? command.ModuleName ?? string.Empty,
            commandType: command.CommandType == 0 ? string.Empty : command.CommandType.ToString(),
            isAlias: command is AliasInfo,
            isPrivate: false,
            error: string.Empty,
            scriptBlock: null);

    private CommandInfo? GetCommandFromCurrentSessionCached(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (_currentSessionCommandCache.TryGetValue(name, out var cached))
            return cached;

        var resolved = GetCommandFromCurrentSession(name);
        _currentSessionCommandCache[name] = resolved;
        return resolved;
    }

    private CommandInfo? GetCommandFromModuleScopeCached(
        ApprovedModuleSource source,
        string commandName,
        bool includePrivate = true,
        bool requireOwnership = true)
    {
        if (source is null || string.IsNullOrWhiteSpace(source.Name) || string.IsNullOrWhiteSpace(commandName))
            return null;

        var session = GetOrCreateModuleScopeSession(source);
        if (!includePrivate && !session.ExportedCommandNames.Contains(commandName))
            return null;

        var key = source.Name.Trim() + "|" + (source.Version ?? string.Empty) + "|" + source.ModuleBasePath + "|" + commandName.Trim() + "|" + includePrivate + "|" + requireOwnership;
        if (_moduleScopeCommandCache.TryGetValue(key, out var cached))
            return cached;

        var resolved = GetCommandFromModuleScope(source, commandName);
        if (requireOwnership && !CommandBelongsToModule(resolved, source.Name))
            resolved = null;
        _moduleScopeCommandCache[key] = resolved;
        return resolved;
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

    private static PowerShell CreatePowerShell()
    {
        if (Runspace.DefaultRunspace is null)
            return PowerShell.Create();
        return PowerShell.Create(RunspaceMode.CurrentRunspace);
    }

    private static CommandInfo? GetCommandFromCurrentSession(string name)
    {
        using var ps = CreatePowerShell();
        ps.AddCommand("Get-Command")
            .AddParameter("Name", name)
            .AddParameter("CommandType", CommandTypes.All)
            .AddParameter("ErrorAction", "Stop")
            .AddParameter("Verbose", false);

        var results = ps.Invoke();
        if (ps.HadErrors || results.Count == 0)
            return null;

        return results[0].BaseObject as CommandInfo;
    }

    private static bool CommandBelongsToModule(CommandInfo? command, string moduleName)
        => command is not null &&
           (string.Equals(command.Source, moduleName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase));

    private CommandInfo? GetCommandFromModuleScope(ApprovedModuleSource source, string commandName)
    {
        var session = GetOrCreateModuleScopeSession(source);
        using var ps = PowerShell.Create();
        ps.Runspace = session.Runspace;
        var script = EmbeddedScripts.Load("Scripts/Analysis/Get-CommandFromModuleScope.ps1");
        ps.AddScript(script).AddArgument(session.ModuleBase).AddArgument(commandName);
        var results = ps.Invoke();
        if (ps.HadErrors || results.Count == 0)
            return null;

        return results[0].BaseObject as CommandInfo;
    }

    private bool TypeBelongsToApprovedModuleInScope(ApprovedModuleSource source, string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(source.ModuleBasePath))
            return false;

        try
        {
            var session = GetOrCreateModuleScopeSession(source);
            using var ps = PowerShell.Create();
            ps.Runspace = session.Runspace;
            ps.AddScript(@"
param($TypeName)
try {
    $resolvedType = [System.Management.Automation.LanguagePrimitives]::ConvertTo($TypeName, [type])
    $resolvedType.Assembly.Location
} catch {
    $null
}
").AddArgument(typeName);
            var assemblyPath = ps.Invoke()
                .Select(static result => result.BaseObject?.ToString())
                .FirstOrDefault(static path => !string.IsNullOrWhiteSpace(path));
            if (string.IsNullOrWhiteSpace(assemblyPath))
                return false;

            var moduleRoot = Path.GetFullPath(source.ModuleBasePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(assemblyPath!).StartsWith(moduleRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? DescribeInvocation(Ast? invocation)
    {
        if (invocation == null) return null;
        // Never include arguments or script text in the build log.
        var location = $"line {invocation.Extent.StartLineNumber}";
        for (Ast? parent = invocation.Parent; parent != null; parent = parent.Parent)
            if (parent is FunctionDefinitionAst function) return $"in '{function.Name}' at {location}";
        return $"at {location}";
    }

    private sealed class ParsedInput
    {
        public ScriptBlockAst Root { get; }

        public ParsedInput(ScriptBlockAst root,
            string? filePath,
            string[] functionNames,
            string[] commandNames,
            HashSet<string> localFunctionCalls,
            AuthoredAliases declaredAliases,
            string? unresolvedInvocation,
            HashSet<string> requiredTargets,
            string[] nonInlineableApprovedModules)
        {
            Root = root;
            FilePath = filePath;
            FunctionNames = functionNames;
            CommandNames = commandNames;
            LocalFunctionCalls = localFunctionCalls;
            DeclaredAliases = declaredAliases;
            RequiredTargets = requiredTargets;
            UnresolvedInvocation = unresolvedInvocation;
            NonInlineableApprovedModules = nonInlineableApprovedModules ?? Array.Empty<string>();
        }

        public string? FilePath { get; }
        public string[] FunctionNames { get; }
        public string[] CommandNames { get; }
        public HashSet<string> LocalFunctionCalls { get; }
        public AuthoredAliases DeclaredAliases { get; }
        public HashSet<string> RequiredTargets { get; }
        public string? UnresolvedInvocation { get; }
        public string[] NonInlineableApprovedModules { get; }
    }
}
