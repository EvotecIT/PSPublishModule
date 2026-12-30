namespace PowerForge;

internal enum PowerShellSymbolKind
{
    SourceDocument,
    Function,
    Parameter,
    Local,
    PipelineVariable,
    GeneratedCommand,
    ModuleState,
    ModuleInitializer,
    NativeScriptBlock,
    // A root declaration installed by retained module control flow, with an assembly-local factory caller.
    ConditionalFunction
}

/// <summary>
/// Stable semantic identity derived from canonical declaration facts rather than traversal order.
/// </summary>
internal sealed class PowerShellSymbolId : IEquatable<PowerShellSymbolId>
{
    internal PowerShellSymbolId(PowerShellSymbolKind kind, string documentId, string name, SourceSpan declaration, string? identityPath = null)
    {
        Kind = kind;
        DocumentId = documentId ?? string.Empty;
        Name = name ?? string.Empty;
        Declaration = declaration;
        StableKey = string.Concat(kind.ToString(), ":", DocumentId, ":", (identityPath ?? Name).ToUpperInvariant());
    }

    internal PowerShellSymbolKind Kind { get; }
    internal string DocumentId { get; }
    internal string Name { get; }
    internal SourceSpan Declaration { get; }
    internal string StableKey { get; }

    public bool Equals(PowerShellSymbolId? other)
        => other is not null && string.Equals(StableKey, other.StableKey, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as PowerShellSymbolId);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(StableKey);
}

internal enum PowerShellTypeFactProvenance
{
    Explicit,
    Literal,
    Inferred,
    CommandContract,
    Widened,
    Unknown,
    // A closed numeric union keeps the authored boxed CLR type through promotion.
    Int32OrDouble,
    // A command's consumed success stream collapses to empty, one record, or an array.
    CapturedCommandOutput
}

internal enum PowerShellDictionaryValueKind
{
    None,
    String,
    Object,
    HelpMetadata,
    CsvRow,
    ClosedRecord
}

internal sealed class PowerShellTypeFact
{
    internal PowerShellTypeFact(
        Type clrType,
        PowerShellTypeFactProvenance provenance,
        string explanation,
        IReadOnlyDictionary<string, PowerShellTypeFact>? knownProperties = null,
        PowerShellDictionaryValueKind dictionaryValueKind = PowerShellDictionaryValueKind.None,
        PowerShellInt32Range? int32Range = null,
        IReadOnlyList<Type>? closedAlternativeTypes = null)
    {
        ClrType = clrType ?? throw new ArgumentNullException(nameof(clrType));
        Provenance = provenance;
        Explanation = explanation ?? string.Empty;
        KnownProperties = CopyKnownProperties(knownProperties);
        DictionaryValueKind = dictionaryValueKind;
        Int32Range = clrType == typeof(int) ? int32Range : null;
        ClosedAlternativeTypes = Array.AsReadOnly((closedAlternativeTypes ?? Array.Empty<Type>()).ToArray());
    }

    internal Type ClrType { get; }
    internal PowerShellTypeFactProvenance Provenance { get; }
    internal string Explanation { get; }
    internal IReadOnlyDictionary<string, PowerShellTypeFact> KnownProperties { get; }
    internal PowerShellDictionaryValueKind DictionaryValueKind { get; }
    internal PowerShellInt32Range? Int32Range { get; }
    /// <summary>
    /// Exact authored CLR alternatives carried by a compiler-owned envelope. Empty for ordinary
    /// PowerShell values; the general object/ETS path never acquires this evidence.
    /// </summary>
    internal IReadOnlyList<Type> ClosedAlternativeTypes { get; }
    /// <summary>
    /// The CLR return type behind captured command output. A function can run hosted commands and
    /// still return its value directly, so a call that is not captured must pass that value on.
    /// </summary>
    internal Type? UncapturedReturnType { get; init; }

    internal PowerShellTypeFact WithInt32Range(PowerShellInt32Range range)
        => new(ClrType, Provenance, Explanation, KnownProperties, DictionaryValueKind, range, ClosedAlternativeTypes);

    internal bool TryGetKnownProperty(string name, out PowerShellTypeFact property)
        => KnownProperties.TryGetValue(name, out property!);

