using System.Management.Automation.Language;

namespace PowerForge;

internal sealed partial class PowerShellSemanticBinder
{
    internal PowerShellBoundProgram Bind(
        IEnumerable<ParsedSourceDocument> documents,
        string? targetFramework = null,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None)
        => BindWithRegionCandidates(documents, targetFramework, capabilities).Program;

    internal PowerShellSemanticBindingResult BindWithRegionCandidates(
        IEnumerable<ParsedSourceDocument> documents,
        string? targetFramework = null,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None,
        IReadOnlyDictionary<string, PowerShellTypeFact>? analyzedReturnTypes = null,
        CancellationToken cancellationToken = default)
    {
        if (documents is null) throw new ArgumentNullException(nameof(documents));
        cancellationToken.ThrowIfCancellationRequested();
        var orderedDocuments = documents.OrderBy(static item => item.DocumentId, StringComparer.Ordinal).ToArray();
        if (capabilities == PowerShellCompilationCapabilities.HybridModule)
        {
            var runtimeLoadedTypes = PowerShellModuleTypeLoadPolicy.Discover(orderedDocuments);
            if (runtimeLoadedTypes.Count != 0)
                orderedDocuments = orderedDocuments.Select(document =>
                    document.WithNativeDependencyTypes(document.NativeDependencyTypes.WithRuntimeLoadedTypes(runtimeLoadedTypes))).ToArray();
            orderedDocuments = orderedDocuments.Select(static document =>
                document.NativeScriptRootName == PowerShellNativeModuleInitializerPolicy.MethodName &&
                document.TypeClosure.Declarations.Length > 0
                    ? document.WithNativeDependencyTypes(document.NativeDependencyTypes.WithModuleDeclaredTypes(
                        document.TypeClosure.Declarations.Select(static declaration => declaration.Name)))
                    : document).ToArray();
        }
        var diagnostics = new List<PowerShellSemanticDiagnostic>();
        _runtimeFreeModule = capabilities.HasFlag(PowerShellCompilationCapability.RuntimeFreeModuleState)
            ? PowerShellRuntimeFreeModuleDefinition.Discover(orderedDocuments, diagnostics, _commandResolver, capabilities) : null;
        if (_runtimeFreeModule is null) capabilities &= ~PowerShellCompilationCapability.RuntimeFreeModuleState;
        var regionCandidates = new Dictionary<string, PowerShellBoundRegionCandidate>(StringComparer.Ordinal);
        var regionOpportunities = new Dictionary<string, PowerShellBoundRegionOpportunity>(StringComparer.Ordinal);
        var declarations = DeclareFunctions(orderedDocuments, diagnostics, capabilities);
        declarations = DeclareNativeScriptBlocks(declarations, capabilities, targetFramework);
        if (_runtimeFreeModule is not null)
            declarations = declarations.Append(new FunctionDeclaration(_runtimeFreeModule.Document, _runtimeFreeModule.Initializer,
                new PowerShellSymbolId(PowerShellSymbolKind.ModuleInitializer, _runtimeFreeModule.Document.DocumentId,
                    _runtimeFreeModule.Initializer.Name, PowerShellSourceParser.GetSpan(_runtimeFreeModule.Document,
                        _runtimeFreeModule.Initializer.Extent)))).ToArray();
        var availabilitySensitiveFunctions = capabilities == PowerShellCompilationCapabilities.HybridModule
            ? PowerShellHybridFunctionCollisionResolver.FindAvailabilitySensitiveFunctions(
                orderedDocuments.Select(static document => (document.Path, document.SyntaxRoot)),
                declarations.Where(static declaration => declaration.Symbol.Kind == PowerShellSymbolKind.Function)
                    .Select(static declaration => (declaration.Document.Path, declaration.Syntax)))
            : null;
        availabilitySensitiveFunctions?.UnionWith(declarations.Where(declaration =>
                declaration.Document.NativeDependencyTypes.IsUsedBy(declaration.Syntax, capabilities))
            .Select(static declaration => declaration.Syntax.Name));
        var nativeInvocationClosure = PowerShellNativeFunctionBindingPolicy.FindInvocationClosure(
            declarations.Select(static declaration => declaration.Syntax), capabilities, targetFramework,
            orderedDocuments.FirstOrDefault()?.NativeDependencyTypes, availabilitySensitiveFunctions);
        var numericErrorObservedCallees = PowerShellRuntimeExceptionCatchPolicy.FindNumericErrorObservedCallees(orderedDocuments);
        var conditionalNames = orderedDocuments.SelectMany(static document => document.RootFunctionDeclarations)
            .Where(declaration => declaration.UsesConditionalNativeBinding(capabilities))
            .Select(static declaration => declaration.Syntax.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var functionsByName = declarations
            .Where(declaration => !conditionalNames.Contains(declaration.Syntax.Name))
            .GroupBy(static declaration => declaration.Syntax.Name, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() == 1)
            .Where(group => HasTypedFunctionShape(group.Single().Syntax.Body, capabilities))
            .ToDictionary(
                static group => group.Key,
                group => PowerShellLocalCallSemanticBinder.CreateSignature(group.Single().Document, group.Single().Syntax, group.Single().Symbol, targetFramework, capabilities, _semanticProfile.ProfileId,
                    inferLocalArguments: capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
                        orderedDocuments.Length == 2 && orderedDocuments.Any(static item => item.AuthoredProjection is not null)),
                StringComparer.OrdinalIgnoreCase);
        foreach (var signature in functionsByName.Values)
            if (!signature.IsPipelineLifecycle && analyzedReturnTypes is not null &&
                analyzedReturnTypes.TryGetValue(signature.Symbol.StableKey, out var analyzedReturnType))
                signature.SetAnalyzedReturnType(analyzedReturnType);
        for (var iteration = 0; iteration < functionsByName.Count; iteration++)
        {
            var changed = false;
            foreach (var declaration in declarations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!functionsByName.TryGetValue(declaration.Syntax.Name, out var signature) || signature.DeclaredReturnType is not null)
                    continue;
                var inferred = PowerShellLocalCallSemanticBinder.InferReturnType(declaration.Syntax, signature.Parameters, functionsByName);
                if (inferred is not null) changed |= signature.RefineReturnType(inferred);
            }
            if (!changed) break;
        }
        foreach (var declaration in declarations)
        {
            if (!functionsByName.TryGetValue(declaration.Syntax.Name, out var signature) ||
                !signature.IsPipelineLifecycle)
                continue;
            if (PowerShellLocalCallSemanticBinder.HasPipelineLifecycleProcessOutput(
                    declaration.Syntax,
                    signature.Parameters,
                    functionsByName,
                    strictResolver: capabilities == PowerShellCompilationCapabilities.TypedExecutable ? _commandResolver : null))
                signature.SetPipelineLifecycleReturnsCollection();
        }
        if (capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            functionsByName.Values.Any(static signature => signature.IsPipelineLifecycle))
        {
            var ownsExecutableEntry = orderedDocuments.Any(static document => document.AuthoredProjection is not null);
            if (ownsExecutableEntry)
                foreach (var signature in functionsByName.Values.Where(static signature => signature.PipelineLifecycleReturnsCollection))
                    signature.PipelineLifecycleStreamsOutput = true;
            foreach (var pipeline in orderedDocuments.SelectMany(static document =>
                         document.SyntaxRoot.FindAll(static node => node is PipelineAst { PipelineElements.Count: 3 or 4 }, searchNestedScriptBlocks: true))
                     .OfType<PipelineAst>())
            {
                if (TryDescribeComposedLifecycle(pipeline, functionsByName, out var composition))
                {
                    composition.Upstream.PipelineLifecycleSupportsComposition = true;
                    composition.Downstream.PipelineLifecycleSupportsComposition = true;
                    if (composition.First > 0)
                    {
                        composition.Upstream.PipelineLifecycleCompositionMayStopEarly = true;
                        composition.Downstream.PipelineLifecycleCompositionMayStopEarly = true;
                    }
                    continue;
                }
                if (TryGetRuntimeFreePipelineLifecycleSelection(pipeline, functionsByName, capabilities, out var limit) &&
                    limit > 0 && pipeline.PipelineElements[1] is CommandAst target &&
                    TryGetLocalFunction(target, functionsByName, out var signature))
                {
                    signature.PipelineLifecycleHasOutputLimit = true;
                    signature.PipelineLifecycleStreamsOutput = true;
                }
            }
            foreach (var declaration in declarations)
                if (functionsByName.TryGetValue(declaration.Syntax.Name, out var signature) &&
                    signature.PipelineLifecycleSupportsComposition && signature.DeclaredReturnType is null &&
                    PowerShellLocalCallSemanticBinder.InferPipelineLifecycleRecordType(
                        declaration.Syntax, signature, functionsByName) is { } recordType)
                    signature.RefineReturnType(recordType);
        }

        var failedDiagnostics = new Dictionary<string, PowerShellSemanticDiagnostic[]>(StringComparer.OrdinalIgnoreCase);
        List<PowerShellBoundFunction> functions;
        while (true)
        {
            functions = new List<PowerShellBoundFunction>();
            var roundDiagnostics = new List<PowerShellSemanticDiagnostic>();
            foreach (var declaration in declarations.OrderBy(static item => item.Symbol.StableKey, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (declaration.Document.Errors.Length > 0 || !functionsByName.ContainsKey(declaration.Syntax.Name)) continue;
                var functionDiagnostics = new List<PowerShellSemanticDiagnostic>();
                // The guarded region rewriter attaches only to authored functions.
                // A synthetic file initializer must lower as a whole or stay hosted.
                var syntheticRoot = declaration.Document.NativeScriptRootName == declaration.Syntax.Name;
                var canOwnRetainedRegion = declaration.Symbol.Kind == PowerShellSymbolKind.Function && !syntheticRoot;
                var bound = BindFunction(
                    declaration.Document,
                    declaration.Syntax,
                    declaration.Symbol,
                    functionsByName,
                    functionDiagnostics,
                    targetFramework,
                    capabilities,
                    capabilities.HasFlag(PowerShellCompilationCapability.HybridTypedRegions) &&
                    canOwnRetainedRegion
                        ? regionCandidates
                        : null,
                    capabilities.HasFlag(PowerShellCompilationCapability.HybridTypedRegions) && !syntheticRoot
                        ? regionOpportunities
                        : null,
                    declaration.Symbol.Kind is PowerShellSymbolKind.NativeScriptBlock or PowerShellSymbolKind.ConditionalFunction ||
                    nativeInvocationClosure.Contains(declaration.Syntax.Name) ||
                    declaration.Document.PreserveFunctionDeclarationTiming,
                    declaration.NativeNestedDeclaration);
                // An unresolved authored parameter keeps the function hosted. Its native
                // binding may still yield safe prefix regions, while an ordinary hosted
                // binding can independently prove a detached terminal region. Evaluate
                // that second view in isolation so neither binding erases the other's
                // candidates or promotes the unresolved function as a whole.
                if (bound is null && canOwnRetainedRegion &&
                    capabilities.HasFlag(PowerShellCompilationCapability.HybridTypedRegions) &&
                    capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
                    functionDiagnostics.Any(static diagnostic => diagnostic.Code == PowerShellCompilationFeatureIds.ParameterType) &&
                    PowerShellParameterSyntax.GetParameters(declaration.Syntax.Body).Any(static parameter =>
                        PowerShellCompilationParameterTypePolicy.FindUnresolvedAuthoredType(parameter) is not null))
                {
                    var hostedRegions = new Dictionary<string, PowerShellBoundRegionCandidate>(StringComparer.Ordinal);
                    BindFunction(declaration.Document, declaration.Syntax, declaration.Symbol, functionsByName,
                        new List<PowerShellSemanticDiagnostic>(), targetFramework,
                        capabilities & ~PowerShellCompilationCapability.NativeFunctionBinding,
                        hostedRegions);
                    foreach (var region in hostedRegions)
                        if (!regionCandidates.ContainsKey(region.Key))
                            regionCandidates.Add(region.Key, region.Value);
                }
                if (bound is not null && numericErrorObservedCallees.Contains(declaration.Syntax.Name) &&
                    PowerShellRuntimeExceptionCatchPolicy.RequiresNumericErrorWrapping(bound))
                {
                    functionDiagnostics.Add(new PowerShellSemanticDiagnostic(
                        "PSB2411",
                        "A local caller observes PowerShell-specific numeric error wrapping; this numeric callee must retain its PowerShell command behavior.",
                        bound.Body.Span));
                    bound = null;
                }
                if (bound is not null && !PowerShellRuntimeFreeModuleInitializationPolicy.Validate(bound, functionDiagnostics))
                    bound = null;
                if (bound is not null)
                {
                    functions.Add(bound);
                    roundDiagnostics.AddRange(functionDiagnostics);
                }
                else if (!failedDiagnostics.ContainsKey(declaration.Syntax.Name))
                {
                    failedDiagnostics.Add(declaration.Syntax.Name, functionDiagnostics.ToArray());
                }
            }

            var moduleStateOriginsChanged = false;
            foreach (var function in functions)
            {
                if (!PowerShellModuleStateOriginPolicy.ReturnsDerivedModuleState(function)) continue;
                moduleStateOriginsChanged |= functionsByName[function.Symbol.Name].MarkReturnsModuleStateDerived();
            }
            if (moduleStateOriginsChanged) continue;

            if (capabilities == PowerShellCompilationCapabilities.TypedExecutable)
                ExcludeUnprovedFinallyCompositions(functions, functionsByName, failedDiagnostics);

            var boundNames = functions.Select(static function => function.Symbol.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (boundNames.SetEquals(functionsByName.Keys))
            {
                diagnostics.AddRange(failedDiagnostics.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase).SelectMany(static pair => pair.Value));
                diagnostics.AddRange(roundDiagnostics);
                break;
            }
            functionsByName = functionsByName
                .Where(pair => boundNames.Contains(pair.Key))
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        }

        var boundDocuments = orderedDocuments.Select(document => new PowerShellBoundSourceDocument(
            document.DocumentId,
            document.Path,
            PowerShellSourceParser.GetSpan(document, document.SyntaxRoot.Extent),
            declarations.Where(declaration => declaration.Document.DocumentId == document.DocumentId)
                .Select(static declaration => declaration.Symbol)
                .OrderBy(static symbol => symbol.StableKey, StringComparer.Ordinal)
                .ToArray(), document.Text)).ToArray();

        var program = new PowerShellBoundProgram(
            boundDocuments,
            functions.OrderBy(static function => function.Symbol.StableKey, StringComparer.Ordinal).ToArray(),
            OrderDiagnostics(diagnostics), targetCapabilities: capabilities, semanticHostFamily: _semanticProfile.Family);
        return new PowerShellSemanticBindingResult(
            program,
            regionCandidates.Values
                .OrderBy(static candidate => candidate.RegionFunction.Symbol.StableKey, StringComparer.Ordinal)
                .ToArray(),
            regionOpportunities.Values
                .OrderBy(static opportunity => opportunity.RegionFunction.Symbol.StableKey, StringComparer.Ordinal)
                .ToArray(), _runtimeFreeModule);
    }

    private static bool HasTypedFunctionShape(ScriptBlockAst body, PowerShellCompilationCapability capabilities)
        => (body.DynamicParamBlock is null &&
            body.BeginBlock is null &&
            body.ProcessBlock is null &&
            GetCleanBlock(body) is null) ||
           PowerShellBinaryProcessPolicy.CanBind(body, capabilities) ||
           PowerShellRuntimeFreePipelineLifecyclePolicy.TryGetPipelineParameter(body, capabilities, out _, out _) ||
           body.DynamicParamBlock is null && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) ||
           PowerShellNativeFunctionBindingPolicy.SupportsDynamicParameters(body, capabilities);

