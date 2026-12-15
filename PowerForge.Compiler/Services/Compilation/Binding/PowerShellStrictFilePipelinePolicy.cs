using System.Management.Automation.Language;

namespace PowerForge;

internal enum StrictChildItemKind { All, Files, Directories, FileAttribute, DirectoryAttribute, Hidden }

internal static class PowerShellStrictFilePipelinePolicy
{
    internal static bool TryGetSource(CommandAst command, PowerShellCommandInvocationResolution resolution,
        out ExpressionAst path, out StrictChildItemKind kind, out bool force)
        => TryGetSource(command, resolution, out path, out kind, out force, out _, out _);

    internal static bool TryGetSource(CommandAst command, PowerShellCommandInvocationResolution resolution,
        out ExpressionAst path, out StrictChildItemKind kind, out bool force, out string include, out string exclude)
    {
        include = exclude = string.Empty;
        force = false;
        path = null!;
        kind = StrictChildItemKind.All;
        if (resolution is not { IsProvider: true, Contract.ProviderId: "powerforge.command.path-read.children" } ||
            !string.Equals(command.GetCommandName()?.Split('\\').Last(), "Get-ChildItem", StringComparison.OrdinalIgnoreCase) ||
            command.InvocationOperator != TokenKind.Unknown || command.Redirections.Count != 0 ||
            command.Parent is not PipelineAst { PipelineElements.Count: > 1 } pipeline ||
            !ReferenceEquals(pipeline.PipelineElements[0], command) ||
            PowerShellCommandRegionSemanticBinder.IsBackground(pipeline))
            return false;

        ExpressionAst? operand = null;
        var recursive = false;
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst parameter)
            {
                if (operand is not null || elements[index] is not ExpressionAst expression) return false;
                operand = expression;
                continue;
            }
            if (parameter.ParameterName.Equals("Force", StringComparison.OrdinalIgnoreCase))
            {
                if (force || parameter.Argument is not null) return false;
                force = true;
                continue;
            }
            if (parameter.ParameterName.Equals("Recurse", StringComparison.OrdinalIgnoreCase))
            {
                if (recursive || parameter.Argument is not null) return false;
                recursive = true;
                continue;
            }
            if (parameter.ParameterName.Equals("File", StringComparison.OrdinalIgnoreCase) ||
                parameter.ParameterName.Equals("Directory", StringComparison.OrdinalIgnoreCase) ||
                parameter.ParameterName.Equals("Hidden", StringComparison.OrdinalIgnoreCase))
            {
                if (kind != StrictChildItemKind.All || parameter.Argument is not null) return false;
                kind = parameter.ParameterName.Equals("File", StringComparison.OrdinalIgnoreCase)
                    ? StrictChildItemKind.Files
                    : parameter.ParameterName.Equals("Directory", StringComparison.OrdinalIgnoreCase)
                        ? StrictChildItemKind.Directories : StrictChildItemKind.Hidden;
                continue;
            }
            var value = parameter.Argument;
            if (value is null)
            {
                if (++index >= elements.Count || elements[index] is not ExpressionAst next) return false;
                value = next;
            }
            if (parameter.ParameterName.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                if (operand is not null) return false;
                operand = value;
                continue;
            }
            if (parameter.ParameterName.Equals("Include", StringComparison.OrdinalIgnoreCase) ||
                parameter.ParameterName.Equals("Exclude", StringComparison.OrdinalIgnoreCase))
            {
                var which = parameter.ParameterName.Equals("Include", StringComparison.OrdinalIgnoreCase);
                if ((which ? include : exclude).Length != 0 || !TryReadExtensions(value, out var extensions)) return false;
                if (which) include = extensions;
                else exclude = extensions;
                continue;
            }
            if (!parameter.ParameterName.Equals("Attributes", StringComparison.OrdinalIgnoreCase) ||
                kind != StrictChildItemKind.All || value is not StringConstantExpressionAst attribute)
                return false;
            kind = attribute.Value.ToUpperInvariant() switch
            {
                "!DIRECTORY" => StrictChildItemKind.FileAttribute,
                "DIRECTORY" => StrictChildItemKind.DirectoryAttribute,
                "HIDDEN" => StrictChildItemKind.Hidden,
                _ => StrictChildItemKind.All
            };
            if (kind == StrictChildItemKind.All) return false;
        }

        if ((include.Length != 0 || exclude.Length != 0) && kind != StrictChildItemKind.Files) return false;
        if (!recursive || operand is null || operand is VariableExpressionAst { Splatted: true }) return false;
        path = operand;
        return true;
    }

    // Restrict wildcards to a leading star followed by a literal suffix.
    private static bool TryReadExtensions(ExpressionAst value, out string extensions)
    {
        extensions = string.Empty;
        var suffixes = new List<string>();
        foreach (var item in value is ArrayLiteralAst array ? array.Elements.AsEnumerable() : new[] { value })
        {
            if (item is not StringConstantExpressionAst literal || literal.Value.Length < 3 ||
                !literal.Value.StartsWith("*.", StringComparison.Ordinal) ||
                literal.Value.Skip(2).Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.')))
                return false;
            suffixes.Add(literal.Value.Substring(1));
        }
        extensions = string.Join(",", suffixes);
        return suffixes.Count > 0;
    }

    internal static bool IsChildQuery(CommandAst command, PowerShellCommandInvocationResolution resolution)
        => resolution is { IsProvider: true, Contract.ProviderId: "powerforge.command.path-read.children" } &&
           string.Equals(command.GetCommandName()?.Split('\\').Last(), "Get-ChildItem", StringComparison.OrdinalIgnoreCase) &&
           command.InvocationOperator == TokenKind.Unknown && command.Redirections.Count == 0 &&
           command.CommandElements.Count is 2 or 3 &&
           command.CommandElements[1] is MemberExpressionAst { Static: false,
               Expression: VariableExpressionAst { Splatted: false } variable, Member: StringConstantExpressionAst member } access &&
           access is not InvokeMemberExpressionAst && variable.VariablePath.UserPath == "_" &&
           member.Value.Equals("FullName", StringComparison.OrdinalIgnoreCase) &&
           (command.CommandElements.Count == 2 || command.CommandElements[2] is CommandParameterAst { Argument: null } flag &&
               flag.ParameterName.Equals("Force", StringComparison.OrdinalIgnoreCase)) &&
           command.Parent is PipelineAst { PipelineElements.Count: 1, Parent: StatementBlockAst { Parent: ArrayExpressionAst } } pipeline &&
           !PowerShellCommandRegionSemanticBinder.IsBackground(pipeline);

    internal static CommandAst? EmptyDirectoryQuery(Ast? expression)
        => expression is BinaryExpressionAst { Operator: TokenKind.Ieq, Right: ConstantExpressionAst { Value: 0 },
            Left: MemberExpressionAst { Static: false, Expression: ArrayExpressionAst array, Member: StringConstantExpressionAst count } left } &&
           left is not InvokeMemberExpressionAst && count.Value.Equals("Count", StringComparison.OrdinalIgnoreCase) &&
           array.SubExpression.Statements.Count == 1 && array.SubExpression.Traps is not { Count: > 0 } &&
           array.SubExpression.Statements[0] is PipelineAst { PipelineElements.Count: 1 } query
            ? query.PipelineElements[0] as CommandAst : null;
}
