using System.Management.Automation.Language;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>Compiles a literal alias facade into an import-time method in the manifest's module scope.</summary>
internal sealed class PowerShellStrictAliasModule
{
    private readonly List<(string Command, string Value, string? Alias, bool IgnoreErrors)> _operations = new();
    private readonly List<string> _aliases = new();
    private bool _explicitExport;

    internal static PowerShellStrictAliasModule? Bind(ParsedSourceDocument document, string? framework,
        PowerShellCompilationCapability capabilities, string? manifestPath = null)
    {
        var root = document.SyntaxRoot;
        if (capabilities != PowerShellCompilationCapabilities.BinaryModule || framework != "net10.0" ||
            !document.Path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || document.Errors.Length != 0 ||
            root.ParamBlock is not null || root.BeginBlock is not null || root.ProcessBlock is not null ||
            root.DynamicParamBlock is not null || PowerShellSourceParser.HasUsingStatements(root) ||
            root.ScriptRequirements is not null || root.GetType().GetProperty("CleanBlock")?.GetValue(root) is not null ||
            root.EndBlock is not { Unnamed: true, Statements.Count: > 0 } block || block.Traps?.Count > 0)
            return null;

        var result = new PowerShellStrictAliasModule();
        foreach (var statement in block.Statements)
        {
            if (statement is not PipelineAst { PipelineElements.Count: 1 } pipeline ||
                PowerShellCommandRegionSemanticBinder.IsBackground(pipeline) ||
                pipeline.PipelineElements[0] is not CommandAst { Redirections.Count: 0, InvocationOperator: TokenKind.Unknown } command ||
                command.CommandElements[0] is not StringConstantExpressionAst name)
                return null;
            var args = command.CommandElements;
            if (name.Value.Equals("Export-ModuleMember", StringComparison.OrdinalIgnoreCase))
            {
                if (!ReferenceEquals(statement, block.Statements.Last()) ||
                    args.Count != 3 || !Parameter(args[1], "Alias") || result._aliases.Count == 0)
                    return null;
                var exports = args[2] is ArrayLiteralAst array ? array.Elements.Cast<CommandElementAst>() : new[] { args[2] };
                if (!exports.Select(item => (item as StringConstantExpressionAst)?.Value)
                    .SequenceEqual(result._aliases, StringComparer.OrdinalIgnoreCase)) return null;
                result._explicitExport = true;
            }
            else if (name.Value.Equals("Write-Warning", StringComparison.OrdinalIgnoreCase) &&
                     args.Count == 3 && Parameter(args[1], "Message") &&
                     args[2] is StringConstantExpressionAst { Value.Length: > 0 } message)
                result._operations.Add((name.Value, message.Value, null, false));
            else if (name.Value.Equals("Set-Alias", StringComparison.OrdinalIgnoreCase) && args.Count is 5 or 7 &&
                     Parameter(args[1], "Name") && args[2] is StringConstantExpressionAst alias &&
                     Parameter(args[3], "Value") && args[4] is StringConstantExpressionAst target &&
                     Regex.IsMatch(alias.Value, @"\A[A-Za-z][A-Za-z0-9_-]*\z") &&
                     (args.Count == 5
                         ? Regex.IsMatch(target.Value, @"\A[A-Za-z0-9_.-]+\\[A-Za-z][A-Za-z0-9_-]*\z")
                         : Parameter(args[5], "ErrorAction") && args[6] is StringConstantExpressionAst action &&
                           action.Value.Equals("Ignore", StringComparison.OrdinalIgnoreCase) &&
                           Regex.IsMatch(target.Value, @"\A[A-Za-z]+-[A-Za-z][A-Za-z0-9_]*\z")) &&
                     !result._aliases.Contains(alias.Value, StringComparer.OrdinalIgnoreCase))
            {
                result._aliases.Add(alias.Value);
                result._operations.Add((name.Value, target.Value, alias.Value, args.Count == 7));
            }
            else return null;
        }

        var manifest = PowerShellCompiledModuleManifest.ResolveSourceManifest(document.Path, manifestPath);
        if (result._aliases.Count == 0 || !File.Exists(manifest) || !string.Equals(PowerShellCompiledModuleManifest.ReadRootModule(manifest),
                Path.GetFileName(document.Path), StringComparison.OrdinalIgnoreCase) ||
            ModuleManifestValueReader.ReadTopLevelModuleReferencePaths(manifest, "NestedModules").Any() ||
            ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifest, "FunctionsToExport") is not { Length: 0 } ||
            ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifest, "CmdletsToExport") is not { Length: 0 } ||
            ModuleManifestValueReader.ReadTopLevelLiteralStringOrArrayOrThrow(manifest, "AliasesToExport") is not { } aliases ||
            !aliases.SequenceEqual(result._aliases, StringComparer.OrdinalIgnoreCase))
            return null;
        return result;
    }

    private static bool Parameter(CommandElementAst syntax, string name)
        => syntax is CommandParameterAst { Argument: null } parameter &&
           parameter.ParameterName.Equals(name, StringComparison.OrdinalIgnoreCase);

    internal static bool IsInitializer(PowerShellTypedCompilationResult typed)
        => typed.Methods.Length == 1 &&
           typed.Methods[0] is { IsModuleInitializer: true, GeneratedName: "OnImport", SourceName: "<script>" };

    internal PowerShellTypedCompilationResult Emit(ParsedSourceDocument document, string ns, string typeName)
    {
        // Preserve host command discovery. Pass literal data through the SDK rather
        // than parsing a script or embedding the original module in the artifact.
        static string Quote(string text) => PowerShellCSharpLiteral.QuoteString(text);
        var statements = new StringBuilder();
        foreach (var operation in _operations)
        {
            statements.Append("        Invoke(shell.AddCommand(").Append(Quote(operation.Command)).Append(')');
            if (operation.Alias is null)
                statements.Append(".AddParameter(\"Message\", ").Append(Quote(operation.Value));
            else
                statements.Append(".AddParameter(\"Name\", ").Append(Quote(operation.Alias))
                    .Append(").AddParameter(\"Value\", ").Append(Quote(operation.Value));
            if (operation.IgnoreErrors)
                statements.Append(").AddParameter(\"ErrorAction\", ActionPreference.Ignore");
            statements.AppendLine("));");
        }
        var exportCommand = _explicitExport ? "Export-ModuleMember" : @"Microsoft.PowerShell.Core\Export-ModuleMember";
        statements.Append("        Invoke(shell.AddCommand(").Append(Quote(exportCommand)).Append(").AddParameter(\"Alias\", new string[] { ")
            .Append(string.Join(", ", _aliases.Select(Quote))).AppendLine(" }));");
        var source = $$"""
            using System.Management.Automation;
            namespace {{ns}};
            public sealed class {{typeName}} : IModuleAssemblyInitializer
            {
                private static void Invoke(PowerShell shell)
                {
                    shell.Invoke();
                    // A nested SDK pipeline collects nonterminating errors instead of
                    // exposing them to the importer. Never export a partial alias set.
                    if (shell.Streams.Error.Count != 0)
                    {
                        var error = shell.Streams.Error[0];
                        throw new RuntimeException(error.ToString(), error.Exception, error);
                    }
                    shell.Commands.Clear();
                }

                public void OnImport()
                {
                    using var shell = PowerShell.Create(RunspaceMode.CurrentRunspace);
                    var context = shell.AddCommand(@"Microsoft.PowerShell.Utility\Get-Variable")
                        .AddParameter("Name", "ExecutionContext").AddParameter("ValueOnly").Invoke<EngineIntrinsics>()[0];
                    var owner = context.SessionState.Module;
                    if (owner == null || !string.Equals(owner.Path, System.IO.Path.ChangeExtension(GetType().Assembly.Location, ".psd1"),
                        System.StringComparison.OrdinalIgnoreCase))
                        throw new System.InvalidOperationException("Import the alias module through its manifest.");
                    shell.Commands.Clear();
            {{statements}}
                }
            }
            """;
        var method = new PowerShellCompiledMethod("<script>", "OnImport", typeof(void).FullName!,
            Array.Empty<PowerShellCompilationParameter>(), document.SyntaxRoot.Extent.StartLineNumber, document.Path)
        {
            IsModuleInitializer = true,
            GeneratedSource = source
        };
        return new PowerShellTypedCompilationResult(document.Path, ns, typeName, source, new[] { method },
            Array.Empty<PowerShellCompilationDiagnostic>());
    }
}
