using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellConventionalModuleSourceDiscovery
{
    private enum ItemOperation { Set, Create, Copy, Move, Rename, Write }

    private static ItemOperation? GetItemOperation(string name) => name.ToUpperInvariant() switch
    {
        "SET-ITEM" or "SI" => ItemOperation.Set,
        "NEW-ITEM" or "NI" => ItemOperation.Create,
        "COPY-ITEM" or "CPI" or "CP" or "COPY" => ItemOperation.Copy,
        "MOVE-ITEM" or "MI" or "MV" or "MOVE" => ItemOperation.Move,
        "RENAME-ITEM" or "RNI" or "REN" => ItemOperation.Rename,
        "CLEAR-ITEM" or "CLI" or "REMOVE-ITEM" or "RI" or "RM" or "DEL" or "ERASE" or "RD" or "RMDIR" or
        "SET-CONTENT" or "SC" or "ADD-CONTENT" or "AC" or "CLEAR-CONTENT" or "CLC" => ItemOperation.Write,
        _ => null
    };

    private static bool TryReadAliasItem(CommandAst command, ScriptBlockAst root, ItemOperation operation,
        ISet<string>? inherited, out string alias, out string target)
    {
        alias = target = string.Empty;
        var (path, value, newName, literal) = ReadItemArguments(command, operation);
        if (!PowerShellAliasDefinitionPolicy.IsAliasProviderPath(path, command, root) &&
            !(operation is ItemOperation.Copy or ItemOperation.Move &&
              PowerShellAliasDefinitionPolicy.IsAliasProviderPath(value, command, root)))
            return true; // No alias binding to record.
        if (inherited is not null && operation is not (ItemOperation.Set or ItemOperation.Create))
        {
            // A local operation cannot retarget an inherited alias unless one of
            // its operands can name a shared binding. Keep unknown names unsafe.
            bool LocalName(CommandElementAst? operand)
            {
                if (operand is ArrayLiteralAst array) return array.Elements.All(element => LocalName(element));
                if (operand is not StringConstantExpressionAst text) return false;
                var name = text.Value.Substring(text.Value.IndexOf(':') + 1).TrimStart(':', '\\', '/');
                return name.Length > 0 && !WildcardPattern.ContainsWildcardCharacters(name) && !inherited.Contains(name);
            }

            return LocalName(path) && (operation switch
            {
                ItemOperation.Copy or ItemOperation.Move => LocalName(value),
                ItemOperation.Rename => LocalName(newName),
                _ => true
            });
        }
        if (operation is not (ItemOperation.Set or ItemOperation.Create) ||
            path is not StringConstantExpressionAst key)
            return false;
        if (newName is not null && newName is not StringConstantExpressionAst)
            return false;
        alias = (newName as StringConstantExpressionAst)?.Value ?? key.Value.Substring(key.Value.IndexOf(':') + 1).TrimStart(':', '\\', '/');
        if (inherited is not null && !inherited.Contains(alias) && !WildcardPattern.ContainsWildcardCharacters(alias))
        {
            alias = string.Empty;
            return true;
        }
        if (value is not StringConstantExpressionAst destination)
            return false;
        target = destination.Value;
        return alias.Length > 0 && target.Length > 0 && (literal || !WildcardPattern.ContainsWildcardCharacters(alias));
    }

    private static bool CanWriteVariableItem(CommandAst command, string variableName, ItemOperation operation)
    {
        var (path, value, newName, literal) = ReadItemArguments(command, operation);
        // Copy reads its source. Move and rename also remove it. Only copy/move
        // take a second provider path. Set-Item and Set-Content take data.
        if (operation != ItemOperation.Copy && TargetsVariable(path, variableName, literal))
            return true;
        if (operation is ItemOperation.Copy or ItemOperation.Move)
            return TargetsVariable(value, variableName, literal: false);
        if (operation == ItemOperation.Rename || operation == ItemOperation.Create && newName is not null)
            return IsVariablePath(path) &&
                   (newName is not StringConstantExpressionAst name || MatchesVariablePattern(name.Value, variableName));
        return false;
    }

    private static bool IsVariablePath(CommandElementAst? path)
        => path is ArrayLiteralAst array ? array.Elements.Any(IsVariablePath) :
            path is not StringConstantExpressionAst text || PowerShellVariableRemovalPolicy.ReadVariableProviderName(text.Value) is not null;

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
    private static (CommandElementAst? Path, CommandElementAst? Value, CommandElementAst? NewName, bool Literal) ReadItemArguments(
        CommandAst command, ItemOperation operation)
    {
        CommandElementAst? path = null;
        CommandElementAst? value = null;
        CommandElementAst? newName = null;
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
                Is("Verbose") || Is("Debug") || Is("Recurse") || Is("Container") ||
                operation == ItemOperation.Write && (Is("NoNewline") || Is("AsByteStream")) ||
                key.ToUpperInvariant() is "VB" or "DB" or "WI" or "CF")
                continue;
            var argument = parameter.Argument ?? (index + 1 < elements.Count ? elements[++index] : null);
            if (Is("LiteralPath") || key.Equals("PSPath", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("LP", StringComparison.OrdinalIgnoreCase))
            {
                path = argument;
                literal = true;
            }
            else if (Is("Path")) path = argument;
            else if (operation == ItemOperation.Create && Is("Name") ||
                     operation == ItemOperation.Rename && Is("NewName")) newName = argument;
            else if (operation is ItemOperation.Set or ItemOperation.Create && (Is("Value") || Is("Target")) ||
                     operation is ItemOperation.Copy or ItemOperation.Move && Is("Destination")) value = argument;
        }

        var second = positional.ElementAtOrDefault(path is null ? 1 : 0);
        if (operation == ItemOperation.Rename) newName ??= second;
        else value ??= second;
        return (path ?? positional.FirstOrDefault(), value, newName, literal);
    }
}
