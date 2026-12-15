using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellStrictFileCommandPolicy
{
    internal static PowerShellTypeFact HashResult() => new(typeof(System.Collections.Hashtable),
        PowerShellTypeFactProvenance.Inferred, "Only the hash text of the filesystem result is observed.",
        new Dictionary<string, PowerShellTypeFact>(StringComparer.OrdinalIgnoreCase)
        {
            ["Hash"] = new(typeof(string), PowerShellTypeFactProvenance.Inferred, "Uppercase hexadecimal digest.")
        }, PowerShellDictionaryValueKind.ClosedRecord);

    internal static bool TryGetExistenceTest(CommandAst command, ISet<string>? names, out ExpressionAst path, out bool directory)
    {
        directory = false;
        if (!TryGetPathAndOption(command, names, false, out path, out var literal, out var option, existence: true) ||
            path is not StringConstantExpressionAst text || string.IsNullOrWhiteSpace(text.Value) ||
            text.Value.IndexOf('\0') >= 0 || text.Value.EndsWith("::", StringComparison.Ordinal) ||
            !literal && text.Value.IndexOfAny(new[] { '*', '?', '[', '`' }) >= 0)
            return false;
        // Exists hides path length failures. Keep oversized literals with the
        // provider, whose error behavior differs across hosts and filesystems.
        var filePath = PowerForge.Generated.Runtime.PowerShellStrictFileSystemReader.StripFileSystemProvider(text.Value);
        if (System.Text.Encoding.UTF8.GetByteCount(filePath) >= 4096 ||
            filePath.Split('/', '\\').Any(static part => System.Text.Encoding.UTF8.GetByteCount(part) > 255))
            return false;
        // A drive name may resolve to a session-defined provider. Require an
        // explicit filesystem provider or a relative path without a drive.
        if (text.Value.IndexOf(':') >= 0 && !PowerShellCommandIslandPolicy.IsSafeHostedProviderPath(text))
            return false;
        directory = option == "CONTAINER";
        return true;
    }

    internal static bool TryGetLeafTest(CommandAst command, ISet<string>? names, out ExpressionAst path, out bool literal)
    {
        if (!TryGetPathAndOption(command, names, false, out path, out literal, out _)) return false;
        if (path is StringConstantExpressionAst) return true;
        // A variable alone is not evidence that Test-Path targets a file.
        // The paired operation below supplies a filesystem contract at runtime.
        if (command.Parent.Parent is not ParenExpressionAst { Parent: UnaryExpressionAst unary } ||
            unary.Parent?.Parent?.Parent is not IfStatementAst { Parent: StatementBlockAst block } guard)
            return false;
        var index = block.Statements.IndexOf(guard);
        return index >= 0 && index + 1 < block.Statements.Count &&
            block.Statements[index + 1] is AssignmentStatementAst { Right: PipelineAst { PipelineElements.Count: 1 } read } &&
            read.PipelineElements[0] is CommandAst hash && TryGetFileHash(hash, names, out _, out _, out _);
    }

    internal static bool TryGetFileHash(CommandAst command, ISet<string>? names, out ExpressionAst path,
        out bool literal, out string algorithm)
    {
        if (!TryGetPathAndOption(command, names, true, out path, out literal, out algorithm) ||
            command.Parent.Parent is not AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
                Parent: StatementBlockAst { Parent: TryStatementAst attempt } block
            } assignment || !ReferenceEquals(attempt.Body, block) ||
            !PowerShellStrictCatchObservation.HasContainingUntypedCatch(command) ||
            !HasLeafGuard(assignment, block, names, path, literal))
            return false;

        // A wildcard can return multiple records. Only project Hash in a string,
        // where PowerShell joins those values with the default field separator.
        Ast scope = block;
        while (scope.Parent is not null && scope is not ScriptBlockAst) scope = scope.Parent;
        // The reader assumes Continue and a space separator. Both preferences
        // can be inherited from a parent scope outside this function.
        Ast root = scope;
        while (root.Parent is not null) root = root.Parent;
        if (root.Find(static node =>
            {
                if (node is not VariableExpressionAst variable) return false;
                var name = variable.VariablePath.UserPath;
                var unqualified = name.Substring(name.LastIndexOf(':') + 1);
                return unqualified.Equals("OFS", StringComparison.OrdinalIgnoreCase) ||
                    unqualified.Equals("ErrorActionPreference", StringComparison.OrdinalIgnoreCase);
            }, true) is not null)
            return false;
        var observed = false;
        foreach (VariableExpressionAst variable in scope.FindAll(static item => item is VariableExpressionAst, true))
        {
            if (ReferenceEquals(variable, target)) continue;
            if (!variable.VariablePath.UserPath.Equals(target.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (variable.Extent.StartOffset < assignment.Extent.EndOffset ||
                variable.Parent is not MemberExpressionAst { Static: false, Member: StringConstantExpressionAst key } member ||
                member is InvokeMemberExpressionAst || !ReferenceEquals(member.Expression, variable) ||
                !key.Value.Equals("Hash", StringComparison.OrdinalIgnoreCase) ||
                member.Parent is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst { PipelineElements.Count: 1 } pipe } ||
                pipe.Parent is not StatementBlockAst { Statements.Count: 1, Parent: SubExpressionAst { Parent: ExpandableStringExpressionAst text } } ||
                text.Parent?.Parent?.Parent != block)
                return false;
            observed = true;
        }
        return observed;
    }

    // Missing files normally produce a nonterminating Get-FileHash error. Only
    // compile a read when the same path was just checked and failure exits.
    private static bool HasLeafGuard(AssignmentStatementAst assignment, StatementBlockAst block,
        ISet<string>? names, ExpressionAst path, bool literal)
    {
        var index = block.Statements.IndexOf(assignment);
        if (index <= 0 || block.Statements[index - 1] is not IfStatementAst { Clauses.Count: 1, ElseClause: null } guard)
            return false;
        var (condition, body) = guard.Clauses[0];
        if (body.Statements.Count != 1 || body.Statements[0] is not (ThrowStatementAst or ReturnStatementAst or ExitStatementAst) ||
            condition is not PipelineAst pipeline || pipeline.GetPureExpression() is not UnaryExpressionAst
            {
                TokenKind: TokenKind.Not or TokenKind.Exclaim,
                Child: ParenExpressionAst { Pipeline: PipelineAst { PipelineElements.Count: 1 } test }
            } || test.PipelineElements[0] is not CommandAst command ||
            !TryGetPathAndOption(command, names, false, out var checkedPath, out var checkedLiteral, out _) || literal != checkedLiteral)
            return false;
        return (path, checkedPath) switch
        {
            (VariableExpressionAst first, VariableExpressionAst second) => first.VariablePath.IsUnqualified &&
                first.VariablePath.UserPath.Equals(second.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase),
            (StringConstantExpressionAst first, StringConstantExpressionAst second) => first.Value == second.Value,
            _ => false
        };
    }

    private static bool TryGetPathAndOption(CommandAst command, ISet<string>? names, bool hash,
        out ExpressionAst path, out bool literal, out string option, bool existence = false)
    {
        path = null!;
        literal = false;
        option = string.Empty;
        if (!IsDirectCommand(command, hash ? "Get-FileHash" : "Test-Path", hash ? "Utility" : "Management", names))
            return false;
        var elements = command.CommandElements;
        for (var i = 1; i < elements.Count; i++)
        {
            if (elements[i] is CommandParameterAst { Argument: null } parameter)
            {
                if (++i >= elements.Count) return false;
                if (parameter.ParameterName.Equals(hash ? "Algorithm" : "PathType", StringComparison.OrdinalIgnoreCase))
                {
                    if (option.Length != 0 || elements[i] is not StringConstantExpressionAst value) return false;
                    option = value.Value.ToUpperInvariant();
                    if (hash ? option is not ("SHA256" or "SHA384" or "SHA512") :
                        existence ? option is not ("ANY" or "CONTAINER") : option != "LEAF") return false;
                    continue;
                }
                literal = parameter.ParameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase);
                if (!literal && !parameter.ParameterName.Equals("Path", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (path is not null || elements[i] is not (VariableExpressionAst { Splatted: false } or StringConstantExpressionAst))
                return false;
            if (elements[i] is StringConstantExpressionAst text && text.Value.IndexOf(':') >= 0 &&
                text.Value.IndexOf(':') != 1 && !text.Value.StartsWith("FileSystem::", StringComparison.OrdinalIgnoreCase) &&
                !text.Value.StartsWith("Microsoft.PowerShell.Core\\FileSystem::", StringComparison.OrdinalIgnoreCase))
                return false;
            path = (ExpressionAst)elements[i];
        }
        if (hash && option.Length == 0) option = "SHA256";
        return path is not null && (existence || option.Length > 0);
    }
}
