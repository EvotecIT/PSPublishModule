using System.Text;

namespace PowerForge;

internal sealed partial class PowerShellBoundCSharpBackend
{
    private void EmitCommandRegion(StringBuilder builder, PowerShellLoweredCommandRegionStatement region, string prefix)
    {
        if (region.NativeSourcePath is not null)
        {
            builder.Append(prefix).Append(region.GuardedDotSourceRelativePath is not null
                ? "__nativeFunction.InvokeGuardedSourceLoad("
                : region.UsesNativeLocalPipelineInput
                    ? "__nativeFunction.InvokeCommandRegionWithLocalInput("
                    : "__nativeFunction.InvokeCommandRegion(");
            if (region.GuardedDotSourceRelativePath is not null)
                builder.Append(PowerShellCSharpLiteral.QuoteString(region.GuardedDotSourceRelativePath)).Append(", ");
            builder
                .Append(PowerShellCSharpLiteral.QuoteString(region.HostedFallbackSource)).Append(", ")
                .Append(QuotePortableSourcePath(region.NativeSourcePath)).Append(", ")
                .Append(region.Span.StartLine).Append(", ").Append(region.Span.StartColumn).Append(", ")
                .Append(_nativeSourceDocuments.Reference(region.NativeSourceDocument!)).Append(", ")
                .Append(region.Span.StartOffset).Append(", ").Append(region.Span.EndOffset)
                .Append(", __statementErrors.NativePositionSink")
                .Append(EmitPathOperands(region.GuardedPathOperands)).AppendLine(");");
            return;
        }
        builder.Append(prefix).Append("__invokePowerShellRegion(__statementErrors, ")
            .Append(PowerShellCSharpLiteral.QuoteString(region.HostedFallbackSource))
            .Append(", ").Append(EmitCommandRegionArguments(region.Arguments))
            .Append(", ").Append(EmitRegionSource(region.SourceSelection)).AppendLine(");");
    }

    private static string EmitRegionSource(PowerShellCommandRegionSourceSelection? selection)
        => selection is null ? "null" : "new global::PowerForge.Generated.Runtime.PowerShellHostedRegionSource(" +
            PowerShellCSharpLiteral.QuoteString(selection.Path) + ", " + PowerShellCSharpLiteral.QuoteString(selection.Document) +
            ", new int[] { " + string.Join(", ", selection.Statements.SelectMany(span => new[] { span.StartOffset, span.EndOffset })) + " })";

    private string EmitNativeCommandRecords(PowerShellLoweredNativeCommandExpression command, string sink)
        => $"__nativeFunction.InvokeCommandRegion{LocalInputSuffix(command)}({PowerShellCSharpLiteral.QuoteString(command.Source)}, " +
           $"{QuotePortableSourcePath(command.SourcePath)}, {command.Span.StartLine}, {command.Span.StartColumn}, " +
           $"{sink}, {_nativeSourceDocuments.Reference(command.SourceDocument)}, {command.Span.StartOffset}, {command.Span.EndOffset}, __statementErrors.NativePositionSink{EmitPathOperands(command.GuardedPathOperands)})";

    private string EmitNativeCommandCapture(PowerShellLoweredNativeCommandExpression command)
        => $"__nativeFunction.CaptureCommandRegion{LocalInputSuffix(command)}({PowerShellCSharpLiteral.QuoteString(command.Source)}, " +
           $"{QuotePortableSourcePath(command.SourcePath)}, {command.Span.StartLine}, {command.Span.StartColumn}, " +
           $"{(command.PreservePartialOutput ? "true" : "false")}" +
           (_nativeRegionPartialOutputSink is not null ? ", " + _nativeRegionPartialOutputSink :
               command.UsesNativeLocalPipelineInput ? ", null" : string.Empty) +
           $", {_nativeSourceDocuments.Reference(command.SourceDocument)}, {command.Span.StartOffset}, {command.Span.EndOffset}{EmitPathOperands(command.GuardedPathOperands)})";

    private static string LocalInputSuffix(PowerShellLoweredNativeCommandExpression command)
        => command.UsesNativeLocalPipelineInput ? "WithLocalInput" : string.Empty;

    private static string EmitPathOperands(PowerShellImmutableArray<int> operands)
        => operands.Length == 0 ? string.Empty : ", new int[] { " + string.Join(", ", operands) + " }";

    private string EmitHostedBooleanCommand(PowerShellLoweredHostedBooleanCommandExpression command)
    {
        var module = command.Provider.ModuleNames.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(module))
            throw new InvalidOperationException($"Hosted Boolean provider '{command.Provider.ProviderId}' requires one canonical module name.");
        var script = new StringBuilder("param(");
        var values = command.Arguments.Where(static argument => argument.Value is not null).ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            if (index > 0) script.Append(", ");
            script.Append("$__pfArg").Append(index);
        }
        script.Append(") [bool](")
            .Append(module).Append('\\').Append(command.Provider.CommandName);
        var valueIndex = 0;
        foreach (var argument in command.Arguments)
        {
            script.Append(" -").Append(argument.ParameterName);
            if (argument.Value is not null)
                script.Append(" $__pfArg").Append(valueIndex++);
        }
        script.Append(')');

        return "global::System.Management.Automation.LanguagePrimitives.IsTrue(__invokePowerShellCapture(__statementErrors, " +
               PowerShellCSharpLiteral.QuoteString(script.ToString()) + ", new object?[] { " +
               string.Join(", ", values.Select(argument => EmitExpression(argument.Value!))) + " }, null))";
    }
}
