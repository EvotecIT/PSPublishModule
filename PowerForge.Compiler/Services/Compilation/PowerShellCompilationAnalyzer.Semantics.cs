using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

public sealed partial class PowerShellCompilationAnalyzer
{
    internal static PowerShellCompilationFilePlan[] ApplySemanticEvidence(
        PowerShellCompilationFilePlan[] structural,
        string[] sourcePaths,
        string identityRoot,
        string? targetFramework,
        PowerShellCompilationCapability capabilities)
        => ApplySemanticEvidence(structural, sourcePaths.Select(path => PowerShellSourceParser.ParseFile(path, identityRoot)).ToArray(),
            identityRoot, targetFramework, capabilities, PowerShellCommandSemanticRegistry.Default,
            PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId);

    private static PowerShellCompilationFilePlan[] ApplySemanticEvidence(
        PowerShellCompilationFilePlan[] structural,
        IReadOnlyList<ParsedSourceDocument> sourceDocuments,
        string identityRoot,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        PowerShellCommandSemanticRegistry commandRegistry,
        string semanticProfileId,
        PowerShellNativeDependencyTypes? nativeDependencyTypes = null,
        string? moduleManifestPath = null,
        CancellationToken cancellationToken = default)
    {
        var documents = sourceDocuments.Select(document =>
            document.WithNativeDependencyTypes(nativeDependencyTypes ?? PowerShellNativeDependencyTypes.Empty)).ToArray();
        var documentsByPath = documents.ToDictionary(static document => document.Path, PowerShellCompilationPathSafety.PathComparer);
        var sourceDiagnosticsByPath = documents.ToDictionary(
            static document => document.Path,
            document => PowerShellSourceSemanticValidator.Validate(document, semanticProfileId, capabilities, targetFramework),
            PowerShellCompilationPathSafety.PathComparer);
        if (documents.Length == 1 && structural.Length == 1 && structural[0].Units.Length == 1 &&
            structural[0].Units[0] is { Kind: PowerShellCompilationUnitKind.Script } script &&
            sourceDiagnosticsByPath[documents[0].Path].Length == 0 &&
            PowerShellStrictAliasModule.Bind(documents[0], targetFramework, capabilities, moduleManifestPath) is not null)
        {
            var filePlan = structural[0];
            var initializer = new PowerShellCompilationUnitPlan(script.Name, script.Kind, script.StartLine,
                typeof(void).FullName!, script.Parameters, Array.Empty<PowerShellCompilationDiagnostic>());
            return new[] { new PowerShellCompilationFilePlan(filePlan.FullPath, filePlan.RelativePath, new[] { initializer }, filePlan.Diagnostics) };
        }
        var targets = new List<SemanticUnitTarget>();
        var compilationDocuments = new List<ParsedSourceDocument>(documents);
        var moduleDiagnostics = new List<PowerShellSemanticDiagnostic>();
        var managedModule = capabilities.HasFlag(PowerShellCompilationCapability.RuntimeFreeModuleState)
            ? PowerShellRuntimeFreeModuleDefinition.Discover(documents, moduleDiagnostics,
                new PowerShellCommandSemanticResolver(commandRegistry), capabilities) : null;
        foreach (var document in documents)
            sourceDiagnosticsByPath[document.Path] = sourceDiagnosticsByPath[document.Path]
                .Concat(moduleDiagnostics.Where(diagnostic => diagnostic.Span.DocumentId == document.DocumentId)).ToArray();

        foreach (var file in structural)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!documentsByPath.TryGetValue(Path.GetFullPath(file.FullPath), out var document) || document.Errors.Length > 0)
                continue;
            var functions = PowerShellSourceParser.GetTopLevelFunctions(document.SyntaxRoot, capabilities).ToArray();
            foreach (var unit in file.Units.Where(static unit => unit.Kind == PowerShellCompilationUnitKind.Function))
            {
                var occurrence = file.Units.TakeWhile(candidate => !ReferenceEquals(candidate, unit)).Count(candidate =>
                    candidate.Kind == PowerShellCompilationUnitKind.Function &&
                    candidate.Name.Equals(unit.Name, StringComparison.OrdinalIgnoreCase) &&
                    candidate.StartLine == unit.StartLine);
                var function = functions.Where(candidate =>
                        candidate.Name.Equals(unit.Name, StringComparison.OrdinalIgnoreCase) &&
                        candidate.Body.Extent.StartLineNumber == unit.StartLine)
                    .Skip(occurrence)
                    .FirstOrDefault();
                if (function is not null)
                    targets.Add(new SemanticUnitTarget(
                        file.FullPath,
                        unit,
                        document.DocumentId,
                        document.RootFunctionDeclarations.Single(declaration => ReferenceEquals(declaration.Syntax, function))
                            .GetBindingName(document, capabilities),
                        function.Extent.StartOffset,
                        function.Extent.EndOffset,
                        synthetic: false));
            }

