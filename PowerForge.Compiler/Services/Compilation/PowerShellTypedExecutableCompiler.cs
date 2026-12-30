using System.Management.Automation.Language;
using System.Text;

namespace PowerForge;

/// <summary>Compiles one entry script and its contained dot-source closure through the shared semantic pipeline.</summary>
internal static class PowerShellTypedExecutableCompiler
{
    internal static PowerShellTypedExecutableCompilation Compile(
        string entryPointPath,
        IEnumerable<string> sourcePaths,
        PowerShellCompilationPlan plan,
        string targetFramework,
        string semanticProfileId,
        IEnumerable<PowerShellCompilationCommandProviderContract>? commandProviders = null,
        IReadOnlyList<ParsedSourceDocument>? sourceDocuments = null)
        => CompileCore(entryPointPath, sourcePaths, plan, targetFramework, semanticProfileId,
            commandProviders, PowerShellCompilationCapabilities.TypedExecutable, parametersAlreadyBound: false,
            sourceDocuments: sourceDocuments);

    internal static PowerShellTypedExecutableCompilation CompileHybridPreboundEntry(
        string entryPointPath,
        IEnumerable<string> sourcePaths,
        PowerShellCompilationPlan plan,
        string targetFramework,
        string semanticProfileId,
        IEnumerable<PowerShellCompilationCommandProviderContract>? commandProviders = null,
        IReadOnlyList<ParsedSourceDocument>? sourceDocuments = null)
    {
        if (plan.Mode != PowerShellCompilationMode.Hybrid)
            throw new InvalidOperationException("A prebound executable entry requires a Hybrid compilation plan.");
        var entryPoint = Path.GetFullPath(entryPointPath);
        var rootUnit = plan.Files.FirstOrDefault(file =>
                PowerShellCompilationPathSafety.PathEquals(file.FullPath, entryPoint))?
            .Units.SingleOrDefault(static unit => unit.Kind == PowerShellCompilationUnitKind.Script);
        if (rootUnit?.IsCompilable != true)
            throw new InvalidOperationException("A prebound executable entry requires an eligible authored script root.");
        // The authored script has already bound its parameters. Its private entry consumes
        // that frame directly; ordinary native-function binding would create a different
        // invocation ABI and variable owner. Retain the other Hybrid host capabilities.
        var entryCapabilities = PowerShellCompilationCapabilities.HybridExecutable &
                                ~PowerShellCompilationCapability.NativeFunctionBinding;
        return CompileCore(entryPointPath, sourcePaths, plan, targetFramework, semanticProfileId,
            commandProviders, entryCapabilities, parametersAlreadyBound: true, sourceDocuments: sourceDocuments);
    }

    /// <summary>Compiles authored script lifecycle clauses for the native script invocation owner.</summary>
    /// <remarks>This internal lowering route does not admit or package an executable root.</remarks>
    internal static PowerShellTypedExecutableCompilation CompileHybridNativeEntry(
        string entryPointPath, PowerShellCompilationPlan plan, string targetFramework, string semanticProfileId)
        => CompileHybridNativeEntry(entryPointPath, new[] { entryPointPath }, plan, targetFramework, semanticProfileId);

    internal static PowerShellTypedExecutableCompilation CompileHybridNativeEntry(
        string entryPointPath,
        IEnumerable<string> sourcePaths,
        PowerShellCompilationPlan plan,
        string targetFramework,
        string semanticProfileId,
        IReadOnlyList<ParsedSourceDocument>? sourceDocuments = null)
    {
        if (plan.Mode != PowerShellCompilationMode.Hybrid)
            throw new InvalidOperationException("A native script entry requires a Hybrid compilation plan.");
        return CompileCore(entryPointPath, sourcePaths, plan, targetFramework,
            semanticProfileId, null, PowerShellCompilationCapabilities.HybridExecutable,
            parametersAlreadyBound: false, nativeScriptEntry: true, sourceDocuments: sourceDocuments);
    }

