namespace PowerForge;

/// <summary>
/// Gives a command with implicit non-terminal records one success-stream return contract.
/// A returned record is written before unwinding finally blocks; the CLR return only exits.
/// </summary>
internal sealed class PowerShellImplicitOutputPass : IPowerShellSemanticPass
{
    public string Id => "06-implicit-success-output";

    public PowerShellBoundProgram Run(PowerShellBoundProgram program)
    {
        var commandHost = program.TargetCapabilities.HasFlag(PowerShellCompilationCapability.PowerShellStreams) &&
            program.TargetCapabilities.HasFlag(PowerShellCompilationCapability.PipelineParameterBinding);
        var runtimeFree = program.TargetCapabilities == PowerShellCompilationCapabilities.TypedExecutable;
        var calls = program.Functions.ToDictionary(static function => function.Symbol.StableKey,
            static function => GetCallees(function.Body).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var exiting = program.Functions.Where(function => runtimeFree && ContainsRuntimeFreeExit(function.Body))
            .Select(static function => function.Symbol.StableKey).ToHashSet(StringComparer.Ordinal);
        AddCallers(exiting, calls);
        var selected = program.Functions.Where(function =>
                function.NativeFunctionBinding is not null || function.Capabilities.HasFlag(PowerShellRequiredCapability.PowerShellStatementErrors) ||
                PowerShellSemanticAnalyzer.EnumerateStatements(function.Body).Any(static statement =>
                    statement is PowerShellBoundStreamWriteStatement { Provider: null }) ||
                exiting.Contains(function.Symbol.StableKey) &&
                PowerShellSemanticAnalyzer.EnumerateStatements(function.Body).OfType<PowerShellBoundTryStatement>()
                    .Any(attempt => attempt.FinallyBlock is { } cleanup &&
                        (ContainsReturningOutput(attempt.Body) ||
                         attempt.Catches.Any(static clause => ContainsReturningOutput(clause.Body))) &&
                        (ContainsRuntimeFreeExit(cleanup) || GetCallees(cleanup).Any(exiting.Contains))) ||
                commandHost && PowerShellSemanticAnalyzer.EnumerateStatements(function.Body).Any(statement =>
                    PowerShellSemanticAnalyzer.GetSuccessOutputExpression(statement) is { } output &&
                    output is not PowerShellBoundInvocationExpression && output.Type.ClrType != typeof(void) &&
                    !IsDirectOutputRecord(function, output)) ||
                commandHost && function.Body.Effects.HasFlag(PowerShellSemanticEffect.SuccessOutput) &&
                PowerShellSemanticAnalyzer.EnumerateStatements(function.Body).Any(static statement =>
                    statement is PowerShellBoundTryStatement { FinallyBlock: not null }))
            .Select(static function => function.Symbol.StableKey).ToHashSet(StringComparer.Ordinal);
        // A caller must use the same output contract before its own return can unwind.
        // Compute this from canonical bound calls before CLR return-type propagation.
        AddCallers(selected, calls);
        var documents = program.Documents.ToDictionary(static document => document.DocumentId, StringComparer.Ordinal);
        var commandEnumeration = program.TargetCapabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors);
        return program.WithFunctions(program.Functions.Select(function => selected.Contains(function.Symbol.StableKey)
            ? function.WithBody(RewriteBlock(function.Body, function.NativeFunctionBinding is not null,
                commandEnumeration, documents[function.Symbol.DocumentId], runtimeFree: runtimeFree))
            : function).ToArray());
    }

    private static IEnumerable<string> GetCallees(PowerShellBoundBlock block)
        => PowerShellSemanticAnalyzer.EnumerateStatements(block)
            .SelectMany(PowerShellSemanticAnalyzer.EnumerateDirectExpressions)
            .SelectMany(PowerShellSemanticAnalyzer.EnumerateExpressions)
            .OfType<PowerShellBoundInvocationExpression>()
            .Select(static invocation => invocation.Target.StableKey);

    private static bool ContainsRuntimeFreeExit(PowerShellBoundBlock block)
        => PowerShellSemanticAnalyzer.EnumerateStatements(block)
            .Any(static statement => statement is PowerShellBoundExitStatement { RuntimeFree: true });

    private static bool ContainsReturningOutput(PowerShellBoundBlock block)
        => PowerShellSemanticAnalyzer.EnumerateStatements(block, descendIntoCaptures: false)
            .Any(static statement => statement is PowerShellBoundReturnStatement { EmitsSuccessOutput: true });

