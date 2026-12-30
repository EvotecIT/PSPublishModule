namespace PowerForge;

/// <summary>One authored statement whose error route may resume at the following statement.</summary>
internal sealed class PowerShellBoundStatementErrorBoundary : PowerShellBoundStatement
{
    internal PowerShellBoundStatementErrorBoundary(PowerShellBoundBlock body, string sourcePath, string sourceText,
        bool? nativeSuccessStatus = null, bool nativeSequencePoint = false, bool runtimeFree = false,
        PowerShellRuntimeFreeStatementResumption? resumption = null)
        : base(body.Span, body.Effects | PowerShellSemanticEffect.NonSuccessStream | PowerShellSemanticEffect.Host |
            (nativeSuccessStatus.HasValue ? PowerShellSemanticEffect.Mutation : PowerShellSemanticEffect.None),
            body.Capabilities | (runtimeFree ? PowerShellRequiredCapability.None :
                PowerShellRequiredCapability.PowerShellStatementErrors | PowerShellRequiredCapability.PowerShellHostTypes) |
            (nativeSuccessStatus.HasValue || nativeSequencePoint ? PowerShellRequiredCapability.NativeFunctionBinding : PowerShellRequiredCapability.None))
    {
        Body = body;
        SourcePath = sourcePath;
        SourceText = sourceText;
        NativeSuccessStatus = nativeSuccessStatus;
        NativeSequencePoint = nativeSequencePoint;
        RuntimeFree = runtimeFree;
        Resumption = resumption;
    }

    internal PowerShellBoundBlock Body { get; }
    internal string SourcePath { get; }
    internal string SourceText { get; }
    internal bool? NativeSuccessStatus { get; }
    internal bool NativeSequencePoint { get; }
    internal bool RuntimeFree { get; }
    internal PowerShellRuntimeFreeStatementResumption? Resumption { get; }
}

/// <summary>How a runtime-free executable continues after one failed statement.</summary>
/// <param name="CompletionGuard">Set once the statement has succeeded. Until then a failure leaves a value that CLR storage cannot represent.</param>
/// <param name="MissingResult">What happens when a called function fails before producing its value.</param>
/// <param name="MissingResultTarget">The assignment target that receives its empty value when a called function produced none.</param>
/// <param name="CanContinue">False when the failed statement would leave a value that the executable cannot reproduce.</param>
/// <param name="MissingResultReturns">Whether the statement ends its function even when the called function produced no value.</param>
internal sealed record PowerShellRuntimeFreeStatementResumption(
    PowerShellSymbolId? CompletionGuard,
    Generated.Runtime.PowerShellStrictMissingResult MissingResult,
    PowerShellSymbolId? MissingResultTarget = null,
    bool MissingResultReturns = false,
    bool CanContinue = true);
