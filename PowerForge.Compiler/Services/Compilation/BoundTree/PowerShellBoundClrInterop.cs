namespace PowerForge;

internal enum PowerShellClrReceiverBehavior
{
    None,
    NormalizeNullString,
    NormalizeNullArrayLength,
    NormalizeNullCount,
    PropagateNull,
    DictionaryKeyLookup,
    DictionaryKeyLookupWithClrFallback,
    PowerShellAdapter,
    PowerShellAdapterAddNoteProperty,
    PowerShellRuntimeException
}

internal enum PowerShellClrInvocationKind
{
    Constructor,
    StaticMethod,
    InstanceMethod
}

/// <summary>Resolved CLR field or property read. Reflection is complete before this node is created.</summary>
internal sealed class PowerShellBoundClrMemberExpression : PowerShellBoundExpression
{
    internal PowerShellBoundClrMemberExpression(
        SourceSpan span,
        Type declaringType,
        string memberName,
        bool isStatic,
        PowerShellBoundExpression? receiver,
        PowerShellClrReceiverBehavior receiverBehavior,
        PowerShellTypeFact type)
        : base(
            span,
            type,
            PowerShellValueState.Unknown,
            receiver?.Effects ?? PowerShellSemanticEffect.None,
            (receiver?.Capabilities ?? PowerShellRequiredCapability.None) |
            (receiverBehavior == PowerShellClrReceiverBehavior.PowerShellAdapter
                ? PowerShellRequiredCapability.PowerShellHostTypes
                : PowerShellRequiredCapability.None))
    {
        DeclaringType = declaringType;
        MemberName = memberName;
        IsStatic = isStatic;
        Receiver = receiver;
        ReceiverBehavior = receiverBehavior;
    }

    internal Type DeclaringType { get; }
    internal string MemberName { get; }
    internal bool IsStatic { get; }
    internal PowerShellBoundExpression? Receiver { get; }
    internal PowerShellClrReceiverBehavior ReceiverBehavior { get; }
}

/// <summary>Exact CLR constructor or method call selected by the semantic binder.</summary>
internal sealed class PowerShellBoundClrInvocationExpression : PowerShellBoundExpression
{
    internal PowerShellBoundClrInvocationExpression(
        SourceSpan span,
        Type declaringType,
        string memberName,
        PowerShellClrInvocationKind invocationKind,
        PowerShellBoundExpression? receiver,
        PowerShellClrReceiverBehavior receiverBehavior,
        PowerShellBoundExpression[] arguments,
        Type[] parameterTypes,
        PowerShellTypeFact type,
        bool preserveStatementErrors = false,
        bool receiverByReference = false,
        PowerShellClrArgumentConversion[]? argumentConversions = null)
        : base(
            span,
            type,
            invocationKind == PowerShellClrInvocationKind.Constructor || IsStopwatchStart(declaringType, memberName)
                ? PowerShellValueState.Known : PowerShellValueState.Unknown,
            arguments.Aggregate(GetDirectEffects(declaringType, memberName, receiver), static (effects, argument) => effects | argument.Effects),
            arguments.Aggregate(GetDirectCapabilities(declaringType, memberName, receiver), static (capabilities, argument) => capabilities | argument.Capabilities) |
            (preserveStatementErrors ? PowerShellRequiredCapability.PowerShellStatementErrors | PowerShellRequiredCapability.PowerShellHostTypes : PowerShellRequiredCapability.None))
    {
        DeclaringType = declaringType;
        MemberName = memberName;
        InvocationKind = invocationKind;
        Receiver = receiver;
        ReceiverBehavior = receiverBehavior;
        Arguments = arguments ?? Array.Empty<PowerShellBoundExpression>();
        ParameterTypes = parameterTypes ?? Array.Empty<Type>();
        PreserveStatementErrors = preserveStatementErrors;
        ReceiverByReference = receiverByReference;
        ArgumentConversions = argumentConversions ?? new PowerShellClrArgumentConversion[Arguments.Length];
        if (ArgumentConversions.Length != Arguments.Length)
            throw new ArgumentException("Every CLR argument must have one conversion contract.", nameof(argumentConversions));
    }

    internal Type DeclaringType { get; }
    internal string MemberName { get; }
    internal PowerShellClrInvocationKind InvocationKind { get; }
    internal PowerShellBoundExpression? Receiver { get; }
    internal PowerShellClrReceiverBehavior ReceiverBehavior { get; }
    internal PowerShellImmutableArray<PowerShellBoundExpression> Arguments { get; }
    internal PowerShellImmutableArray<Type> ParameterTypes { get; }
    internal bool PreserveStatementErrors { get; }
    /// <summary>Preserves mutable value-type variable storage across the protected call.</summary>
    internal bool ReceiverByReference { get; }
    internal PowerShellImmutableArray<PowerShellClrArgumentConversion> ArgumentConversions { get; }