    internal PowerShellTypeFact WithKnownProperty(string name, PowerShellTypeFact property)
    {
        var properties = CopyKnownProperties(KnownProperties);
        properties[name] = property;
        return new PowerShellTypeFact(ClrType, Provenance, Explanation, properties, DictionaryValueKind, Int32Range, ClosedAlternativeTypes);
    }

    private static Dictionary<string, PowerShellTypeFact> CopyKnownProperties(
        IEnumerable<KeyValuePair<string, PowerShellTypeFact>>? properties)
    {
        var copy = new Dictionary<string, PowerShellTypeFact>(StringComparer.OrdinalIgnoreCase);
        if (properties is null) return copy;
        foreach (var property in properties) copy[property.Key] = property.Value;
        return copy;
    }

    internal static PowerShellTypeFact Unknown { get; } = new(typeof(object), PowerShellTypeFactProvenance.Unknown, "No static type fact is available.");
}

internal enum PowerShellValueState
{
    Known,
    Null,
    Missing,
    AutomationNull,
    Unknown
}

internal enum PowerShellOutputCardinality
{
    None,
    Scalar,
    Collection,
    Unknown
}

[Flags]
internal enum PowerShellSemanticEffect
{
    None = 0,
    SuccessOutput = 1,
    NonSuccessStream = 2,
    Mutation = 4,
    FileSystem = 8,
    Network = 16,
    Process = 32,
    Host = 64,
    TerminatingError = 128
}

[Flags]
internal enum PowerShellRequiredCapability
{
    None = 0,
    PowerShellHost = 1,
    CommandRegion = 2,
    FileSystem = 4,
    Network = 8,
    NativeProcess = 16,
    Com = 32,
    Reflection = 64,
    PowerShellLanguageOperators = 128,
    RuntimeStateIntrinsics = 256,
    PowerShellHostTypes = 512,
    PowerShellStreams = 1024,
    PowerShellLanguageConversions = 2048,
    RuntimeFreeProviderOperations = 4096,
    PowerShellModuleState = 8192,
    PowerShellModuleStateRead = 16384,
    PowerShellModuleStateWrite = 32768,
    PowerShellStatementErrors = 65536,
    PowerShellStopping = 131072,
    NativeFunctionBinding = 262144,
    RuntimeFreeSuccessOutput = 524288,
    RuntimeFreeDiagnostics = 1048576
}

internal enum PowerShellExecutionDispositionKind
{
    Typed,
    Hosted,
    Fallback,
    Rejected
}

internal sealed class PowerShellExecutionDisposition
{
    internal PowerShellExecutionDisposition(PowerShellExecutionDispositionKind kind, string reasonCode, string explanation)
    {
        Kind = kind;
        ReasonCode = reasonCode ?? string.Empty;
        Explanation = explanation ?? string.Empty;
    }

    internal PowerShellExecutionDispositionKind Kind { get; }
    internal string ReasonCode { get; }
    internal string Explanation { get; }

    internal static PowerShellExecutionDisposition Typed { get; } = new(PowerShellExecutionDispositionKind.Typed, string.Empty, string.Empty);
}

internal abstract class PowerShellBoundNode
{
    protected PowerShellBoundNode(
        SourceSpan span,
        PowerShellTypeFact type,
        PowerShellValueState valueState,
        PowerShellOutputCardinality cardinality,
        PowerShellSemanticEffect effects,
        PowerShellRequiredCapability capabilities,
        PowerShellExecutionDisposition disposition)
    {
        Span = span;
        Type = type;
        ValueState = valueState;
        Cardinality = cardinality;
        Effects = effects;
        Capabilities = capabilities;
        Disposition = disposition;
    }

    internal SourceSpan Span { get; }
    internal PowerShellTypeFact Type { get; }
    internal PowerShellValueState ValueState { get; }
    internal PowerShellOutputCardinality Cardinality { get; }
    internal PowerShellSemanticEffect Effects { get; }
    internal PowerShellRequiredCapability Capabilities { get; }
    internal PowerShellExecutionDisposition Disposition { get; }
}

