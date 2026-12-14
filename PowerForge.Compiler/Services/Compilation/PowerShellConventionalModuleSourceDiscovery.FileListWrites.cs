using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>
/// Checks whether a module can replace a discovered file list before use.
/// </summary>
internal static partial class PowerShellConventionalModuleSourceDiscovery
{
    private static readonly HashSet<string> VariableWritingCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "Set-Variable", "New-Variable", "Remove-Variable", "Clear-Variable", "set", "sv", "nv", "rv", "clv"
    };

    private static readonly string[] VariableWritingParameters =
    {
        "OutVariable", "ErrorVariable", "WarningVariable", "InformationVariable", "PipelineVariable",
        "ov", "ev", "wv", "iv", "pv"
    };

    private static bool HasInterveningAssignment(ScriptBlockAst root, string variableName, int producerOffset, int loaderOffset, bool afterLoad = false)
    {
        var aliases = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!TryCollectAliases(root, loaderOffset, aliases))
            return true;

        return root.Find(
            node => node.Extent.StartOffset >= producerOffset && node.Extent.StartOffset < loaderOffset &&
                    (node is AssignmentStatementAst assignment && WritesVariable(assignment.Left, variableName) ||
                     node is ForEachStatementAst loop && MatchesVariable(loop.Variable, variableName) ||
                     node is UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus } unary &&
                        WritesVariable(unary.Child, variableName) ||
                     node is CommandAst command && CanChangeFileList(command, variableName, afterLoad, aliases)),
            searchNestedScriptBlocks: true) is not null;
    }

    private static bool TryCollectAliases(ScriptBlockAst root, int loaderOffset, Dictionary<string, List<string>> aliases)
    {
        // Declarations can precede the producer. Keep all possible literal bindings
        // since a conditional redefinition need not execute.
        // Provider writes update the inherited alias object when it has AllScope.
        // Include PowerShell's built-in shared aliases without querying the build host.
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "?", "%", "cd", "copy", "cp", "del", "dir", "echo", "foreach", "md", "move", "popd", "pushd", "select", "where"
        };
        bool changed = false;
        void Record(CommandAst declaration, string alias, string target)
        {
            if (PowerShellAliasDefinitionPolicy.MayShareAliasWithChildScopes(declaration))
                changed |= shared.Add(alias);
            if (!aliases.TryGetValue(alias, out var targets))
                aliases[alias] = targets = new List<string>();
            var name = target.Substring(target.LastIndexOf('\\') + 1);
            if (targets.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            targets.Add(name);
            changed = true;
        }

        // Function declaration order need not match invocation order. Resolve direct
        // definitions first, then revisit provider writes until no binding or shared
        // name is added. Only literal bindings are recorded, so cycles terminate.
        var candidates = new List<(CommandAst Command, string Name, bool InFunction)>();
        foreach (var declaration in root.FindAll(node => node is CommandAst && node.Extent.StartOffset < loaderOffset,
                     searchNestedScriptBlocks: true).Cast<CommandAst>())
        {
            var inFunction = FindAncestor<FunctionDefinitionAst>(declaration, root) is not null;
            if (PowerShellAliasDefinitionPolicy.IsAliasDefinitionCommand(declaration))
            {
                if (inFunction && !PowerShellAliasDefinitionPolicy.MayWriteOutsideLocalScope(declaration))
                    continue;
                if (!PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(declaration, out var alias, out var target))
                    return false;
                Record(declaration, alias, target);
            }
            else if (GetUnqualifiedCommandName(declaration) is { } name)
                candidates.Add((declaration, name, inFunction));
        }

        do
        {
            changed = false;
            foreach (var (command, name, inFunction) in candidates)
            {
                foreach (var operation in PossibleCommandNames(name, aliases).Select(GetItemOperation).OfType<ItemOperation>().Distinct().ToArray())
                {
                    if (!TryReadAliasItem(command, root, operation, inFunction ? shared : null, out var alias, out var target))
                        return false;
                    if (alias.Length > 0) Record(command, alias, target);
                }
            }
        } while (changed);
        return true;
    }

    private static IEnumerable<string> PossibleCommandNames(string name, Dictionary<string, List<string>> aliases)
    {
        yield return name;
        if (!aliases.ContainsKey(name))
            yield break;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var pending = new Queue<string>();
        pending.Enqueue(name);
        while (pending.Count > 0)
        {
            if (!aliases.TryGetValue(pending.Dequeue(), out var targets))
                continue;
            foreach (var target in targets)
            {
                if (!seen.Add(target)) continue;
                yield return target;
                pending.Enqueue(target);
            }
        }
    }

    private static bool CanChangeFileList(CommandAst command, string variableName, bool afterLoad, Dictionary<string, List<string>> aliases)
    {
        var name = GetUnqualifiedCommandName(command);
        var tee = false;
        var variableCommand = false;
        if (name is not null)
        {
            foreach (var possible in PossibleCommandNames(name, aliases))
            {
                tee |= possible.Equals("Tee-Object", StringComparison.OrdinalIgnoreCase) ||
                       possible.Equals("tee", StringComparison.OrdinalIgnoreCase);
                variableCommand |= VariableWritingCommands.Contains(possible);
                if (GetItemOperation(possible) is { } operation && CanWriteVariableItem(command, variableName, operation))
                    return true;
            }
        }
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            // Common parameters and Tee-Object can write a variable without a variable expression.
            if (elements[index] is VariableExpressionAst { Splatted: true })
                return true;
            if (elements[index] is not CommandParameterAst parameter)
                continue;
            var teeVariable = tee && "Variable".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase);
            if (!teeVariable && !VariableWritingParameters.Any(candidate =>
                    candidate.StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase)))
                continue;
            var argument = parameter.Argument ?? (index + 1 < elements.Count ? elements[index + 1] : null);
            if (CouldTargetVariable(argument, variableName, afterLoad, commonParameter: !teeVariable))
                return true;
        }

        if (!variableCommand)
            return false;

        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter ||
                !"Name".StartsWith(parameter.ParameterName, StringComparison.OrdinalIgnoreCase))
                continue;
            return CouldTargetVariable(parameter.Argument ?? (index + 1 < elements.Count ? elements[index + 1] : null), variableName, afterLoad);
        }
        return CouldTargetVariable(elements.Count > 1 ? elements[1] : null, variableName, afterLoad);
    }

    private static bool CouldTargetVariable(CommandElementAst? argument, string name, bool afterLoad, bool commonParameter = false)
    {
        if (afterLoad && argument is VariableExpressionAst)
            return false;
        if (argument is not StringConstantExpressionAst target)
            return true;
        if (commonParameter)
            return PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(target.Value.TrimStart('+'))
                .Equals(name, StringComparison.OrdinalIgnoreCase);
        return MatchesVariablePattern(target.Value, name);
    }

    private static bool MatchesVariablePattern(string pattern, string name)
    {
        try
        {
            return new WildcardPattern(PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(pattern), WildcardOptions.IgnoreCase)
                .IsMatch(name);
        }
        catch (WildcardPatternException)
        {
            return true;
        }
    }
}
