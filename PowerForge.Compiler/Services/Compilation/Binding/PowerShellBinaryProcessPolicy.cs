using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Qualifies independent process records for the generated cmdlet's ProcessRecord method.</summary>
internal static class PowerShellBinaryProcessPolicy
{
    internal static bool CanBind(ScriptBlockAst body, PowerShellCompilationCapability capabilities)
    {
        if (capabilities != PowerShellCompilationCapabilities.BinaryModule ||
            body.Parent is not FunctionDefinitionAst { IsFilter: false, IsWorkflow: false } ||
            body.DynamicParamBlock is not null || body.BeginBlock is not null || body.EndBlock is not null ||
            body.GetType().GetProperty("CleanBlock")?.GetValue(body) is not null ||
            body.ProcessBlock is not { Statements.Count: > 0 } process || process.Traps?.Count > 0 ||
            !PowerShellAdvancedFunctionPolicy.IsAdvancedBody(body)) return false;

        // The only local writes admitted here are unconditional, single-assignment
        // declarations. Statement errors must preserve a preceding record's value.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "true", "false", "null" };
        foreach (var parameter in PowerShellParameterSyntax.GetParameters(body))
            // The method prologue runs per record. Recreating a mutable default
            // would discard mutations that belong to the invocation.
            if (parameter.DefaultValue is not null &&
                (parameter.DefaultValue is not ConstantExpressionAst ||
                 parameter.StaticType.IsArray || parameter.StaticType.IsByRef ||
                 !parameter.StaticType.IsValueType && parameter.StaticType != typeof(string) && parameter.StaticType != typeof(object)) ||
                parameter.Name.VariablePath.UserPath.Equals("__recordLocals", StringComparison.OrdinalIgnoreCase) ||
                !names.Add(parameter.Name.VariablePath.UserPath)) return false;
        foreach (var statement in process.Statements.OfType<AssignmentStatementAst>())
        {
            if (statement is not { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
                    Right: CommandExpressionAst { Expression: InvokeMemberExpressionAst } } ||
                !names.Add(target.VariablePath.UserPath)) return false;
        }
        return process.Find(node => node is AssignmentStatementAst assignment && assignment.Parent != process ||
            node is ForEachStatementAst or ScriptBlockExpressionAst or
                FunctionDefinitionAst or CommandAst or ExitStatementAst or BreakStatementAst or ContinueStatementAst ||
            node is UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } ||
            node is VariableExpressionAst variable && !names.Contains(variable.VariablePath.UserPath), true) is null;
    }
}
