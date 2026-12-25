using System.Text;

namespace PowerForge;

internal sealed partial class PowerShellBoundCSharpBackend
{
    private const string RuntimeFreeStatementErrors = "global::PowerForge.Generated.Runtime.PowerShellStrictStatementErrors";
    private const string RuntimeFreeMissingResult = "global::PowerForge.Generated.Runtime.PowerShellStrictMissingResult";

    private bool _usesRuntimeFreeStatementErrors;
    private string _entryHandlerDepth = string.Empty;
    private int _handlerDepth;

    private void BeginRuntimeFreeStatementErrors(StringBuilder builder, PowerShellLoweredFunction function, string prefix,
        Func<string, string> getTemporaryIdentifier)
    {
        if (_targetCapabilities != PowerShellCompilationCapabilities.TypedExecutable) return;
        var statements = PowerShellLoweredTreeEnumerator.EnumerateStatements(function.Statements).ToArray();
        _usesRuntimeFreeStatementErrors = statements.Any(static statement =>
            statement is PowerShellLoweredStatementErrorBoundary or PowerShellLoweredTryStatement or PowerShellLoweredThrowStatement);
        if (!statements.Any(static statement => statement is PowerShellLoweredStatementErrorBoundary or PowerShellLoweredTryStatement)) return;
        _entryHandlerDepth = getTemporaryIdentifier("tryDepth");
        builder.Append(prefix).Append("var ").Append(_entryHandlerDepth).Append(" = ")
            .Append(RuntimeFreeStatementErrors).AppendLine(".TryDepth;");
    }

    /// <summary>A failed return continues with the next statement, so a value-returning function can reach its end.</summary>
    private static void EndRuntimeFreeStatementErrors(StringBuilder builder, PowerShellLoweredFunction function, string prefix)
    {
        if (function.ReturnType == typeof(void) || !PowerShellLoweredTreeEnumerator.EnumerateStatements(function.Statements)
                .OfType<PowerShellLoweredStatementErrorBoundary>().Any(static boundary => boundary.RuntimeFree &&
                    PowerShellLoweredTreeEnumerator.EnumerateStatements(boundary.Statements).Any(static statement => statement is PowerShellLoweredReturnStatement)))
            return;
        builder.Append(prefix).AppendLine("throw new global::PowerForge.Generated.Runtime.PowerShellStrictMissingResultException();");
    }

    private void EmitRuntimeFreeThrow(StringBuilder builder, PowerShellLoweredThrowStatement thrown, string prefix)
    {
        if (thrown.Expression is null)
        {
            builder.Append(prefix).Append(RuntimeFreeStatementErrors).Append(".Terminate(").Append(_strictCaughtException).AppendLine(");");
            builder.Append(prefix).AppendLine("throw;");
            return;
        }
        builder.Append(prefix).Append("throw ").Append(RuntimeFreeStatementErrors).Append(".Terminate(")
            .Append(EmitExpression(thrown.Expression)).AppendLine(");");
    }

    private void EmitRuntimeFreeStatementErrorBoundary(StringBuilder builder, PowerShellLoweredStatementErrorBoundary boundary,
        int indent, Func<string, string> getTemporaryIdentifier, string? discardHelper,
        ICollection<PowerShellCompilationSourceMapEntry> sourceMap, string? successOutputSink)
    {
        var prefix = new string(' ', indent * 4);
        var error = boundary.ExceptionTemporary;
        var resumption = boundary.Resumption ?? throw new InvalidOperationException("A runtime-free statement boundary requires its resumption contract.");
        builder.Append(prefix).AppendLine("try");
        EmitBlock(builder, boundary.Statements, indent, getTemporaryIdentifier, discardHelper, sourceMap,
            successOutputSink: successOutputSink);
        builder.Append(prefix).AppendLine(EmitResumableCatch(error,
            !resumption.CanContinue ? "false" : resumption.CompletionGuard is { } guard ? RenderStorage(guard) : "true",
            resumption.MissingResult));
        builder.Append(prefix).AppendLine("{");
        builder.Append(prefix).Append("    ").Append(RuntimeFreeStatementErrors).Append(".Report(").Append(error).AppendLine(");");
        var missing = "    if (" + error + " is global::PowerForge.Generated.Runtime.PowerShellStrictMissingResultException) ";
        if (resumption.MissingResultTarget is { } target)
            builder.Append(prefix).Append(missing).Append(RenderStorage(target)).AppendLine(" = default;");
        if (resumption.MissingResultReturns)
            builder.Append(prefix).Append(missing).AppendLine("return;");
        builder.Append(prefix).AppendLine("}");
    }

    private string EmitResumableCatch(string error, string canContinue, Generated.Runtime.PowerShellStrictMissingResult missingResult)
        => $"catch (global::System.Exception {error}) when ({error} is not global::PowerForge.Compiled.PowerShellScriptExit && " +
           (_usesStrictPipelineComposition ? $"{error} is not global::PowerForge.Generated.Runtime.PowerShellStrictPipelineStopSignal && " : string.Empty) +
           $"{RuntimeFreeStatementErrors}.CanResume({error}, {_entryHandlerDepth}, {canContinue}, {RuntimeFreeMissingResult}.{missingResult}))";

    private string EmitResumableText(string text)
    {
        // Inside a try or catch body the error belongs to that handler.
        if (_handlerDepth > 0) return text;
        var error = _getTemporaryIdentifier("textError");
        return $"new global::System.Func<string>(() => {{ try {{ return {text}; }} " +
            EmitResumableCatch(error, "true", Generated.Runtime.PowerShellStrictMissingResult.Accept) +
            $" {{ {RuntimeFreeStatementErrors}.Report({error}); return string.Empty; }} }})()";
    }

    private bool IsLifecycleCleanup(PowerShellLoweredTryStatement attempted)
        => attempted.Catches.Length == 0 && _sourceFunction is { } function && attempted.Span.Equals(function.Span);

    // Exception filters run before finally blocks, so each boundary compares against the depth at which its function was entered.
    private void EnterHandler(StringBuilder builder, string prefix)
        => builder.Append(prefix).Append("{ ").Append(HandlerDepth(++_handlerDepth)).AppendLine(";");

    private void LeaveHandler(StringBuilder builder, string prefix)
    {
        _handlerDepth--;
        builder.Append(prefix).AppendLine("}");
    }

    private string HandlerDepth(int depth)
        => RuntimeFreeStatementErrors + ".TryDepth = " + _entryHandlerDepth +
           (depth == 0 ? string.Empty : " + " + depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
