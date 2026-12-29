using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    private sealed partial class DonorData
    {
        private readonly Dictionary<string, string> _privateNames = new(StringComparer.OrdinalIgnoreCase);
        internal bool HasRenames => _privateNames.Count > 0;
        internal bool Redirected(string? source, string name) =>
            source != null && _privateNames.ContainsKey(source + "\\" + name);
        internal bool Renamed(MissingFunctionCommand command) => Redirected(command.Source, GetInlineFunctionName(command));
        internal string OutputName(MissingFunctionCommand command) =>
            _privateNames.TryGetValue(command.Source + "\\" + GetInlineFunctionName(command), out var name)
                ? name : GetInlineFunctionName(command);

        // A direct call needs one unambiguous export. When the consumer
        // never calls the name, each donor can keep its own private copy.
        internal void PlanPrivateCommands(MissingFunctionCommand[] functions, ParsedInput consumer,
            List<ApprovedInvocationScope> scopes, IReadOnlyDictionary<string, ApprovedModuleSource> sources,
            MissingFunctionsAnalyzer analyzer)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            foreach (var group in functions.GroupBy(GetInlineFunctionName, comparer))
            {
                string name = group.Key;
                bool direct = consumer.CommandNames.Contains(name, comparer);
                if (group.Select(f => f.Source).Distinct(comparer).Count() < 2 ||
                    group.Any(f => f.IsAlias || f.InlineFunctionName != null)) continue;
                var exports = group.Select(f => f.Source).Distinct(comparer)
                    .Where(owner => sources.TryGetValue(owner, out var selected) &&
                        analyzer.GetOrCreateModuleScopeSession(selected).Module.ExportedCommands.ContainsKey(name))
                    .ToArray();
                if (exports.Length > 1 || (direct && exports.Length != 1)) continue;
                foreach (var f in group)
                {
                    if (!sources.ContainsKey(f.Source) || exports.Contains(f.Source, comparer))
                        continue;

                    var callers = scopes.Where(scope => comparer.Equals(scope.Donor?.Name, f.Source)).ToArray();
                    if (!callers.Any(scope => scope.InvokedNames.Contains(name)) ||
                        callers.Any(scope => scope.LocalFunctionCalls.Contains(name)) ||
                        ReadFunctionAliases(f).Any(alias => callers.Any(scope => scope.InvokedNames.Contains(alias))))
                        continue;
                    string unique = "__PF_" + Encode(f.Source) + "_" + Encode(name);
                    while (scopes.Any(scope => scope.InvokedNames.Contains(unique) ||
                             scope.LocalFunctionCalls.Contains(unique) || scope.DeclaredNames.Contains(unique)))
                        unique += "_";
                    _privateNames[f.Source + "\\" + name] = unique;
                }
            }
        }

        internal string RewritePrivateCommands(MissingFunctionCommand command, string definition)
        {
            var parsed = Parser.ParseInput(definition, out var tokens, out var errors);
            if (errors.Length != 0 || parsed.EndBlock?.Statements.FirstOrDefault() is not FunctionDefinitionAst function)
                throw new InvalidDataException($"Unable to isolate private commands for '{command.Name}'.");

            var edits = new List<(IScriptExtent Span, string Replacement)>();
            if (Renamed(command))
            {
                edits.Add((tokens[1].Extent, OutputName(command)));
                // Function-level aliases would otherwise overwrite the consumer's alias.
                // Parameter aliases are part of the call contract and must survive.
                if (function.Body.ParamBlock != null)
                    foreach (var attribute in function.Body.ParamBlock.Attributes)
                        if (attribute.TypeName.GetReflectionAttributeType() == typeof(System.Management.Automation.AliasAttribute))
                            edits.Add((attribute.Extent, string.Empty));
            }
            foreach (CommandAst call in function.Body.FindAll(n => n is CommandAst, true))
            {
                string? name = call.GetCommandName();
                if (name != null && _privateNames.TryGetValue(command.Source + "\\" + name, out var replacement))
                    edits.Add((call.CommandElements[0].Extent, replacement));
            }
            var result = new StringBuilder(definition);
            foreach (var edit in edits.OrderByDescending(e => e.Span.StartOffset))
                result.Remove(edit.Span.StartOffset, edit.Span.EndOffset - edit.Span.StartOffset)
                    .Insert(edit.Span.StartOffset, edit.Replacement);
            return result.ToString();
        }
    }
}
