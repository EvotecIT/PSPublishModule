using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellConventionalModuleSourceDiscovery
{
    internal static bool IsPublicFileExport(CommandAst export) =>
        export.CommandElements.Count == 3 &&
        export.CommandElements[2] is MemberExpressionAst { Static: false,
            Expression: VariableExpressionAst { Splatted: false } receiver, Member: StringConstantExpressionAst member } access &&
        access is not InvokeMemberExpressionAst &&
        receiver.VariablePath.UserPath.Equals("Public", StringComparison.OrdinalIgnoreCase) &&
        member.Value.Equals("BaseName", StringComparison.OrdinalIgnoreCase);

    private static bool AddDeclarationDirectory(string folder, string name, HashSet<string> paths, List<string> directories)
    {
        var directory = Path.Combine(folder, name);
        if (!Directory.Exists(directory)) return false;
        PowerShellCompilationPathSafety.EnsureNoLinks(folder, directory, $"Module loader traverses a link at '{directory}'.");
        directories.Add(directory);
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            if (!path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) continue;
            PowerShellCompilationPathSafety.EnsureNoLinks(folder, path, $"Module loader traverses a link at '{path}'.");
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Hidden)) != 0 ||
                WildcardPattern.ContainsWildcardCharacters(path) || !paths.Add(path)) return false;
        }
        return true;
    }

    // Both operands must be arrays, even when a directory contains one script.
    // A scalar FileInfo on the left of + does not concatenate file lists.
    private static PowerShellConventionalModuleSourceDiscoveryResult? DiscoverListDeclarations(
        ParsedSourceDocument document, string folder)
    {
        var paths = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        var directories = new List<string>();
        var dot = ReadDeclarationLoop(document.SyntaxRoot, name => AddDeclarationDirectory(folder, name, paths, directories));
        if (dot is null || paths.Count == 0) return null;
        return new PowerShellConventionalModuleSourceDiscoveryResult(
            paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(), directories.ToArray(),
            Array.Empty<string>(), new[] { new PowerShellConventionalLoaderIdentity(document.Path, dot.Extent.StartOffset) });
    }

    private static CommandAst? ReadDeclarationLoop(ScriptBlockAst root, Func<string, bool> acceptDirectory)
    {
        var statements = root.EndBlock!.Statements;
        if (statements.Count is < 3 or > 5 || statements[statements.Count - 2] is not ForEachStatementAst loop ||
            loop.Flags != ForEachFlags.None || loop.Label is not null || loop.Body.Traps is { Count: > 0 } ||
            loop.Variable.VariablePath.UserPath.ToUpperInvariant() is not ("IMPORT" or "FILE" or "SCRIPT" or "SOURCE" or "ITEM") ||
            loop.Body.Statements.Count != 1 ||
            !IsDeclarationImport(loop.Body.Statements[0]) ||
            GetDirectDotSourceLoaders(loop).SingleOrDefault() is not { } dot ||
            dot.CommandElements[0] is not MemberExpressionAst { Static: false, Expression: VariableExpressionAst { Splatted: false } } access ||
            access is InvokeMemberExpressionAst || root.Find(node => node is TrapStatementAst, true) is not null) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = ReadLoaderOptions(statements[0]);
        foreach (var statement in statements.Take(statements.Count - 2).Skip(options is null ? 0 : 1))
        {
            if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst variable,
                    Right: CommandExpressionAst { Expression: ArrayExpressionAst array } } ||
                array.SubExpression.Statements.Count != 1 ||
                array.SubExpression.Statements[0] is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                pipeline.PipelineElements[0] is not CommandAst { InvocationOperator: TokenKind.Unknown } producer ||
                !string.Equals(producer.GetCommandName(), "Get-ChildItem", StringComparison.OrdinalIgnoreCase) ||
                !TryReadPathPattern(producer, out var pattern, out var literal, out var index) || literal || index != 1)
                return null;
            if (options is not null)
            {
                var args = producer.CommandElements;
                var last = args[1] is CommandParameterAst { Argument: null } ? 3 : 2;
                if (args.Count != last + 1 || args[last] is not VariableExpressionAst { Splatted: true } splat ||
                    !splat.VariablePath.UserPath.Equals(options, StringComparison.OrdinalIgnoreCase)) return null;
                if (!pattern.Replace('\\', '/').EndsWith("/*.ps1", StringComparison.Ordinal)) pattern += "/*.ps1";
            }
            else if (!HasOnlyPathAndErrorAction(producer)) return null;
            var name = variable.VariablePath.UserPath;
            var parts = pattern.Replace('\\', '/').Split('/');
            if (!(name.Equals("Public", StringComparison.OrdinalIgnoreCase) || name.Equals("Private", StringComparison.OrdinalIgnoreCase)) ||
                !names.Add(name) || parts.Length != 2 || !parts[0].Equals(name, StringComparison.OrdinalIgnoreCase) ||
                parts[1] != "*.ps1" || !acceptDirectory(parts[0])) return null;
        }
        var inputs = new List<VariableExpressionAst>();
        if (!names.Contains("Public") || names.Contains(loop.Variable.VariablePath.UserPath) ||
            !TryReadFileEnumerationInputs(loop.Condition, inputs) || inputs.Count != names.Count ||
            !names.SetEquals(inputs.Select(input => input.VariablePath.UserPath))) return null;
        return dot;
    }
    // A single, immutable splat shared by all producers. No evaluated values,
    // provider overrides, recursion or assignments between the list producers.
    private static string? ReadLoaderOptions(StatementAst statement)
    {
        if (statement is not AssignmentStatementAst { Operator: TokenKind.Equals, Left: VariableExpressionAst variable,
                Right: CommandExpressionAst { Expression: HashtableAst table } } ||
            variable.VariablePath.UserPath.ToUpperInvariant() is not ("LOADEROPTIONS" or "DOTSOURCEPARAMS" or "GCIARGS"))
            return null;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in table.KeyValuePairs)
        {
            if (pair.Item1 is not StringConstantExpressionAst key || !keys.Add(key.Value) ||
                pair.Item2 is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                pipeline.GetPureExpression() is not StringConstantExpressionAst value) return null;
            switch (key.Value.ToUpperInvariant())
            {
                case "FILTER" when value.Value == "*.ps1": break;
                case "ERRORACTION" when value.Value.ToUpperInvariant() is "STOP" or "SILENTLYCONTINUE": break;
                default: return null;
            }
        }
        return keys.Contains("Filter") ? variable.VariablePath.UserPath : null;
    }

    // The imported files must still pass the declaration-only proof. A bare
    // rethrow cannot suppress an import error or add observable initialization.
    private static bool IsDeclarationImport(StatementAst statement) =>
        statement is PipelineAst { PipelineElements.Count: 1 } ||
        statement is TryStatementAst { Finally: null, CatchClauses.Count: 1, Body.Statements.Count: 1 } guard &&
        guard.Body.Statements[0] is PipelineAst { PipelineElements.Count: 1 } &&
        guard.CatchClauses[0] is { IsCatchAll: true, Body.Statements.Count: 1 } handler &&
        handler.Body.Statements[0] is ThrowStatementAst { Pipeline: null };

    private static bool HasOnlyPathAndErrorAction(CommandAst producer)
    {
        var args = producer.CommandElements;
        var end = args[1] is CommandParameterAst { Argument: null } ? 3 : 2;
        return args.Count == end || args.Count == end + 2 &&
            args[end] is CommandParameterAst { Argument: null } action &&
            action.ParameterName.Equals("ErrorAction", StringComparison.OrdinalIgnoreCase) &&
            args[end + 1] is StringConstantExpressionAst value &&
            value.Value.ToUpperInvariant() is "STOP" or "SILENTLYCONTINUE";
    }
}
