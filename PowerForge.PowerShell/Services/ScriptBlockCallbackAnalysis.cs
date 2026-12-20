using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Resolves bindings at a call site without evaluating module code.</summary>
internal sealed partial class ScriptBlockCallbackAnalysis
{
    private readonly bool _consumer;
    private readonly ISet<string> _approved;

    internal ScriptBlockCallbackAnalysis(bool consumer, ISet<string> approved)
    {
        _consumer = consumer;
        _approved = approved;
    }

    internal HashSet<string> RequiredTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsKnownCallback(CommandAst command)
    {
        if (command.InvocationOperator != TokenKind.Ampersand ||
            command.CommandElements.FirstOrDefault() is not ExpressionAst target)
            return false;
        if (IsBlock(target)) return true;
        if (!_consumer || target is not VariableExpressionAst variable) return false;
        var binding = Resolve(variable);
        return IsExecutable(binding) || IsCommandLookup(binding) ||
               (binding is CommandAst import && IsModuleOperation(import, "Import-Module") &&
                HasSwitch(import, "PassThru") && command.CommandElements.Count > 1 &&
                command.CommandElements[1] is ExpressionAst body && IsBlock(body));
    }

    internal bool IsKnownInvocation(InvokeMemberExpressionAst call)
    {
        if (call.Member is not StringConstantExpressionAst method) return false;
        if (call.Static)
            return _consumer && IsScriptFactory(call);
        if (method.Value.ToLowerInvariant() is not ("invoke" or "invokereturnasis" or "invokewithcontext"))
            return false;
        if (IsBlock(call.Expression)) return true;
        return _consumer && call.Expression is VariableExpressionAst receiver &&
            Resolve(receiver) is InvokeMemberExpressionAst factory && IsFactory(factory, typeof(PowerShell)) &&
            HasKnownPipeline(receiver);
    }

    private bool IsBlock(ExpressionAst target)
    {
        if (target is ScriptBlockExpressionAst) return true;
        if (_consumer && target is VariableExpressionAst or MemberExpressionAst or IndexExpressionAst &&
            IsGuardedBlock(target)) return true;
        if (target is VariableExpressionAst variable)
        {
            var value = Resolve(variable);
            if (value is ParameterAst parameter)
            {
                if (parameter.StaticType != typeof(ScriptBlock)) return false;
                // Defaults execute module code even when no argument is supplied.
                if (parameter.DefaultValue is ScriptBlockExpressionAst fallback)
                    foreach (CommandAst call in fallback.FindAll(n => n is CommandAst, true))
                        if (call.GetCommandName() is string name) RequiredTargets.Add(name);
                return true;
            }
            if (value is ScriptBlockExpressionAst) return true;
            if (!_consumer) return false;
            if (value is InvokeMemberExpressionAst factory) return IsScriptFactory(factory);
        }
        return false;
    }

    private static bool IsGuardedBlock(ExpressionAst target)
    {
        ExpressionAst root = target;
        while (true)
        {
            if (root is IndexExpressionAst { Index: StringConstantExpressionAst } index) root = index.Target;
            else if (root is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } field &&
                     field is not InvokeMemberExpressionAst) root = field.Expression;
            else break;
        }
        if (root is not VariableExpressionAst) return false;