            var scriptUnit = file.Units.FirstOrDefault(static unit => unit.Kind == PowerShellCompilationUnitKind.Script);
            if (scriptUnit is null) continue;
            if (managedModule is not null && managedModule.Document.DocumentId == document.DocumentId)
            {
                targets.Add(new SemanticUnitTarget(file.FullPath, scriptUnit, document.DocumentId,
                    managedModule.Initializer.Name, managedModule.Initializer.Extent.StartOffset,
                    managedModule.Initializer.Extent.EndOffset, synthetic: false));
                continue;
            }
            var statements = GetEndStatements(
                    document.SyntaxRoot,
                    excludeFunctionDefinitions: true,
                    excludeModuleExports: Path.GetExtension(file.FullPath).Equals(".psm1", StringComparison.OrdinalIgnoreCase))
                .Where(static statement => !IsTopLevelDotSource(statement))
                .ToArray();
            var symbolName = "__PowerForgeScript_" + document.DocumentId.Substring(0, 16);
            var parameterBlock = PowerShellSourceParser.GetParameterBlockSource(document.SyntaxRoot.ParamBlock);
            var source = new StringBuilder().Append("function ").Append(symbolName).AppendLine(" {").AppendLine(parameterBlock);
            var mappings = new List<PowerShellRegionSourceRemap>();
            foreach (var statement in statements)
            {
                var start = source.Length;
                source.Append(statement.Extent.Text);
                mappings.Add(new PowerShellRegionSourceRemap(start, source.Length, statement.Extent.StartOffset, statement.Extent.EndOffset));
                source.AppendLine();
            }
            if (statements.Length == 0) source.AppendLine();
            var synthetic = PowerShellSourceParser.Parse(source.Append('}').ToString(),
                document.Path + ".powerforge-analysis.ps1", identityRoot);
            if (capabilities == PowerShellCompilationCapabilities.TypedExecutable)
                synthetic = new ParsedSourceDocument(synthetic.DocumentId, synthetic.Path, synthetic.Text, synthetic.SyntaxRoot,
                    synthetic.Tokens, synthetic.Errors, new PowerShellAuthoredSourceProjection(document, mappings.ToArray()));
            compilationDocuments.Add(synthetic);
            var definition = synthetic.SyntaxRoot.EndBlock!.Statements.OfType<FunctionDefinitionAst>().Single();
            targets.Add(new SemanticUnitTarget(
                file.FullPath,
                scriptUnit,
                synthetic.DocumentId,
                symbolName,
                definition.Extent.StartOffset,
                definition.Extent.EndOffset,
                synthetic: true));
        }

        var semantic = new PowerShellSemanticCompilationPipeline(commandRegistry, semanticProfileId).Compile(
            compilationDocuments, targetFramework, capabilities, nativeDependencyTypes, cancellationToken);
        var result = structural.Select(file => new PowerShellCompilationFilePlan(
            file.FullPath,
            file.RelativePath,
            file.Units.Select(unit => ApplySemanticUnitEvidence(
                file.FullPath,
                unit,
                targets,
                semantic,
                sourceDiagnosticsByPath.TryGetValue(Path.GetFullPath(file.FullPath), out var sourceDiagnostics)
                    ? FilterUnitSourceDiagnostics(file.FullPath, unit, targets, documentsByPath, sourceDiagnostics, capabilities)
                    : Array.Empty<PowerShellSemanticDiagnostic>())).ToArray(),
            file.Diagnostics)).ToArray();
        AttachLocalCallEvidence(structural, result, targets, semantic);
        return result;
    }

    private static PowerShellSemanticDiagnostic[] FilterUnitSourceDiagnostics(string filePath,
        PowerShellCompilationUnitPlan unit, IReadOnlyList<SemanticUnitTarget> targets,
        IReadOnlyDictionary<string, ParsedSourceDocument> documents,
        PowerShellSemanticDiagnostic[] diagnostics, PowerShellCompilationCapability capabilities)
    {
        if (unit.Kind != PowerShellCompilationUnitKind.Function ||
            !diagnostics.Any(static diagnostic => diagnostic.Code == PowerShellCompilationFeatureIds.TypeDefinition) ||
            !documents.TryGetValue(Path.GetFullPath(filePath), out var document))
            return diagnostics;
        var target = targets.FirstOrDefault(candidate => ReferenceEquals(candidate.Unit, unit) &&
            PowerShellCompilationPathSafety.PathEquals(candidate.FilePath, filePath));
        if (target is null || target.Synthetic ||
            !PowerShellSourceSemanticValidator.CanRetainTypesBesideFunction(document,
                target.DeclarationOffset, target.EndOffset, capabilities))
            return diagnostics;
        return diagnostics.Where(static diagnostic => diagnostic.Code != PowerShellCompilationFeatureIds.TypeDefinition).ToArray();
    }

    private static PowerShellCompilationUnitPlan ApplySemanticUnitEvidence(
        string filePath,
        PowerShellCompilationUnitPlan unit,
        IReadOnlyList<SemanticUnitTarget> targets,
        PowerShellSemanticCompilationResult semantic,
        IReadOnlyList<PowerShellSemanticDiagnostic> sourceDiagnostics)
    {
        if (sourceDiagnostics.Count > 0)
        {
            return new PowerShellCompilationUnitPlan(
                unit.Name,
                unit.Kind,
                unit.StartLine,
                typeof(object).FullName!,
                unit.Parameters,
                sourceDiagnostics.Select(diagnostic => CreatePublicSemanticDiagnostic(unit, filePath, null, diagnostic)).ToArray());
        }
        var target = targets.FirstOrDefault(candidate =>
            PowerShellCompilationPathSafety.PathEquals(candidate.FilePath, filePath) &&
            ReferenceEquals(candidate.Unit, unit));
        if (target is null)
            return ReplaceWithSemanticDiagnostic(unit, filePath, "semantic.target.missing", "The semantic pipeline could not identify this compilation unit.", unit.StartLine, 1);

        var lowered = semantic.Lowered.Functions.FirstOrDefault(function =>
            function.Symbol.DocumentId == target.DocumentId &&
            function.Symbol.Name.Equals(target.SymbolName, StringComparison.OrdinalIgnoreCase) &&
            function.Symbol.Declaration.StartOffset == target.DeclarationOffset);
        if (lowered is not null)
        {
            return new PowerShellCompilationUnitPlan(
                unit.Name,
                unit.Kind,
                unit.StartLine,
                lowered.ReturnType.FullName ?? lowered.ReturnType.Name,
                lowered.Parameters.Where(static parameter => !PowerShellTypedLowerer.IsStrictStageType(parameter.ClrType))
                    .Select(static parameter => parameter.Contract).ToArray(),
                Array.Empty<PowerShellCompilationDiagnostic>());
        }

        var analyzed = semantic.Analyzed.Functions.FirstOrDefault(function =>
            function.Symbol.DocumentId == target.DocumentId &&
            function.Symbol.Name.Equals(target.SymbolName, StringComparison.OrdinalIgnoreCase) &&
            function.Symbol.Declaration.StartOffset == target.DeclarationOffset);
        var semanticDiagnostics = semantic.Lowered.Diagnostics.Where(diagnostic =>
                diagnostic.Span.DocumentId == target.DocumentId &&
                diagnostic.Span.StartOffset >= target.DeclarationOffset &&
                diagnostic.Span.StartOffset <= target.EndOffset)
            .ToArray();
        var analyzedFallback = analyzed?.Disposition.Kind != PowerShellExecutionDispositionKind.Typed ? analyzed?.Disposition : null;
        if (analyzedFallback is null && semanticDiagnostics.Length == 0)
            return ReplaceWithSemanticDiagnostic(unit, filePath, "semantic.lowering.missing", "The semantic pipeline did not produce a lowered compilation contract.", unit.StartLine, 1);
        var blockers = semanticDiagnostics.Select(diagnostic => CreatePublicSemanticDiagnostic(unit, filePath, target, diagnostic)).ToList();
        if (analyzedFallback is not null)
        {
            var fallbackFeatureId = analyzedFallback.ReasonCode ?? PowerShellCompilationFeatureIds.FunctionGraph;
            if (!blockers.Any(diagnostic => diagnostic.FeatureId.Equals(fallbackFeatureId, StringComparison.Ordinal)))
            {
                blockers.Add(new PowerShellCompilationDiagnostic(
                    PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                    analyzedFallback.Explanation,
                    filePath,
                    unit.StartLine,
                    1,
                    fallbackFeatureId));
            }
        }
        var retained = blockers
            .GroupBy(static item => item.FeatureId + "\0" + item.Line + "\0" + item.Column, StringComparer.Ordinal)
            .Select(static group => group.First())
            .ToArray();
        return new PowerShellCompilationUnitPlan(
            unit.Name,
            unit.Kind,
            unit.StartLine,
            typeof(object).FullName!,
            unit.Parameters,
            retained);
    }

    private static PowerShellCompilationDiagnostic CreatePublicSemanticDiagnostic(
        PowerShellCompilationUnitPlan unit,
        string filePath,
        SemanticUnitTarget? target,
        PowerShellSemanticDiagnostic semanticDiagnostic)
    {
        var featureId = GetPublicFeatureId(semanticDiagnostic);
        var code = GetPublicDiagnosticCode(featureId, semanticDiagnostic);
        return new PowerShellCompilationDiagnostic(
            code,
            semanticDiagnostic.Message,
            filePath,
            target?.Synthetic == true ? unit.StartLine : semanticDiagnostic.Span.StartLine,
            target?.Synthetic == true ? 1 : semanticDiagnostic.Span.StartColumn,
            featureId);
    }

    private static string GetPublicFeatureId(PowerShellSemanticDiagnostic diagnostic)
        => diagnostic.Code.StartsWith("PSB", StringComparison.Ordinal)
            ? PowerShellCompilationFeatureIds.Resolve(PowerShellCompilationDiagnosticCode.UnsupportedSyntax, diagnostic.Message, null)
            : diagnostic.Code;

    private static PowerShellCompilationDiagnosticCode GetPublicDiagnosticCode(string featureId, PowerShellSemanticDiagnostic diagnostic)
    {
        if (featureId.Equals(PowerShellCompilationFeatureIds.ParameterType, StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.UnsupportedParameterType;
        if (featureId.Equals(PowerShellCompilationFeatureIds.DynamicCommand, StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.DynamicCommandInvocation;
        if (featureId.StartsWith("command.", StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.CommandInvocation;
        if (featureId.Equals(PowerShellCompilationFeatureIds.ScriptBlock, StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.ScriptBlock;
        if (featureId.Equals(PowerShellCompilationFeatureIds.RuntimeScope, StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.RuntimeScope;
        if (diagnostic.Code.Equals("PSB0001", StringComparison.Ordinal))
            return PowerShellCompilationDiagnosticCode.ParseError;
        return PowerShellCompilationDiagnosticCode.UnsupportedSyntax;
    }

    private static PowerShellCompilationUnitPlan ReplaceWithSemanticDiagnostic(
        PowerShellCompilationUnitPlan unit,
        string filePath,
        string featureId,
        string message,
        int line,
        int column)
        => ReplaceUnit(unit, typeof(object), new[]
        {
            new PowerShellCompilationDiagnostic(
                PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                message,
                filePath,
                line,
                column,
                featureId)
        });

    private static bool IsTopLevelDotSource(StatementAst statement)
        => statement is PipelineAst { PipelineElements.Count: 1 } pipeline &&
           pipeline.PipelineElements[0] is CommandAst { InvocationOperator: TokenKind.Dot };

    private sealed class SemanticUnitTarget
    {
        internal SemanticUnitTarget(
            string filePath,
            PowerShellCompilationUnitPlan unit,
            string documentId,
            string symbolName,
            int declarationOffset,
            int endOffset,
            bool synthetic)
        {
            FilePath = filePath;
            Unit = unit;
            DocumentId = documentId;
            SymbolName = symbolName;
            DeclarationOffset = declarationOffset;
            EndOffset = endOffset;
            Synthetic = synthetic;
        }

        internal string FilePath { get; }
        internal PowerShellCompilationUnitPlan Unit { get; }
        internal string DocumentId { get; }
        internal string SymbolName { get; }
        internal int DeclarationOffset { get; }
        internal int EndOffset { get; }
        internal bool Synthetic { get; }
    }
}
