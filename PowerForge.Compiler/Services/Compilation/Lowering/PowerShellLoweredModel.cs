namespace PowerForge;

internal abstract class PowerShellLoweredNode
{
    protected PowerShellLoweredNode(SourceSpan span) => Span = span;
    internal SourceSpan Span { get; }
}

internal abstract class PowerShellLoweredStatement : PowerShellLoweredNode
{
    protected PowerShellLoweredStatement(SourceSpan span) : base(span) { }
}

internal abstract class PowerShellLoweredExpression : PowerShellLoweredNode
{
    protected PowerShellLoweredExpression(SourceSpan span, Type clrType) : base(span) => ClrType = clrType;
    internal Type ClrType { get; }
}

internal sealed class PowerShellLoweredLiteralExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredLiteralExpression(SourceSpan span, Type clrType, object? value) : base(span, clrType) => Value = value;
    internal object? Value { get; }
}

internal sealed class PowerShellLoweredStrictSuccessSinkExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredStrictSuccessSinkExpression(SourceSpan span) : base(span, typeof(Action<object>)) { }
}

internal sealed class PowerShellLoweredVariableExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredVariableExpression(SourceSpan span, Type clrType, PowerShellSymbolId symbol) : base(span, clrType) => Symbol = symbol;
    internal PowerShellSymbolId Symbol { get; }
}

internal sealed class PowerShellLoweredConversionExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredConversionExpression(
        SourceSpan span,
        Type clrType,
        PowerShellLoweredExpression operand,
        bool usePowerShellLanguageRuntime,
        bool usePowerShellTruthiness,
        bool normalizeNullString = false,
        string? nativeSourcePath = null,
        string nativeSourceText = "", bool nativePostTestCondition = false, bool useNativeConversion = false,
        bool useNativeCustomObjectConversion = false, string? nativeRuntimeTypeName = null, SourceSpan? nativeRuntimeTypeSpan = null) : base(span, clrType)
    {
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
    internal PowerShellLoweredExpression Operand { get; }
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

internal sealed class PowerShellLoweredInvocationExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredInvocationExpression(
        SourceSpan span,
        Type clrType,
        PowerShellSymbolId target,
        PowerShellLoweredExpression[] arguments,
        int[] authoredEvaluationOrder,
        string[] boundParameterNames,
        string?[] evaluationTemporaryNames,
        bool requiresBoundParameters,
        bool requiresPowerShellStreams,
        bool requiresProviderCancellation,
        bool requiresPowerShellCommandRegions,
        bool requiresPowerShellRuntimeState,
        bool requiresPowerShellModuleStateRead,
        bool requiresPowerShellModuleStateWrite,
        bool requiresPowerShellStatementErrors = false,
        string statementErrorContextTemporary = "",
        string statementErrorTemporary = "",
        bool requiresPowerShellStopping = false,
        bool capturesSuccessOutput = false,
        string capturedOutputTemporary = "",
        bool capturesClrReturn = false)
        : base(span, clrType)
    {
        Target = target;
        Arguments = arguments;
        AuthoredEvaluationOrder = authoredEvaluationOrder;
        BoundParameterNames = boundParameterNames;
        EvaluationTemporaryNames = evaluationTemporaryNames;
        RequiresBoundParameters = requiresBoundParameters;
        RequiresPowerShellStreams = requiresPowerShellStreams;
        RequiresProviderCancellation = requiresProviderCancellation;
        RequiresPowerShellCommandRegions = requiresPowerShellCommandRegions;
        RequiresPowerShellRuntimeState = requiresPowerShellRuntimeState;
        RequiresPowerShellModuleStateRead = requiresPowerShellModuleStateRead;
        RequiresPowerShellModuleStateWrite = requiresPowerShellModuleStateWrite;
        RequiresPowerShellStatementErrors = requiresPowerShellStatementErrors;
        StatementErrorContextTemporary = statementErrorContextTemporary;
        StatementErrorTemporary = statementErrorTemporary;
        RequiresPowerShellStopping = requiresPowerShellStopping;
        CapturesSuccessOutput = capturesSuccessOutput;
        CapturedOutputTemporary = capturedOutputTemporary;
        CapturesClrReturn = capturesClrReturn;
    }

    internal PowerShellSymbolId Target { get; }
    internal PowerShellImmutableArray<PowerShellLoweredExpression> Arguments { get; }
    internal PowerShellImmutableArray<int> AuthoredEvaluationOrder { get; }
    internal PowerShellImmutableArray<string> BoundParameterNames { get; }
    internal PowerShellImmutableArray<string?> EvaluationTemporaryNames { get; }
    internal bool RequiresBoundParameters { get; }
    internal bool RequiresPowerShellStreams { get; }
    internal bool RequiresProviderCancellation { get; }
    internal bool RequiresPowerShellCommandRegions { get; }
    internal bool RequiresPowerShellRuntimeState { get; }
    internal bool RequiresPowerShellModuleStateRead { get; }
    internal bool RequiresPowerShellModuleStateWrite { get; }
    internal bool RequiresPowerShellModuleState => RequiresPowerShellModuleStateRead || RequiresPowerShellModuleStateWrite;
    internal bool RequiresPowerShellStatementErrors { get; }
    internal string StatementErrorContextTemporary { get; }
    internal string StatementErrorTemporary { get; }
    internal bool RequiresPowerShellStopping { get; }
    internal bool CapturesSuccessOutput { get; }
    internal string CapturedOutputTemporary { get; }
    internal bool CapturesClrReturn { get; }
}

