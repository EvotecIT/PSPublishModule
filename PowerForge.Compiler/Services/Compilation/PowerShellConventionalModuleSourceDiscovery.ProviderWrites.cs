using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellConventionalModuleSourceDiscovery
{
    private static readonly HashSet<string> ItemSetters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Set-Item", "si", "New-Item", "ni"
    };

    private static readonly HashSet<string> ItemWriters = new(ItemSetters, StringComparer.OrdinalIgnoreCase)
    {
        "Clear-Item", "cli", "Remove-Item", "ri", "rm", "del", "erase", "rd", "rmdir",
        "Copy-Item", "cpi", "cp", "copy", "Move-Item", "mi", "mv", "move", "Rename-Item", "rni", "ren",
        "Set-Content", "sc", "Add-Content", "ac", "Clear-Content", "clc"
    };

    private static bool IsQualifiedAliasWrite(CommandAst command)
        => GetUnqualifiedCommandName(command) is { } name && ItemWriters.Contains(name) &&
           command.CommandElements.OfType<StringConstantExpressionAst>().Any(element =>
               element.Value.StartsWith("Microsoft.PowerShell.Core\\Alias::", StringComparison.OrdinalIgnoreCase));

    private static bool TryReadAliasItem(CommandAst command, out string alias, out string target)
    {
        alias = target = string.Empty;
        if (GetUnqualifiedCommandName(command) is not { } name || !ItemSetters.Contains(name))
            return false;
        var (path, value, literal) = ReadItemArguments(command);
        if (path is not StringConstantExpressionAst key || value is not StringConstantExpressionAst destination)
            return false;
        const string qualified = "Microsoft.PowerShell.Core\\Alias::";
        const string drive = "Alias:";
        var offset = key.Value.StartsWith(qualified, StringComparison.OrdinalIgnoreCase) ? qualified.Length :
            key.Value.StartsWith(drive, StringComparison.OrdinalIgnoreCase) ? drive.Length : 0;
        if (offset == 0) return false;
        alias = key.Value.Substring(offset).TrimStart(':', '\\', '/');
        target = destination.Value;
        return alias.Length > 0 && target.Length > 0 && (literal || !WildcardPattern.ContainsWildcardCharacters(alias));
    }

    private static bool CanWriteVariableItem(CommandAst command, string variableName)
    {
        var (path, value, literal) = ReadItemArguments(command);
        if (TargetsVariable(path, variableName, literal))
            return true;
        // A provider destination can also replace a variable. Bound values passed
        // to Set-Item are data and need not be statically known.
        var name = GetUnqualifiedCommandName(command);
        return name is not null && !ItemSetters.Contains(name) && value is StringConstantExpressionAst destination &&
               PowerShellVariableRemovalPolicy.ReadVariableProviderName(destination.Value) is { } target &&
               MatchesVariablePattern(target, variableName);
    }

    private static bool TargetsVariable(CommandElementAst? path, string name, bool literal)
    {
        if (path is ArrayLiteralAst array)
            return array.Elements.Any(element => TargetsVariable(element, name, literal));
        if (path is not StringConstantExpressionAst text)
            return true;
        var target = PowerShellVariableRemovalPolicy.ReadVariableProviderName(text.Value);
        return target is not null && (literal
            ? PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(target).Equals(name, StringComparison.OrdinalIgnoreCase)
            : MatchesVariablePattern(target, name));
    }

    // Read the common literal provider forms without resolving commands in a live runspace.
    private static (CommandElementAst? Path, CommandElementAst? Value, bool Literal) ReadItemArguments(CommandAst command)
    {
        CommandElementAst? path = null;
        CommandElementAst? value = null;
        var literal = false;
        var positional = new List<CommandElementAst>();
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                positional.Add(elements[index]);
                continue;
            }

            var key = parameter.ParameterName;
            bool Is(string full) => full.StartsWith(key, StringComparison.OrdinalIgnoreCase);
            if (Is("Force") || Is("PassThru") && key.Length > 2 || Is("WhatIf") || Is("Confirm") ||
                key.Equals("Verbose", StringComparison.OrdinalIgnoreCase) || Is("Debug"))
                continue;
            var argument = parameter.Argument ?? (index + 1 < elements.Count ? elements[++index] : null);
            if (Is("LiteralPath") || key.Equals("PSPath", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("LP", StringComparison.OrdinalIgnoreCase))
            {
                path = argument;
                literal = true;
            }
            else if (Is("Path")) path = argument;
            else if (Is("Value") || Is("Destination") || Is("NewName")) value = argument;
        }

        return (path ?? positional.FirstOrDefault(), value ?? positional.ElementAtOrDefault(path is null ? 1 : 0), literal);
    }
}