internal abstract class PowerShellBoundStatement : PowerShellBoundNode
{
    protected PowerShellBoundStatement(
        SourceSpan span,
        PowerShellSemanticEffect effects,
        PowerShellRequiredCapability capabilities = PowerShellRequiredCapability.None,
        PowerShellExecutionDisposition? disposition = null)
        : base(span, new PowerShellTypeFact(typeof(void), PowerShellTypeFactProvenance.Inferred, "Statements do not produce a CLR value."), PowerShellValueState.Known, PowerShellOutputCardinality.None, effects, capabilities, disposition ?? PowerShellExecutionDisposition.Typed)
    {
    }
}

internal abstract class PowerShellBoundExpression : PowerShellBoundNode
{
    protected PowerShellBoundExpression(
        SourceSpan span,
        PowerShellTypeFact type,
        PowerShellValueState valueState,
        PowerShellSemanticEffect effects = PowerShellSemanticEffect.None,
        PowerShellRequiredCapability capabilities = PowerShellRequiredCapability.None)
        : base(span, type, valueState, PowerShellOutputCardinality.Scalar, effects, capabilities, PowerShellExecutionDisposition.Typed)
    {
    }
}

internal sealed class PowerShellBoundLiteralExpression : PowerShellBoundExpression
{
    internal PowerShellBoundLiteralExpression(SourceSpan span, object? value, PowerShellTypeFact type, PowerShellValueState valueState)
        : base(span, type, valueState)
    {
        Value = value;
    }

    internal object? Value { get; }
}

internal sealed class PowerShellBoundVariableExpression : PowerShellBoundExpression
{
    internal PowerShellBoundVariableExpression(
        SourceSpan span,
        PowerShellSymbolId symbol,
        PowerShellTypeFact type,
        PowerShellValueState valueState = PowerShellValueState.Unknown,
        bool isModuleStateDerived = false,
        bool isBraceFreeString = false)
        : base(span, type, valueState)
    {
        Symbol = symbol;
        IsModuleStateDerived = isModuleStateDerived;
        IsBraceFreeString = type.ClrType == typeof(string) && isBraceFreeString;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal bool IsModuleStateDerived { get; }
    internal bool IsBraceFreeString { get; }
}

internal sealed class PowerShellBoundConversionExpression : PowerShellBoundExpression
{
    internal PowerShellBoundConversionExpression(
        SourceSpan span,
        PowerShellTypeFact targetType,
        PowerShellBoundExpression operand,
        bool usePowerShellLanguageRuntime = false,
        bool usePowerShellTruthiness = false,
        bool normalizeNullString = false,
        string? nativeSourcePath = null,
        string nativeSourceText = "", bool nativePostTestCondition = false, bool useNativeConversion = false,
        bool useNativeCustomObjectConversion = false, string? nativeRuntimeTypeName = null, SourceSpan? nativeRuntimeTypeSpan = null)
        : base(
            span,
            targetType,
            normalizeNullString ? PowerShellValueState.Known : operand.ValueState,
            operand.Effects | (nativeSourcePath is null && !useNativeConversion ? PowerShellSemanticEffect.None : PowerShellSemanticEffect.Host | PowerShellSemanticEffect.TerminatingError),
            operand.Capabilities | (usePowerShellLanguageRuntime || usePowerShellTruthiness ? PowerShellRequiredCapability.PowerShellLanguageConversions : PowerShellRequiredCapability.None) |
                (nativeSourcePath is null && !useNativeConversion ? PowerShellRequiredCapability.None : PowerShellRequiredCapability.NativeFunctionBinding |
                    PowerShellRequiredCapability.PowerShellHost | PowerShellRequiredCapability.PowerShellStatementErrors))
    {
        if (usePowerShellLanguageRuntime && usePowerShellTruthiness)
            throw new ArgumentException("A bound conversion cannot select two PowerShell language conversion operations.");
        if (useNativeCustomObjectConversion && (!useNativeConversion || targetType.ClrType != typeof(object)))
            throw new ArgumentException("Custom-object conversion requires the native binder and an object result contract.");
        if (nativeRuntimeTypeName is not null && (!useNativeConversion || targetType.ClrType != typeof(object)))
            throw new ArgumentException("A runtime-resolved conversion target requires the native binder and an object result contract.");
        if (normalizeNullString && (usePowerShellLanguageRuntime || usePowerShellTruthiness ||
            targetType.ClrType != typeof(string) || operand.Type.ClrType != typeof(string)))
            throw new ArgumentException("Null-string normalization requires one CLR string operand and destination.");
        Operand = operand;
        UsePowerShellLanguageRuntime = usePowerShellLanguageRuntime;
        UsePowerShellTruthiness = usePowerShellTruthiness;
        NormalizeNullString = normalizeNullString;
        NativeSourcePath = nativeSourcePath;
        NativeSourceText = nativeSourceText;
        NativePostTestCondition = nativePostTestCondition;
        UseNativeConversion = useNativeConversion;
        UseNativeCustomObjectConversion = useNativeCustomObjectConversion;
        NativeRuntimeTypeName = nativeRuntimeTypeName;
        NativeRuntimeTypeSpan = nativeRuntimeTypeSpan;
    }

