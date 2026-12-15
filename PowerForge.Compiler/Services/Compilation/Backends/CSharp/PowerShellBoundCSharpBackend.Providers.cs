using System.Text;

namespace PowerForge;

internal sealed partial class PowerShellBoundCSharpBackend
{
    private void EmitProviderStreamWrite(
        StringBuilder builder,
        PowerShellLoweredStreamWriteStatement stream,
        string prefix,
        Func<string, string> getTemporaryIdentifier,
        string? successOutputSink)
    {
        if (stream.Kind != PowerShellStreamCommandKind.Success) _usesMessageWriters = true;
        var successSink = successOutputSink ?? "__writeOutput";
        if (stream.OutputBinding != PowerShellOutputBindingKind.Default)
        {
            var value = getTemporaryIdentifier("outputArgument");
            builder.Append(prefix).Append("object? ").Append(value).Append(" = (object?)")
                .Append(EmitExpression(stream.Message)).AppendLine(";");
            builder.Append(prefix).Append("if (global::System.Object.ReferenceEquals(").Append(value)
                .Append(", global::System.Management.Automation.Internal.AutomationNull.Value)) ")
                .Append(value).AppendLine(" = null;");
            if (stream.OutputBinding == PowerShellOutputBindingKind.PositionalNoEnumeratePowerShell7)
            {
                builder.Append(prefix).Append("if (global::System.Management.Automation.LanguagePrimitives.GetEnumerable(")
                    .Append(value).AppendLine(") is null)")
                    .Append(prefix).Append("    ").Append(value)
                    .Append(" = new global::System.Collections.Generic.List<object?> { ").Append(value).AppendLine(" };");
            }
            builder.Append(prefix).Append(successSink).Append('(').Append(value).AppendLine(");");
            return;
        }
        if (stream.Provider is null)
        {
            string RenderOutput() => _usesStrictPipelineComposition && stream.Message is PowerShellLoweredInvocationExpression local
                ? EmitLocalInvocation(local, successSink) : EmitExpression(stream.Message);
            if (stream.Kind != PowerShellStreamCommandKind.Success)
                throw new InvalidOperationException("Implicit stream output must target the success stream.");
            if (stream.Message is PowerShellLoweredNativeCommandExpression { PreserveReturnRecords: true } returnedPipeline)
            {
                builder.Append(prefix).Append(EmitNativeCommandRecords(returnedPipeline, successSink)).AppendLine(";");
                return;
            }
            if (stream.Message.ClrType == typeof(void))
            {
                builder.Append(prefix).Append(RenderOutput()).AppendLine(";");
                return;
            }
            if (stream.UsesNativeInvocation)
            {
                builder.Append(prefix).Append("__nativeFunction.WriteOutput((object?)")
                    .Append(EmitExpression(stream.Message)).Append(", ").Append(successSink).AppendLine(");");
                return;
            }
            if (stream.UsesCommandHostEnumeration)
            {
                // A bare success-stream write has no CLR target type. Keep the
                // actual object from the invocation, including callback edits.
                var output = _sourceFunction is { ProcessRecord: true, RequiresPowerShellStatementErrors: true } &&
                    stream.Message is PowerShellLoweredVariableExpression { Symbol.Kind: PowerShellSymbolKind.Local } variable
                    ? "__statementErrors.ReadRecordLocal<object>(" + PowerShellCSharpLiteral.QuoteString(variable.Symbol.Name) + ")"
                    : EmitExpression(stream.Message);
                builder.Append(prefix).Append("__statementErrors.WriteOutput((object?)")
                    .Append(output).Append(", ").Append(successSink).Append(", ")
                    .Append(EmitSourceExtentArguments(stream.Message.Span)).AppendLine(");");
                return;
            }
            if (stream.EnumerateAuthoredArray)
            {
                var record = getTemporaryIdentifier("outputRecord");
                var collection = RenderOutput();
                if (stream.Message is not PowerShellLoweredArrayExpression)
                {
                    var array = getTemporaryIdentifier("outputArray");
                    builder.Append(prefix).Append("var ").Append(array).Append(" = ").Append(collection).AppendLine(";")
                        .Append(prefix).Append("if (").Append(array).AppendLine(" is null)")
                        .Append(prefix).Append("    ").Append(successSink).AppendLine("(null);")
                        .Append(prefix).AppendLine("else");
                    collection = array;
                }
                builder.Append(prefix).Append("foreach (var ").Append(record).Append(" in ")
                    .Append(collection).AppendLine(")")
                    .Append(prefix).Append("    ").Append(successSink).Append("((object?)").Append(record).AppendLine(");");
                return;
            }
            builder.Append(prefix).Append(successSink).Append("((object?)").Append(RenderOutput()).AppendLine(");");
            return;
        }
        var sink = stream.Kind switch
        {
            PowerShellStreamCommandKind.Success => successSink,
            PowerShellStreamCommandKind.Verbose => "__writeVerbose",
            PowerShellStreamCommandKind.Debug => "__writeDebug",
            PowerShellStreamCommandKind.Warning => "__writeWarning",
            PowerShellStreamCommandKind.Information => "__writeInformation",
            PowerShellStreamCommandKind.Host => "__writeHost",
            PowerShellStreamCommandKind.Error => "__writeError",
            _ => throw new InvalidOperationException($"Stream kind '{stream.Kind}' has no C# host binding.")
        };
        var entryPoint = stream.Provider.Adapter.EntryPoint;
        var convertedMessage = "global::System.Convert.ToString(" + EmitExpression(stream.Message) +
            ", global::System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty";
        var cancellationArgument = stream.Provider.Adapter.Cancellation is
            PowerShellCompilationProviderCancellation.Cooperative or
            PowerShellCompilationProviderCancellation.PostInitializationCooperative
            ? ", __providerCancellationToken"
            : string.Empty;
        var providerInvocation = entryPoint is null
            ? string.Empty
            : stream.Provider.Adapter.Cancellation == PowerShellCompilationProviderCancellation.ProcessIsolated
                ? "global::PowerForge.Compiled.PowerForgeProviderProcessIsolation.Invoke(" +
                  PowerShellCSharpLiteral.QuoteString(stream.Provider.ProviderId) + ", " + convertedMessage + ", " +
                  stream.Provider.Adapter.ProcessIsolationTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                  ", __providerCancellationToken)"
                : "global::" + EscapeQualifiedProviderIdentifier(entryPoint.TypeName) + "." +
                  EscapeProviderIdentifier(entryPoint.MethodName) + "(" + convertedMessage + cancellationArgument + ")";
        var nullFailure = "new global::System.InvalidOperationException(" +
            PowerShellCSharpLiteral.QuoteString($"Provider '{stream.Provider.ProviderId}' returned a null value outside its contract.") + ")";
        if (entryPoint is not null && stream.Kind == PowerShellStreamCommandKind.Success &&
            stream.Provider.Cardinality == PowerShellCompilationCommandCardinality.Collection)
        {
            var item = getTemporaryIdentifier("providerItem");
            builder.Append(prefix).Append("foreach (").Append(GetProviderResultTypeName(entryPoint.ResultType)).Append(' ')
                .Append(item).Append(" in (").Append(providerInvocation)
                .Append(" ?? throw ").Append(nullFailure).AppendLine("))")
                .Append(prefix).AppendLine("{");
            if (entryPoint.ResultType == PowerShellCompilationProviderValueType.String)
                builder.Append(prefix).Append("    if (").Append(item).Append(" is null) throw ").Append(nullFailure).AppendLine(";");
            builder.Append(prefix).Append("    ").Append(sink).Append("((object?)").Append(item).AppendLine(");")
                .Append(prefix).AppendLine("}");
            return;
        }
        builder.Append(prefix).Append(sink).Append('(');
        if (entryPoint is not null)
        {
            var nullableResult = entryPoint.ResultType == PowerShellCompilationProviderValueType.String;
            if (stream.Kind == PowerShellStreamCommandKind.Success)
                builder.Append(nullableResult ? "(object?)(" : "(object?)");
            else if (nullableResult)
                builder.Append('(');
            builder.Append(providerInvocation);
            if (nullableResult)
                builder.Append(" ?? throw ").Append(nullFailure).Append(')');
        }
        else if (stream.Kind == PowerShellStreamCommandKind.Success)
            builder.Append("(object?)").Append(EmitExpression(stream.Message));
        else
            builder.Append(convertedMessage);
        builder.AppendLine(");");
    }

    private static string EscapeQualifiedProviderIdentifier(string value)
        => string.Join(".", value.Split('.').Select(EscapeProviderIdentifier));

    private static string EscapeProviderIdentifier(string value) => "@" + value;

    private static string GetProviderResultTypeName(PowerShellCompilationProviderValueType valueType)
        => valueType switch
        {
            PowerShellCompilationProviderValueType.String => "string",
            PowerShellCompilationProviderValueType.Int32 => "int",
            PowerShellCompilationProviderValueType.Int64 => "long",
            PowerShellCompilationProviderValueType.Double => "double",
            PowerShellCompilationProviderValueType.Boolean => "bool",
            _ => throw new ArgumentOutOfRangeException(nameof(valueType), valueType, "Provider result type is not defined.")
        };
}
