using System;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    private sealed partial class DonorData
    {
        // Rewriting a direct call does not rewrite a Get-Command guard.
        // Inspect only the Name argument, including positional and array forms.
        internal string? UnsafeLookup(ScriptBlockAst body, MissingFunctionCommand owner,
            ScriptBlockAst consumer, MissingFunctionCommand[] functions)
        {
            string prefix = owner.Source + "\\";
            var names = _privateNames.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(key => key.Substring(prefix.Length)).ToArray();
            if (names.Length == 0) return null;

            foreach (CommandAst lookup in body.FindAll(node => node is CommandAst command &&
                         command.GetCommandName()?.Split('\\').Last().ToLowerInvariant() is "get-command" or "gcm", true))
            {
                var target = BoundArgument(lookup, "Name", true);
                if (target is VariableExpressionAst variable &&
                    HasOnlyLiteralArguments(variable, lookup, owner, body, consumer, functions, names))
                    continue;
                if (target is ArrayLiteralAst array && array.Elements.All(item => Unrelated(item, names)))
                    continue;
                if (!Unrelated(target, names)) return names[0];
            }
            return null;
        }

        private static bool Unrelated(Ast? target, string[] names)
            => target is StringConstantExpressionAst literal &&
               !WildcardPattern.ContainsWildcardCharacters(literal.Value) &&
               !names.Contains(literal.Value, StringComparer.OrdinalIgnoreCase);

        private static Ast? BoundArgument(CommandAst command, string parameter, bool resolve)
        {
            if (command.CommandElements.Any(e => e is VariableExpressionAst { Splatted: true })) return null;
            try
            {
                var binding = StaticParameterBinder.BindCommand(command, resolve);
                return binding.BindingExceptions.Count == 0 &&
                       binding.BoundParameters.TryGetValue(parameter, out var value) ? value.Value : null;
            }
            catch (RuntimeException) { return null; }
        }

        // A helper can look up the caller's command to read its version.
        // Only accept a direct first-statement lookup of an unchanged string
        // parameter supplied by name at every call site in the merged module.
        private static bool HasOnlyLiteralArguments(VariableExpressionAst variable, CommandAst lookup,
            MissingFunctionCommand owner, ScriptBlockAst body, ScriptBlockAst consumer,
            MissingFunctionCommand[] functions, string[] names)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            string parameter = variable.VariablePath.UserPath;
            if (!variable.VariablePath.IsUnqualified || owner.IsAlias || ReadFunctionAliases(owner).Any() ||
                body.ParamBlock is null || body.ParamBlock.Parameters.Any(p =>
                    p.DefaultValue?.Find(node => !IsLiteralNode(node), true) != null) ||
                !body.ParamBlock.Parameters.Any(p => comparer.Equals(p.Name.VariablePath.UserPath, parameter) &&
                    p.StaticType == typeof(string)) ||
                body.BeginBlock != null || body.ProcessBlock != null || body.DynamicParamBlock != null ||
                lookup.Parent is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                pipeline.Parent is not AssignmentStatementAst assignment ||
                !ReferenceEquals(body.EndBlock?.Statements.FirstOrDefault(), assignment) ||
                lookup.CommandElements.Any(arg => arg is not (StringConstantExpressionAst or CommandParameterAst) &&
                    !ReferenceEquals(arg, variable)))
                return false;

            string name = GetInlineFunctionName(owner);
            bool found = false;
            foreach (var root in functions.Select(f => f.ScriptBlock!.Ast).Concat(new Ast[] { consumer }))
            {
                foreach (CommandAst call in root.FindAll(n => n is CommandAst, true))
                {
                    if (PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(call, out _, out var aliasTarget) &&
                        comparer.Equals(aliasTarget, name)) return false;
                    if (!comparer.Equals(call.GetCommandName(), name)) continue;
                    if (!Unrelated(BoundArgument(call, parameter, false), names)) return false;
                    found = true;
                }
            }
            return found;
        }
    }
}