    internal PowerShellBoundExpression Operand { get; }
    internal bool UsePowerShellLanguageRuntime { get; }
    internal bool UsePowerShellTruthiness { get; }
    internal bool NormalizeNullString { get; }
    internal string? NativeSourcePath { get; }
    internal string NativeSourceText { get; }
    internal bool NativePostTestCondition { get; }
    internal bool UseNativeConversion { get; }
    internal bool UseNativeCustomObjectConversion { get; }
    internal string? NativeRuntimeTypeName { get; }
    internal SourceSpan? NativeRuntimeTypeSpan { get; }
}

internal enum PowerShellLocalCallResultProjection
{
    None,
    ClosedCollectionFactory
}

internal sealed class PowerShellBoundInvocationExpression : PowerShellBoundExpression
{
    internal PowerShellBoundInvocationExpression(
        SourceSpan span,
        PowerShellSymbolId target,
        PowerShellBoundExpression[] arguments,
        PowerShellTypeFact returnType,
        int[]? authoredEvaluationOrder = null,
        string[]? boundParameterNames = null,
        bool returnsModuleStateDerived = false,
        bool capturesSuccessOutput = false,
        PowerShellLocalCallResultProjection resultProjection = PowerShellLocalCallResultProjection.None,
        PowerShellCompiledRegionLocalCall? closedCollectionFactory = null)
        : base(
            span,
            returnType,
            PowerShellValueState.Unknown,
            arguments.Aggregate(PowerShellSemanticEffect.None, static (effects, argument) => effects | argument.Effects),
            arguments.Aggregate(capturesSuccessOutput ? PowerShellRequiredCapability.PowerShellStatementErrors | PowerShellRequiredCapability.PowerShellStreams :
                PowerShellRequiredCapability.None, static (capabilities, argument) => capabilities | argument.Capabilities))
    {
        Target = target;
        Arguments = arguments ?? Array.Empty<PowerShellBoundExpression>();
        AuthoredEvaluationOrder = authoredEvaluationOrder ?? Enumerable.Range(0, Arguments.Length).ToArray();
        BoundParameterNames = boundParameterNames ?? Array.Empty<string>();
        ReturnsModuleStateDerived = returnsModuleStateDerived;
        CapturesSuccessOutput = capturesSuccessOutput;
        ResultProjection = resultProjection;
        ClosedCollectionFactory = closedCollectionFactory;
    }

    internal PowerShellSymbolId Target { get; }
    internal PowerShellImmutableArray<PowerShellBoundExpression> Arguments { get; }
    internal PowerShellImmutableArray<int> AuthoredEvaluationOrder { get; }
    internal PowerShellImmutableArray<string> BoundParameterNames { get; }
    internal bool ReturnsModuleStateDerived { get; }
    internal bool CapturesSuccessOutput { get; }
    internal PowerShellLocalCallResultProjection ResultProjection { get; }
    internal PowerShellCompiledRegionLocalCall? ClosedCollectionFactory { get; }
}

/// <summary>One proved non-enumerated record returned by a closed local collection factory.</summary>
internal sealed class PowerShellBoundClosedCollectionFactoryResultExpression : PowerShellBoundExpression
{
    internal PowerShellBoundClosedCollectionFactoryResultExpression(PowerShellBoundVariableExpression value)
        : base(value.Span, value.Type, value.ValueState, value.Effects, value.Capabilities)
    {
        Value = value;
    }