internal class PowerShellLoweredReturnStatement : PowerShellLoweredStatement
{
    internal PowerShellLoweredReturnStatement(SourceSpan span, PowerShellLoweredExpression? expression, bool emitsValue)
        : this(span, expression, emitsValue, emitsSuccessOutput: true) { }

    protected PowerShellLoweredReturnStatement(SourceSpan span, PowerShellLoweredExpression? expression, bool emitsValue, bool emitsSuccessOutput)
        : base(span)
    {
        Expression = expression;
        EmitsValue = expression is not null && emitsValue;
        EmitsSuccessOutput = EmitsValue && emitsSuccessOutput;
    }

    internal PowerShellLoweredExpression? Expression { get; }
    internal bool EmitsValue { get; }
    internal bool EmitsSuccessOutput { get; }
}

internal sealed class PowerShellLoweredExpressionStatement : PowerShellLoweredStatement
{
    internal PowerShellLoweredExpressionStatement(SourceSpan span, PowerShellLoweredExpression expression, bool discardValue,
        PowerShellLoweredExpression? attachedLifecycleRecord = null)
        : base(span)
    {
        Expression = expression;
        DiscardValue = discardValue;
        AttachedLifecycleRecord = attachedLifecycleRecord;
    }

    internal PowerShellLoweredExpression Expression { get; }
    internal bool DiscardValue { get; }
    internal PowerShellLoweredExpression? AttachedLifecycleRecord { get; }
}

internal sealed class PowerShellLoweredAssignmentStatement : PowerShellLoweredStatement
{
    internal PowerShellLoweredAssignmentStatement(
        SourceSpan span,
        PowerShellSymbolId target,
        Type clrType,
        PowerShellLoweredExpression value,
        bool declare,
        PowerShellBoundMutationOperator operation = PowerShellBoundMutationOperator.Assign,
        bool normalizeNullString = false,
        PowerShellIntegralMutationSemantics integralSemantics = PowerShellIntegralMutationSemantics.None,
        bool preserveStatementErrors = false)
        : base(span)
    {
        Target = target;
        ClrType = clrType;
        Value = value;
        Declare = declare;
        Operation = operation;
        NormalizeNullString = normalizeNullString;
        IntegralSemantics = integralSemantics;
        PreserveStatementErrors = preserveStatementErrors;
    }

