namespace PowerForge;

internal sealed class PowerShellLoweredInterpolatedStringPart
{
    internal PowerShellLoweredInterpolatedStringPart(string? text, PowerShellLoweredExpression? expression, string numericTemporary = "",
        bool resumesOnFailure = false)
    {
        Text = text;
        Expression = expression;
        NumericTemporary = numericTemporary;
        ResumesOnFailure = resumesOnFailure;
    }

    internal string? Text { get; }
    internal PowerShellLoweredExpression? Expression { get; }
    internal string NumericTemporary { get; }
    /// <summary>A failed subexpression is reported and leaves its part of the text empty.</summary>
    internal bool ResumesOnFailure { get; }
}

internal sealed class PowerShellLoweredInterpolatedStringExpression : PowerShellLoweredExpression
{
    internal PowerShellLoweredInterpolatedStringExpression(SourceSpan span, PowerShellLoweredInterpolatedStringPart[] parts, bool usesNativeInvocation = false)
        : base(span, typeof(string))
    {
        Parts = parts;
        UsesNativeInvocation = usesNativeInvocation;
    }

    internal PowerShellImmutableArray<PowerShellLoweredInterpolatedStringPart> Parts { get; }
    internal bool UsesNativeInvocation { get; }
}
