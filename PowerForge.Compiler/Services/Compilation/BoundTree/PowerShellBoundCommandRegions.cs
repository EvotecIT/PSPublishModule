namespace PowerForge;

internal sealed class PowerShellBoundPipelineSymbol
{
    internal PowerShellBoundPipelineSymbol(PowerShellSymbolId symbol) => Symbol = symbol;
    internal PowerShellSymbolId Symbol { get; }
}

internal abstract class PowerShellBoundCommandStage
{
    internal PowerShellBoundCommandStage(
        SourceSpan span,
        PowerShellCompilationCommandProviderContract provider,
        PowerShellBoundPipelineSymbol[] pipelineSymbols)
    {
        Span = span;
        Provider = provider;
        PipelineSymbols = pipelineSymbols ?? Array.Empty<PowerShellBoundPipelineSymbol>();
    }

    internal SourceSpan Span { get; }
    internal PowerShellCompilationCommandProviderContract Provider { get; }
    internal PowerShellImmutableArray<PowerShellBoundPipelineSymbol> PipelineSymbols { get; }
}

internal sealed class PowerShellBoundProjectionCommandStage : PowerShellBoundCommandStage
{
    internal PowerShellBoundProjectionCommandStage(SourceSpan span, PowerShellCompilationCommandProviderContract provider, PowerShellBoundPipelineSymbol[] symbols) : base(span, provider, symbols) { }
}

internal sealed class PowerShellBoundFilteringCommandStage : PowerShellBoundCommandStage
{
    internal PowerShellBoundFilteringCommandStage(SourceSpan span, PowerShellCompilationCommandProviderContract provider, PowerShellBoundPipelineSymbol[] symbols) : base(span, provider, symbols) { }
}

internal sealed class PowerShellBoundMappingCommandStage : PowerShellBoundCommandStage
{
    internal PowerShellBoundMappingCommandStage(SourceSpan span, PowerShellCompilationCommandProviderContract provider, PowerShellBoundPipelineSymbol[] symbols) : base(span, provider, symbols) { }
}

internal sealed class PowerShellBoundSortingCommandStage : PowerShellBoundCommandStage
{
    internal PowerShellBoundSortingCommandStage(SourceSpan span, PowerShellCompilationCommandProviderContract provider, PowerShellBoundPipelineSymbol[] symbols) : base(span, provider, symbols) { }
}

internal sealed class PowerShellBoundHostedCommandStage : PowerShellBoundCommandStage
{
    internal PowerShellBoundHostedCommandStage(SourceSpan span, PowerShellCompilationCommandProviderContract provider, PowerShellBoundPipelineSymbol[] symbols) : base(span, provider, symbols) { }
}

internal sealed class PowerShellBoundCommandRegionArgument
{
    internal PowerShellBoundCommandRegionArgument(PowerShellSymbolId symbol, bool isSwitch)
    {
        Symbol = symbol;
        IsSwitch = isSwitch;
    }

    internal PowerShellSymbolId Symbol { get; }
    internal bool IsSwitch { get; }
}

internal sealed class PowerShellBoundCommandRegionStatement : PowerShellBoundStatement
{
    internal PowerShellBoundCommandRegionStatement(
        SourceSpan span,
        string source,
        PowerShellBoundCommandRegionArgument[] arguments,
        PowerShellBoundCommandStage[]? stages = null,
        int statementCount = 1, string? nativeSourcePath = null, string? nativeSourceDocument = null, PowerShellCommandRegionSourceSelection? sourceSelection = null,
        string? guardedDotSourceRelativePath = null, int[]? guardedPathOperands = null)
        : base(span, PowerShellSemanticEffect.Host | PowerShellSemanticEffect.SuccessOutput | PowerShellSemanticEffect.NonSuccessStream |
            (nativeSourcePath is null ? PowerShellSemanticEffect.None : PowerShellSemanticEffect.Mutation | PowerShellSemanticEffect.TerminatingError),
            PowerShellRequiredCapability.CommandRegion | (nativeSourcePath is null ? PowerShellRequiredCapability.None :
                PowerShellRequiredCapability.NativeFunctionBinding | PowerShellRequiredCapability.PowerShellHost))
    {
        HostedFallbackSource = source;
        Arguments = arguments ?? Array.Empty<PowerShellBoundCommandRegionArgument>();
        Stages = stages ?? Array.Empty<PowerShellBoundCommandStage>();
        StatementCount = Math.Max(1, statementCount);
        NativeSourcePath = nativeSourcePath;
        NativeSourceDocument = nativeSourceDocument;
        SourceSelection = sourceSelection;
        GuardedDotSourceRelativePath = guardedDotSourceRelativePath;
        GuardedPathOperands = guardedPathOperands ?? Array.Empty<int>();
    }

    internal string HostedFallbackSource { get; }
    internal PowerShellImmutableArray<PowerShellBoundCommandRegionArgument> Arguments { get; }
    internal PowerShellImmutableArray<PowerShellBoundCommandStage> Stages { get; }
    internal int StatementCount { get; }
    internal string? NativeSourcePath { get; }
    internal string? NativeSourceDocument { get; }
    internal PowerShellCommandRegionSourceSelection? SourceSelection { get; }
    internal string? GuardedDotSourceRelativePath { get; }
    internal PowerShellImmutableArray<int> GuardedPathOperands { get; }
    internal bool UsesNativeLocalPipelineInput { get; init; }
}

internal sealed class PowerShellBoundCommandCaptureStatement : PowerShellBoundStatement
{
    internal PowerShellBoundCommandCaptureStatement(
        SourceSpan span,
        PowerShellSymbolId target,
        Type targetType,
        string source,
        PowerShellBoundCommandRegionArgument[] arguments,
        PowerShellBoundCommandStage[]? stages = null, PowerShellCommandRegionSourceSelection? sourceSelection = null)
        : base(span, PowerShellSemanticEffect.Host | PowerShellSemanticEffect.Mutation | PowerShellSemanticEffect.NonSuccessStream, PowerShellRequiredCapability.CommandRegion)
    {
        Target = target;
        TargetType = targetType;
        HostedFallbackSource = source;
        SourceSelection = sourceSelection;
        Arguments = arguments ?? Array.Empty<PowerShellBoundCommandRegionArgument>();
        Stages = stages ?? Array.Empty<PowerShellBoundCommandStage>();
    }

    internal PowerShellSymbolId Target { get; }
    internal Type TargetType { get; }
    internal string HostedFallbackSource { get; }
    internal PowerShellCommandRegionSourceSelection? SourceSelection { get; }
    internal PowerShellImmutableArray<PowerShellBoundCommandRegionArgument> Arguments { get; }
    internal PowerShellImmutableArray<PowerShellBoundCommandStage> Stages { get; }
}
