using System.Management.Automation.Language;
using System.Reflection;

namespace PowerForge;

/// <summary>
/// Translates structurally eligible PowerShell functions into readable typed C# source.
/// </summary>
public sealed partial class PowerShellTypedCompilationTranspiler
{
    private const string TemplateResourceName = "PowerForge.PowerShell.Compilation.TypedLibrary.cs.template";
    private readonly PowerShellCommandSemanticRegistry _commandRegistry;
    private readonly string _semanticProfileId;
    private readonly PowerShellNativeDependencyTypes _nativeDependencyTypes;

    /// <summary>Creates a transpiler with the built-in deterministic command providers.</summary>
    public PowerShellTypedCompilationTranspiler()
        : this(Array.Empty<PowerShellCompilationCommandProviderContract>())
    {
    }

    /// <summary>Creates a transpiler with additional compile-time-only command providers.</summary>
    public PowerShellTypedCompilationTranspiler(IEnumerable<PowerShellCompilationCommandProviderContract> commandProviders)
        : this(commandProviders, PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId)
    {
    }

    /// <summary>Creates a transpiler with additional providers under one exact named semantic profile.</summary>
    public PowerShellTypedCompilationTranspiler(IEnumerable<PowerShellCompilationCommandProviderContract> commandProviders, string semanticProfileId)
        : this(commandProviders, semanticProfileId, PowerShellNativeDependencyTypes.Empty)
    {
    }

    internal PowerShellTypedCompilationTranspiler(IEnumerable<PowerShellCompilationCommandProviderContract> commandProviders, string semanticProfileId,
        PowerShellNativeDependencyTypes nativeDependencyTypes)
    {
        _commandRegistry = PowerShellCommandSemanticRegistry.Create(commandProviders);
        _semanticProfileId = PowerShellCompilationSemanticOracleCatalog.Get(semanticProfileId).ProfileId;
        _nativeDependencyTypes = nativeDependencyTypes;
    }

    /// <summary>Translates all eligible functions in one PowerShell source file.</summary>
    public PowerShellTypedCompilationResult Transpile(
        string sourcePath,
        string namespaceName = "PowerForge.Compiled",
        string typeName = "CompiledPowerShell",
        string? targetFramework = null)
        => TranspileCore(new[] { sourcePath }, namespaceName, typeName, targetFramework, excludedMethods: null, PowerShellCompilationCapabilities.TypedLibrary, _commandRegistry, _semanticProfileId);

    /// <summary>Translates eligible functions from files sharing one PowerShell module scope.</summary>
    public PowerShellTypedCompilationResult Transpile(
        IEnumerable<string> sourcePaths,
        string namespaceName = "PowerForge.Compiled",
        string typeName = "CompiledPowerShell",
        string? targetFramework = null)
        => TranspileCore(sourcePaths, namespaceName, typeName, targetFramework, excludedMethods: null, PowerShellCompilationCapabilities.TypedLibrary, _commandRegistry, _semanticProfileId);

    internal PowerShellTypedCompilationResult TranspileForBinaryModule(
        IEnumerable<string> sourcePaths,
        string namespaceName,
        string typeName,
        string? targetFramework,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapabilities.BinaryModule,
        string? guardedExecutableEntryPath = null,
        bool nativeScriptEntry = false)
        => TranspileCore(
            sourcePaths,
            namespaceName,
            typeName,
            targetFramework,
            excludedMethods: null,
            capabilities,
            _commandRegistry,
            _semanticProfileId,
            _nativeDependencyTypes,
            guardedExecutableEntryPath,
            nativeScriptEntry: nativeScriptEntry);

    internal PowerShellTypedCompilationResult TranspileExcluding(
        IEnumerable<string> sourcePaths,
        string namespaceName,
        string typeName,
        string? targetFramework,
        ISet<string> excludedMethods,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None,
        IReadOnlyCollection<string>? nativeDeclarationTimingSourcePaths = null,
        string? guardedExecutableEntryPath = null,
        IReadOnlyList<ParsedSourceDocument>? analyzedDocuments = null,
        PowerShellCompilationPlan? analysisPlan = null)
        => TranspileCore(sourcePaths, namespaceName, typeName, targetFramework, excludedMethods, capabilities, _commandRegistry, _semanticProfileId,
            _nativeDependencyTypes, guardedExecutableEntryPath, nativeDeclarationTimingSourcePaths, analyzedDocuments: analyzedDocuments, analysisPlan: analysisPlan);

    internal PowerShellTypedCompilationResult TranspileAnalyzed(
        IReadOnlyList<ParsedSourceDocument> documents,
        PowerShellCompilationPlan plan,
        string namespaceName,
        string typeName,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        string? guardedExecutableEntryPath = null,
        bool nativeScriptEntry = false,
        string? moduleManifestPath = null)
        => plan.Mode == PowerShellCompilationMode.Strict && documents.Count == 1 &&
            PowerShellStrictAliasModule.Bind(documents[0], targetFramework, capabilities, moduleManifestPath) is { } aliases
            ? aliases.Emit(documents[0], namespaceName, typeName)
            : TranspileCore(documents.Select(static document => document.Path), namespaceName, typeName, targetFramework,
            excludedMethods: null, capabilities, _commandRegistry, _semanticProfileId, _nativeDependencyTypes,
            guardedExecutableEntryPath, nativeScriptEntry: nativeScriptEntry, analyzedDocuments: documents,
            analysisPlan: plan, moduleManifestPath: moduleManifestPath);

