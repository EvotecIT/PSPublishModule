using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>Proves that a simple string predicate adds no command error to a guarded data operation.</summary>
internal static class PowerShellStrictStringPredicate
{
    internal static bool IsClosedCall(CommandAst command, string name,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature>? signatures)
    {
        if (command.InvocationOperator != TokenKind.Unknown || command.Redirections.Count != 0 ||
            command.Parent is not PipelineAst { PipelineElements.Count: 1, Parent: IfStatementAst } pipeline ||
            PowerShellCommandRegionSemanticBinder.IsBackground(pipeline) || command.CommandElements.Count != 2 ||
            command.CommandElements[1] is not VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true })
            return false;
        if (signatures is not null)
            return signatures.TryGetValue(name, out var signature) && signature.IsClosedStringPredicate;

        // File analysis precedes binding. The executable binder checks the
        // final resolved signature too, including the projected script entry.
        Ast root = command;
        while (root.Parent is not null) root = root.Parent;
        if (root is not ScriptBlockAst script) return false;
        var candidates = PowerShellSourceParser.GetTopLevelFunctions(script, PowerShellCompilationCapabilities.TypedExecutable)
            .Where(item => name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return candidates.Length == 1 && IsClosed(candidates[0]);
    }

    internal static bool IsClosed(FunctionDefinitionAst function)
    {
        var body = function.Body;
        if (function.IsFilter || body.DynamicParamBlock is not null || body.BeginBlock is not null ||
            body.ProcessBlock is not null || body.GetType().GetProperty("CleanBlock")?.GetValue(body) is not null ||
            body.ParamBlock is not { Attributes.Count: 0, Parameters.Count: 1 } parameters ||
            parameters.Parameters[0] is not { DefaultValue: null, Attributes.Count: 1 } parameter ||
            parameter.Attributes[0] is not TypeConstraintAst || parameter.StaticType != typeof(string) ||
            body.EndBlock is not { Unnamed: true, Traps: null or { Count: 0 } } end ||
            end.Statements.Count is not (1 or 2) ||
            end.Statements.Last() is not IfStatementAst { Clauses.Count: 1, ElseClause: { } otherwise } test ||
            !ReturnsBoolean(test.Clauses[0].Item2) || !ReturnsBoolean(otherwise) ||
            test.Clauses[0].Item1 is not PipelineAst { PipelineElements.Count: 1 } condition ||
            PowerShellCommandRegionSemanticBinder.IsBackground(condition) ||
            condition.PipelineElements[0] is not CommandExpressionAst
            {
                Redirections.Count: 0, Expression: BinaryExpressionAst
                {
                    Operator: TokenKind.Imatch or TokenKind.Cmatch,
                    Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } input
                } match
            } || !SameVariable(input, parameter.Name)) return false;

        StringConstantExpressionAst pattern;
        if (end.Statements.Count == 1 && match.Right is StringConstantExpressionAst literal)
            pattern = literal;
        else if (end.Statements.Count == 2 &&
            end.Statements[0] is AssignmentStatementAst
            {
                Operator: TokenKind.Equals,
                Left: VariableExpressionAst { Splatted: false, VariablePath.IsUnqualified: true } local,
                Right: CommandExpressionAst { Redirections.Count: 0, Expression: StringConstantExpressionAst assigned }
            } && !SameVariable(input, local) && !PowerShellAssignmentTargetPolicy.IsAutomaticVariable(local.VariablePath.UserPath) &&
            match.Right is VariableExpressionAst { Splatted: false } reference && SameVariable(reference, local))
            pattern = assigned;
        else return false;

        // Validate the literal only. The ordinary regex binder still owns
        // matching, case handling and the guard against observing $Matches.
        try
        {
            _ = new Regex(pattern.Value, match.Operator == TokenKind.Imatch ? RegexOptions.IgnoreCase : RegexOptions.None);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool ReturnsBoolean(StatementBlockAst block)
        => block.Traps is null or { Count: 0 } && block.Statements.Count == 1 &&
           block.Statements[0] is ReturnStatementAst returned &&
           PowerShellConstantBooleanDelegateSemanticBinder.TryGetBoolean(returned, out _);

    private static bool SameVariable(VariableExpressionAst first, VariableExpressionAst second)
        => first.VariablePath.UserPath.Equals(second.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase);
}