    internal PowerShellBoundVariableExpression Value { get; }
}

internal class PowerShellBoundReturnStatement : PowerShellBoundStatement
{
    internal PowerShellBoundReturnStatement(SourceSpan span, PowerShellBoundExpression? expression, bool emitsValue = true)
        : this(span, expression, emitsValue, emitsSuccessOutput: true) { }

    protected PowerShellBoundReturnStatement(SourceSpan span, PowerShellBoundExpression? expression, bool emitsValue, bool emitsSuccessOutput)
        : base(span,
            (expression?.Effects ?? PowerShellSemanticEffect.None) |
            (expression is null || !emitsValue || !emitsSuccessOutput ? PowerShellSemanticEffect.None : PowerShellSemanticEffect.SuccessOutput) |
            (expression is PowerShellBoundMutationExpression ? PowerShellSemanticEffect.Mutation : PowerShellSemanticEffect.None),
            expression?.Capabilities ?? PowerShellRequiredCapability.None)
    {
        Expression = expression;
        EmitsValue = expression is not null && emitsValue;
        EmitsSuccessOutput = EmitsValue && emitsSuccessOutput;
    }

    internal PowerShellBoundExpression? Expression { get; }
    internal bool EmitsValue { get; }
    internal bool EmitsSuccessOutput { get; }
}

internal sealed class PowerShellBoundExpressionStatement : PowerShellBoundStatement
{
    internal PowerShellBoundExpressionStatement(SourceSpan span, PowerShellBoundExpression expression, bool emitsOutput,
        bool requiresOutputContinuation = false, bool discardsSuccessOutput = false,
        bool collectsLifecycleOutput = false)
        : base(span,
            expression.Effects |
            (emitsOutput ? PowerShellSemanticEffect.SuccessOutput : PowerShellSemanticEffect.None) |
            (expression is PowerShellBoundMutationExpression ? PowerShellSemanticEffect.Mutation : PowerShellSemanticEffect.None),
            expression.Capabilities)
    {
        Expression = expression;
        EmitsOutput = emitsOutput;
        RequiresOutputContinuation = requiresOutputContinuation;
        DiscardsSuccessOutput = discardsSuccessOutput;
        CollectsLifecycleOutput = collectsLifecycleOutput;
    }

    internal PowerShellBoundExpression Expression { get; }
    internal bool EmitsOutput { get; }
    /// <summary>Success output must continue execution rather than become the method return.</summary>
    internal bool RequiresOutputContinuation { get; }
    /// <summary>The authored statement explicitly discards its operand's success output.</summary>
    internal bool DiscardsSuccessOutput { get; }
    internal bool CollectsLifecycleOutput { get; }
}

internal sealed class PowerShellBoundAssignmentStatement : PowerShellBoundStatement
{
    internal PowerShellBoundAssignmentStatement(
        SourceSpan span,
        PowerShellSymbolId target,
        PowerShellBoundExpression value,
        PowerShellBoundMutationOperator operation = PowerShellBoundMutationOperator.Assign,
        bool normalizeNullString = false,
        PowerShellIntegralMutationSemantics integralSemantics = PowerShellIntegralMutationSemantics.None,
        bool preserveStatementErrors = false)
        : base(span, PowerShellSemanticEffect.Mutation | value.Effects |
                (preserveStatementErrors ? PowerShellSemanticEffect.TerminatingError : PowerShellSemanticEffect.None),
            value.Capabilities | (preserveStatementErrors ? PowerShellRequiredCapability.PowerShellStatementErrors : PowerShellRequiredCapability.None))
    {
        Target = target;
        Value = value;
        Operation = operation;
        NormalizeNullString = normalizeNullString;
        IntegralSemantics = integralSemantics;
        PreserveStatementErrors = preserveStatementErrors;
    }