    private static PowerShellSemanticEffect GetDirectEffects(Type declaringType, string memberName, PowerShellBoundExpression? receiver)
        => (receiver?.Effects ?? PowerShellSemanticEffect.None) |
           (declaringType == typeof(Generated.Runtime.PowerShellStrictFileSystemReader) &&
            memberName == nameof(Generated.Runtime.PowerShellStrictFileSystemReader.ReadRaw) ? PowerShellSemanticEffect.FileSystem | PowerShellSemanticEffect.TerminatingError :
            declaringType == typeof(Generated.Runtime.PowerShellStrictFileSystemReader) ? PowerShellSemanticEffect.FileSystem | PowerShellSemanticEffect.NonSuccessStream :
            declaringType == typeof(Generated.Runtime.PowerShellStrictCsvReader) ? PowerShellSemanticEffect.FileSystem | PowerShellSemanticEffect.TerminatingError :
            declaringType == typeof(Generated.Runtime.PowerShellStrictPipelineOperations) ? PowerShellSemanticEffect.TerminatingError :
            declaringType == typeof(Generated.Runtime.PowerShellStrictPipelineComposition) ? PowerShellSemanticEffect.TerminatingError :
            declaringType == typeof(Generated.Runtime.PowerShellStrictConsoleProgress) ? PowerShellSemanticEffect.NonSuccessStream : PowerShellSemanticEffect.None) |
           (IsProcessStart(declaringType, memberName) ? PowerShellSemanticEffect.Process : PowerShellSemanticEffect.None) |
           (IsStopwatchStart(declaringType, memberName) ? PowerShellSemanticEffect.Host : PowerShellSemanticEffect.None) |
           (IsPotentiallyMutatingInvocation(declaringType, receiver) ? PowerShellSemanticEffect.Mutation : PowerShellSemanticEffect.None);

    private static PowerShellRequiredCapability GetDirectCapabilities(Type declaringType, string memberName, PowerShellBoundExpression? receiver)
        => (receiver?.Capabilities ?? PowerShellRequiredCapability.None) |
           (IsProcessStart(declaringType, memberName) ? PowerShellRequiredCapability.NativeProcess : PowerShellRequiredCapability.None);

    private static bool IsProcessStart(Type declaringType, string memberName)
        => declaringType == typeof(System.Diagnostics.Process) &&
           memberName.Equals(nameof(System.Diagnostics.Process.Start), StringComparison.Ordinal);

    private static bool IsStopwatchStart(Type declaringType, string memberName)
        => declaringType == typeof(System.Diagnostics.Stopwatch) &&
           memberName.Equals(nameof(System.Diagnostics.Stopwatch.StartNew), StringComparison.Ordinal);

    private static bool IsPotentiallyMutatingInvocation(Type declaringType, PowerShellBoundExpression? receiver)
        => receiver is not null &&
           (declaringType.IsValueType || declaringType.IsConstructedGenericType &&
            (declaringType.GetGenericTypeDefinition() == typeof(List<>) ||
             declaringType.GetGenericTypeDefinition() == typeof(HashSet<>) ||
             declaringType.GetGenericTypeDefinition() == typeof(Dictionary<,>)));
}

internal sealed class PowerShellBoundClrMemberAssignmentStatement : PowerShellBoundStatement
{
    internal PowerShellBoundClrMemberAssignmentStatement(
        SourceSpan span,
        PowerShellBoundExpression? receiver,
        Type declaringType,
        string memberName,
        PowerShellClrReceiverBehavior receiverBehavior,
        PowerShellBoundExpression value)
        : base(
            span,
            PowerShellSemanticEffect.Mutation | (receiver?.Effects ?? PowerShellSemanticEffect.None) | value.Effects,
            (receiver?.Capabilities ?? PowerShellRequiredCapability.None) | value.Capabilities)
    {
        Receiver = receiver;
        DeclaringType = declaringType;
        MemberName = memberName;
        ReceiverBehavior = receiverBehavior;
        Value = value;
    }

    internal PowerShellBoundExpression? Receiver { get; }
    internal Type DeclaringType { get; }
    internal string MemberName { get; }
    internal PowerShellClrReceiverBehavior ReceiverBehavior { get; }
    internal PowerShellBoundExpression Value { get; }
}
