using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class ScriptBlockCallbackAnalysis
{
    private static bool IsFactory(InvokeMemberExpressionAst call, Type type) =>
        call.Static && call.Expression is TypeExpressionAst receiver && receiver.TypeName.GetReflectionType() == type &&
        call.Member is StringConstantExpressionAst method && method.Value.Equals("Create", StringComparison.OrdinalIgnoreCase);

    private static bool IsScriptFactory(InvokeMemberExpressionAst call)
    {
        if (!IsFactory(call, typeof(ScriptBlock)) || call.Arguments?.Count != 1) return false;
        // Only accept external file input or a parameter preamble around a caller block.
        if (call.Arguments[0] is not VariableExpressionAst input) return false;
        var binding = Resolve(input);
        if (binding is CommandAst read)
            return string.Equals(read.GetCommandName(), "Get-Content", StringComparison.OrdinalIgnoreCase) &&
                HasSwitch(read, "Raw") && HasSwitch(read, "LiteralPath");
        if (binding is not ArrayExpressionAst array) return false;
        var parts = array.SubExpression.Statements;
        return parts.Count == 4 && Literal(parts[0]) == "param(" && parts[1] is ForEachStatementAst loop &&
            IsParameterList(loop) &&
            Literal(parts[2]) == ")" && parts[3] is PipelineAst last &&
            last.GetPureExpression() is InvokeMemberExpressionAst { Expression: VariableExpressionAst body,
                Member: StringConstantExpressionAst method } &&
            method.Value.Equals("ToString", StringComparison.OrdinalIgnoreCase) &&
            Resolve(body) is ParameterAst p && p.StaticType == typeof(ScriptBlock);

        static string? Literal(StatementAst statement) =>
            ((statement as PipelineAst)?.GetPureExpression() as StringConstantExpressionAst)?.Value;
    }

    private static bool IsParameterList(ForEachStatementAst loop)
    {
        if (loop.Condition is not PipelineAst source ||
            source.GetPureExpression() is not MemberExpressionAst { Expression: VariableExpressionAst input,
                Member: StringConstantExpressionAst property } ||
            !property.Value.Equals("Keys", StringComparison.OrdinalIgnoreCase) ||
            Resolve(input) is not ParameterAst p || !typeof(System.Collections.IDictionary).IsAssignableFrom(p.StaticType))
            return false;
        // The loop may emit parameter names and separators, never executable text.
        var key = loop.Variable.VariablePath.UserPath;
        return loop.Body.Find(node => node switch
        {
            CommandAst or InvokeMemberExpressionAst => true,
            StringConstantExpressionAst text => text.Parent is not MemberExpressionAst,
            ExpandableStringExpressionAst text => text.Value.TrimEnd(',') != "$$($" + key + ")",
            _ => false
        }, true) == null;
    }

    // A PowerShell instance can queue code that the outer command walk never sees.
    // Only accept calls whose input is already analyzed or a literal setting.
    private bool HasKnownPipeline(VariableExpressionAst receiver)
    {
        Ast? scope = receiver.Parent;
        while (scope != null && scope is not ScriptBlockAst) scope = scope.Parent;
        if (scope == null) return false;
        foreach (VariableExpressionAst use in scope.FindAll(n => IsVariable(n, receiver.VariablePath.UserPath), true))
        {
            if (use.Parent is AssignmentStatementAst assignment && assignment.Left == use) continue;
            if (use.Parent is not MemberExpressionAst access || access.Expression != use ||
                access.Member is not StringConstantExpressionAst member) return false;
            if (access is not InvokeMemberExpressionAst call)
            {
                if (member.Value.Equals("Streams", StringComparison.OrdinalIgnoreCase)) continue;
                return false;
            }
            switch (member.Value.ToLowerInvariant())
            {
                case "addscript":
                    if (call.Arguments?.Count != 1) return false;
                    var text = call.Arguments[0];
                    if (text is StringConstantExpressionAst literal)
                    {
                        var script = Parser.ParseInput(literal.Value, out _, out var errors);
                        if (errors.Length != 0 || script.EndBlock?.Statements.Count != 1 ||
                            script.EndBlock.Statements[0] is not AssignmentStatementAst
                            { Left: VariableExpressionAst, Operator: TokenKind.Equals,
                              Right: CommandExpressionAst { Expression: ConstantExpressionAst, Redirections.Count: 0 } } ||
                            script.Find(n => n is CommandAst or InvokeMemberExpressionAst, true) != null) return false;
                    }
                    else if (!IsBlock(text)) return false;
                    break;
                case "addparameter":
                case "addargument":
                case "addstatement":
                case "invoke":
                case "dispose":
                    break;
                default: return false;
            }
            if (call.Parent is MemberExpressionAst chained && chained.Expression == call &&
                (chained is not InvokeMemberExpressionAst { Member: StringConstantExpressionAst next } ||
                 !next.Value.Equals("AddStatement", StringComparison.OrdinalIgnoreCase) ||
                 chained.Parent is MemberExpressionAst)) return false;
        }
        return true;
    }

    private static bool IsExecutable(Ast? binding) =>
        binding is InvokeMemberExpressionAst { Static: true, Expression: TypeExpressionAst type,
            Member: StringConstantExpressionAst method } call &&
        type.TypeName.GetReflectionType() == typeof(System.IO.Path) &&
        string.Equals(method.Value, "Combine", StringComparison.OrdinalIgnoreCase) &&
        call.Arguments?.LastOrDefault() is StringConstantExpressionAst leaf &&
        leaf.Value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool HasSwitch(CommandAst command, string name) =>
        command.CommandElements.OfType<CommandParameterAst>().Any(p =>
            p.ParameterName.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Argument == null);

    private static bool IsModuleOperation(CommandAst command, string name) =>
        string.Equals(command.GetCommandName(), name, StringComparison.OrdinalIgnoreCase) &&
        command.CommandElements.OfType<VariableExpressionAst>().Any(v => Resolve(v) is ParameterAst p &&
            p.StaticType == typeof(string));

    internal bool IsRuntimeModuleInput(CommandAst command, ExpressionAst target)
    {
        if (!_consumer || target is not VariableExpressionAst v || v.Splatted || !v.VariablePath.IsUnqualified ||
            command.GetCommandName()?.ToLowerInvariant() is not ("get-module" or "import-module")) return false;
        var source = Resolve(v);
        if (source is ParameterAst p && p.StaticType == typeof(string) ||
            source is CommandAst lookup && IsModuleOperation(lookup, "Get-Module")) return true;
        return source is InvokeMemberExpressionAst { Static: true, Expression: TypeExpressionAst type,
            Member: StringConstantExpressionAst method } path &&
            type.TypeName.GetReflectionType() == typeof(System.IO.Path) &&
            method.Value.Equals("GetFullPath", StringComparison.OrdinalIgnoreCase) &&
            path.Arguments?.Count == 1 && path.Arguments[0] is VariableExpressionAst input &&
            (Resolve(input) is ParameterAst || IsIterationInput(input));
    }

    private static bool IsIterationInput(VariableExpressionAst input)
    {
        for (Ast? parent = input.Parent; parent != null && parent is not ScriptBlockAst; parent = parent.Parent)
            if (parent is ForEachStatementAst loop && IsVariable(loop.Variable, input.VariablePath.UserPath))
                return loop.Condition is PipelineAst source && source.GetPureExpression() is VariableExpressionAst;
        return false;
    }

    private static string? LookupName(Ast? binding)
    {
        if (binding is not CommandAst command ||
            !string.Equals(command.GetCommandName(), "Get-Command", StringComparison.OrdinalIgnoreCase) ||
            command.CommandElements.Any(e => e is VariableExpressionAst { Splatted: true })) return null;
        string? name = null, module = null;
        var elements = command.CommandElements;
        for (int i = 1; i < elements.Count; i++)
        {
            var key = "name";
            if (elements[i] is CommandParameterAst option)
            {
                if (option.Argument != null || ++i >= elements.Count) return null;
                key = option.ParameterName.ToLowerInvariant();
            }
            if (elements[i] is not StringConstantExpressionAst value ||
                WildcardPattern.ContainsWildcardCharacters(value.Value)) return null;
            switch (key)
            {
                case "name" when name == null: name = value.Value; break;
                case "module" when module == null: module = value.Value; break;
                case "erroraction": break;
                default: return null;
            }
        }
        if (name == null || module == null) return name;
        return name.IndexOf('\\') >= 0 ? null : module + "\\" + name;
    }

    private bool IsCommandLookup(Ast? binding)
    {
        var name = binding is StringConstantExpressionAst literal ? literal.Value : LookupName(binding);
        if (string.IsNullOrEmpty(name)) return false;
        if (name!.IndexOf('\\') > 0)
            return binding is CommandAst && !_approved.Contains(name.Split('\\')[0]);
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^\w+-[\w-]+\z") ||
            name.Equals("Invoke-Expression", StringComparison.OrdinalIgnoreCase)) return false;
        RequiredTargets.Add(name);
        return true;
    }

    // An optional command can be looked up by its qualified name first, then
    // by the same name through a module-filtered lookup.
    private static bool IsEquivalentLookup(AssignmentStatementAst? initial, AssignmentStatementAst alternate)
    {
        if (initial?.Right is not PipelineAst first || first.PipelineElements.Count != 1 ||
            alternate.Operator != TokenKind.Equals || alternate.Right is not PipelineAst second ||
            second.PipelineElements.Count != 1 || second.PipelineElements[0] is not CommandAst command) return false;
        return LookupName(first.PipelineElements[0]) is string original &&
            original.Equals(LookupName(command), StringComparison.OrdinalIgnoreCase);
    }
}
