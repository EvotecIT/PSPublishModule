using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class PowerShellSemanticBinder
{
    // PowerShell evaluates the entire RHS before writing any target. Splitting
    // is equivalent only for independent constants and equal target arity.
    private static AssignmentStatementAst[]? ExpandStrictAssignments(AssignmentStatementAst assignment)
    {
        if (assignment.Operator != TokenKind.Equals || assignment.Left is not ArrayLiteralAst left ||
            assignment.Right is not CommandExpressionAst { Redirections.Count: 0, Expression: ArrayLiteralAst right } ||
            left.Elements.Count != right.Elements.Count ||
            !right.Elements.All(static item => item is ConstantExpressionAst { Value: string or int }) ||
            !left.Elements.All(static item => item is VariableExpressionAst { VariablePath.IsUnqualified: true, Splatted: false } variable &&
                !PowerShellAssignmentTargetPolicy.IsAutomaticVariable(variable.VariablePath.UserPath))) return null;

        var result = new AssignmentStatementAst[left.Elements.Count];
        for (var index = 0; index < result.Length; index++)
        {
            var value = right.Elements[index];
            result[index] = new AssignmentStatementAst(assignment.Extent, (ExpressionAst)left.Elements[index].Copy(),
                TokenKind.Equals, new CommandExpressionAst(value.Extent, (ExpressionAst)value.Copy(), null), assignment.ErrorPosition);
        }
        return result;
    }

    private bool TryBindStrictAssignments(StrictStreamingBinding? binding, ParsedSourceDocument document,
        StatementAst statement, IReadOnlyDictionary<string, PowerShellSemanticSymbolBinding> symbols,
        IReadOnlyDictionary<string, PowerShellLocalCallSignature> functions, ICollection<PowerShellSemanticDiagnostic> diagnostics,
        string? targetFramework, out PowerShellBoundStatement[]? result)
    {
        result = null;
        if (binding is null || statement is not AssignmentStatementAst assignment ||
            ExpandStrictAssignments(assignment) is not { } assignments) return false;
        var bound = new List<PowerShellBoundStatement>();
        foreach (var item in assignments)
        {
            var part = BindStatement(document, item, symbols, functions, diagnostics, false, targetFramework,
                PowerShellCompilationCapabilities.TypedExecutable);
            if (part is null) return true;
            bound.Add(part);
        }
        result = bound.ToArray();
        return true;
    }
}