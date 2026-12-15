using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Qualifies process-only functions for the generated cmdlet's ProcessRecord method.</summary>
internal static class PowerShellBinaryProcessPolicy
{
    private static bool IsReserved(string name)
        => PowerShellAssignmentTargetPolicy.IsAutomaticVariable(name) ||
           PowerShellRuntimeStateIntrinsicPolicy.IsActionPreference(name) ||
           name.EndsWith("Preference", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("__recordLocals", StringComparison.OrdinalIgnoreCase);

    private static bool CanReuseParameter(ParameterAst parameter)
    {
        // The method prologue runs per record. Neither a copied mutable struct
        // nor a newly constructed default would preserve invocation state.
        var type = parameter.StaticType;
        if (type.IsValueType && !type.IsPrimitive && !type.IsEnum &&
            type != typeof(decimal) && type != typeof(DateTime) &&
            type != typeof(TimeSpan) && type != typeof(System.Management.Automation.SwitchParameter))
            return false;
        return parameter.DefaultValue is null ||
               parameter.DefaultValue is ConstantExpressionAst &&
               (type.IsValueType || type == typeof(string) || type == typeof(object));
    }

    private static bool IsSupportedLocalUse(VariableExpressionAst variable)
        => variable.Parent switch
        {
            AssignmentStatementAst assignment => ReferenceEquals(assignment.Left, variable),
            CommandExpressionAst { Parent: PipelineAst { PipelineElements.Count: 1, Parent: NamedBlockAst } } => true,
            BinaryExpressionAst { Operator: TokenKind.Is or TokenKind.IsNot } test => ReferenceEquals(test.Left, variable),
            InvokeMemberExpressionAst call => call.Arguments?.Contains(variable) == true,
            _ => false
        };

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
            if (!CanReuseParameter(parameter) ||
                IsReserved(parameter.Name.VariablePath.UserPath) ||
                !names.Add(parameter.Name.VariablePath.UserPath)) return false;
        var locals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in process.Statements.OfType<AssignmentStatementAst>())
        {
            if (statement is not { Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
                    Right: CommandExpressionAst { Expression: InvokeMemberExpressionAst } } ||
                IsReserved(target.VariablePath.UserPath) || !names.Add(target.VariablePath.UserPath)) return false;
            locals.Add(target.VariablePath.UserPath);
        }
        return process.Find(node => node is AssignmentStatementAst assignment && assignment.Parent != process ||
            node is ForEachStatementAst or ScriptBlockExpressionAst or
                FunctionDefinitionAst or CommandAst or ExitStatementAst or BreakStatementAst or ContinueStatementAst ||
            node is UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus } ||
            node is VariableExpressionAst variable && (!names.Contains(variable.VariablePath.UserPath) ||
                locals.Contains(variable.VariablePath.UserPath) && !IsSupportedLocalUse(variable)), true) is null;
    }
}
