using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    private static bool MatchesObservedModuleIdentity(PSModuleInfo? observed, PSModuleInfo selected)
        => observed is not null &&
           string.Equals(observed.Name, selected.Name, StringComparison.OrdinalIgnoreCase) &&
           observed.Version == selected.Version &&
           string.Equals(GetModulePrerelease(observed), GetModulePrerelease(selected), StringComparison.OrdinalIgnoreCase) &&
           observed.Guid == selected.Guid &&
           PathComparison.FileSystemAware.Equals(observed.ModuleBase, selected.ModuleBase);

    private string? FindDonorContextIssue(
        ScriptBlockAst root,
        ApprovedModuleSource? source,
        HashSet<string> consumerFunctions,
        AuthoredAliases consumerAliases, DonorData data, ScriptBlockAst consumerRoot, bool renamed)
    {
        HashSet<string>? moduleVariableNames = null;
        NestedFunctionVisibilityAnalyzer? visibility = null;
        var removals = new List<(CommandAst Command, Func<string, bool> Affects)>();
        var reads = new List<(CommandAst Command, Func<string, bool> Matches)>();
        foreach (var command in root.FindAll(static node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>())
        {
            var affects = PowerShellVariableRemovalPolicy.ReadAffectedNames(command, out bool accessesEnclosingScope, out bool readsVariables);
            if (accessesEnclosingScope)
                return $"accesses a variable outside the function's local scope using '{command.GetCommandName()}'.";
            if (affects is not null)
            {
                if (readsVariables)
                    reads.Add((command, affects));
                else
                    removals.Add((command, affects));
            }
        }
        foreach (var variable in root.FindAll(static node => node is VariableExpressionAst, searchNestedScriptBlocks: true)
                     .Cast<VariableExpressionAst>())
        {
            var path = variable.VariablePath;
            string name = PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(path.UserPath);
            if (path.IsScript && source is not null && IsParameterDefaults(name) &&
                !data.Allowed.Contains(source.Name + ":" + name) &&
                data.TryBindState(source.Name, name, GetOrCreateModuleScopeSession(source).Module.Path, consumerRoot))
                continue;
            if (path.IsScript && (!IsPotentialModuleVariable(name) || EngineVariables.Contains(name)))
                return DescribeContextVariable(path.UserPath);
            if (path.IsScript && source is not null && !data.Allowed.Contains(source.Name + ":" + name))
            {
                if (data.TryBindState(source.Name, name, GetOrCreateModuleScopeSession(source).Module.Path, consumerRoot))
                    continue;
                return $"cannot isolate '${path.UserPath}'. Expected a literal initializer or assignment in a selected helper without conflicting module initialization.";
            }
            if (path.IsScript && source is not null && data.Allowed.Contains(source.Name + ":" + name) &&
                data.TryInclude(source.Name, name, GetOrCreateModuleScopeSession(source).Module.Path, consumerRoot))
                continue;
            if (path.IsScript ||
                name.Equals("PSScriptRoot", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("PSCommandPath", StringComparison.OrdinalIgnoreCase))
                return DescribeContextVariable(path.UserPath);
            if (name.Equals("MyInvocation", StringComparison.OrdinalIgnoreCase))
            {
                if (renamed || !ReadsCurrentFunctionName(variable))
                    return DescribeContextVariable(path.UserPath);
                continue;
            }
            if (source is null || !path.IsUnqualified || !IsPotentialModuleVariable(name))
                continue;

            moduleVariableNames ??= GetModuleScriptVariableNames(source);
            // Both spellings refer to the same variable. Outside a binding
            // context even an unqualified read can fall back to module state.
            name = LocalVariableName(name);
            if (name == "_" && BindsCurrentItem(variable)) continue;
            if ((!moduleVariableNames.Contains(name) && !data.StateVariables(source.Name).Contains(name, StringComparer.OrdinalIgnoreCase)) || IsLocalDeclaration(variable))
                continue;
            if (!IsProvenLocalRead(variable, name))
                return DescribeContextVariable(path.UserPath);
        }
        if (reads.Count > 0 && source is not null)
        {
            moduleVariableNames ??= GetModuleScriptVariableNames(source);
            foreach (var read in reads)
            {
                var name = moduleVariableNames.Concat(data.StateVariables(source.Name)).FirstOrDefault(name =>
                    IsPotentialModuleVariable(name) && read.Matches(name) && !IsProvenLocalRead(read.Command, name));
                if (name is not null)
                    return DescribeContextVariable(name);
            }
        }
        return null;

        bool BindsCurrentItem(Ast read)
        {
            for (Ast? node = read; node != null; node = node.Parent)
            {
                if (node.Parent is CatchClauseAst or TrapStatementAst ||
                    node.Parent is SwitchStatementAst statement && !ReferenceEquals(statement.Condition, node) ||
                    node is NamedBlockAst { BlockKind: TokenKind.Process, Parent: ScriptBlockAst process } &&
                    (ReferenceEquals(process, root) || process.Parent is FunctionDefinitionAst))
                    return true;
                if (node is ScriptBlockAst scope)
                    return scope.Parent is ScriptBlockExpressionAst callback &&
                        (callback.Parent is SwitchStatementAst ||
                         CanReadEnclosingScope(scope) && visibility!.BindsPipelineItem(callback));
            }
            return false;
        }

        bool IsProvenLocalRead(Ast read, string name)
            => !removals.Any(removal => removal.Affects(name) &&
                    !FollowsReadInSameSingleRunBlock(removal.Command, read)) &&
               HasLocalBinding(read, name, root, CanReadEnclosingScope);

        bool CanReadEnclosingScope(ScriptBlockAst scope)
        {
            visibility ??= NestedFunctionVisibilityAnalyzer.Create(root);
            if (scope.Parent is FunctionDefinitionAst function)
                return visibility.HasSynchronousEnclosingFunction(function, CanReadEnclosingScope);
            if (scope.Parent is not ScriptBlockExpressionAst callback || !visibility.IsSynchronousScriptBlock(callback))
                return false;
            if (callback.Parent is not CommandAst invocation)
                return false;
            if (invocation.InvocationOperator is TokenKind.Ampersand or TokenKind.Dot &&
                ReferenceEquals(invocation.CommandElements[0], callback))
                return true;
            if (source is null || invocation.GetCommandName() is not { } commandName)
                return false;

            string name = GetUnqualifiedCommandName(commandName);
            if (GetModuleQualifier(commandName) is null &&
                (consumerFunctions.Contains(name) || consumerAliases.Names.Contains(name)))
                return false;

            var command = GetCommandFromModuleScopeCached(source, commandName, includePrivate: true, requireOwnership: false);
            if (command is AliasInfo alias)
                command = alias.ResolvedCommand;
            return command is CmdletInfo cmdlet &&
                   cmdlet.Source.StartsWith("Microsoft.PowerShell.", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string DescribeContextVariable(string name)
        => $"uses donor context variable '{name}', which is unavailable after merging.";

    private HashSet<string> GetModuleScriptVariableNames(ApprovedModuleSource source)
    {
        var session = GetOrCreateModuleScopeSession(source);
        if (session.ScriptVariableNames is { } cached)
            return cached;

        using var ps = PowerShell.Create();
        ps.Runspace = session.Runspace;
        ps.AddScript(@"
param($module)
& $module {
    Microsoft.PowerShell.Utility\Get-Variable -Scope Script -ErrorAction Stop |
        Microsoft.PowerShell.Utility\Select-Object -ExpandProperty Name
}
").AddArgument(session.Module);
        var names = ps.Invoke<string>();
        if (ps.HadErrors)
            throw new InvalidOperationException($"Cannot inspect variable names in approved module '{source.Name}'.");
        return session.ScriptVariableNames = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
    }

    private static bool ReadsCurrentFunctionName(VariableExpressionAst variable)
        => variable.Parent is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst command } member &&
           member is not InvokeMemberExpressionAst &&
           ReferenceEquals(member.Expression, variable) &&
           command.Value.Equals("MyCommand", StringComparison.OrdinalIgnoreCase) &&
           member.Parent is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst name } access &&
           access is not InvokeMemberExpressionAst &&
           ReferenceEquals(access.Expression, member) &&
           name.Value.Equals("Name", StringComparison.OrdinalIgnoreCase);

    private static bool IsParameterDefaults(string name) =>
        name.Equals("PSDefaultParameterValues", StringComparison.OrdinalIgnoreCase);

    // Renaming these would disconnect the helper from PowerShell's own state.
    private static readonly HashSet<string> EngineVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "ErrorActionPreference", "DebugPreference", "WarningPreference", "VerbosePreference",
        "InformationPreference", "ProgressPreference", "WhatIfPreference", "ConfirmPreference",
        "ErrorView", "PSDefaultParameterValues", "OutputEncoding", "PSModuleAutoLoadingPreference",
        "PSNativeCommandUseErrorActionPreference", "PSNativeCommandArgumentPassing", "PSEmailServer",
        "OFS", "FormatEnumerationLimit", "PSStyle", "PSDebugContext", "PSModulePath",
        "PSSessionApplicationName", "PSSessionConfigurationName", "PSSessionOption", "MaximumHistoryCount",
        "LogCommandHealthEvent", "LogCommandLifecycleEvent", "LogEngineHealthEvent", "LogEngineLifecycleEvent",
        "LogProviderHealthEvent", "LogProviderLifecycleEvent", "PSScriptRoot", "PSCommandPath", "MyInvocation",
        "PSBoundParameters", "PSCmdlet", "PSItem", "_", "?", "^", "$", "LASTEXITCODE", "Matches",
        "ExecutionContext", "Host", "PID", "PWD", "HOME", "PSHOME", "PSVersionTable", "PSEdition",
        "StackTrace", "Input", "This", "ForEach", "Switch", "NestedPromptLevel", "Profile",
        "IsCoreCLR", "IsLinux", "IsMacOS", "IsWindows", "PSCulture", "PSUICulture", "ShellId"
    };

    private static bool IsPotentialModuleVariable(string name)
        => !name.Equals("args", StringComparison.OrdinalIgnoreCase) &&
           !name.Equals("Error", StringComparison.OrdinalIgnoreCase) &&
           !name.Equals("null", StringComparison.OrdinalIgnoreCase) &&
           !name.Equals("true", StringComparison.OrdinalIgnoreCase) &&
           !name.Equals("false", StringComparison.OrdinalIgnoreCase);

    private static bool FollowsReadInSameSingleRunBlock(CommandAst command, Ast read)
    {
        if (command.Extent.StartOffset < read.Extent.EndOffset)
            return false;
        var block = DirectNamedBlock(read);
        return block is { BlockKind: TokenKind.Begin or TokenKind.End } && ReferenceEquals(block, DirectNamedBlock(command));

        static NamedBlockAst? DirectNamedBlock(Ast node)
        {
            for (Ast? current = node; current is not null; current = current.Parent)
            {
                if (current is StatementBlockAst or ScriptBlockAst)
                    return null;
                if (current is NamedBlockAst named)
                    return named;
            }
            return null;
        }
    }

    private static bool IsLocalDeclaration(VariableExpressionAst variable)
    {
        if (variable.Parent is ParameterAst parameter && ReferenceEquals(parameter.Name, variable) ||
            variable.Parent is ForEachStatementAst loop && ReferenceEquals(loop.Variable, variable))
            return true;

        Ast target = variable.Parent is ConvertExpressionAst conversion ? conversion : variable;
        return target.Parent is AssignmentStatementAst { Operator: TokenKind.Equals } assignment &&
               ReferenceEquals(assignment.Left, target);
    }

    private static string LocalVariableName(string name) =>
        name.Equals("PSItem", StringComparison.OrdinalIgnoreCase) ? "_" : name;

    private static bool IsLocalName(VariableExpressionAst variable, string name) =>
        (variable.VariablePath.IsUnqualified || variable.VariablePath.IsLocal) &&
        string.Equals(LocalVariableName(PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(variable.VariablePath.UserPath)),
            name, StringComparison.OrdinalIgnoreCase);

    private static bool HasLocalBinding(
        Ast read,
        string name,
        ScriptBlockAst root,
        Func<ScriptBlockAst, bool> canReadEnclosingScope)
    {
        // A direct earlier assignment in the same executing statement block initializes this local.
        // Assignments in sibling branches or nested functions do not prove the binding.
        ParameterAst? defaultParameter = null;
        for (Ast? node = read; node is not null; node = node.Parent)
        {
            if (node.Parent is ParameterAst parameterAst && ReferenceEquals(parameterAst.DefaultValue, node))
                defaultParameter = parameterAst;
            if (node is ScriptBlockAst scope)
            {
                var parameters = (scope.ParamBlock?.Parameters ?? (scope.Parent as FunctionDefinitionAst)?.Parameters)
                    ?.TakeWhile(item => !ReferenceEquals(item, defaultParameter));
                if (parameters?.Any(item => IsLocalName(item.Name, name)) == true)
                    return true;
                if (defaultParameter is null &&
                    (ReferenceEquals(scope, root) || scope.Parent is FunctionDefinitionAst) &&
                    (name.Equals("PSBoundParameters", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("input", StringComparison.OrdinalIgnoreCase)))
                    return true;
                // begin runs in the same function scope before process and end.
                if (defaultParameter is null && scope.BeginBlock is { } begin &&
                    begin.Extent.EndOffset <= read.Extent.StartOffset && HasPriorAssignment(begin.Statements, read, name))
                    return true;
                if (ReferenceEquals(scope, root) || !canReadEnclosingScope(scope))
                    return false;
            }
            if (node.Parent is ForEachStatementAst loop && ReferenceEquals(loop.Body, node) &&
                IsLocalName(loop.Variable, name))
                return true;
            if (node is StatementAst && node.Parent is StatementBlockAst statements &&
                HasPriorAssignment(statements.Statements, node, name))
                return true;
            if (node is StatementAst && node.Parent is NamedBlockAst named &&
                HasPriorAssignment(named.Statements, node, name))
                return true;
        }
        return false;
    }

    private static bool HasPriorAssignment(IEnumerable<StatementAst> statements, Ast before, string name)
        => statements.Any(statement => statement.Extent.EndOffset <= before.Extent.StartOffset &&
            (statement is AssignmentStatementAst { Operator: TokenKind.Equals } assignment &&
             PowerShellAssignmentTargetPolicy.FindDirectVariable(assignment.Left) is { } assigned &&
             IsLocalName(assigned, name) ||
             statement is PipelineAst { PipelineElements.Count: 1 } pipeline &&
             pipeline.PipelineElements[0] is CommandAst command &&
             PowerShellVariableRemovalPolicy.EstablishesLocalBinding(command, name)));
}