        for (Ast? parent = target.Parent; parent != null && parent is not FunctionDefinitionAst; parent = parent.Parent)
        {
            if (parent is StatementBlockAst { Parent: IfStatementAst condition } block &&
                condition.Clauses.Any(pair => pair.Item2 == block &&
                    pair.Item1 is PipelineAst pipeline && pipeline.GetPureExpression() is BinaryExpressionAst
                    { Operator: TokenKind.Is, Right: TypeExpressionAst type } test &&
                    type.TypeName.GetReflectionType() == typeof(ScriptBlock) &&
                    test.Left.Extent.Text == target.Extent.Text &&
                    !block.Statements.Any(s => s.Extent.EndOffset <= target.Extent.StartOffset)))
                return true;
        }
        return false;
    }

    // Only traverse inline callbacks. Stored/returned blocks and nested
    // functions can run outside the declaring scope.
    private static Ast? Resolve(VariableExpressionAst variable)
    {
        if (!variable.VariablePath.IsUnqualified || variable.Splatted) return null;
        var name = variable.VariablePath.UserPath;
        for (Ast? node = variable.Parent; node != null; node = node.Parent)
        {
            if (node is not ScriptBlockAst scope) continue;
            var parameters = scope.ParamBlock?.Parameters ?? (scope.Parent as FunctionDefinitionAst)?.Parameters;
            var parameter = parameters?.FirstOrDefault(p => IsVariable(p.Name, name));
            AssignmentStatementAst? initializer = null;
            if (parameter == null)
            {
                for (Ast? current = variable; current != null && current != scope; current = current.Parent)
                {
                    var statements = (current.Parent as StatementBlockAst)?.Statements ??
                        (current.Parent as NamedBlockAst)?.Statements;
                    initializer = statements?.OfType<AssignmentStatementAst>().FirstOrDefault(a =>
                        a.Extent.EndOffset <= current.Extent.StartOffset && a.Operator == TokenKind.Equals &&
                        IsVariable(a.Left is ConvertExpressionAst cast ? cast.Child : a.Left, name));
                    if (initializer != null) break;
                }
            }

            if (HasWrite(scope, name, initializer)) return null;
            if (parameter != null)
                return HasSafeDefault(parameter) ? parameter : null;
            if (initializer != null)
                return initializer.Right switch
                {
                    CommandExpressionAst { Redirections.Count: 0 } right => right.Expression,
                    PipelineAst pipeline when pipeline.PipelineElements.Count == 1 => pipeline.PipelineElements[0],
                    _ => null
                };
            if (scope.Parent is not ScriptBlockExpressionAst { Parent: CommandAst }) break;
        }
        return null;
    }

    private static bool HasSafeDefault(ParameterAst parameter) =>
        parameter.DefaultValue is null or ScriptBlockExpressionAst ||
        parameter.DefaultValue is SubExpressionAst sub && sub.SubExpression.Statements.Count == 1 &&
            sub.SubExpression.Statements[0] is ThrowStatementAst;

    private static bool HasWrite(ScriptBlockAst scope, string name, AssignmentStatementAst? initializer) =>
        scope.Find(node =>
        {
            if (node is AssignmentStatementAst assignment)
                return assignment != initializer && assignment.Left.Find(child => IsVariable(child, name), true) != null &&
                    !IsEquivalentLookup(initializer, assignment);
            if (node is UnaryExpressionAst unary &&
                unary.TokenKind is TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus)
                return IsVariable(unary.Child, name);
            if (node is ForEachStatementAst loop) return IsVariable(loop.Variable, name);
            if (node is ConvertExpressionAst conversion && conversion.Type.TypeName.FullName.Equals("ref", StringComparison.OrdinalIgnoreCase))
                return conversion.Child.Find(child => IsVariable(child, name), true) != null;
            if (node is not CommandAst invocation) return false;
            if (invocation.InvocationOperator == TokenKind.Dot || WritesOutputVariable(invocation, name)) return true;
            var command = invocation.GetCommandName()?.Split('\\').Last().ToLowerInvariant();
            if (command is "set-variable" or "new-variable" or "sv" or "nv" or "clear-variable" or "clv") return true;
            if (command is not ("remove-variable" or "rv" or "remove-item" or "ri" or "rm" or "del" or "erase" or "rd" or "rmdir"))
                return false;
            // A file's FullName is a filesystem path. A computed provider path
            // could instead select Variable:, so keep it conservative.
            var args = invocation.CommandElements;
            if (command == "remove-item" && args.Count >= 3 &&
                args[1] is CommandParameterAst { Argument: null } option &&
                option.ParameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase) &&
                args[2] is MemberExpressionAst { Member: StringConstantExpressionAst member } &&
                member.Value.Equals("FullName", StringComparison.OrdinalIgnoreCase)) return false;
            var affected = PowerShellVariableRemovalPolicy.ReadAffectedNames(invocation, out var enclosing, out _);
            return enclosing || affected?.Invoke(name) == true;
        }, true) != null;

    private static bool WritesOutputVariable(CommandAst command, string name)
    {
        var elements = command.CommandElements;
        for (int i = 1; i < elements.Count; i++)
        {
            if (elements[i] is not CommandParameterAst option ||
                !(option.ParameterName.EndsWith("Variable", StringComparison.OrdinalIgnoreCase) ||
                  option.ParameterName.ToLowerInvariant() is "ov" or "ev" or "wv" or "iv" or "pv")) continue;
            var target = option.Argument ?? elements.ElementAtOrDefault(i + 1);
            if (target is not StringConstantExpressionAst literal ||
                literal.Value.TrimStart('+').Split(':').Last().Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsVariable(Ast node, string name) =>
        node is VariableExpressionAst variable &&
        string.Equals(variable.VariablePath.UserPath.Split(':').Last(), name, StringComparison.OrdinalIgnoreCase);
}