    internal PowerShellSymbolId Target { get; }
    internal PowerShellBoundExpression Value { get; }
    internal PowerShellBoundMutationOperator Operation { get; }
    internal bool NormalizeNullString { get; }
    internal PowerShellIntegralMutationSemantics IntegralSemantics { get; }
    internal bool PreserveStatementErrors { get; }
}

internal sealed class PowerShellBoundParameter
{
    internal PowerShellBoundParameter(
        PowerShellSymbolId symbol,
        PowerShellTypeFact type,
        PowerShellCompilationParameter contract,
        bool defaultsToCurrentDirectory = false)
    {
        Symbol = symbol;
        Type = type;
        Contract = contract;
        DefaultsToCurrentDirectory = defaultsToCurrentDirectory;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal PowerShellTypeFact Type { get; }
    internal PowerShellCompilationParameter Contract { get; }
    internal bool DefaultsToCurrentDirectory { get; }
}

internal sealed class PowerShellBoundLocal
{
    internal PowerShellBoundLocal(PowerShellSymbolId symbol, PowerShellTypeFact type)
    {
        Symbol = symbol;
        Type = type;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal PowerShellTypeFact Type { get; }
}

internal sealed class PowerShellLexicalScope
{
    internal PowerShellLexicalScope(PowerShellSymbolId owner, PowerShellSymbolId[] symbols, bool processRecord = false)
    {
        ProcessRecord = processRecord;
        Owner = owner;
        Symbols = symbols ?? Array.Empty<PowerShellSymbolId>();
    }

    internal PowerShellSymbolId Owner { get; }
    internal bool ProcessRecord { get; }
    internal PowerShellImmutableArray<PowerShellSymbolId> Symbols { get; }
}

internal sealed class PowerShellBoundHelpMetadata
{
    internal PowerShellBoundHelpMetadata(
        string synopsis,
        string description,
        string notes,
        IReadOnlyDictionary<string, string> parameters,
        string[] examples,
        string[] links,
        string[] inputs,
        string[] outputs)
    {
        Synopsis = synopsis ?? string.Empty;
        Description = description ?? string.Empty;
        Notes = notes ?? string.Empty;
        Parameters = parameters ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Examples = examples ?? Array.Empty<string>();
        Links = links ?? Array.Empty<string>();
        Inputs = inputs ?? Array.Empty<string>();
        Outputs = outputs ?? Array.Empty<string>();
    }

    internal string Synopsis { get; }
    internal string Description { get; }
    internal string Notes { get; }
    internal IReadOnlyDictionary<string, string> Parameters { get; }
    internal PowerShellImmutableArray<string> Examples { get; }
    internal PowerShellImmutableArray<string> Links { get; }
    internal PowerShellImmutableArray<string> Inputs { get; }
    internal PowerShellImmutableArray<string> Outputs { get; }

    internal PowerShellCompilationHelp ToPublicModel()
        => new()
        {
            Synopsis = Synopsis,
            Description = Description,
            Notes = Notes,
            Parameters = Parameters.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase),
            Examples = Examples.ToArray(),
            Links = Links.ToArray(),
            Inputs = Inputs.ToArray(),
            Outputs = Outputs.ToArray()
        };
}

internal sealed class PowerShellBoundBlock
{
    internal PowerShellBoundBlock(SourceSpan span, PowerShellBoundStatement[] statements)
    {
        Span = span;
        Statements = statements ?? Array.Empty<PowerShellBoundStatement>();
    }