    private static NamedBlockAst? GetCleanBlock(ScriptBlockAst body)
        => body.GetType().GetProperty("CleanBlock")?.GetValue(body) as NamedBlockAst;
}

internal sealed class PowerShellSemanticBindingResult
{
    internal PowerShellSemanticBindingResult(
        PowerShellBoundProgram program,
        PowerShellBoundRegionCandidate[] regionCandidates,
        PowerShellBoundRegionOpportunity[] regionOpportunities)
        : this(program, regionCandidates, regionOpportunities, null) { }

    internal PowerShellSemanticBindingResult(
        PowerShellBoundProgram program,
        PowerShellBoundRegionCandidate[] regionCandidates,
        PowerShellBoundRegionOpportunity[] regionOpportunities,
        PowerShellRuntimeFreeModuleDefinition? runtimeFreeModule)
    {
        Program = program;
        RegionCandidates = regionCandidates ?? Array.Empty<PowerShellBoundRegionCandidate>();
        RegionOpportunities = regionOpportunities ?? Array.Empty<PowerShellBoundRegionOpportunity>();
        RuntimeFreeModule = runtimeFreeModule;
    }

    internal PowerShellBoundProgram Program { get; }
    internal PowerShellImmutableArray<PowerShellBoundRegionCandidate> RegionCandidates { get; }
    internal PowerShellImmutableArray<PowerShellBoundRegionOpportunity> RegionOpportunities { get; }
    internal PowerShellRuntimeFreeModuleDefinition? RuntimeFreeModule { get; }
}