    private static void AddCallers(HashSet<string> selected, IReadOnlyDictionary<string, string[]> calls)
    {
        if (selected.Count == 0) return;
        bool changed;
        do
        {
            changed = false;
            foreach (var call in calls)
                if (!selected.Contains(call.Key) && call.Value.Any(selected.Contains))
                    changed |= selected.Add(call.Key);
        } while (changed);
    }

    /// <summary>Uses the canonical native output rewrite before a statement block becomes an expression value.</summary>
    internal static PowerShellBoundBlock NormalizeNativeCapture(PowerShellBoundBlock body, string sourcePath, string sourceText)
        => RewriteBlock(body, true, true, new PowerShellBoundSourceDocument(body.Span.DocumentId,
            sourcePath, body.Span, Array.Empty<PowerShellSymbolId>(), sourceText));

    private static PowerShellBoundBlock RewriteBlock(PowerShellBoundBlock block, bool usesNativeInvocation,
        bool commandEnumeration, PowerShellBoundSourceDocument document, bool alreadyProtected = false, bool runtimeFree = false)
    {
        var statements = new List<PowerShellBoundStatement>();
        foreach (var statement in block.Statements)
        {
            if (statement is PowerShellBoundStatementErrorBoundary boundary)
            {
                statements.Add(new PowerShellBoundStatementErrorBoundary(
                    RewriteBlock(boundary.Body, usesNativeInvocation, commandEnumeration, document, true, runtimeFree),
                    boundary.SourcePath, boundary.SourceText, boundary.NativeSuccessStatus, boundary.NativeSequencePoint, boundary.RuntimeFree, boundary.Resumption));
            }
            else if (statement is PowerShellBoundReturnStatement { EmitsSuccessOutput: true, Expression: not null } returned)
            {
                var output = Output(returned.Span, returned.Expression, usesNativeInvocation, commandEnumeration, runtimeFree);
                var exit = new PowerShellBoundReturnStatement(returned.Span, null);
                if (output.UsesCommandHostEnumeration && !alreadyProtected)
                    statements.Add(Protect(new PowerShellBoundStatement[] { output, exit }, returned.Span, document));
                else
                {
                    statements.Add(output);
                    statements.Add(exit);
                }
            }
            else if (statement is PowerShellBoundExpressionStatement { EmitsOutput: true } expression)
            {
                statements.Add(Output(expression.Span, expression.Expression, usesNativeInvocation, commandEnumeration, runtimeFree));
            }
            else if (statement is PowerShellBoundStreamWriteStatement { Provider: null } stream)
            {
                statements.Add(Output(stream.Span, stream.Message, usesNativeInvocation, commandEnumeration, runtimeFree));
            }
            else
            {
                statements.Add(PowerShellBoundStatementRewriter.RewriteNestedBlocks(statement,
                    nested => RewriteBlock(nested, usesNativeInvocation, commandEnumeration, document, runtimeFree: runtimeFree)));
            }
        }
        return new PowerShellBoundBlock(block.Span, statements.ToArray());
    }

    private static PowerShellBoundStreamWriteStatement Output(SourceSpan span, PowerShellBoundExpression expression,
        bool usesNativeInvocation, bool commandEnumeration, bool runtimeFree)
        => new(span, PowerShellStreamCommandKind.Success, provider: null, expression, usesNativeInvocation: usesNativeInvocation,
            usesCommandHostEnumeration: !usesNativeInvocation && commandEnumeration &&
                expression.Type.ClrType != typeof(void) &&
                !PowerShellStableScalarTypePolicy.IsSupported(expression.Type), runtimeFree: runtimeFree);

    private static bool IsDirectOutputRecord(
        PowerShellBoundFunction function,
        PowerShellBoundExpression expression)
        => expression.ValueState == PowerShellValueState.Null ||
           expression is PowerShellBoundClosedCollectionFactoryResultExpression ||
           PowerShellStableScalarTypePolicy.IsSupported(expression.Type) ||
           expression is PowerShellBoundVariableExpression variable &&
           PowerShellRegionTransferTypePolicy.IsSupported(expression.Type) &&
           function.Parameters.Any(parameter =>
               parameter.Symbol.Kind == PowerShellSymbolKind.Local &&
               parameter.Symbol.StableKey.Equals(variable.Symbol.StableKey, StringComparison.Ordinal));

    // A failed returned output must resume after the authored return statement,
    // rather than execute the CLR exit after its output operation has failed.
    private static PowerShellBoundStatementErrorBoundary Protect(PowerShellBoundStatement[] statements,
        SourceSpan span, PowerShellBoundSourceDocument document)
        => new(new PowerShellBoundBlock(span, statements), document.Path,
            string.Join("\n", document.SourceText.Replace("\r\n", "\n").Split('\n')
                .Skip(span.StartLine - 1).Take(span.EndLine - span.StartLine + 1)));

}
