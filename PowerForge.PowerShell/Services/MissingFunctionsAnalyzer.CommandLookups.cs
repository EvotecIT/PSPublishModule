using System;
using System.Collections.Generic;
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
            var names = _privateNames.Where(pair => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .SelectMany(pair => new[] { pair.Key.Substring(prefix.Length), pair.Value }).ToArray();
            if (names.Length == 0) return null;

            var commands = body.FindAll(node => node is CommandAst, true).Cast<CommandAst>().ToArray();
            var called = commands.Select(c => c.GetCommandName())
                .FirstOrDefault(name => name != null && Redirected(owner.Source, name));
            var lookups = LookupNames(commands);
            foreach (var lookup in commands)
            {
                if (lookup.GetCommandName() is not { } command ||
                    !lookups.Contains(GetUnqualifiedCommandName(command))) continue;
                var target = BoundArgument(AsGetCommand(lookup), "Name", true);
                if (target is VariableExpressionAst variable &&
                    called != null &&
                    HasOnlyLiteralArguments(variable, lookup, owner, body, consumer, functions, names))
                    continue;
                // A general lookup utility can take an arbitrary command name.
                // A dynamic guard in a caller of a renamed helper is ambiguous.
                IEnumerable<Ast?> operands = target is ArrayLiteralAst array ? array.Elements : new[] { target };
                foreach (var operand in operands)
                {
                    if (operand is StringConstantExpressionAst literal)
                    {
                        if (Match(literal.Value, names) is { } match) return match;
                    }
                    else if (called != null) return called;
                }
            }
            return null;
        }

        private static string? Match(string value, string[] names)
        {
            try
            {
                var pattern = new WildcardPattern(value, WildcardOptions.IgnoreCase);
                return names.FirstOrDefault(pattern.IsMatch);
            }
            catch (WildcardPatternException) { return names[0]; }
        }

        private static HashSet<string> LookupNames(CommandAst[] commands)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Get-Command", "gcm" };
            var aliases = new List<(string Alias, string Target)>();
            foreach (var command in commands)
                if (PowerShellAliasDefinitionPolicy.TryGetLiteralDefinition(command, out var alias, out var target))
                    aliases.Add((alias, GetUnqualifiedCommandName(target)));

            bool added;
            do
            {
                added = false;
                foreach (var alias in aliases)
                    if (names.Contains(alias.Target)) added |= names.Add(alias.Alias);
            } while (added);
            return names;
        }

        // The build host does not know aliases defined inside the donor function.
        private static CommandAst AsGetCommand(CommandAst lookup)
        {
            if (string.Equals(lookup.GetCommandName(), "Get-Command", StringComparison.OrdinalIgnoreCase))
                return lookup;
            var elements = lookup.CommandElements.Select((element, index) => index == 0
                ? new StringConstantExpressionAst(element.Extent, @"Microsoft.PowerShell.Core\Get-Command", StringConstantType.BareWord)
                : (CommandElementAst)element.Copy());
            var command = new CommandAst(lookup.Extent, elements, lookup.InvocationOperator, null);
            // StaticParameterBinder expects a parent pipeline even for a single command.
            _ = new PipelineAst(lookup.Extent, command);
            return command;
        }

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
                    arg.Extent.StartOffset != variable.Extent.StartOffset))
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
                    if (BoundArgument(call, parameter, false) is not StringConstantExpressionAst literal ||
                        Match(literal.Value, names) != null) return false;
                    found = true;
                }
            }
            return found;
        }
    }
}
