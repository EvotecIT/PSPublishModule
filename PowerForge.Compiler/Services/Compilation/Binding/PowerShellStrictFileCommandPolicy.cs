using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellStrictFileCommandPolicy
{
    internal static bool TryGetRawContent(CommandAst command, ISet<string>? localFunctions, out ExpressionAst operand)
    {
        operand = null!;
        if (!IsDirectCommand(command, "Get-Content", "Management", localFunctions) ||
            command.Parent.Parent is not AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: ConvertExpressionAst { Child: VariableExpressionAst { VariablePath.IsUnqualified: true } } target,
                Parent: StatementBlockAst { Parent: TryStatementAst attempt } block
            } || target.StaticType != typeof(string) || !ReferenceEquals(attempt.Body, block) ||
            !PowerShellStrictCatchObservation.HasContainingUntypedCatch(command) ||
            attempt.CatchClauses.Any(static clause => clause.Body.Find(static item => item is VariableExpressionAst v &&
                (v.VariablePath.UserPath == "_" || v.VariablePath.UserPath.Equals("PSItem", StringComparison.OrdinalIgnoreCase) ||
                 v.VariablePath.UserPath.Equals("Error", StringComparison.OrdinalIgnoreCase)), true) is not null))
            return false;

        var elements = command.CommandElements;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < elements.Count; index++)
        {
            if (elements[index] is not CommandParameterAst { Argument: null } parameter ||
                !seen.Add(parameter.ParameterName)) return false;
            if (parameter.ParameterName.Equals("Raw", StringComparison.OrdinalIgnoreCase)) continue;
            if (++index >= elements.Count || elements[index] is not ExpressionAst value) return false;
            if (parameter.ParameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase) &&
                value is StringConstantExpressionAst or VariableExpressionAst { Splatted: false })
                operand = value;
            else if (value is not StringConstantExpressionAst text ||
                !(parameter.ParameterName.Equals("ErrorAction", StringComparison.OrdinalIgnoreCase) &&
                  text.Value.Equals("Stop", StringComparison.OrdinalIgnoreCase) ||
                  parameter.ParameterName.Equals("Encoding", StringComparison.OrdinalIgnoreCase) &&
                  text.Value.Equals("UTF8", StringComparison.OrdinalIgnoreCase))) return false;
        }
        return operand is not null && seen.Contains("Raw") && seen.Contains("ErrorAction") && seen.Contains("Encoding");
    }

    internal static bool TryGetResolvePath(CommandAst command, ISet<string>? localFunctions,
        out ExpressionAst operand, out bool literal)
    {
        operand = null!;
        literal = false;
        if (!IsDirectCommand(command, "Resolve-Path", "Management", localFunctions) ||
            command.Parent.Parent is not AssignmentStatementAst
            {
                Operator: TokenKind.Equals,
                Left: VariableExpressionAst { VariablePath.IsUnqualified: true }
            } || !PowerShellStrictCatchObservation.HasContainingUntypedCatch(command))
            return false;

        var args = command.CommandElements;
        ExpressionAst? value = null;
        if (args.Count == 2 && args[1] is ExpressionAst positional)
            value = positional;
        else if (args.Count is 2 or 3 && args[1] is CommandParameterAst parameter &&
                 (parameter.ParameterName.Equals("Path", StringComparison.OrdinalIgnoreCase) ||
                  parameter.ParameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase)))
        {
            value = args.Count == 2 ? parameter.Argument : parameter.Argument is null ? args[2] as ExpressionAst : null;
            literal = parameter.ParameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase);
        }
        if (value is null or VariableExpressionAst { Splatted: true }) return false;
        operand = value;
        return true;
    }

    internal static bool TryGetProgress(CommandAst command, ISet<string>? localFunctions,
        out ExpressionAst activity, out bool completed)
    {
        activity = null!;
        completed = false;
        if (!IsDirectCommand(command, "Write-Progress", "Utility", localFunctions) || command.Parent.Parent is not StatementBlockAst and not NamedBlockAst)
            return false;
        ExpressionAst? value = null;
        var args = command.CommandElements;
        for (var index = 1; index < args.Count; index++)
        {
            if (args[index] is CommandParameterAst parameter)
            {
                if (parameter.ParameterName.Equals("Completed", StringComparison.OrdinalIgnoreCase) && parameter.Argument is null && !completed)
                {
                    completed = true;
                    continue;
                }
                if (!parameter.ParameterName.Equals("Activity", StringComparison.OrdinalIgnoreCase) || value is not null)
                    return false;
                value = parameter.Argument ?? (++index < args.Count ? args[index] as ExpressionAst : null);
                if (value is null) return false;
            }
            else
            {
                if (value is not null || args[index] is not ExpressionAst positional) return false;
                value = positional;
            }
        }
        if (value is null or VariableExpressionAst { Splatted: true }) return false;
        activity = value;
        return true;
    }

    private static bool IsDirectCommand(CommandAst command, string name, string module, ISet<string>? localFunctions)
    {
        var writtenName = command.GetCommandName();
        return command.InvocationOperator == TokenKind.Unknown && command.Redirections.Count == 0 &&
               (string.Equals(writtenName, name, StringComparison.OrdinalIgnoreCase) && localFunctions?.Contains(name) != true ||
                string.Equals(writtenName, $"Microsoft.PowerShell.{module}\\{name}", StringComparison.OrdinalIgnoreCase)) &&
               command.Parent is PipelineAst { PipelineElements.Count: 1 } pipeline &&
               !PowerShellCommandRegionSemanticBinder.IsBackground(pipeline);
    }
}