    internal PowerShellSymbolId Target { get; }
    internal Type ClrType { get; }
    internal PowerShellLoweredExpression Value { get; }
    internal bool Declare { get; }
    internal PowerShellBoundMutationOperator Operation { get; }
    internal bool NormalizeNullString { get; }
    internal PowerShellIntegralMutationSemantics IntegralSemantics { get; }
    internal bool PreserveStatementErrors { get; }
}

internal sealed class PowerShellLoweredLocalDeclarationStatement : PowerShellLoweredStatement
{
    internal PowerShellLoweredLocalDeclarationStatement(SourceSpan span, PowerShellSymbolId symbol, Type clrType)
        : base(span)
    {
        Symbol = symbol;
        ClrType = clrType;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal Type ClrType { get; }
}

internal sealed class PowerShellLoweredParameter
{
    internal PowerShellLoweredParameter(PowerShellSymbolId symbol, Type clrType, PowerShellCompilationParameter contract,
        bool defaultsToCurrentDirectory)
    {
        Symbol = symbol;
        ClrType = clrType;
        Contract = contract;
        DefaultsToCurrentDirectory = defaultsToCurrentDirectory;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal Type ClrType { get; }
    internal PowerShellCompilationParameter Contract { get; }
    internal bool DefaultsToCurrentDirectory { get; }
}

internal sealed class PowerShellLoweredFunction
{
    internal PowerShellLoweredFunction(
        PowerShellSymbolId symbol,
        string generatedName,
        Type returnType,
        PowerShellLoweredParameter[] parameters,
        PowerShellLoweredLocal[] locals,
        PowerShellBoundHelpMetadata? help,
        string[] aliases,
        PowerShellCompilationCommandBinding commandBinding,
        Type? declaredOutputType,
        string declaredOutputTypeName,
        bool requiresPowerShellBoundParameters,
        bool requiresPowerShellStreams,
        bool requiresRuntimeFreeProviderOperations,
        bool requiresPowerShellHostStreams,
        bool requiresProviderCancellation,
        bool requiresPowerShellCommandRegions,
        bool requiresPowerShellRuntimeState,
        bool requiresPowerShellModuleStateRead,
        bool requiresPowerShellModuleStateWrite,
        PowerShellOutputCardinality outputCardinality,
        PowerShellValueState[] outputValueStates,
        Type? collectionElementType,
        PowerShellLoweredStatement[] statements,
        SourceSpan span,
        bool requiresPowerShellStatementErrors = false,
        bool requiresPowerShellStopping = false,
        PowerShellNativeFunctionBinding? nativeFunctionBinding = null,
        string sourcePath = "", string sourceText = "", Type? successOutputType = null,
        PowerShellOutputTypeDeclaration[]? outputTypeDeclarations = null,
        PowerShellLoweredStrictLifecycle? strictLifecycle = null, bool processRecord = false)
    {
        ProcessRecord = processRecord;
        Symbol = symbol;
        GeneratedName = generatedName;
        ReturnType = returnType;
        Parameters = parameters;
        Locals = locals;
        Help = help;
        Aliases = aliases ?? Array.Empty<string>();
        CommandBinding = commandBinding ?? new PowerShellCompilationCommandBinding();
        DeclaredOutputType = declaredOutputType;
        DeclaredOutputTypeName = declaredOutputTypeName ?? string.Empty;
        OutputTypeDeclarations = outputTypeDeclarations ?? Array.Empty<PowerShellOutputTypeDeclaration>();
        RequiresPowerShellBoundParameters = requiresPowerShellBoundParameters;
        RequiresPowerShellStreams = requiresPowerShellStreams;
        RequiresRuntimeFreeProviderOperations = requiresRuntimeFreeProviderOperations;
        RequiresPowerShellHostStreams = requiresPowerShellHostStreams;
        RequiresProviderCancellation = requiresProviderCancellation;
        RequiresPowerShellCommandRegions = requiresPowerShellCommandRegions;
        RequiresPowerShellRuntimeState = requiresPowerShellRuntimeState;
        RequiresPowerShellModuleStateRead = requiresPowerShellModuleStateRead;
        RequiresPowerShellModuleStateWrite = requiresPowerShellModuleStateWrite;
        OutputCardinality = outputCardinality;
        OutputValueStates = outputValueStates ?? Array.Empty<PowerShellValueState>();
        CollectionElementType = collectionElementType;
        Statements = statements;
        Span = span;
        RequiresPowerShellStatementErrors = requiresPowerShellStatementErrors;
        RequiresPowerShellStopping = requiresPowerShellStopping;
        NativeFunctionBinding = nativeFunctionBinding;
        SourcePath = sourcePath;
        SourceText = sourceText;
        SuccessOutputType = successOutputType;
        StrictLifecycle = strictLifecycle;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal string GeneratedName { get; }
    internal Type ReturnType { get; }
    internal PowerShellImmutableArray<PowerShellLoweredParameter> Parameters { get; }
    internal PowerShellImmutableArray<PowerShellLoweredLocal> Locals { get; }
    internal PowerShellBoundHelpMetadata? Help { get; }
    internal PowerShellImmutableArray<string> Aliases { get; }
    internal PowerShellCompilationCommandBinding CommandBinding { get; }
    internal Type? DeclaredOutputType { get; }
    internal string DeclaredOutputTypeName { get; }
    internal PowerShellOutputTypeDeclaration[] OutputTypeDeclarations { get; }
    internal bool RequiresPowerShellBoundParameters { get; }
    internal bool RequiresPowerShellStreams { get; }
    internal bool RequiresRuntimeFreeProviderOperations { get; }
    internal bool RequiresPowerShellHostStreams { get; }
    internal bool RequiresPowerShellStatementErrors { get; }
    internal bool RequiresPowerShellStopping { get; }
    internal PowerShellNativeFunctionBinding? NativeFunctionBinding { get; }
    internal string SourcePath { get; }
    internal string SourceText { get; }
    internal bool RequiresProviderCancellation { get; }
    internal bool RequiresPowerShellCommandRegions { get; }
    internal bool RequiresPowerShellRuntimeState { get; }
    internal bool RequiresPowerShellModuleStateRead { get; }
    internal bool RequiresPowerShellModuleStateWrite { get; }
    internal bool RequiresPowerShellModuleState => RequiresPowerShellModuleStateRead || RequiresPowerShellModuleStateWrite;
    internal PowerShellOutputCardinality OutputCardinality { get; }
    internal PowerShellImmutableArray<PowerShellValueState> OutputValueStates { get; }
    internal Type? CollectionElementType { get; }
    internal Type? SuccessOutputType { get; }
    internal PowerShellImmutableArray<PowerShellLoweredStatement> Statements { get; }
    internal PowerShellLoweredStrictLifecycle? StrictLifecycle { get; }
    internal bool ProcessRecord { get; }
    internal SourceSpan Span { get; }
}

internal sealed class PowerShellLoweredLocal
{
    internal PowerShellLoweredLocal(PowerShellSymbolId symbol, Type clrType)
    {
        Symbol = symbol;
        ClrType = clrType;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal Type ClrType { get; }
}

internal sealed class PowerShellLoweredProgram
{
    internal PowerShellLoweredProgram(
        PowerShellLoweredFunction[] functions,
        PowerShellSemanticDiagnostic[] diagnostics,
        PowerShellCompilationCapability targetCapabilities,
        PowerShellCompilationSemanticHostFamily semanticHostFamily)
    {
        Functions = functions;
        Diagnostics = diagnostics;
        TargetCapabilities = targetCapabilities;
        SemanticHostFamily = semanticHostFamily;
    }

    internal PowerShellImmutableArray<PowerShellLoweredFunction> Functions { get; }
    internal PowerShellImmutableArray<PowerShellSemanticDiagnostic> Diagnostics { get; }
    internal PowerShellCompilationCapability TargetCapabilities { get; }
    internal PowerShellCompilationSemanticHostFamily SemanticHostFamily { get; }
}
