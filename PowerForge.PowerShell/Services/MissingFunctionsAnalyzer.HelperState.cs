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
        private readonly Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScriptBlockAst> _scripts = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _writes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _references = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string>? _consumerNames;

        internal string[] DescribeHelpers(MissingFunctionCommand[] commands, IEnumerable<string> approved) =>
            approved.OrderBy(source => source, StringComparer.OrdinalIgnoreCase).Select(source =>
            {
                var selected = commands.Where(c => c.Source.Equals(source, StringComparison.OrdinalIgnoreCase)).ToArray();
                var count = selected.Select(GetInlineFunctionName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var aliases = selected.Count(c => c.IsAlias);
                var variables = StateVariables(source).Count(name => !IsParameterDefaults(name));
                return $"ApprovedModule {source}: {count} helper(s), {aliases} alias(es), {variables} isolated script variable(s).";
            }).ToArray();

        internal void IndexHelpers(IEnumerable<MissingFunctionCommand> functions)
        {
            foreach (var function in functions)
            {
                _owners[OutputName(function)] = function.Source;
                foreach (var variable in ScriptVariables(function.ScriptBlock!.Ast))
                {
                    var name = PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(variable.VariablePath.UserPath);
                    // Explicit literal declarations retain the existing shared binding and conflict checks.
                    if (Allowed.Contains(function.Source + ":" + name)) continue;
                    if (!_references.TryGetValue(function.Source, out var names))
                        _references.Add(function.Source, names = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    names.Add(name);
                    if ((variable.Parent is AssignmentStatementAst assignment &&
                         ReferenceEquals(assignment.Left, variable) && assignment.Operator == TokenKind.Equals) ||
                        variable.Parent is UnaryExpressionAst { TokenKind: TokenKind.PlusPlus or TokenKind.MinusMinus
                            or TokenKind.PostfixPlusPlus or TokenKind.PostfixMinusMinus })
                        _writes.Add(StateName(function.Source, name));
                }
            }
        }

        internal IReadOnlyCollection<string> StateVariables(string source) =>
            _references.TryGetValue(source, out var names) ? names : Array.Empty<string>();

        // Never read a live value from the analysis runspace. Either copy one source
        // literal or leave initialization to the selected functions at runtime.
        internal bool TryBindState(string source, string name, string file, ScriptBlockAst consumer)
        {
            // Logging helpers set parameter defaults for subsequent calls in the
            // merged module. Keep PowerShell's binding with a single writer source.
            var defaults = IsParameterDefaults(name);
            var key = defaults ? name : StateName(source, name);
            if (_data.TryGetValue(key, out var existing))
                return string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase);
            if (!_scripts.TryGetValue(source, out var script))
            {
                if (!File.Exists(file) || !file.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase))
                    return false;
                script = Parser.ParseFile(file, out _, out var errors);
                if (errors.Length != 0 || script.EndBlock is null) return false;
                _scripts.Add(source, script);
            }

            _consumerNames ??= new HashSet<string>(consumer.FindAll(node => node is VariableExpressionAst, true)
                .Cast<VariableExpressionAst>().Select(v => PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(v.VariablePath.UserPath)),
                StringComparer.OrdinalIgnoreCase);
            var deferred = DeferredCallbacks(script);
            if (_consumerNames.Contains(key) || InitializationTouchesState(script, name, deferred))
                return false;

            var initializer = string.Empty;
            foreach (var statement in script.EndBlock!.Statements)
            {
                if (statement is FunctionDefinitionAst) continue;
                if (statement.Find(node => (node is VariableExpressionAst v &&
                        (IsScriptName(v, name) || v.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                        node is CommandAst command && WritesVariable(command, name)) && !InCallback(node, deferred), true) == null)
                    continue;
                // An argument completer stored in a separate variable can read the
                // same immutable table. It is not part of the selected helpers.
                if (statement is AssignmentStatementAst { Operator: TokenKind.Equals,
                        Left: VariableExpressionAst other, Right: CommandExpressionAst { Expression: ScriptBlockExpressionAst } } &&
                    !IsScriptName(other, name) && !other.VariablePath.UserPath.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    statement.Find(node => node is CommandAst command && WritesVariable(command, name), true) is null &&
                    TryReadLiteral(script, name, out _))
                    continue;
                if (initializer.Length != 0 || statement is not AssignmentStatementAst assignment ||
                    assignment.Left is not VariableExpressionAst left || !IsScriptName(left, name) ||
                    assignment.Operator != TokenKind.Equals || assignment.Right.Find(node => !IsLiteralNode(node), true) != null)
                    return false;
                initializer = $"$script:{key} = {assignment.Right.Extent.Text}";
            }
            if (defaults && (initializer.Length != 0 || HasAmbiguousBinding(consumer, name))) return false;
            if (initializer.Length == 0 && !_writes.Contains(StateName(source, name))) return false;
            _data.Add(key, (source, initializer));
            return true;
        }

        // Follow import-time calls, including indirect calls. A helper reached this way
        // can mutate even a literal table without mentioning it at the call site.
        private static bool InitializationTouchesState(ScriptBlockAst script, string name, HashSet<Ast> deferred)
        {
            var statements = script.EndBlock!.Statements;
            var functions = statements.OfType<FunctionDefinitionAst>()
                .ToLookup(f => f.Name.Split(':').Last(), StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<Ast>(statements.Where(s => s is not FunctionDefinitionAst));
            var visited = new HashSet<FunctionDefinitionAst>();
            while (pending.Count != 0)
            {
                var current = pending.Dequeue();
                foreach (CommandAst call in current.FindAll(n => n is CommandAst && !InCallback(n, deferred), true))
                {
                    var target = call.GetCommandName();
                    if (target is null) continue;
                    foreach (var function in functions[target.Split('\\').Last()])
                    {
                        if (!visited.Add(function)) continue;
                        if (function.Body.Find(n => n is VariableExpressionAst v && IsScriptName(v, name) ||
                                n is CommandAst command && WritesVariable(command, name), true) != null)
                            return true;
                        pending.Enqueue(function.Body);
                    }
                }
            }
            return false;
        }

        internal void RewriteHelpers(List<string> definitions)
        {
            if (_references.Count == 0) return;
            for (var index = 0; index < definitions.Count; index++)
            {
                var text = definitions[index];
                var script = Parser.ParseInput(text, out _, out var errors);
                if (errors.Length != 0)
                    throw new InvalidDataException("Unable to parse merged helper for script variable isolation.");
                if (script.EndBlock?.Statements.FirstOrDefault() is not FunctionDefinitionAst function ||
                    !_owners.TryGetValue(function.Name, out var source))
                    continue;

                var result = new StringBuilder(text);
                foreach (var variable in ScriptVariables(function).OrderByDescending(v => v.Extent.StartOffset))
                {
                    var name = PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(variable.VariablePath.UserPath);
                    if (IsParameterDefaults(name) || Allowed.Contains(source + ":" + name)) continue;
                    var key = StateName(source, name);
                    if (!_data.ContainsKey(key))
                        throw new InvalidDataException($"Unresolved script variable '{name}' in '{source}\\{function.Name}'.");
                    result.Remove(variable.Extent.StartOffset, variable.Extent.EndOffset - variable.Extent.StartOffset)
                        .Insert(variable.Extent.StartOffset, variable.Splatted ? "@script:" + key : "${script:" + key + "}");
                }
                definitions[index] = result.ToString();
            }
        }

        private static IEnumerable<VariableExpressionAst> ScriptVariables(Ast ast) =>
            ast.FindAll(node => node is VariableExpressionAst variable && variable.VariablePath.IsScript, true)
                .Cast<VariableExpressionAst>();

        private static string StateName(string source, string name) =>
            "__PF_" + Encode(source) + "_" + Encode(name);

        // Keep ordinary names readable. Escape separators too, so no two
        // source/name pairs can generate the same script variable.
        private static string Encode(string value)
        {
            var result = new StringBuilder();
            foreach (char ch in value)
            {
                if (ch is >= 'a' and <= 'y' or >= 'A' and <= 'Y' or >= '0' and <= '9')
                    result.Append(ch);
                else
                    result.Append('Z').Append(((int)char.ToUpperInvariant(ch)).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            }
            return result.ToString();
        }
    }
}
