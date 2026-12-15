using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerForge;

internal static partial class PowerShellConventionalModuleSourceDiscovery
{
    // Discovery supplies a bounded candidate set. Only the complete parsed set can prove
    // that replacing the pipelines with declarations preserves module initialization.
    internal static ParsedSourceDocument? ProveDeclarations(IReadOnlyList<ParsedSourceDocument> documents)
    {
        if (documents.Count < 2 || DiscoverDeclarations(documents[0]) is not { } found) return null;
        var remaining = new HashSet<string>(found.SourcePaths, PowerShellCompilationPathSafety.PathComparer);
        var byName = documents[0].SyntaxRoot.EndBlock!.Statements.Last() is PipelineAst last &&
            last.PipelineElements[0] is CommandAst export && IsPublicFileExport(export);
        var publicCount = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Get-ChildItem", "ForEach-Object", "Export-ModuleMember" };
        foreach (var file in documents.Skip(1))
        {
            var body = file.SyntaxRoot;
            if (!remaining.Remove(file.Path) || file.Errors.Length != 0 || !IsPlainBody(body)) return null;
            if (byName && string.Equals(Path.GetFileName(Path.GetDirectoryName(file.Path)), "Public", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(file.Path);
                if (!body.EndBlock!.Statements.OfType<FunctionDefinitionAst>()
                    .Any(function => function.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
                publicCount++;
            }
            foreach (var statement in body.EndBlock!.Statements)
            {
                if (statement is not FunctionDefinitionAst function || function.IsFilter || function.IsWorkflow ||
                    function.Name.Contains(':') || !names.Add(function.Name) ||
                    function.Body.ParamBlock?.Attributes.Any(attribute =>
                        attribute.TypeName.FullName.EndsWith("Alias", StringComparison.OrdinalIgnoreCase) ||
                        attribute.TypeName.FullName.EndsWith("AliasAttribute", StringComparison.OrdinalIgnoreCase)) == true)
                    return null;
            }
        }
        return remaining.Count == 0 && (!byName || publicCount > 0) ? documents[0] : null;
    }

    private static bool IsPlainBody(ScriptBlockAst body) =>
        body.ParamBlock is null && body.ScriptRequirements is null && body.UsingStatements.Count == 0 &&
        body.BeginBlock is null && body.ProcessBlock is null && body.DynamicParamBlock is null &&
        body.GetType().GetProperty("CleanBlock")?.GetValue(body) is null &&
        body.EndBlock is { Unnamed: true } end && !(end.Traps?.Count > 0);

    internal static PowerShellConventionalModuleSourceDiscoveryResult? DiscoverDeclarations(ParsedSourceDocument document)
    {
        var root = document.SyntaxRoot;
        if (!document.Path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || document.Errors.Length != 0 ||
            !IsPlainBody(root) || root.EndBlock!.Statements.Count == 0 ||
            root.Find(node => node is RedirectionAst ||
                node is PipelineAst pipeline && pipeline.GetType().GetProperty("Background")?.GetValue(pipeline) is true, true) is not null)
            return null;
        var lists = root.EndBlock.Statements[0] is AssignmentStatementAst;
        // A literal dot-source list has no export side effects. Leave its default
        // exports to the ordinary manifest intersection after proving every file.
        var directOnly = root.EndBlock.Statements.All(statement =>
            statement is PipelineAst { PipelineElements.Count: 1 } pipeline &&
            pipeline.PipelineElements[0] is CommandAst { InvocationOperator: TokenKind.Dot, CommandElements.Count: 1 });
        if (!directOnly)
        {
            if (root.EndBlock.Statements.Count < 2 ||
                root.EndBlock.Statements.Last() is not PipelineAst { PipelineElements.Count: 1 } last ||
                last.PipelineElements[0] is not CommandAst { CommandElements.Count: 3, InvocationOperator: TokenKind.Unknown } export ||
                !string.Equals(export.GetCommandName(), "Export-ModuleMember", StringComparison.OrdinalIgnoreCase) ||
                export.CommandElements[1] is not CommandParameterAst { Argument: null } parameter ||
                !parameter.ParameterName.Equals("Function", StringComparison.OrdinalIgnoreCase)) return null;
            var contract = PowerShellModuleExportContract.TryRead(root);
            if (!(lists && contract is { HasRuntimeControlledExports: true } && IsPublicFileExport(export)) &&
                (contract is not
                    { HasRuntimeControlledExports: false, Commands.Length: 1, Functions.Length: > 0, HasWildcardFunctions: false } exports ||
                !ReferenceEquals(exports.Commands[0], export)))
                return null;
        }

        var folder = Path.GetDirectoryName(document.Path)!;
        if (WildcardPattern.ContainsWildcardCharacters(folder)) return null;
        var paths = new HashSet<string>(PowerShellCompilationPathSafety.PathComparer);
        var directories = new List<string>();
        var loaders = new List<PowerShellConventionalLoaderIdentity>();
        if (lists) return DiscoverListDeclarations(document, folder);
        foreach (var statement in root.EndBlock.Statements.Take(root.EndBlock.Statements.Count - (directOnly ? 0 : 1)))
        {
            if (statement is PipelineAst { PipelineElements.Count: 1 } single &&
                single.PipelineElements[0] is CommandAst { InvocationOperator: TokenKind.Dot, CommandElements.Count: 1 } direct &&
                PowerShellCompilationSourcePathPlanner.TryReadScriptRootLiteral(direct.CommandElements[0], out var relative))
            {
                var name = relative.Replace('\\', '/');
                if (!name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || name.Contains(':') ||
                    name.Contains('`') || WildcardPattern.ContainsWildcardCharacters(name) ||
                    name.Split('/').Any(part => part is "" or "." or "..")) return null;
                var source = Path.GetFullPath(Path.Combine(folder, name));
                PowerShellCompilationPathSafety.EnsureContained(folder, source, $"Source '{source}' escapes the module.");
                PowerShellCompilationPathSafety.EnsureNoLinks(folder, source, $"Module loader traverses a link at '{source}'.");
                if (!File.Exists(source) || !paths.Add(source)) return null;
                continue;
            }
            if (statement is not PipelineAst { PipelineElements.Count: 2 } pipeline ||
                pipeline.PipelineElements[0] is not CommandAst { InvocationOperator: TokenKind.Unknown } producer ||
                pipeline.PipelineElements[1] is not CommandAst { InvocationOperator: TokenKind.Unknown } ||
                !TryReadPathPattern(producer, out var pattern, out var literal, out var index) || literal ||
                index != 1 || producer.CommandElements.Count !=
                    (producer.CommandElements[1] is CommandParameterAst { Argument: null } ? 3 : 2) ||
                GetPipelineDotSourceLoaders(producer, root, declarationsOnly: true).SingleOrDefault() is not { } dot ||
                dot.CommandElements[0] is not MemberExpressionAst { Static: false, Expression: VariableExpressionAst { Splatted: false } } member ||
                member is InvokeMemberExpressionAst)
                return null;

            var parts = pattern.Replace('\\', '/').Split('/');
            if (parts.Length != 2 || parts[1] != "*.ps1" ||
                !(parts[0].Equals("Public", StringComparison.OrdinalIgnoreCase) ||
                  parts[0].Equals("Private", StringComparison.OrdinalIgnoreCase))) return null;
            if (!AddDeclarationDirectory(folder, parts[0], paths, directories)) return null;
            loaders.Add(new PowerShellConventionalLoaderIdentity(document.Path, dot.Extent.StartOffset));
        }
        return paths.Count == 0 ? null : new PowerShellConventionalModuleSourceDiscoveryResult(
            paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            directories.ToArray(), Array.Empty<string>(), loaders.ToArray());
    }
}
