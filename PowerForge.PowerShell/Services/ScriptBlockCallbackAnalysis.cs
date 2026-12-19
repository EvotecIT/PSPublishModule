using System;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Separates caller-supplied callbacks from computed module command names.</summary>
internal static class ScriptBlockCallbackAnalysis
{
    internal static bool IsKnownCallback(CommandAst command)
    {
        // Dot-sourcing can alter the module scope; only the call operator is a callback boundary.
        if (command.InvocationOperator != TokenKind.Ampersand ||
            command.CommandElements.FirstOrDefault() is not VariableExpressionAst variable ||
            !variable.VariablePath.IsUnqualified)
            return false;

        var name = variable.VariablePath.UserPath;
        ScriptBlockAst? scope = null;
        for (var parent = command.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ScriptBlockAst scriptBlock)
            {
                scope = scriptBlock;
                break;
            }
        }
        if (scope is null)
            return false;

        var parameter = scope.ParamBlock?.Parameters.FirstOrDefault(candidate =>
            string.Equals(candidate.Name.VariablePath.UserPath, name, StringComparison.OrdinalIgnoreCase));
        // A direct literal assignment in the same block dominates later calls.
        // Its body is already visited by the recursive command walk.
        AssignmentStatementAst? initializer = null;
        if (parameter is null)
        {
            Ast? block = command.Parent;
            while (block != null && block is not NamedBlockAst && block != scope)
                block = block.Parent;
            if (block is not NamedBlockAst named || named.Parent != scope || scope.Parent is not FunctionDefinitionAst)
                return false;
            initializer = named.Statements.OfType<AssignmentStatementAst>().FirstOrDefault(a =>
                a.Extent.EndOffset <= command.Extent.StartOffset && a.Operator == TokenKind.Equals &&
                a.Left is VariableExpressionAst left && left.VariablePath.IsUnqualified && IsVariable(left, name) &&
                a.Right is CommandExpressionAst { Expression: ScriptBlockExpressionAst, Redirections.Count: 0 });
            if (initializer is null) return false;
        }
        else if (parameter.StaticType != typeof(ScriptBlock) || parameter.DefaultValue is not null)
            return false;

        // A typed parameter may subsequently be replaced with generated code. Keep the
        // conservative dependency rule when the callback's binding is changed locally.
        return !scope.FindAll(node =>
        {
            if (node is AssignmentStatementAst assignment)
                return assignment != initializer && assignment.Left.FindAll(child => IsVariable(child, name), true).Any();
            if (initializer != null && node is UnaryExpressionAst unary &&
                unary.TokenKind is TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus &&
                IsVariable(unary.Child, name))
                return true;
            if (node is ForEachStatementAst loop)
                return IsVariable(loop.Variable, name);
            if (node is ConvertExpressionAst conversion && conversion.Type.TypeName.FullName.Equals("ref", StringComparison.OrdinalIgnoreCase))
                return conversion.Child.FindAll(child => IsVariable(child, name), true).Any();
            if (node is CommandAst invocation)
            {
                if (initializer != null)
                {
                    if (invocation.InvocationOperator == TokenKind.Dot ||
                        invocation.CommandElements.OfType<CommandParameterAst>().Any(p =>
                            p.ParameterName.EndsWith("Variable", StringComparison.OrdinalIgnoreCase) ||
                            p.ParameterName.ToLowerInvariant() is "ov" or "ev" or "wv" or "iv" or "pv")) return true;
                    var affected = PowerShellVariableRemovalPolicy.ReadAffectedNames(invocation, out _, out bool read);
                    if (!read && affected?.Invoke(name) == true) return true;
                }
                var commandName = invocation.GetCommandName()?.Split('\\').Last();
                return string.Equals(commandName, "Set-Variable", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(commandName, "New-Variable", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(commandName, "sv", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(commandName, "nv", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }, searchNestedScriptBlocks: true).Any();
    }

    private static bool IsVariable(Ast node, string name) =>
        node is VariableExpressionAst variable &&
        string.Equals(variable.VariablePath.UserPath.Split(':').Last(), name, StringComparison.OrdinalIgnoreCase);
}