    internal SourceSpan Span { get; }
    internal PowerShellImmutableArray<PowerShellBoundStatement> Statements { get; }
    internal PowerShellSemanticEffect Effects => Statements.Aggregate(PowerShellSemanticEffect.None, static (value, statement) => value | statement.Effects);
    internal PowerShellRequiredCapability Capabilities => Statements.Aggregate(PowerShellRequiredCapability.None, static (value, statement) => value | statement.Capabilities);
}

internal sealed class PowerShellBoundFunction
{
    internal PowerShellBoundFunction(
        PowerShellSymbolId symbol,
        PowerShellBoundParameter[] parameters,
        PowerShellBoundLocal[] locals,
        PowerShellLexicalScope scope,
        PowerShellBoundHelpMetadata? help,
        string[] aliases,
        PowerShellCompilationCommandBinding commandBinding,
        Type? declaredOutputType,
        string declaredOutputTypeName,
        PowerShellBoundBlock body,
        PowerShellTypeFact returnType,
        PowerShellOutputCardinality outputCardinality,
        PowerShellSemanticEffect effects,
        PowerShellRequiredCapability capabilities,
        PowerShellExecutionDisposition disposition,
        PowerShellNativeFunctionBinding? nativeFunctionBinding = null,
        PowerShellOutputTypeDeclaration[]? outputTypeDeclarations = null,
        PowerShellBoundStrictLifecycle? strictLifecycle = null)
    {
        Symbol = symbol;
        Parameters = parameters ?? Array.Empty<PowerShellBoundParameter>();
        Locals = locals ?? Array.Empty<PowerShellBoundLocal>();
        Scope = scope;
        Help = help;
        Aliases = aliases ?? Array.Empty<string>();
        CommandBinding = commandBinding ?? new PowerShellCompilationCommandBinding();
        DeclaredOutputType = declaredOutputType;
        DeclaredOutputTypeName = declaredOutputTypeName ?? string.Empty;
        OutputTypeDeclarations = outputTypeDeclarations ?? Array.Empty<PowerShellOutputTypeDeclaration>();
        Body = body;
        ReturnType = returnType;
        OutputCardinality = outputCardinality;
        Effects = effects;
        Capabilities = capabilities;
        Disposition = disposition;
        NativeFunctionBinding = nativeFunctionBinding;
        StrictLifecycle = strictLifecycle;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal PowerShellImmutableArray<PowerShellBoundParameter> Parameters { get; }
    internal PowerShellImmutableArray<PowerShellBoundLocal> Locals { get; }
    internal PowerShellLexicalScope Scope { get; }
    internal PowerShellBoundHelpMetadata? Help { get; }
    internal PowerShellImmutableArray<string> Aliases { get; }
    internal PowerShellCompilationCommandBinding CommandBinding { get; }
    internal Type? DeclaredOutputType { get; }
    internal string DeclaredOutputTypeName { get; }
    internal PowerShellOutputTypeDeclaration[] OutputTypeDeclarations { get; }
    internal PowerShellBoundBlock Body { get; }
    internal PowerShellTypeFact ReturnType { get; }
    internal PowerShellOutputCardinality OutputCardinality { get; }
    internal PowerShellSemanticEffect Effects { get; }
    internal PowerShellRequiredCapability Capabilities { get; }
    internal PowerShellExecutionDisposition Disposition { get; }

    internal PowerShellNativeFunctionBinding? NativeFunctionBinding { get; }
    internal PowerShellBoundStrictLifecycle? StrictLifecycle { get; }

    internal PowerShellBoundFunction WithAnalysis(
        PowerShellTypeFact? returnType = null,
        PowerShellOutputCardinality? outputCardinality = null,
        PowerShellSemanticEffect? effects = null,
        PowerShellRequiredCapability? capabilities = null,
        PowerShellExecutionDisposition? disposition = null)
        => new(Symbol, Parameters.ToArray(), Locals.ToArray(), Scope, Help, Aliases.ToArray(), CommandBinding, DeclaredOutputType, DeclaredOutputTypeName, Body, returnType ?? ReturnType, outputCardinality ?? OutputCardinality, effects ?? Effects, capabilities ?? Capabilities, disposition ?? Disposition, NativeFunctionBinding, OutputTypeDeclarations, StrictLifecycle);

    /// <summary>Replaces the body after analysis, keeping the propagated effects and capabilities.</summary>
    internal PowerShellBoundFunction WithAnalyzedBody(PowerShellBoundBlock body, PowerShellBoundLocal[] locals)
        => new(Symbol, Parameters.ToArray(), locals, Scope, Help, Aliases.ToArray(), CommandBinding, DeclaredOutputType, DeclaredOutputTypeName, body, ReturnType, OutputCardinality, Effects, Capabilities, Disposition, NativeFunctionBinding, OutputTypeDeclarations, StrictLifecycle);

    internal PowerShellBoundFunction WithBody(PowerShellBoundBlock body)
        => new(Symbol, Parameters.ToArray(), Locals.ToArray(), Scope, Help, Aliases.ToArray(), CommandBinding, DeclaredOutputType, DeclaredOutputTypeName, body, ReturnType, OutputCardinality, body.Effects, body.Capabilities, Disposition, NativeFunctionBinding, OutputTypeDeclarations, StrictLifecycle);
}

internal sealed class PowerShellBoundSourceDocument
{
    internal PowerShellBoundSourceDocument(string documentId, string path, SourceSpan span, PowerShellSymbolId[] functions, string sourceText = "")
    {
        DocumentId = documentId;
        Path = path;
        Span = span;
        Functions = functions ?? Array.Empty<PowerShellSymbolId>();
        SourceText = sourceText;
    }