    private static PowerShellTypedExecutableCompilation CompileCore(
        string entryPointPath,
        IEnumerable<string> sourcePaths,
        PowerShellCompilationPlan plan,
        string targetFramework,
        string semanticProfileId,
        IEnumerable<PowerShellCompilationCommandProviderContract>? commandProviders,
        PowerShellCompilationCapability capabilities,
        bool parametersAlreadyBound,
        bool nativeScriptEntry = false,
        IReadOnlyList<ParsedSourceDocument>? sourceDocuments = null)
    {
        if (!plan.CanProceed) throw CreatePlanFailure(plan);

        var entryPoint = Path.GetFullPath(entryPointPath);
        var requestedSources = sourcePaths.Select(Path.GetFullPath)
            .Distinct(PowerShellCompilationPathSafety.PathComparer).ToArray();
        var identityRoot = Path.GetDirectoryName(entryPoint) ?? Directory.GetCurrentDirectory();
        var documents = sourceDocuments ?? requestedSources.Select(path =>
            PowerShellSourceParser.ParseFile(path, identityRoot, semanticProfileId)).ToArray();
        ValidateSourceClosure(entryPoint, requestedSources, documents, allowDerivedPaths: nativeScriptEntry);
        var parsed = documents.Select(Parse)
            .ToDictionary(static source => source.Path, PowerShellCompilationPathSafety.PathComparer);
        if (!parsed.TryGetValue(entryPoint, out var entrySource))
            throw new InvalidOperationException("The typed executable entrypoint is not present in its compilation source closure.");

        var definitions = parsed.Values
            .SelectMany(source => GetTopLevelFunctions(source)
                .Select(function => new LocalDefinition(source.Path, function, GetUnit(plan, source.Path, function.Name))))
            .ToArray();
        ValidateDefinitions(definitions, emitTopLevelMethods: !nativeScriptEntry);
        ValidateDependencyTopLevels(parsed.Values, entryPoint);
        ValidateEntryPointDeclarationOrder(entrySource, preserveNativeDeclarationTiming: nativeScriptEntry);
        if (nativeScriptEntry && (PowerShellSourceParser.HasUsingStatements(entrySource.Ast) || entrySource.Ast.ScriptRequirements is not null ||
            entrySource.Ast.EndBlock?.Statements.Any(static statement => statement is TypeDefinitionAst) == true ||
            entrySource.Ast.DynamicParamBlock is not null ||
            entrySource.Ast.GetType().GetProperty("CleanBlock")?.GetValue(entrySource.Ast) is not null))
            throw new InvalidOperationException("Native script-root lowering requires source without types or requirements; dynamic parameters and clean blocks are also unsupported, and dependencies must contain declarations only.");
        if (nativeScriptEntry && entrySource.Ast.Find(node => node is ScriptBlockExpressionAst block &&
                PowerShellSemanticBinder.IsCompiledValueScriptBlock(block, targetFramework), searchNestedScriptBlocks: true) is not null)
            throw new InvalidOperationException("Native script roots cannot create compiled script-block values that require a defining PowerShell module.");

        var statements = entrySource.Ast.EndBlock?.Statements
            .Where(static statement => statement is not FunctionDefinitionAst && !IsTopLevelDotSource(statement))
            .ToArray() ?? Array.Empty<StatementAst>();

        var entryDocument = nativeScriptEntry
            ? CreateNativeEntryDocument(entrySource)
            : CreateEntryDocument(entrySource, statements, identityRoot, parametersAlreadyBound);
        var registry = PowerShellCommandSemanticRegistry.Create(commandProviders);
        var semantic = new PowerShellSemanticCompilationPipeline(registry, semanticProfileId).Compile(
            parsed.Values.Where(source => !nativeScriptEntry)
                .Select(static source => source.Document).Append(entryDocument.Document),
            targetFramework,
            capabilities);
        var emissions = semantic.Lowered.Functions
            .Zip(semantic.Emitted.Methods, static (function, emission) => new SemanticEmission(function, emission))
            .ToArray();
        var entry = emissions.SingleOrDefault(item =>
            item.Function.Symbol.DocumentId == entryDocument.Document.DocumentId &&
            item.Function.Symbol.Name.Equals("Invoke", StringComparison.Ordinal));
        if (entry is null) throw CreateSemanticFailure(semantic, "entrypoint");
        if (!nativeScriptEntry)
        {
            entry.Emission.RegionGraph = PowerShellLoweredRegionGraphBuilder.Remap(
                entry.Emission.RegionGraph,
                entrySource.Document.DocumentId,
                entrySource.Document.Text,
                entryDocument.SourceMappings);
            PowerShellTypedExecutableEntrySourceMapper.Remap(
                entry.Emission,
                entryDocument.Document,
                entrySource.Document,
                entryDocument.SourceMappings);
        }

        var localMethods = new List<PowerShellCSharpMethodEmission>();
        var descriptions = new List<PowerShellCompiledMethod>();
        foreach (var definition in (nativeScriptEntry ? Array.Empty<LocalDefinition>() : definitions)
                     .OrderBy(static definition => definition.Path, PowerShellCompilationPathSafety.PathComparer)
                     .ThenBy(static definition => definition.Function.Extent.StartOffset))
        {
            var documentId = parsed[definition.Path].Document.DocumentId;
            var emitted = emissions.SingleOrDefault(item =>
                item.Function.Symbol.DocumentId == documentId &&
                item.Function.Symbol.Name.Equals(definition.Function.Name, StringComparison.OrdinalIgnoreCase));
            if (emitted is null) throw CreateSemanticFailure(semantic, $"local function '{definition.Function.Name}'");
            localMethods.Add(emitted.Emission);
            descriptions.Add(CreateMethodDescription(definition.Unit, emitted.Function, emitted.Emission, definition.Path));
        }

        var entryUnit = plan.Files.First(file => PowerShellCompilationPathSafety.PathEquals(file.FullPath, entryPoint))
            .Units.SingleOrDefault(static unit => unit.Kind == PowerShellCompilationUnitKind.Script);
        var syntheticNoOpEntry = entryUnit is null;
        if (entryUnit is null)
        {
            if (statements.Length != 0)
                throw new InvalidOperationException("The executable entrypoint has executable statements but no analyzed script unit.");
            // Empty and declaration-only scripts still have a valid no-op process
            // entrypoint. Keep this generated method out of authored-unit counts.
            entryUnit = new PowerShellCompilationUnitPlan("<script>", PowerShellCompilationUnitKind.Script, 1,
                typeof(void).FullName!, entry.Function.Parameters.Select(static parameter => parameter.Contract).ToArray(),
                Array.Empty<PowerShellCompilationDiagnostic>());
        }
        var entryDescription = CreateMethodDescription(entryUnit, entry.Function, entry.Emission, entryPoint);
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            entryDescription.CollectionElementType == typeof(object).FullName)
        {
            var analyzedFunctions = semantic.Analyzed.Functions.ToDictionary(static function => function.Symbol.StableKey, StringComparer.Ordinal);
            var types = PowerShellSuccessOutputTypePolicy.ResolveTypes(analyzedFunctions[entry.Function.Symbol.StableKey], analyzedFunctions);
            if (types.Length > 1 && types.All(type => PowerShellCompilationSemanticRuntimeFreeArtifactObserver.IsFramedScalarType(type.FullName ?? type.Name) ||
                    type == typeof(Generated.Runtime.PowerShellStrictProjectionRecord)))
                entryDescription.ClosedSuccessRecordTypes = types.Select(static type => type.FullName!)
                    .OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        }
        entryDescription.IsSyntheticNoOpExecutableEntry = syntheticNoOpEntry;
        descriptions.Add(entryDescription);
        var declaringType = nativeScriptEntry ? PowerShellHybridNativeEntryEmitter.DeclaringTypeName :
            parametersAlreadyBound ? PowerShellHybridExecutableEntryEmitter.DeclaringTypeName :
            PowerShellTypedExecutableEmitter.DeclaringTypeName;
        foreach (var description in descriptions)
        {
            description.GeneratedDeclaringTypeName = declaringType;
            foreach (var body in description.NestedBodies)
                body.GeneratedDeclaringTypeName = declaringType;
        }
        var reachableCommandProviders = CollectReachableCommandProviders(semantic, entry.Function.Symbol);
        var expressions = semantic.Lowered.Functions
            .SelectMany(static function => PowerShellLoweredTreeEnumerator.EnumerateExpressions(function.Statements))
            .ToArray();
        var runtimeSources = expressions
            .OfType<PowerShellLoweredClrInvocationExpression>()
            .Select(static invocation => invocation.DeclaringType)
            .Where(static type => type == typeof(Generated.Runtime.PowerShellStrictFileSystemReader) ||
                type == typeof(Generated.Runtime.PowerShellStrictTruth) ||
                type == typeof(Generated.Runtime.PowerShellStrictRange) ||
                type == typeof(Generated.Runtime.PowerShellStrictString) ||
                type == typeof(Generated.Runtime.PowerShellScriptCommandError) ||
                type == typeof(Generated.Runtime.PowerShellStrictCsvReader) ||
                type == typeof(Generated.Runtime.PowerShellStrictRecord) ||
                type == typeof(Generated.Runtime.PowerShellStrictPipelineOperations) ||
                type == typeof(Generated.Runtime.PowerShellStrictPipelineComposition) ||
                type == typeof(Generated.Runtime.PowerShellStrictConsoleProgress) ||
                type == typeof(Generated.Runtime.PowerShellStrictProjectionRecord))
            .Select(static type => type.Name).Distinct(StringComparer.Ordinal).ToArray();
        if (semantic.Lowered.Functions.Any(static function =>
                function.Parameters.Any(static parameter => PowerShellTypedLowerer.IsStrictStageType(parameter.ClrType))) &&
            !runtimeSources.Contains(nameof(Generated.Runtime.PowerShellStrictPipelineComposition), StringComparer.Ordinal))
            runtimeSources = runtimeSources.Append(nameof(Generated.Runtime.PowerShellStrictPipelineComposition)).ToArray();
        if (!runtimeSources.Contains(nameof(Generated.Runtime.PowerShellScriptCommandError)) &&
            expressions.OfType<PowerShellLoweredRuntimeStateExpression>().Any(static expression =>
                expression.Kind == PowerShellRuntimeStateIntrinsicKind.CaughtCommandErrorLine))
            runtimeSources = runtimeSources.Append(nameof(Generated.Runtime.PowerShellScriptCommandError)).ToArray();
        if (semantic.Emitted.Methods.Any(static method => method.UsesRuntimeFreeStatementErrors))
            runtimeSources = runtimeSources.Append(nameof(Generated.Runtime.PowerShellStrictStatementErrors)).ToArray();
        return new PowerShellTypedExecutableCompilation(
            new PowerShellTypedExecutableContract(entryDescription, entry.Function.Parameters
                .Select(static parameter => new PowerShellTypedExecutableParameter(parameter.ClrType, parameter.Contract))
                .ToArray()),
            entry.Emission,
            localMethods.ToArray(),
            descriptions.ToArray(),
            reachableCommandProviders,
            semantic.Optimization.ToPublicModel(),
            PowerShellCompilationIrSnapshotBuilder.Create(semantic),
            runtimeSources);
    }

    private static PowerShellCompilationCommandProviderContract[] CollectReachableCommandProviders(
        PowerShellSemanticCompilationResult semantic,
        PowerShellSymbolId entryPoint)
    {
        var reachable = new HashSet<string>(StringComparer.Ordinal) { entryPoint.StableKey };
        bool changed;
        do
        {
            changed = false;
            foreach (var edge in semantic.Analyzed.CallGraph)
                if (reachable.Contains(edge.Caller.StableKey) && reachable.Add(edge.Callee.StableKey))
                    changed = true;
        } while (changed);

        return semantic.Lowered.Functions
            .Where(function => reachable.Contains(function.Symbol.StableKey))
            .SelectMany(function => PowerShellLoweredCommandProviderCollector.Collect(function.Statements))
            .GroupBy(static provider => provider.ProviderId, StringComparer.Ordinal)
            .Select(static group => group.First())
            .OrderBy(static provider => provider.ProviderId, StringComparer.Ordinal)
            .ToArray();
    }

    private static void ValidateSourceClosure(string entryPoint, string[] requestedSources,
        IReadOnlyList<ParsedSourceDocument> documents, bool allowDerivedPaths)
    {
        var reachableSources = PowerShellHybridDependencyResolver.DiscoverDependencies(entryPoint, allowDerivedPaths: allowDerivedPaths,
            sourceDocuments: documents.ToDictionary(static document => document.Path, PowerShellCompilationPathSafety.PathComparer));
        var injected = requestedSources.Except(reachableSources, PowerShellCompilationPathSafety.PathComparer).ToArray();
        var missing = reachableSources.Except(requestedSources, PowerShellCompilationPathSafety.PathComparer).ToArray();
        if (injected.Length == 0 && missing.Length == 0) return;
        var details = injected.Length > 0
            ? $"unreachable source(s): {string.Join(", ", injected.Select(Path.GetFileName))}"
            : $"missing reachable source(s): {string.Join(", ", missing.Select(Path.GetFileName))}";
        throw new InvalidOperationException($"The typed executable compilation source set must exactly match the entrypoint's contained dot-source closure; {details}.");
    }

    private static void ValidateDefinitions(LocalDefinition[] definitions, bool emitTopLevelMethods)
    {
        var duplicate = definitions.GroupBy(static definition => definition.Function.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Typed executable local function '{duplicate.Key}' is declared more than once in the source closure.");
        if (!emitTopLevelMethods) return;
        var generatedCollision = definitions.GroupBy(static definition => PowerShellClrSymbolMapper.MapIdentifier(definition.Function.Name), StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (generatedCollision is not null)
            throw new InvalidOperationException($"Typed executable local functions collide after CLR identifier normalization: {string.Join(", ", generatedCollision.Select(static item => item.Function.Name))}.");
        var entryPointCollision = definitions.FirstOrDefault(static definition =>
            PowerShellClrSymbolMapper.MapIdentifier(definition.Function.Name).Equals("Invoke", StringComparison.Ordinal));
        if (entryPointCollision is not null)
            throw new InvalidOperationException($"Typed executable local function '{entryPointCollision.Function.Name}' collides with the reserved generated entry-point method 'Invoke'.");
    }

    private static void ValidateDependencyTopLevels(IEnumerable<ParsedSource> sources, string entryPoint)
    {
        foreach (var source in sources.Where(source => !PowerShellCompilationPathSafety.PathEquals(source.Path, entryPoint)))
        {
            if (source.Ast.ParamBlock is not null)
                throw new InvalidOperationException($"Typed executable dependency '{source.Path}' declares a parameter block whose dot-source binding semantics are not yet supported.");
            var unsupported = source.Ast.EndBlock?.Statements.FirstOrDefault(static statement =>
                statement is not FunctionDefinitionAst && !IsTopLevelDotSource(statement));
            if (unsupported is not null)
                throw new InvalidOperationException($"Typed executable dependency '{source.Path}' contains executable module-scope statement '{unsupported.GetType().Name}'. Dependencies may declare functions and top-level literal dot-source includes only.");
        }
    }

    private static ExecutableEntryDocument CreateEntryDocument(
        ParsedSource entrySource,
        IEnumerable<StatementAst> statements,
        string identityRoot,
        bool parametersAlreadyBound)
    {
        var parameterBlock = parametersAlreadyBound
            ? GetAlreadyBoundParameterBlock(entrySource.Ast.ParamBlock)
            : PowerShellSourceParser.GetParameterBlockSource(entrySource.Ast.ParamBlock);
        var builder = new StringBuilder().AppendLine("function Invoke {").AppendLine(parameterBlock);
        var mappings = new List<PowerShellRegionSourceRemap>();
        foreach (var statement in statements)
        {
            var startOffset = builder.Length;
            builder.Append(statement.Extent.Text);
            mappings.Add(new PowerShellRegionSourceRemap(
                startOffset,
                builder.Length,
                statement.Extent.StartOffset,
                statement.Extent.EndOffset));
            builder.AppendLine();
        }
        builder.Append('}');
        var parsed = PowerShellSourceParser.Parse(builder.ToString(), entrySource.Path + ".powerforge-entry.ps1", identityRoot);
        var remaps = mappings.ToArray();
        return new ExecutableEntryDocument(
            new ParsedSourceDocument(parsed.DocumentId, parsed.Path, parsed.Text, parsed.SyntaxRoot,
                parsed.Tokens, parsed.Errors, new PowerShellAuthoredSourceProjection(entrySource.Document, remaps),
                guardPackagedPathReads: true),
            remaps);
    }

    private static ExecutableEntryDocument CreateNativeEntryDocument(ParsedSource source)
    {
        // Adapt the authored AST rather than reparsing an inserted function header. All
        // variable/error/command extents keep the authored document, lines and columns.
        var body = (ScriptBlockAst)source.Ast.Copy();
        var function = new FunctionDefinitionAst(source.Ast.Extent, false, false, "Invoke", null, body);
        var block = new StatementBlockAst(source.Ast.Extent, new[] { function }, null);
        var root = new ScriptBlockAst(source.Ast.Extent, null, block, false);
        var document = new ParsedSourceDocument(source.Document.DocumentId, source.Path,
            source.Document.Text, root, source.Document.Tokens, source.Document.Errors,
            nativeScriptRootName: "Invoke", guardPackagedPathReads: true);
        return new ExecutableEntryDocument(document, Array.Empty<PowerShellRegionSourceRemap>());
    }

    private static string GetAlreadyBoundParameterBlock(ParamBlockAst? parameterBlock)
    {
        if (parameterBlock is null) return string.Empty;
        var parameters = parameterBlock.Parameters.Select(parameter =>
        {
            var typeConstraints = parameter.Attributes.OfType<TypeConstraintAst>()
                .Select(static constraint => constraint.Extent.Text);
            return string.Join(" ", typeConstraints.Append(parameter.Name.Extent.Text));
        });
        return string.Join(Environment.NewLine, parameterBlock.Attributes.Select(static attribute => attribute.Extent.Text)
            .Append("param(" + string.Join(", ", parameters) + ")"));
    }

    private static InvalidOperationException CreateSemanticFailure(PowerShellSemanticCompilationResult result, string owner)
    {
        var diagnostic = result.Lowered.Diagnostics.FirstOrDefault(item =>
                             item.Code.Equals(PowerShellCompilationFeatureIds.FunctionGraph, StringComparison.Ordinal) ||
                             item.Message.Contains("cycle", StringComparison.OrdinalIgnoreCase)) ??
                         result.Lowered.Diagnostics.FirstOrDefault();
        return new InvalidOperationException(diagnostic is null
            ? $"The shared semantic compiler did not emit the typed executable {owner}."
            : $"The shared semantic compiler could not emit the typed executable {owner}: {diagnostic.Message}");
    }

    private static PowerShellCompiledMethod CreateMethodDescription(
        PowerShellCompilationUnitPlan unit,
        PowerShellLoweredFunction function,
        PowerShellCSharpMethodEmission method,
        string sourcePath)
    {
        var description = new PowerShellCompiledMethod(
            unit.Name,
            method.GeneratedName,
            method.ReturnType.FullName ?? method.ReturnType.Name,
            unit.Parameters,
            method.SourceSpan.StartLine,
            sourcePath,
            requiresPowerShellStreams: method.RequiresPowerShellStreams,
            requiresPowerShellCommandRegions: method.RequiresPowerShellCommandRegions,
            aliases: function.Aliases.ToArray(),
            requiresPowerShellBoundParameters: method.RequiresPowerShellBoundParameters,
            isAdvancedFunction: function.CommandBinding.IsAdvancedFunction,
            commandBinding: function.CommandBinding,
            requiresPowerShellRuntimeState: method.RequiresPowerShellRuntimeState,
            declaredOutputType: method.DeclaredOutputTypeName,
            sourceColumn: method.SourceSpan.StartColumn,
            sourceEndLine: method.SourceSpan.EndLine,
            sourceEndColumn: method.SourceSpan.EndColumn,
            sourceMap: method.SourceMap,
            commandProviders: method.CommandProviders,
            outputCardinality: method.OutputCardinality,
            outputValueStates: method.OutputValueStates,
            collectionElementType: method.CollectionElementType,
            outputScalarization: method.OutputScalarization,
            hostedRegionSiteCount: method.HostedRegionSiteCount,
            requiresProviderCancellation: method.RequiresProviderCancellation);
        description.GeneratedSource = method.Source;
        description.DocumentId = method.SourceSpan.DocumentId;
        description.NestedBodies = method.NestedBodies;
        description.NativeFunctionBinding = method.NativeFunctionBinding;
        description.DeclaredOutputTypeIsSemanticContract = method.DeclaredOutputType is not null;
        description.SuccessOutputType = method.SuccessOutputType?.FullName ?? string.Empty;
        description.RequiresPowerShellModuleState = method.RequiresPowerShellModuleState;
        description.RequiresPowerShellModuleStateRead = method.RequiresPowerShellModuleStateRead;
        description.RequiresPowerShellModuleStateWrite = method.RequiresPowerShellModuleStateWrite;
        description.RequiresPowerShellStatementErrors = method.RequiresPowerShellStatementErrors;
        description.RequiresPowerShellStopping = method.RequiresPowerShellStopping;
        description.RequiredPowerShellModuleVariables = method.ModuleStateVariableNames;
        description.PowerShellModuleStateReadSiteCount = method.ModuleStateReadSiteCount;
        description.WrittenPowerShellModuleVariables = method.WrittenModuleStateVariableNames;
        description.PowerShellModuleStateWriteSiteCount = method.ModuleStateWriteSiteCount;
        description.RegionGraph = method.RegionGraph;
        return description;
    }

    private static ParsedSource Parse(ParsedSourceDocument document)
    {
        if (document.Errors.Length > 0)
            throw new InvalidOperationException($"Typed executable source '{document.Path}' could not be parsed.");
        return new ParsedSource(document.Path, document);
    }

    private static IEnumerable<FunctionDefinitionAst> GetTopLevelFunctions(ParsedSource source)
        => source.Ast.EndBlock?.Statements.OfType<FunctionDefinitionAst>() ?? Enumerable.Empty<FunctionDefinitionAst>();

    private static PowerShellCompilationUnitPlan GetUnit(PowerShellCompilationPlan plan, string path, string name)
        => plan.Files.First(file => PowerShellCompilationPathSafety.PathEquals(file.FullPath, path))
            .Units.Single(unit => unit.Kind == PowerShellCompilationUnitKind.Function && unit.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsTopLevelDotSource(StatementAst statement)
        => statement is PipelineAst { PipelineElements.Count: 1 } pipeline &&
           pipeline.PipelineElements[0] is CommandAst { InvocationOperator: TokenKind.Dot };

    private static void ValidateEntryPointDeclarationOrder(ParsedSource entrySource, bool preserveNativeDeclarationTiming = false)
    {
        var executableStatementSeen = false;
        foreach (var statement in entrySource.Ast.EndBlock?.Statements.AsEnumerable() ?? Enumerable.Empty<StatementAst>())
        {
            // The native root emits declaration operations at their authored statements.
            // Strict/prebound entrypoints still remove them before executing their compiled body.
            if (preserveNativeDeclarationTiming && (statement is FunctionDefinitionAst || IsTopLevelDotSource(statement))) continue;
            if (statement is FunctionDefinitionAst || IsTopLevelDotSource(statement))
            {
                if (executableStatementSeen)
                    throw new InvalidOperationException(
                        $"Typed executable declaration '{statement.Extent.Text}' at {entrySource.Path}:{statement.Extent.StartLineNumber} appears after executable code. Local functions and dot-source includes must execute before the compiled entrypoint body.");
                continue;
            }
            executableStatementSeen = true;
        }
    }

    private static InvalidOperationException CreatePlanFailure(PowerShellCompilationPlan plan)
    {
        var blockers = plan.Files.SelectMany(static file => file.Diagnostics.Concat(file.Units.SelectMany(static unit => unit.Diagnostics)))
            .Select(static diagnostic => diagnostic.Message)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new InvalidOperationException(blockers.Length == 0
            ? "Strict typed executable generation requires every source-closure unit to be eligible for direct CLR compilation."
            : $"Strict typed executable generation requires every source-closure unit to be eligible. Blockers: {string.Join(" ", blockers)}");
    }

    private sealed class ParsedSource
    {
        internal ParsedSource(string path, ParsedSourceDocument document) { Path = path; Document = document; }
        internal string Path { get; }
        internal ParsedSourceDocument Document { get; }
        internal ScriptBlockAst Ast => Document.SyntaxRoot;
    }

    private sealed class ExecutableEntryDocument
    {
        internal ExecutableEntryDocument(ParsedSourceDocument document, PowerShellRegionSourceRemap[] sourceMappings)
        {
            Document = document;
            SourceMappings = sourceMappings;
        }

        internal ParsedSourceDocument Document { get; }
        internal PowerShellRegionSourceRemap[] SourceMappings { get; }
    }

    private sealed class LocalDefinition
    {
        internal LocalDefinition(string path, FunctionDefinitionAst function, PowerShellCompilationUnitPlan unit)
        { Path = path; Function = function; Unit = unit; }
        internal string Path { get; }
        internal FunctionDefinitionAst Function { get; }
        internal PowerShellCompilationUnitPlan Unit { get; }
    }

    private sealed class SemanticEmission
    {
        internal SemanticEmission(PowerShellLoweredFunction function, PowerShellCSharpMethodEmission emission)
        {
            Function = function;
            Emission = emission;
        }

        internal PowerShellLoweredFunction Function { get; }
        internal PowerShellCSharpMethodEmission Emission { get; }
    }
}

internal sealed class PowerShellTypedExecutableCompilation
{
    internal PowerShellTypedExecutableCompilation(
        PowerShellTypedExecutableContract entryPoint,
        PowerShellCSharpMethodEmission entryPointMethod,
        PowerShellCSharpMethodEmission[] localMethods,
        PowerShellCompiledMethod[] methods,
        PowerShellCompilationCommandProviderContract[] reachableCommandProviders,
        PowerShellCompilationOptimizationEvidence optimization,
        PowerShellCompilationIrSnapshotBundle irSnapshots,
        string[] runtimeSources)
    {
        EntryPoint = entryPoint;
        EntryPointMethod = entryPointMethod;
        LocalMethods = localMethods;
        Methods = methods;
        ReachableCommandProviders = reachableCommandProviders;
        Optimization = optimization;
        IrSnapshots = irSnapshots;
        RuntimeSources = runtimeSources;
    }

    internal PowerShellTypedExecutableContract EntryPoint { get; }
    internal PowerShellCSharpMethodEmission EntryPointMethod { get; }
    internal PowerShellCSharpMethodEmission[] LocalMethods { get; }
    internal PowerShellCompiledMethod[] Methods { get; }
    internal PowerShellCompilationCommandProviderContract[] ReachableCommandProviders { get; }
    internal PowerShellCompilationOptimizationEvidence Optimization { get; }
    internal PowerShellCompilationIrSnapshotBundle IrSnapshots { get; }
    internal string[] RuntimeSources { get; }
}

internal sealed class PowerShellTypedExecutableContract
{
    internal PowerShellTypedExecutableContract(
        PowerShellCompiledMethod method,
        PowerShellTypedExecutableParameter[] parameters)
    {
        Method = method;
        Parameters = parameters ?? Array.Empty<PowerShellTypedExecutableParameter>();
    }

    internal PowerShellCompiledMethod Method { get; }
    internal PowerShellTypedExecutableParameter[] Parameters { get; }
}

internal sealed class PowerShellTypedExecutableParameter
{
    internal PowerShellTypedExecutableParameter(Type clrType, PowerShellCompilationParameter contract)
    {
        ClrType = clrType;
        Contract = contract;
    }

    internal Type ClrType { get; }
    internal PowerShellCompilationParameter Contract { get; }
}