    private static PowerShellTypedCompilationResult TranspileCore(
        IEnumerable<string> sourcePaths,
        string namespaceName,
        string typeName,
        string? targetFramework,
        ISet<string>? excludedMethods,
        PowerShellCompilationCapability capabilities,
        PowerShellCommandSemanticRegistry commandRegistry,
        string semanticProfileId,
        PowerShellNativeDependencyTypes? nativeDependencyTypes = null,
        string? guardedExecutableEntryPath = null,
        IReadOnlyCollection<string>? nativeDeclarationTimingSourcePaths = null,
        bool nativeScriptEntry = false,
        IReadOnlyList<ParsedSourceDocument>? analyzedDocuments = null,
        PowerShellCompilationPlan? analysisPlan = null,
        string? moduleManifestPath = null)
    {
        if (sourcePaths is null)
            throw new ArgumentNullException(nameof(sourcePaths));
        if (string.IsNullOrWhiteSpace(namespaceName))
            throw new ArgumentException("A generated namespace is required.", nameof(namespaceName));
        if (string.IsNullOrWhiteSpace(typeName))
            throw new ArgumentException("A generated type name is required.", nameof(typeName));

        var fullPaths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path.Trim().Trim('"')))
            .Distinct(PowerShellCompilationPathSafety.PathComparer)
            .ToArray();
        if (fullPaths.Length == 0)
            throw new ArgumentException("At least one PowerShell source path is required.", nameof(sourcePaths));

        var diagnostics = new List<PowerShellCompilationDiagnostic>();
        var parsedFiles = new List<ParsedSource>();
        var basePath = Path.GetDirectoryName(fullPaths[0]) ?? Directory.GetCurrentDirectory();
        var documents = analyzedDocuments ?? fullPaths.Select(path => PowerShellSourceParser.ParseFile(path, basePath, semanticProfileId)).ToArray();
        var combinedPlan = analysisPlan ?? new PowerShellCompilationAnalyzer(commandRegistry, semanticProfileId,
            nativeDependencyTypes ?? PowerShellNativeDependencyTypes.Empty).AnalyzeDocuments(
            PowerShellCompilationMode.Analyze,
            documents,
            basePath,
            targetFramework,
            capabilities,
            moduleManifestPath);
        foreach (var document in documents)
        {
            var filePlan = combinedPlan.Files.Single(file =>
                PowerShellCompilationPathSafety.PathEquals(file.FullPath, document.Path));
            diagnostics.AddRange(filePlan.Diagnostics);
            diagnostics.AddRange(filePlan.Units.SelectMany(static unit => unit.Diagnostics));

            if (document.Errors.Length == 0)
                parsedFiles.Add(new ParsedSource(document.Path, document.SyntaxRoot, filePlan, document));
        }
        if (parsedFiles.Count != fullPaths.Length)
            return CreateResult(fullPaths, namespaceName, typeName, Array.Empty<PowerShellCompiledMethod>(), Array.Empty<string>(), diagnostics, parsedFiles, targetFramework, semanticProfileId);
        ApplyDeclarationSourceContext(parsedFiles, capabilities, guardedExecutableEntryPath,
            nativeDeclarationTimingSourcePaths, nativeScriptEntry, moduleManifestPath);
        var (boundResult, nativeModuleInitializer, nativeModuleEmission) = BindModuleStartup(parsedFiles, targetFramework,
            capabilities, diagnostics, commandRegistry, semanticProfileId, nativeDependencyTypes);
        var boundEmissions = boundResult.Emissions;
        if (boundResult.RuntimeFreeModule is not null &&
            PowerShellRuntimeFreeModuleDefinition.IsReservedMemberName(PowerShellClrSymbolMapper.MapIdentifier(typeName)))
            typeName += "Module";
        typeName = ResolveCollisionFreeTypeName(typeName, parsedFiles.Select(static file => file.Ast));

        var duplicateFunctions = parsedFiles
            .SelectMany(file => file.Document.RootFunctionDeclarations
                .Select(declaration => new { file.Path, Function = declaration.Syntax, Declaration = declaration }))
            .GroupBy(static item => item.Function.Name, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .SelectMany(group => group.Select(item =>
            {
                if (item.Declaration.UsesConditionalNativeBinding(capabilities) &&
                    boundEmissions.TryGetValue(GetSemanticMethodKey(item.Path, item.Function.Name, item.Function.Extent.StartOffset), out var emission) &&
                    emission.NativeFunctionBinding is not null) return null;
                if (!diagnostics.Any(diagnostic =>
                        PowerShellCompilationPathSafety.PathEquals(diagnostic.FilePath, item.Path) &&
                        diagnostic.Message.Contains("multiple retained definitions", StringComparison.OrdinalIgnoreCase)))
                {
                    diagnostics.Add(new PowerShellCompilationDiagnostic(
                        PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                        $"Function '{item.Function.Name}' has multiple retained definitions across the resolved module source scope.",
                        item.Path,
                        item.Function.Extent.StartLineNumber,
                        item.Function.Extent.StartColumnNumber));
                }
                return GetMethodKey(item.Path, item.Function.Name, item.Function.Body.Extent.StartLineNumber,
                    item.Declaration.UsesConditionalNativeBinding(capabilities) ? item.Function.Extent.StartOffset : null);
            }))
            .Where(static key => key is not null).Select(static key => key!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var declaredFunctionNames = parsedFiles
            .SelectMany(parsed => parsed.Ast.FindAll(static node => node is FunctionDefinitionAst, searchNestedScriptBlocks: false)
                .Cast<FunctionDefinitionAst>()
                .Select(static function => function.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var functionSources = parsedFiles
            .SelectMany(parsed => parsed.Document.RootFunctionDeclarations
                .Where(declaration => !declaration.IsConditional || declaration.UsesConditionalNativeBinding(capabilities))
                .Select(declaration => CreateFunctionSource(parsed, declaration, capabilities))
                .OfType<FunctionSource>())
            .ToArray();

        var collidingFunctions = functionSources
            .Where(source => source.Unit.IsCompilable &&
                             !duplicateFunctions.Contains(GetMethodKey(source)))
            .GroupBy(static source =>
                PowerShellCSharpSymbolRenderer.Identifier(source.BindingName) + "\0" +
                string.Join("\0", source.Unit.Parameters.Select(static parameter => parameter.TypeName)),
                StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .SelectMany(group => group.Select(source =>
            {
                diagnostics.Add(new PowerShellCompilationDiagnostic(
                    PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                    $"Function '{source.Function.Name}' collides with another generated CLR method signature '{PowerShellCSharpSymbolRenderer.Identifier(source.Function.Name)}'.",
                    source.Parsed.Path,
                    source.Function.Extent.StartLineNumber,
                    source.Function.Extent.StartColumnNumber));
                return GetMethodKey(source);
            }))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var methods = new List<PowerShellCompiledMethod>();
        var methodSources = new List<string>();
        if (capabilities.HasFlag(PowerShellCompilationCapability.LocalFunctionCalls))
        {
            EmitFunctionGraph(
                functionSources,
                boundEmissions,
                duplicateFunctions,
                collidingFunctions,
                excludedMethods,
                capabilities,
                methods,
                methodSources,
                diagnostics);
        }
        else
        {
            foreach (var source in functionSources)
            {
                var key = GetMethodKey(source);
                var duplicateKey = key;
                if (!source.Unit.IsCompilable || duplicateFunctions.Contains(duplicateKey) || collidingFunctions.Contains(key) || excludedMethods?.Contains(key) == true)
                    continue;
                TryEmitIndependent(source, targetFramework, capabilities, boundEmissions, methods, methodSources, diagnostics);
            }
        }

        var collidingMethodIndexes = methods
            .Select((method, index) => new
            {
                Method = method,
                Index = index,
                Signature = method.GeneratedName + "\0" + string.Join("\0", method.Parameters.Select(static parameter => parameter.TypeName))
            })
            .GroupBy(static item => item.Signature, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .SelectMany(group => group.Select(item =>
            {
                diagnostics.Add(new PowerShellCompilationDiagnostic(
                    PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                    $"Function '{item.Method.SourceName}' collides with another generated CLR method signature '{item.Method.GeneratedName}'.",
                    item.Method.SourcePath,
                    item.Method.SourceLine,
                    1));
                return item.Index;
            }))
            .OrderByDescending(static index => index)
            .ToArray();
        foreach (var index in collidingMethodIndexes)
        {
            methods.RemoveAt(index);
            methodSources.RemoveAt(index);
        }

        var selectedRegions = PowerShellTypedRegionSelectionReconciler.Resolve(
            boundResult.PromotedRegions,
            boundResult.RegionCandidates,
            methods,
            diagnostics);
        methodSources.AddRange(selectedRegions.Promoted.Select(static region => region.GeneratedSource));

        if (nativeModuleInitializer is { } nativeInitializer && nativeModuleEmission is { } nativeEmission)
        {
            var method = CreateCompiledMethod(nativeInitializer, nativeEmission, nativeInitializer.Unit.Name);
            method.IsModuleInitializer = true;
            method.NativeModuleInitializerSource = nativeInitializer.Parsed.Document.Text;
            methods.Add(method);
            methodSources.Add(nativeEmission.Source);
        }

        if (boundResult.RuntimeFreeModule is { } module && boundResult.Initializer is { } initializer)
        {
            var parsed = parsedFiles.Single(file => file.Document.DocumentId == module.Document.DocumentId);
            var unit = parsed.Plan.Units.Single(unit => unit.Kind != PowerShellCompilationUnitKind.Function);
            var emission = boundEmissions[GetSemanticMethodKey(parsed.Path, initializer.Symbol.Name, initializer.Symbol.Declaration.StartOffset)];
            var method = CreateCompiledMethod(new FunctionSource(parsed, module.Initializer, unit), emission, unit.Name);
            method.IsModuleInitializer = true;
            methods.Add(method);
            methodSources.Add(emission.Source);
            foreach (var instanceMethod in methods) instanceMethod.IsInstanceMethod = true;
        }

        return CreateResult(
            fullPaths,
            namespaceName,
            typeName,
            methods.ToArray(),
            methodSources.ToArray(),
            diagnostics,
            parsedFiles,
            targetFramework,
            semanticProfileId,
            boundResult.Optimization,
            boundResult.IrSnapshots,
            selectedRegions.Promoted,
            selectedRegions.Candidates,
            boundResult.RegionOpportunities,
            boundResult.RuntimeFreeModule,
            boundResult.Initializer,
            capabilities == PowerShellCompilationCapabilities.HybridExecutable ? guardedExecutableEntryPath : null,
            boundResult.NativeSourceDocuments);
    }

    private static void EmitFunctionGraph(
        IReadOnlyList<FunctionSource> sources,
        IReadOnlyDictionary<string, PowerShellCSharpMethodEmission> boundEmissions,
        ISet<string> duplicateFunctions,
        ISet<string> collidingFunctions,
        ISet<string>? excludedMethods,
        PowerShellCompilationCapability capabilities,
        List<PowerShellCompiledMethod> methods,
        List<string> methodSources,
        List<PowerShellCompilationDiagnostic> diagnostics)
    {
        foreach (var source in sources
                     .Where(source =>
                     {
                         var key = GetMethodKey(source);
                         return source.Unit.IsCompilable &&
                                !duplicateFunctions.Contains(key) &&
                                !collidingFunctions.Contains(key) &&
                                excludedMethods?.Contains(key) != true;
                     })
                     .OrderBy(static source => source.Parsed.Path, PowerShellCompilationPathSafety.PathComparer)
                     .ThenBy(static source => source.Function.Extent.StartOffset))
        {
            TryEmitIndependent(source, null, capabilities, boundEmissions, methods, methodSources, diagnostics);
        }
    }

    private static void TryEmitIndependent(
        FunctionSource source,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        IReadOnlyDictionary<string, PowerShellCSharpMethodEmission> boundEmissions,
        List<PowerShellCompiledMethod> methods,
        List<string> methodSources,
        List<PowerShellCompilationDiagnostic> diagnostics)
    {
        try
        {
            var emitted = TryEmitBoundIndependent(source, boundEmissions) ??
                          throw new PowerShellCSharpEmissionException(source.Function, $"Function '{source.Function.Name}' is not eligible in the shared semantic compilation result.");
            EnsureBasicFunctionBinarySurfacePreserved(source, emitted, capabilities);
            methodSources.Add(emitted.Source);
            methods.Add(CreateCompiledMethod(source, emitted));
        }
        catch (PowerShellCSharpEmissionException ex)
        {
            diagnostics.Add(CreateDiagnostic(source, ex.Node, ex.Message));
        }
    }

    private static PowerShellCSharpMethodEmission? TryEmitBoundIndependent(
        FunctionSource source,
        IReadOnlyDictionary<string, PowerShellCSharpMethodEmission> boundEmissions)
    {
        return boundEmissions.TryGetValue(
            GetSemanticMethodKey(source.Parsed.Path, source.Function.Name, source.Function.Extent.StartOffset),
            out var emitted)
            ? emitted
            : null;
    }

    private static BoundEmissionIndex CreateBoundEmissionIndex(
        IReadOnlyList<ParsedSource> sources,
        string? targetFramework,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellCompilationDiagnostic> diagnostics,
        PowerShellCommandSemanticRegistry commandRegistry,
        string semanticProfileId,
        PowerShellNativeDependencyTypes? nativeDependencyTypes = null)
    {
        var result = new PowerShellSemanticCompilationPipeline(commandRegistry, semanticProfileId).Compile(
            sources.Select(static source => source.Document),
            targetFramework,
            capabilities,
            nativeDependencyTypes);
        var paths = sources.ToDictionary(static source => source.Document.DocumentId, static source => source.Path, StringComparer.Ordinal);
        foreach (var diagnostic in result.Lowered.Diagnostics
                     .Where(static diagnostic => diagnostic.Code != "PSB1002")
                     .GroupBy(static item => item.Code + "\0" + item.Message + "\0" + item.Span.DocumentId + "\0" + item.Span.StartOffset, StringComparer.Ordinal)
                     .Select(static group => group.First()))
        {
            var path = paths.TryGetValue(diagnostic.Span.DocumentId, out var resolvedPath)
                ? resolvedPath
                : diagnostic.Span.DocumentId;
            if (diagnostics.Any(existing =>
                    existing.Message.Equals(diagnostic.Message, StringComparison.Ordinal) &&
                    PowerShellCompilationPathSafety.PathEquals(existing.FilePath, path) &&
                    existing.Line == diagnostic.Span.StartLine &&
                    existing.Column == diagnostic.Span.StartColumn))
                continue;
            diagnostics.Add(new PowerShellCompilationDiagnostic(
                PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
                diagnostic.Message,
                path,
                diagnostic.Span.StartLine,
                diagnostic.Span.StartColumn,
                diagnostic.Code));
        }
        var emissions = new Dictionary<string, PowerShellCSharpMethodEmission>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < result.Lowered.Functions.Length && index < result.Emitted.Methods.Length; index++)
        {
            var function = result.Lowered.Functions[index];
            if (!paths.TryGetValue(function.Symbol.DocumentId, out var path)) continue;
            var document = sources.Single(source => source.Document.DocumentId == function.Symbol.DocumentId).Document;
            var declaration = document.RootFunctionDeclarations.FirstOrDefault(candidate =>
                candidate.Syntax.Extent.StartOffset == function.Symbol.Declaration.StartOffset);
            var authoredName = declaration?.UsesConditionalNativeBinding(capabilities) == true
                ? declaration.Syntax.Name : function.Symbol.Name;
            emissions[GetSemanticMethodKey(path, authoredName, function.Symbol.Declaration.StartOffset)] = result.Emitted.Methods[index];
        }
        var promotedRegions = result.PromotedRegions.Select(static region => CreateCompiledRegion(region)).ToArray();
        var regionCandidates = result.RegionCandidateDecisions
            .Select(static decision => PowerShellTypedRegionSelectionReconciler.CreateEvidence(decision))
            .ToArray();
        return new BoundEmissionIndex(
            emissions,
            result.Emitted.Methods.Select(static emission => emission.NativeSourceDocuments)
                .Concat(result.PromotedRegions.Select(static region => region.Emission.NativeSourceDocuments)).ToArray(),
            result.Optimization.ToPublicModel(),
            PowerShellCompilationIrSnapshotBuilder.Create(result),
            promotedRegions,
            regionCandidates,
            result.RegionOpportunities.ToArray(),
            result.RuntimeFreeModule,
            result.Lowered.Functions.SingleOrDefault(static function => function.Symbol.Kind == PowerShellSymbolKind.ModuleInitializer));
    }

    private static string GetSemanticMethodKey(string path, string name, int definitionStartOffset)
        => path + "\0" + name + "\0" + definitionStartOffset;

    private static void EnsureBasicFunctionBinarySurfacePreserved(
        FunctionSource source,
        PowerShellCSharpMethodEmission emitted,
        PowerShellCompilationCapability capabilities)
    {
        if (emitted.NativeFunctionBinding is not null || !capabilities.HasFlag(PowerShellCompilationCapability.PowerShellHostTypes) ||
            PowerShellAdvancedFunctionPolicy.IsAdvanced(source.Function) ||
            // Stopping and local statement continuation are execution services.
            // Neither needs a command region or a common-parameter stream binding.
            (!emitted.RequiresPowerShellStreams || emitted.SupportsBasicSuccessSurface) && !emitted.RequiresPowerShellCommandRegions ||
            emitted.SupportsBasicCommandQuerySurface && !emitted.RequiresPowerShellStatementErrors && !emitted.RequiresPowerShellStopping)
            return;
        throw new PowerShellCSharpEmissionException(
            source.Function,
            $"Basic function '{source.Function.Name}' uses PowerShell stream or command-host behavior that cannot preserve loose handling of generated binary-cmdlet common-parameter names.");
    }

    private static PowerShellCompiledMethod CreateCompiledMethod(FunctionSource source, PowerShellCSharpMethodEmission emitted, string? sourceName = null)
    {
        var method = new PowerShellCompiledMethod(
            sourceName ?? source.Function.Name,
            emitted.GeneratedName,
            emitted.ReturnType.FullName ?? emitted.ReturnType.Name,
            source.Unit.Parameters,
            source.ConditionalDeclarationOffset is not null ? source.Function.Body.Extent.StartLineNumber : emitted.SourceSpan.StartLine,
            source.Parsed.Path,
            emitted.RequiresPowerShellStreams,
            emitted.RequiresPowerShellCommandRegions,
            emitted.Aliases,
            emitted.RequiresPowerShellBoundParameters,
            emitted.CommandBinding.IsAdvancedFunction,
            emitted.CommandBinding,
            emitted.RequiresPowerShellRuntimeState,
            emitted.DeclaredOutputTypeName,
            emitted.SourceSpan.StartColumn,
            emitted.SourceSpan.EndLine,
            emitted.SourceSpan.EndColumn,
            emitted.SourceMap,
            emitted.CommandProviders,
            emitted.OutputCardinality,
            emitted.OutputValueStates,
            emitted.CollectionElementType,
            emitted.OutputScalarization,
            emitted.HostedRegionSiteCount,
            emitted.RequiresProviderCancellation);
        method.RegionGraph = emitted.RegionGraph;
        method.NestedBodies = emitted.NestedBodies;
        method.ConditionalDeclarationOffset = source.ConditionalDeclarationOffset;
        method.NativeFunctionBinding = emitted.NativeFunctionBinding;
        method.UsesProcessRecord = emitted.NativeFunctionBinding is null &&
            PowerShellBinaryProcessPolicy.CanBind(source.Function.Body, PowerShellCompilationCapabilities.BinaryModule);
        if (method.UsesProcessRecord)
            method.ProcessRecordLocals = source.Function.Body.ProcessBlock!.Statements.OfType<AssignmentStatementAst>()
                .Select(statement => ((VariableExpressionAst)statement.Left).VariablePath.UserPath).ToArray();
        method.UsesMessageWriters = emitted.UsesMessageWriters;
        method.UsesStrictTruth = emitted.UsesStrictTruth;
        if (emitted.NativeFunctionBinding is { } native && (native.HasBegin || native.HasProcess || native.HasClean))
        {
            method.Lifecycle = PowerShellNativeLifecycleContract.Create(native, source.Unit.Parameters, emitted.CommandBinding);
            method.Lifecycle.SourceSha256 = PowerShellLifecycleSourceBinder.ComputeSha256(source.Function.Extent.Text);
        }
        method.GeneratedSource = emitted.Source;
        method.DocumentId = emitted.SourceSpan.DocumentId;
        method.DeclaredOutputTypeIsSemanticContract = emitted.DeclaredOutputType is not null;
        method.OutputTypeDeclarations = emitted.OutputTypeDeclarations;
        method.SuccessOutputType = emitted.SuccessOutputType?.FullName ?? string.Empty;
        method.RequiresPowerShellModuleState = emitted.RequiresPowerShellModuleState;
        method.RequiresPowerShellModuleStateRead = emitted.RequiresPowerShellModuleStateRead;
        method.RequiresPowerShellModuleStateWrite = emitted.RequiresPowerShellModuleStateWrite;
        method.RequiresPowerShellStatementErrors = emitted.RequiresPowerShellStatementErrors;
        method.RequiresPowerShellStopping = emitted.RequiresPowerShellStopping;
        method.RequiredPowerShellModuleVariables = emitted.ModuleStateVariableNames;
        method.PowerShellModuleStateReadSiteCount = emitted.ModuleStateReadSiteCount;
        method.WrittenPowerShellModuleVariables = emitted.WrittenModuleStateVariableNames;
        method.PowerShellModuleStateWriteSiteCount = emitted.ModuleStateWriteSiteCount;
        method.Help = emitted.Help ?? PowerShellCommentHelpBinder.Bind(source.Function)?.ToPublicModel();
        return method;
    }

    private static PowerShellCompiledRegion CreateCompiledRegion(PowerShellPromotedRegionEmission region)
    {
        var candidate = region.Candidate;
        var emitted = region.Emission;
        var compiled = new PowerShellCompiledRegion(
            candidate.RegionId,
            candidate.SourceSha256,
            candidate.SourceDocumentSha256,
            candidate.SourceName,
            candidate.SourceLine,
            candidate.SourcePath,
            emitted.GeneratedName,
            emitted.ReturnType.FullName ?? emitted.ReturnType.Name,
            candidate.InputParameters.ToArray(),
            emitted.SourceSpan.StartOffset,
            emitted.SourceSpan.EndOffset,
            emitted.SourceSpan.StartLine,
            emitted.SourceSpan.StartColumn,
            emitted.SourceSpan.EndLine,
            emitted.SourceSpan.EndColumn,
            emitted.SourceMap,
            emitted.RegionGraph,
            emitted.SourceSpan.DocumentId,
            candidate.ContinuationLocals.ToArray(),
            emitted.RequiresPowerShellStopping,
            candidate.RequiresLocalOwnershipGuard,
            candidate.InputLocals.ToArray(),
            candidate.TerminalTransferContract,
            candidate.ControlFlowContract,
            candidate.LocalCalls.ToArray());
        compiled.GeneratedSource = emitted.Source;
        return compiled;
    }

    private static PowerShellCompilationDiagnostic CreateDiagnostic(FunctionSource source, Ast node, string message)
        => new(
            PowerShellCompilationDiagnosticCode.UnsupportedSyntax,
            message,
            source.Parsed.Path,
            node.Extent.StartLineNumber,
            node.Extent.StartColumnNumber);

    private static PowerShellTypedCompilationResult CreateResult(
        string[] sourcePaths,
        string namespaceName,
        string typeName,
        PowerShellCompiledMethod[] methods,
        string[] methodSources,
        IEnumerable<PowerShellCompilationDiagnostic> diagnostics,
        IEnumerable<ParsedSource> parsedFiles,
        string? targetFramework,
        string semanticProfileId,
        PowerShellCompilationOptimizationEvidence? optimization = null,
        PowerShellCompilationIrSnapshotBundle? irSnapshots = null,
        PowerShellCompiledRegion[]? promotedRegions = null,
        PowerShellCompilationRegionCandidate[]? regionCandidates = null,
        PowerShellCompilationRegionOpportunity[]? regionOpportunities = null,
        PowerShellRuntimeFreeModuleDefinition? runtimeFreeModule = null,
        PowerShellLoweredFunction? initializer = null,
        string? guardedExecutableEntryPath = null,
        IEnumerable<IReadOnlyDictionary<string, string>>? nativeSourceDocuments = null)
    {
        var pooledDocuments = nativeSourceDocuments is null ? Array.Empty<KeyValuePair<string, string>>() :
            PowerShellCSharpSourceDocumentPool.SelectDocuments(methodSources, nativeSourceDocuments);
        var guardedDocumentFields = (promotedRegions ?? Array.Empty<PowerShellCompiledRegion>())
            .Where(static region => region.RequiresLocalOwnershipGuard)
            .Select(static region => PowerShellCSharpSourceDocumentPool.FieldName(region.SourceDocumentSha256))
            .ToHashSet(StringComparer.Ordinal);
        var guardedSources = pooledDocuments.Select(static document => document.Key)
            .Where(guardedDocumentFields.Contains).ToArray();
        if (pooledDocuments.Length > 0)
            methodSources = PowerShellCSharpSourceDocumentPool.Declarations(pooledDocuments)
                .Concat(guardedSources.Select(static field => "    public static string " +
                    PowerShellCSharpSourceDocumentPool.PropertyName(field) + " => " + field + ";"))
                .Concat(methodSources).ToArray();
        var template = ReadTemplate();
        var source = template
            .Replace("{{NAMESPACE}}", SanitizeQualifiedName(namespaceName))
            .Replace("{{TYPE_NAME}}", PowerShellCSharpSymbolRenderer.Identifier(typeName))
            .Replace("{{METHODS}}", string.Join(Environment.NewLine + Environment.NewLine, methodSources));
        if (runtimeFreeModule is not null && initializer is not null)
            source = PowerShellRuntimeFreeModuleSourceGenerator.Generate(SanitizeQualifiedName(namespaceName),
                PowerShellCSharpSymbolRenderer.Identifier(typeName), methodSources, runtimeFreeModule, initializer);
        var result = new PowerShellTypedCompilationResult(
            sourcePaths[0],
            SanitizeQualifiedName(namespaceName),
            PowerShellCSharpSymbolRenderer.Identifier(typeName),
            source,
            methods,
            diagnostics
                .GroupBy(static diagnostic => new { diagnostic.FilePath, diagnostic.Code, diagnostic.Line, diagnostic.Column, diagnostic.Message })
                .Select(static group => group.First())
                .OrderBy(static diagnostic => diagnostic.Line)
                .ThenBy(static diagnostic => diagnostic.Column)
                .ToArray(),
            sourcePaths,
            parsedFiles.SelectMany(parsed => PowerShellLifecycleSourceBinder.Bind(parsed.Document, targetFramework, semanticProfileId)).ToArray(),
            optimization,
            irSnapshots);
        result.NativeDeclarationTimingSourcePaths = parsedFiles.Where(static file => file.Document.PreserveFunctionDeclarationTiming)
            .Select(static file => file.Path).ToArray();
        result.GuardedSourceDocumentFields = guardedSources;
        result.GuardedExecutableEntryPath = guardedExecutableEntryPath;
        // C# identifier escapes are source syntax and do not appear in CLR stack frames.
        var declaringTypeName = (result.NamespaceName + "." + result.TypeName).Replace("@", string.Empty);
        foreach (var method in result.Methods)
        {
            method.GeneratedDeclaringTypeName = declaringTypeName;
            foreach (var body in method.NestedBodies)
                body.GeneratedDeclaringTypeName = declaringTypeName;
        }
        if (runtimeFreeModule is not null && initializer is not null)
            result.RuntimeFreeModule = new PowerShellRuntimeFreeModuleContract
            {
                SourcePath = runtimeFreeModule.Document.Path,
                DocumentId = runtimeFreeModule.Document.DocumentId,
                InitializerName = initializer.GeneratedName,
                Parameters = initializer.Parameters.Select(static parameter => parameter.Contract).ToArray(),
                SupportedParameterCounts = PowerShellRuntimeFreeModuleSourceGenerator.SupportedParameterCounts(
                    initializer.Parameters.Select(static parameter => parameter.Contract)),
                Fields = runtimeFreeModule.Fields.Select(static field => new PowerShellRuntimeFreeModuleField
                {
                    Name = field.Symbol.Name,
                    TypeName = field.Type.ClrType.FullName ?? field.Type.ClrType.Name
                }).ToArray()
            };
        result.PromotedRegions = promotedRegions ?? Array.Empty<PowerShellCompiledRegion>();
        foreach (var region in result.PromotedRegions)
            region.GeneratedDeclaringTypeName = declaringTypeName;
        result.RegionCandidates = regionCandidates ?? Array.Empty<PowerShellCompilationRegionCandidate>();
        result.RegionOpportunities = (regionOpportunities ?? Array.Empty<PowerShellCompilationRegionOpportunity>())
            .Where(opportunity => !methods.Any(method =>
                PowerShellCompilationPathSafety.PathEquals(method.SourcePath, opportunity.SourcePath) &&
                method.SourceName.Equals(opportunity.SourceName, StringComparison.OrdinalIgnoreCase) &&
                method.SourceLine == opportunity.SourceLine))
            .ToArray();
        return result;
    }

    private sealed class BoundEmissionIndex
    {
        internal BoundEmissionIndex(
            IReadOnlyDictionary<string, PowerShellCSharpMethodEmission> emissions,
            IReadOnlyDictionary<string, string>[] nativeSourceDocuments,
            PowerShellCompilationOptimizationEvidence optimization,
            PowerShellCompilationIrSnapshotBundle irSnapshots,
            PowerShellCompiledRegion[] promotedRegions,
            PowerShellCompilationRegionCandidate[] regionCandidates,
            PowerShellCompilationRegionOpportunity[] regionOpportunities,
            PowerShellRuntimeFreeModuleDefinition? runtimeFreeModule,
            PowerShellLoweredFunction? initializer)
        {
            Emissions = emissions;
            NativeSourceDocuments = nativeSourceDocuments;
            Optimization = optimization;
            IrSnapshots = irSnapshots;
            PromotedRegions = promotedRegions ?? Array.Empty<PowerShellCompiledRegion>();
            RegionCandidates = regionCandidates ?? Array.Empty<PowerShellCompilationRegionCandidate>();
            RegionOpportunities = regionOpportunities ?? Array.Empty<PowerShellCompilationRegionOpportunity>();
            RuntimeFreeModule = runtimeFreeModule;
            Initializer = initializer;
        }

        internal IReadOnlyDictionary<string, PowerShellCSharpMethodEmission> Emissions { get; }
        internal IReadOnlyDictionary<string, string>[] NativeSourceDocuments { get; }
        internal PowerShellCompilationOptimizationEvidence Optimization { get; }
        internal PowerShellCompilationIrSnapshotBundle IrSnapshots { get; }
        internal PowerShellCompiledRegion[] PromotedRegions { get; }
        internal PowerShellCompilationRegionCandidate[] RegionCandidates { get; }
        internal PowerShellCompilationRegionOpportunity[] RegionOpportunities { get; }
        internal PowerShellRuntimeFreeModuleDefinition? RuntimeFreeModule { get; }
        internal PowerShellLoweredFunction? Initializer { get; }
    }

    private static string ReadTemplate()
    {
        using var stream = typeof(PowerShellTypedCompilationTranspiler).Assembly.GetManifestResourceStream(TemplateResourceName)
            ?? throw new InvalidOperationException($"Embedded compilation template '{TemplateResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string SanitizeQualifiedName(string value)
        => string.Join(".", value.Split('.').Select(PowerShellCSharpSymbolRenderer.Identifier));

}

internal sealed class PowerShellCSharpEmissionException : Exception
{
    internal PowerShellCSharpEmissionException(Ast node, string message) : base(message)
    {
        Node = node;
    }

    internal Ast Node { get; }
}

internal sealed class PowerShellCSharpMethodEmission
{
    internal PowerShellCSharpMethodEmission(
        string generatedName,
        Type returnType,
        string source,
        SourceSpan sourceSpan,
        bool requiresPowerShellStreams = false,
        bool requiresProviderCancellation = false,
        bool requiresPowerShellCommandRegions = false,
        bool requiresPowerShellBoundParameters = false,
        bool requiresPowerShellRuntimeState = false,
        bool requiresPowerShellModuleStateRead = false,
        bool requiresPowerShellModuleStateWrite = false,
        Type? declaredOutputType = null,
        string? declaredOutputTypeName = null,
        PowerShellCompilationHelp? help = null,
        string[]? aliases = null,
        PowerShellCompilationCommandBinding? commandBinding = null,
        PowerShellCompilationSourceMapEntry[]? sourceMap = null,
        PowerShellCompilationCommandProviderContract[]? commandProviders = null,
        string? outputCardinality = null,
        string[]? outputValueStates = null,
        string? collectionElementType = null,
        string? outputScalarization = null,
        int hostedRegionSiteCount = 0,
        bool supportsBasicCommandQuerySurface = false,
        bool supportsBasicSuccessSurface = false,
        string[]? moduleStateVariableNames = null,
        int moduleStateReadSiteCount = 0,
        string[]? writtenModuleStateVariableNames = null,
        int moduleStateWriteSiteCount = 0,
        PowerShellCompilationRegionGraph? regionGraph = null,
        bool requiresPowerShellStatementErrors = false,
        bool requiresPowerShellStopping = false,
        PowerShellNativeFunctionBinding? nativeFunctionBinding = null,
        Type? successOutputType = null,
        PowerShellOutputTypeDeclaration[]? outputTypeDeclarations = null)
    {
        GeneratedName = generatedName;
        ReturnType = returnType;
        Source = source;
        SourceSpan = sourceSpan;
        RequiresPowerShellStreams = requiresPowerShellStreams;
        RequiresProviderCancellation = requiresProviderCancellation;
        RequiresPowerShellCommandRegions = requiresPowerShellCommandRegions;
        RequiresPowerShellBoundParameters = requiresPowerShellBoundParameters;
        RequiresPowerShellRuntimeState = requiresPowerShellRuntimeState;
        RequiresPowerShellModuleStateRead = requiresPowerShellModuleStateRead;
        RequiresPowerShellModuleStateWrite = requiresPowerShellModuleStateWrite;
        RequiresPowerShellStatementErrors = requiresPowerShellStatementErrors;
        RequiresPowerShellStopping = requiresPowerShellStopping;
        NativeFunctionBinding = nativeFunctionBinding;
        DeclaredOutputType = declaredOutputType;
        DeclaredOutputTypeName = declaredOutputTypeName ?? declaredOutputType?.FullName ?? string.Empty;
        OutputTypeDeclarations = outputTypeDeclarations ?? Array.Empty<PowerShellOutputTypeDeclaration>();
        Help = help;
        Aliases = aliases ?? Array.Empty<string>();
        CommandBinding = commandBinding ?? new PowerShellCompilationCommandBinding();
        SourceMap = sourceMap ?? Array.Empty<PowerShellCompilationSourceMapEntry>();
        CommandProviders = commandProviders ?? Array.Empty<PowerShellCompilationCommandProviderContract>();
        OutputCardinality = outputCardinality ?? string.Empty;
        OutputValueStates = outputValueStates ?? Array.Empty<string>();
        CollectionElementType = collectionElementType ?? string.Empty;
        SuccessOutputType = successOutputType;
        OutputScalarization = outputScalarization ?? string.Empty;
        HostedRegionSiteCount = hostedRegionSiteCount;
        SupportsBasicCommandQuerySurface = supportsBasicCommandQuerySurface;
        SupportsBasicSuccessSurface = supportsBasicSuccessSurface;
        ModuleStateVariableNames = moduleStateVariableNames ?? Array.Empty<string>();
        ModuleStateReadSiteCount = Math.Max(0, moduleStateReadSiteCount);
        WrittenModuleStateVariableNames = writtenModuleStateVariableNames ?? Array.Empty<string>();
        ModuleStateWriteSiteCount = Math.Max(0, moduleStateWriteSiteCount);
        RegionGraph = regionGraph ?? new PowerShellCompilationRegionGraph(Array.Empty<PowerShellCompilationRegion>());
    }

    internal string GeneratedName { get; }
    internal Type ReturnType { get; }
    internal string Source { get; set; }
    internal SourceSpan SourceSpan { get; set; }
    internal bool RequiresPowerShellStreams { get; }
    internal bool UsesMessageWriters { get; set; } = true;
    internal bool RequiresProviderCancellation { get; }
    internal bool RequiresPowerShellCommandRegions { get; }
    internal bool RequiresPowerShellBoundParameters { get; }
    internal bool RequiresPowerShellRuntimeState { get; }
    internal bool RequiresPowerShellModuleStateRead { get; }
    internal bool RequiresPowerShellModuleStateWrite { get; }
    internal bool RequiresPowerShellStatementErrors { get; }
    internal bool RequiresPowerShellStopping { get; }
    internal PowerShellNativeFunctionBinding? NativeFunctionBinding { get; }
    internal bool RequiresPowerShellModuleState => RequiresPowerShellModuleStateRead || RequiresPowerShellModuleStateWrite;
    internal Type? DeclaredOutputType { get; }
    internal string DeclaredOutputTypeName { get; }
    internal PowerShellOutputTypeDeclaration[] OutputTypeDeclarations { get; }
    internal PowerShellCompilationHelp? Help { get; }
    internal string[] Aliases { get; }
    internal PowerShellCompilationCommandBinding CommandBinding { get; }
    internal PowerShellCompilationSourceMapEntry[] SourceMap { get; set; }
    internal PowerShellCompiledBodyIdentity[] NestedBodies { get; set; } = Array.Empty<PowerShellCompiledBodyIdentity>();
    internal IReadOnlyDictionary<string, string> NativeSourceDocuments { get; set; } = new Dictionary<string, string>();
    internal PowerShellCompilationCommandProviderContract[] CommandProviders { get; }
    internal string OutputCardinality { get; }
    internal string[] OutputValueStates { get; }
    internal string CollectionElementType { get; }
    internal Type? SuccessOutputType { get; }
    internal string OutputScalarization { get; }
    internal int HostedRegionSiteCount { get; }
    internal bool SupportsBasicCommandQuerySurface { get; }
    internal bool SupportsBasicSuccessSurface { get; }
    internal bool UsesStrictTruth { get; set; }
    internal bool UsesRuntimeFreeStatementErrors { get; set; }
    internal string[] ModuleStateVariableNames { get; }
    internal int ModuleStateReadSiteCount { get; }
    internal string[] WrittenModuleStateVariableNames { get; }
    internal int ModuleStateWriteSiteCount { get; }
    internal PowerShellCompilationRegionGraph RegionGraph { get; set; }
}