    internal string DocumentId { get; }
    internal string Path { get; }
    internal SourceSpan Span { get; }
    internal PowerShellImmutableArray<PowerShellSymbolId> Functions { get; }
    internal string SourceText { get; }
}

internal sealed class PowerShellBoundProgram
{
    internal PowerShellBoundProgram(
        PowerShellBoundSourceDocument[] documents,
        PowerShellBoundFunction[] functions,
        PowerShellSemanticDiagnostic[] diagnostics,
        PowerShellCallGraphEdge[]? callGraph = null,
        PowerShellCompilationCapability targetCapabilities = PowerShellCompilationCapability.None,
        PowerShellCompilationSemanticHostFamily semanticHostFamily = PowerShellCompilationSemanticHostFamily.PowerShell7)
    {
        Documents = documents ?? Array.Empty<PowerShellBoundSourceDocument>();
        Functions = functions ?? Array.Empty<PowerShellBoundFunction>();
        Diagnostics = diagnostics ?? Array.Empty<PowerShellSemanticDiagnostic>();
        CallGraph = callGraph ?? Array.Empty<PowerShellCallGraphEdge>();
        TargetCapabilities = targetCapabilities;
        SemanticHostFamily = semanticHostFamily;
    }

    internal PowerShellImmutableArray<PowerShellBoundSourceDocument> Documents { get; }
    internal PowerShellImmutableArray<PowerShellBoundFunction> Functions { get; }
    internal PowerShellImmutableArray<PowerShellSemanticDiagnostic> Diagnostics { get; }
    internal PowerShellImmutableArray<PowerShellCallGraphEdge> CallGraph { get; }
    /// <summary>The selected artifact host contract, separate from capabilities required by authored operations.</summary>
    internal PowerShellCompilationCapability TargetCapabilities { get; }
    internal PowerShellCompilationSemanticHostFamily SemanticHostFamily { get; }
    internal PowerShellBoundProgram WithFunctions(PowerShellBoundFunction[] functions) => new(Documents.ToArray(), functions, Diagnostics.ToArray(), CallGraph.ToArray(), TargetCapabilities, SemanticHostFamily);
    internal PowerShellBoundProgram WithDiagnostics(PowerShellSemanticDiagnostic[] diagnostics) => new(Documents.ToArray(), Functions.ToArray(), diagnostics, CallGraph.ToArray(), TargetCapabilities, SemanticHostFamily);
    internal PowerShellBoundProgram WithCallGraph(PowerShellCallGraphEdge[] callGraph) => new(Documents.ToArray(), Functions.ToArray(), Diagnostics.ToArray(), callGraph, TargetCapabilities, SemanticHostFamily);
    internal PowerShellBoundProgram WithAnalysis(PowerShellBoundFunction[] functions, PowerShellSemanticDiagnostic[] diagnostics)
        => new(Documents.ToArray(), functions, diagnostics, CallGraph.ToArray(), TargetCapabilities, SemanticHostFamily);
}

internal sealed class PowerShellCallGraphEdge
{
    internal PowerShellCallGraphEdge(PowerShellSymbolId caller, PowerShellSymbolId callee, SourceSpan invocation)
    {
        Caller = caller;
        Callee = callee;
        Invocation = invocation;
    }

    internal PowerShellSymbolId Caller { get; }
    internal PowerShellSymbolId Callee { get; }
    internal SourceSpan Invocation { get; }
    internal string StableKey => Caller.StableKey + "->" + Callee.StableKey + ":" + Invocation.StartOffset.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class PowerShellSemanticDiagnostic
{
    internal PowerShellSemanticDiagnostic(string code, string message, SourceSpan span)
    {
        Code = code;
        Message = message;
        Span = span;
    }

    internal string Code { get; }
    internal string Message { get; }
    internal SourceSpan Span { get; }
}
