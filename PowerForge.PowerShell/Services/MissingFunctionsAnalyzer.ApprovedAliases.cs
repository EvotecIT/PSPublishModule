using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    private static AuthoredAliases ReadRootAliases(ScriptBlockAst ast, FunctionDefinitionAst[] functions)
    {
        var names = new HashSet<string>(functions.SelectMany(PowerShellAdvancedFunctionPolicy.GetAliases),
            StringComparer.OrdinalIgnoreCase);
        var sharedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasUnknownNames = functions.Any(PowerShellAdvancedFunctionPolicy.HasNonLiteralAlias);
        var scriptLevelCommands = new HashSet<CommandAst>(
            ast.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: false).Cast<CommandAst>());
        foreach (var command in ast.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>())
        {
            if (!scriptLevelCommands.Contains(command) && !PowerShellAliasDefinitionPolicy.MayWriteOutsideLocalScope(command))
                continue;
            if (PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(command, out string alias, out _))
            {
                names.Add(alias);
                if (PowerShellAliasDefinitionPolicy.MayShareAliasWithChildScopes(command))
                    sharedNames.Add(alias);
            }
            else if (PowerShellAliasDefinitionPolicy.IsAliasDefinitionCommand(command) ||
                     PowerShellAliasDefinitionPolicy.TargetsAliasProvider(command, ast))
                hasUnknownNames = true;
        }
        return new AuthoredAliases(names, sharedNames, hasUnknownNames);
    }

    private static MissingFunctionCommand[] DistinctResolvedCommands(IEnumerable<MissingFunctionCommand> commands)
        => commands.GroupBy(command => command.Source + "\0" + command.Name + "\0" + command.CommandType,
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.FirstOrDefault(command => !string.IsNullOrWhiteSpace(command.Error)) ?? group.First())
            .ToArray();

    private static IEnumerable<string> ReadLocalAliasTargets(
        ScriptBlockAst root,
        IEnumerable<CommandAst> commands,
        NestedFunctionVisibilityAnalyzer visibility)
    {
        var rootCommands = new HashSet<CommandAst>(
            root.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: false).Cast<CommandAst>());
        foreach (var command in commands)
        {
            if (!rootCommands.Contains(command) &&
                PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(command, out _, out string target) &&
                !PowerShellAliasDefinitionPolicy.MayWriteOutsideLocalScope(command) &&
                !visibility.HasEstablishedLocalAlias(command, target) &&
                !visibility.IsDeclaredInVisibleScope(command, target))
                yield return target;
        }
    }

    private string? FindUnpreservableAlias(
        ScriptBlockAst body,
        ApprovedModuleSource? source,
        Func<string, ApprovedModuleSource?, MissingFunctionCommand> resolveInvocation,
        HashSet<string> consumerFunctions,
        AuthoredAliases consumerAliases, DonorData data)
    {
        NestedFunctionVisibilityAnalyzer? visibility = null;
        // Even a conditional declaration can shadow a direct call at runtime.
        // Rewriting the call unconditionally would bypass that local binding.
        if (data.HasRenames)
        {
            foreach (FunctionDefinitionAst nested in body.FindAll(n => n is FunctionDefinitionAst, true))
            {
                var name = NestedFunctionVisibilityAnalyzer.NormalizeDeclaredFunctionName(nested.Name);
                var conflict = PowerShellAdvancedFunctionPolicy.GetAliases(nested).Concat(new[] { name })
                    .FirstOrDefault(candidate => data.Redirected(source?.Name, candidate));
                if (conflict != null)
                    return $"declares a nested function or alias that can shadow renamed helper '{conflict}'.";
            }
        }
        foreach (var command in body.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>())
        {
            if (!PowerShellAliasDefinitionPolicy.IsAliasDefinitionCommand(command))
            {
                if (PowerShellAliasDefinitionPolicy.TargetsAliasProvider(command, body))
                    return "changes the donor alias scope through the Alias provider, which cannot be preserved after merging.";
                continue;
            }

            if (PowerShellAliasDefinitionPolicy.MayWriteOutsideLocalScope(command))
                return "changes the donor alias scope, which cannot be preserved after merging.";
            if (PowerShellAliasDefinitionPolicy.MaySkipThroughShouldProcess(command))
                return "conditionally creates a local alias with WhatIf or Confirm, whose binding cannot be proven after merging.";
            if (!PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(command, out string alias, out string target))
                return "creates a local alias whose name or target cannot be resolved statically.";
            if (consumerAliases.SharedNames.Contains(alias))
                return $"creates local alias '{alias}', which conflicts with a consumer alias shared with child scopes.";
            if (data.Redirected(source?.Name, alias))
                return $"creates local alias '{alias}', which would be hidden by a renamed private helper.";

            visibility ??= NestedFunctionVisibilityAnalyzer.Create(body);
            if (visibility.HasLocalAliasDeclaration(command, target))
            {
                if (visibility.HasEstablishedLocalAlias(command, target))
                    continue;
                return $"creates local alias '{alias}' with target '{target}', whose function-local binding is ambiguous.";
            }
            if (visibility.IsDeclaredInVisibleScope(command, target))
                continue;

            if (data.Redirected(source?.Name, target))
                return $"creates local alias '{alias}' targeting private helper '{target}', which would be renamed during merging.";
            var unqualified = GetModuleQualifier(target) is null;
            var observed = unqualified && source is not null
                ? GetCommandFromModuleScopeCached(source, target, includePrivate: true, requireOwnership: false)
                : null;
            var resolution = resolveInvocation(target, source);
            if (!string.IsNullOrWhiteSpace(resolution.Error) || unqualified && (source is not null && observed is null ||
                    consumerFunctions.Contains(target) || consumerAliases.Names.Contains(target)))
            {
                return $"creates local alias '{alias}' with target '{target}', whose donor binding cannot be preserved after merging.";
            }
        }
        return null;
    }

    private bool RejectUnsafeApprovedBindings(
        List<MissingFunctionCommand> commands, HashSet<string> approvedModules,
        IReadOnlyDictionary<string, ApprovedModuleSource> approvedModuleSources,
        HashSet<string> consumerFunctions, ParsedInput consumer,
        List<ApprovedInvocationScope> invocationScopes,
        Func<string, ApprovedModuleSource?, MissingFunctionCommand> resolveInvocation, DonorData data)
    {
        var functions = commands.Where(command => command.ScriptBlock is not null && approvedModules.Contains(command.Source))
            .ToArray();
        var comparer = StringComparer.OrdinalIgnoreCase;
        data.PlanPrivateCommands(functions, consumer, invocationScopes, approvedModuleSources, this);
        var functionsByName = functions.ToLookup(data.OutputName, comparer);
        var emittedAliases = functions.SelectMany(command => (data.Renamed(command) ? Array.Empty<string>() : ReadFunctionAliases(command))
            .Concat(command.InlineFunctionName is null ? Array.Empty<string>() : new[] { command.Name })
            .Distinct(comparer)
            .Select(name => (Name: name, Command: command)))
            .ToArray();
        var aliasesByName = emittedAliases.ToLookup(binding => binding.Name, binding => binding.Command, comparer);
        var aliasesByTarget = emittedAliases.ToLookup(binding => binding.Command);

        data.IndexHelpers(functions);
        foreach (var function in functions)
        {
            string target = data.OutputName(function);
            approvedModuleSources.TryGetValue(function.Source, out var source);
            var body = function.ScriptBlock!.Ast switch
            {
                // Function-header parameters become a param block in the emitted definition.
                FunctionDefinitionAst { Parameters.Count: > 0 } => Parser.ParseInput(function.ScriptBlock.ToString(), out _, out _),
                FunctionDefinitionAst declaration => declaration.Body,
                ScriptBlockAst script => script,
                _ => null
            };
            if (body is null)
            {
                function.Error = $"Cannot inspect the script body of '{function.Name}' from '{function.Source}'.";
                continue;
            }
            if (FindDonorContextIssue(body, source, consumerFunctions, consumer.DeclaredAliases, data, consumer.Root, data.Renamed(function)) is { } contextIssue)
            {
                function.Error = $"Command '{function.Name}' from '{function.Source}' {contextIssue}";
                continue;
            }
            if (data.HasRenames && data.UnsafeLookup(body, function, consumer.Root, functions) is { } lookup)
            {
                function.Error = $"Command '{function.Name}' from '{function.Source}' uses a command lookup that may depend on renamed helper '{lookup}'.";
                continue;
            }
            if (FindUnpreservableAlias(body, source, resolveInvocation, consumerFunctions, consumer.DeclaredAliases, data) is { } aliasError)
            {
                function.Error = $"Command '{function.Name}' from '{function.Source}' {aliasError}";
                continue;
            }
            if (consumer.DeclaredAliases.HasUnknownNames)
            {
                function.Error = $"Command '{function.Name}' from '{function.Source}' cannot be merged safely because a consumer alias declaration cannot be resolved statically.";
                continue;
            }
            if (consumerFunctions.Contains(target) || consumer.DeclaredAliases.Names.Contains(target) ||
                aliasesByName.Contains(target) || functionsByName[target].Any(other => !SameTarget(other)))
            {
                function.Error = DescribeConflict(target, "the merged module");
                continue;
            }

            var names = aliasesByTarget[function].Select(binding => binding.Name).ToArray();
            var conflict = names.FirstOrDefault(name => consumerFunctions.Contains(name) ||
                consumer.DeclaredAliases.Names.Contains(name) || functionsByName.Contains(name) ||
                aliasesByName[name].Any(other => !SameTarget(other)));
            if (conflict is not null)
            {
                function.Error = DescribeConflict(conflict, "the merged module");
                continue;
            }

            foreach (var scope in invocationScopes)
            {
                if (comparer.Equals(function.Source, scope.Donor?.Name))
                    continue;
                conflict = names.FirstOrDefault(name => scope.LocalFunctionCalls.Contains(name) || ChangesBinding(name));
                if (conflict is null && ChangesBinding(target))
                    conflict = target;
                if (conflict is null)
                    continue;
                string caller = scope.Donor is null ? "the consumer" : $"donor '{scope.Donor.Name}'";
                function.Error = DescribeConflict(conflict, caller);
                break;

                bool ChangesBinding(string name)
                    => scope.InvokedNames.Contains(name) && !data.Redirected(scope.Donor?.Name, name) &&
                       !SameTarget(resolveInvocation(name, scope.Donor));
            }

            bool SameTarget(MissingFunctionCommand command)
                => string.IsNullOrWhiteSpace(command.Error) && comparer.Equals(command.Source, function.Source) &&
                   comparer.Equals(data.OutputName(command), target);

            string DescribeConflict(string name, string scope)
                => $"Command '{function.Name}' from '{function.Source}', with function '{target}', would cause a name conflict at '{name}' in {scope}.";
        }

        return functions.Any(command => !string.IsNullOrWhiteSpace(command.Error));
    }

    private static string GetInlineFunctionName(MissingFunctionCommand command)
        => command.InlineFunctionName ?? command.Name;

    private static IEnumerable<string> ReadFunctionAliases(MissingFunctionCommand command)
        => command.ScriptBlock!.Attributes.OfType<AliasAttribute>().SelectMany(attribute => attribute.AliasNames);

    private sealed class AuthoredAliases
    {
        internal AuthoredAliases(HashSet<string> names, HashSet<string> sharedNames, bool hasUnknownNames)
            => (Names, SharedNames, HasUnknownNames) = (names, sharedNames, hasUnknownNames);

        internal HashSet<string> Names { get; }
        internal HashSet<string> SharedNames { get; }
        internal bool HasUnknownNames { get; }
    }

    private sealed class ApprovedInvocationScope
    {
        public ApprovedInvocationScope(ApprovedModuleSource? donor, ParsedInput parsed)
        {
            Donor = donor;
            InvokedNames = new HashSet<string>(parsed.CommandNames, StringComparer.OrdinalIgnoreCase);
            LocalFunctionCalls = new HashSet<string>(parsed.LocalFunctionCalls, StringComparer.OrdinalIgnoreCase);
            // Even an unused local declaration can shadow a generated call.
            DeclaredNames = new HashSet<string>(parsed.DeclaredAliases.Names, StringComparer.OrdinalIgnoreCase);
            var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in parsed.Root.FindAll(n => n is FunctionDefinitionAst or CommandAst, true))
            {
                if (node is FunctionDefinitionAst function)
                {
                    var declared = NestedFunctionVisibilityAnalyzer.NormalizeDeclaredFunctionName(function.Name);
                    if (!DeclaredNames.Add(declared)) duplicates.Add(declared);
                    DeclaredNames.UnionWith(PowerShellAdvancedFunctionPolicy.GetAliases(function));
                }
                else if (node is CommandAst command &&
                    PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(command, out string alias, out _))
                    DeclaredNames.Add(alias);
            }
            // Copied definitions are parsed together per donor. A recursive call
            // or a call to a sibling in that batch follows its renamed definition.
            if (donor is null || LocalFunctionCalls.Count == 0) return;
            foreach (var name in parsed.FunctionNames.Where(LocalFunctionCalls.Contains))
            {
                if (duplicates.Contains(name)) continue;
                LocalFunctionCalls.Remove(name);
                InvokedNames.Add(name);
            }
        }

        public ApprovedModuleSource? Donor { get; }
        public HashSet<string> InvokedNames { get; }
        public HashSet<string> LocalFunctionCalls { get; }
        public HashSet<string> DeclaredNames { get; }
    }

    private MissingFunctionCommand CreateApprovedResolution(
        ApprovedModuleSource source,
        CommandInfo command,
        bool qualified = false,
        bool isPrivate = true)
    {
        if (command is not AliasInfo alias)
            return CreateResolution(command, isAlias: false, isPrivate: isPrivate);

        // Resolve inside the selected module. The target can be private or reached through
        // another alias, and the build host can have unrelated commands with the same names.
        CommandInfo? target = alias;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!qualified && target is AliasInfo next && visited.Add(next.Name))
        {
            if (GetModuleQualifier(next.Definition) is not null || WildcardPattern.ContainsWildcardCharacters(next.Definition))
                break;
            target = GetCommandFromModuleScopeCached(source, next.Definition, includePrivate: true);
        }

        if (target is FunctionInfo function && function.ScriptBlock is not null)
        {
            return new MissingFunctionCommand(alias.Name, source.Name, "Alias", isAlias: true,
                isPrivate: isPrivate, error: string.Empty, scriptBlock: function.ScriptBlock)
            {
                InlineFunctionName = function.Name,
                InlineFunctionIsFilter = function is FilterInfo
            };
        }

        string error = qualified
            ? $"The module-qualified alias '{source.Name}\\{alias.Name}' cannot refer to a donor removed from the package."
            : $"The alias '{alias.Name}' does not resolve to a script function owned by '{source.Name}'.";
        return new MissingFunctionCommand(alias.Name, source.Name, "Alias", isAlias: true,
            isPrivate: isPrivate, error: error, scriptBlock: null);
    }
}
