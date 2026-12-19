using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation.Language;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    // Match only the named call operator in its declaring consumer function.
    // Donor code and dot-sourcing never inherit these declarations.
    private static bool IsDeclaredCallback(CommandAst call, HashSet<string>? callbacks)
    {
        if (callbacks is null || callbacks.Count == 0 || call.InvocationOperator != TokenKind.Ampersand ||
            call.CommandElements.FirstOrDefault() is not ExpressionAst target)
            return false;

        return CallbackTarget(target) is string name && HasCallbackDeclaration(call, name, callbacks);
    }

    private static string? CallbackTarget(ExpressionAst target)
    {
        if (target is VariableExpressionAst variable && variable.VariablePath.IsUnqualified && !variable.Splatted)
            return variable.VariablePath.UserPath;
        if (target is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } member &&
            target is not InvokeMemberExpressionAst && CallbackTarget(member.Expression) != null ||
            target is IndexExpressionAst index && index.Index is StringConstantExpressionAst or VariableExpressionAst &&
            CallbackTarget(index.Target) != null)
            return "& " + target.Extent.Text;
        return null;
    }

    private static bool IsDeclaredCallback(InvokeMemberExpressionAst call, HashSet<string>? callbacks)
    {
        if (callbacks is null || callbacks.Count == 0 || call.Member is not StringConstantExpressionAst member)
            return false;
        ExpressionAst? variable = null;
        if (!call.Static && member.Value.Equals("Invoke", StringComparison.OrdinalIgnoreCase))
            variable = call.Expression as VariableExpressionAst;
        else if (call.Static && member.Value.Equals("Create", StringComparison.OrdinalIgnoreCase) &&
                 call.Expression is TypeExpressionAst type && type.TypeName.FullName.Equals("scriptblock", StringComparison.OrdinalIgnoreCase) &&
                 call.Arguments?.Count == 1)
            variable = call.Arguments[0];
        return variable != null && CallbackTarget(variable) is string name &&
               HasCallbackDeclaration(call, name + "." + member.Value, callbacks);
    }

    internal static bool HasCallbackDeclaration(Ast call, string target, HashSet<string> callbacks)
    {
        for (Ast? parent = call.Parent; parent != null; parent = parent.Parent)
            if (parent is FunctionDefinitionAst function)
                return callbacks.Contains(function.Name + ":" + target);
        return false;
    }

    private sealed partial class DonorData
    {
        internal HashSet<string> Allowed { get; } = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> Callbacks { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal HashSet<string> CallbacksFor(string? source)
        {
            if (source is null) return Callbacks;
            // A declaration on a consumer function never authorizes a same-named
            // function in a donor. Donor declarations require a module qualifier.
            string prefix = source + "\\";
            return new HashSet<string>(Callbacks.Where(value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(value => value.Substring(prefix.Length)), StringComparer.OrdinalIgnoreCase);
        }
        private readonly Dictionary<string, (string Source, string Assignment)> _data = new(StringComparer.OrdinalIgnoreCase);
        internal IEnumerable<string> Initializers => _data.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.Value.Assignment).Where(text => text.Length > 0);

        internal DonorData(MissingFunctionsOptions options)
        {
            Allowed.UnionWith(options.ApprovedModuleVariable ?? Array.Empty<string>());
            Callbacks.UnionWith(options.ExternalCommandCallback ?? Array.Empty<string>());
        }

        internal bool TryInclude(string source, string name, string file, ScriptBlockAst consumer)
        {
            if (_data.TryGetValue(name, out var existing))
                return string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase);

            if (!File.Exists(file) || !file.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase))
                return false;

            var script = Parser.ParseFile(file, out _, out var errors);
            if (errors.Length != 0 || !TryReadLiteral(script, name, out var assignment)) return false;
            if (HasAmbiguousBinding(consumer, name) || HasAmbiguousBinding(script, name)) return false;
            if (consumer.Find(node => node is VariableExpressionAst v && IsScriptName(v, name), true) != null)
            {
                if (!TryReadLiteral(consumer, name, out var local) ||
                    !SameLiteral(assignment.Right, local.Right)) return false;

                _data.Add(name, (source, string.Empty));
                return true;
            }

            _data.Add(name, (source, assignment.Extent.Text));
            return true;
        }

        private static bool SameLiteral(Ast first, Ast second)
        {
            // Keep token boundaries and quoted whitespace, including here-string contents.
            static IEnumerable<string> Tokens(Ast value)
            {
                Parser.ParseInput(value.Extent.Text, out var tokens, out _);
                return tokens.Where(token => token.Kind != TokenKind.Comment && token.Kind != TokenKind.NewLine)
                    .Select(token => token.Text);
            }
            return Tokens(first).SequenceEqual(Tokens(second), StringComparer.Ordinal);
        }

        private static bool TryReadLiteral(ScriptBlockAst script, string name, out AssignmentStatementAst result)
        {
            result = null!;
            if (script.EndBlock is null) return false;
            var assignments = script.EndBlock.Statements.OfType<AssignmentStatementAst>()
                .Where(a => a.Left is VariableExpressionAst variable && IsScriptName(variable, name)).ToArray();
            if (assignments.Length != 1 || assignments[0].Operator != TokenKind.Equals ||
                assignments[0].Right.Find(node => !IsLiteralNode(node), true) != null)
                return false;

            // Do not transplant values modified after initialization or by another function.
            foreach (VariableExpressionAst reference in script.FindAll(node =>
                         node is VariableExpressionAst v && IsScriptName(v, name), true))
            {
                if (ReferenceEquals(reference, assignments[0].Left)) continue;
                Ast target = reference;
                while (target.Parent is MemberExpressionAst member && ReferenceEquals(member.Expression, target) ||
                       target.Parent is IndexExpressionAst index && ReferenceEquals(index.Target, target))
                {
                    if (target.Parent is InvokeMemberExpressionAst) return false;
                    target = target.Parent;
                }
                if (target.Parent is UnaryExpressionAst ||
                    target.Parent is AssignmentStatementAst assignment && ReferenceEquals(assignment.Left, target))
                    return false;
            }

            result = assignments[0];
            return true;
        }

        private static bool HasAmbiguousBinding(ScriptBlockAst script, string name)
        {
            // An unqualified reference could bind to the new script variable. Also reject
            // variable commands that explicitly target it outside a normal assignment.
            return script.Find(node => node switch
            {
                VariableExpressionAst v => v.VariablePath.IsUnqualified &&
                    v.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase),
                CommandAst command => WritesVariable(command, name),
                _ => false
            }, true) != null;
        }

        private static bool WritesVariable(CommandAst command, string name)
        {
            var verb = command.GetCommandName()?.Split('\\').Last().ToLowerInvariant();
            if (verb is not ("set-variable" or "new-variable" or "clear-variable" or "remove-variable" or
                "sv" or "nv" or "clv" or "rv" or "set-item" or "remove-item" or "clear-item" or "new-item"))
                return false;
            return command.CommandElements.OfType<StringConstantExpressionAst>().Any(arg =>
                arg.Value.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                arg.Value.Equals("variable:" + name, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsScriptName(VariableExpressionAst variable, string name)
            => variable.VariablePath.UserPath.Equals("script:" + name, StringComparison.OrdinalIgnoreCase);

        // Copy only source literals, never values from a live session or arbitrary executable setup.
        private static bool IsLiteralNode(Ast node) => node switch
        {
            ConstantExpressionAst or HashtableAst or ArrayLiteralAst => true,
            PipelineAst pipeline => pipeline.PipelineElements.Count == 1 && pipeline.Extent.EndOffset == pipeline.PipelineElements[0].Extent.EndOffset,
            CommandExpressionAst expression => expression.Redirections.Count == 0,
            ConvertExpressionAst cast => cast.Type.TypeName.FullName.Equals("ordered", StringComparison.OrdinalIgnoreCase)
                                         && cast.Child is HashtableAst,
            TypeConstraintAst type => type.Parent is ConvertExpressionAst,
            VariableExpressionAst variable => variable.VariablePath.UserPath.ToLowerInvariant() is "true" or "false" or "null",
            _ => false
        };
    }
}
