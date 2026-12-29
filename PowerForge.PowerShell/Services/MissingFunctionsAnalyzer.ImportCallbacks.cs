using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation.Language;

namespace PowerForge;

public sealed partial class MissingFunctionsAnalyzer
{
    private sealed partial class DonorData
    {
        private readonly Dictionary<ScriptBlockAst, HashSet<Ast>> _deferred = new();

        // A report definition can hold callbacks and other report definitions.
        // Storing either is inert. Any other use at import makes the whole
        // value reachable, including nested tables and calls via a helper.
        private HashSet<Ast> DeferredCallbacks(ScriptBlockAst script)
        {
            if (_deferred.TryGetValue(script, out var cached)) return cached;
            var statements = script.EndBlock!.Statements;
            var comparer = StringComparer.OrdinalIgnoreCase;
            var stored = new Dictionary<string, List<ExpressionAst>>(comparer);
            var knownKeys = new HashSet<string>(comparer);
            var slots = new HashSet<Ast>();
            var deferred = new HashSet<Ast>();
            foreach (var assignment in statements.OfType<AssignmentStatementAst>())
            {
                if (assignment.Operator != TokenKind.Equals ||
                    assignment.Left is not VariableExpressionAst left ||
                    assignment.Right is not CommandExpressionAst { Redirections.Count: 0 } right)
                    continue;
                var expression = right.Expression;
                if (expression is ConvertExpressionAst cast && comparer.Equals(cast.Type.TypeName.FullName, "ordered"))
                    expression = cast.Child;
                if (expression is not HashtableAst table) continue;

                slots.Add(left);
                var owner = VariableName(left);
                if (!stored.TryGetValue(owner, out var values))
                {
                    stored.Add(owner, values = new List<ExpressionAst>());
                    if (table.KeyValuePairs.All(p => p.Item1 is StringConstantExpressionAst key &&
                            !comparer.Equals(key.Value, "Keys")))
                        knownKeys.Add(owner);
                }
                else knownKeys.Remove(owner);
                foreach (var pair in table.KeyValuePairs)
                {
                    if (pair.Item2 is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                        pipeline.PipelineElements[0] is not CommandExpressionAst { Redirections.Count: 0 } item ||
                        item.Expression is not (ScriptBlockExpressionAst or VariableExpressionAst))
                        continue;
                    values.Add(item.Expression);
                    slots.Add(item.Expression);
                    if (item.Expression is ScriptBlockExpressionAst block)
                        deferred.Add(block);
                }
            }

            if (deferred.Count == 0 || statements.OfType<FunctionDefinitionAst>()
                    .Any(PowerShellAdvancedFunctionPolicy.HasNonLiteralAlias))
                return _deferred[script] = new HashSet<Ast>();
            var functions = ImportFunctions(script);
            var queue = new Queue<Ast>(statements.Where(s => s is not FunctionDefinitionAst));
            var visited = new HashSet<Ast>();
            while (queue.Count != 0 && deferred.Count != 0)
            {
                var current = queue.Dequeue();
                if (!visited.Add(current)) continue;
                foreach (var node in current.FindAll(n => n is CommandAst or VariableExpressionAst or MemberExpressionAst, true))
                {
                    if (slots.Contains(node) || InCallback(node, deferred)) continue;
                    // Dynamic lookup can consume a callback without a variable
                    // reference. Keep the original conservative scan in that case.
                    if (node is MemberExpressionAst memberAccess)
                    {
                        if (memberAccess.Member is not StringConstantExpressionAst property ||
                            comparer.Equals(property.Value, "PSVariable") ||
                            comparer.Equals(property.Value, "ScriptBlock") ||
                            comparer.Equals(property.Value, "NewScriptBlock") ||
                            memberAccess is InvokeMemberExpressionAst invocation &&
                            (IsRuntimeCodeInvocation(invocation) || comparer.Equals(property.Value, "ExpandString")))
                            return _deferred[script] = new HashSet<Ast>();
                        continue;
                    }
                    if (node is CommandAst command)
                    {
                        var target = command.GetCommandName()?.Split('\\').Last();
                        if (PowerShellAliasDefinitionPolicy.IsAliasDefinitionCommand(command) ||
                            PowerShellAliasDefinitionPolicy.TargetsAliasProvider(command, script) ||
                            target?.ToLowerInvariant() is null or "get-variable" or "gv" or "get-item" or "gi"
                            or "get-childitem" or "gci" or "ls" or "dir" or "invoke-expression" or "iex")
                            return _deferred[script] = new HashSet<Ast>();
                        foreach (var function in functions[target])
                            queue.Enqueue(function.Body);
                        continue;
                    }
                    var variable = (VariableExpressionAst)node;
                    if (comparer.Equals(variable.VariablePath.DriveName, "function"))
                        return _deferred[script] = new HashSet<Ast>();
                    if (!stored.TryGetValue(VariableName(variable), out var entries)) continue;
                    // Listing a literal table's keys for completion does not
                    // read its values. A key named Keys shadows the property.
                    if (variable.Parent is MemberExpressionAst { Member: StringConstantExpressionAst member } access &&
                        access is not InvokeMemberExpressionAst && ReferenceEquals(access.Expression, variable) &&
                        comparer.Equals(member.Value, "Keys") && knownKeys.Contains(VariableName(variable)))
                        continue;
                    foreach (var entry in entries)
                    {
                        slots.Remove(entry);
                        deferred.Remove(entry);
                        queue.Enqueue(entry);
                    }
                }
            }
            _deferred.Add(script, deferred);
            return deferred;
        }

        // A function-level alias is available as soon as the function is
        // defined. Imperative alias changes instead disable callback deferral.
        private static ILookup<string, FunctionDefinitionAst> ImportFunctions(ScriptBlockAst script)
            => script.EndBlock!.Statements.OfType<FunctionDefinitionAst>()
                .SelectMany(function => PowerShellAdvancedFunctionPolicy.GetAliases(function)
                    .Concat(new[] { function.Name.Split(':').Last() })
                    .Select(name => (name, function)))
                .ToLookup(pair => pair.name, pair => pair.function, StringComparer.OrdinalIgnoreCase);

        private static string VariableName(VariableExpressionAst variable)
        {
            var path = variable.VariablePath.UserPath;
            const string provider = "variable:";
            if (path.StartsWith(provider, StringComparison.OrdinalIgnoreCase))
                path = path.Substring(provider.Length);
            return PowerShellAssignmentTargetPolicy.GetUnscopedVariableName(path);
        }

        private static bool InCallback(Ast node, HashSet<Ast> deferred)
        {
            if (deferred.Count == 0) return false;
            for (Ast? parent = node.Parent; parent != null; parent = parent.Parent)
                if (deferred.Contains(parent)) return true;
            return false;
        }
    }
}
