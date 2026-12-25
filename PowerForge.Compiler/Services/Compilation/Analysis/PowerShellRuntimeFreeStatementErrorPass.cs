using PowerForge.Generated.Runtime;

namespace PowerForge;

/// <summary>
/// Lets a runtime-free executable report a failed statement and resume at the next one, as PowerShell does.
/// Try and catch bodies are left alone: an error there reaches the handler, or the statement that owns the try.
/// </summary>
internal sealed class PowerShellRuntimeFreeStatementErrorPass : IPowerShellSemanticPass
{
    // Runs last because the boundaries describe control flow and must not change earlier eligibility decisions.
    public string Id => "70-runtime-free-statement-errors";

    public PowerShellBoundProgram Run(PowerShellBoundProgram program)
        => program.TargetCapabilities != PowerShellCompilationCapabilities.TypedExecutable
            ? program
            : program.WithFunctions(program.Functions.Select(static function =>
                function.Disposition.Kind == PowerShellExecutionDispositionKind.Typed ? Protect(function) : function).ToArray());

    private static PowerShellBoundFunction Protect(PowerShellBoundFunction function)
    {
        var types = function.Locals.Select(static local => (local.Symbol, local.Type))
            .Concat(function.Parameters.Select(static parameter => (parameter.Symbol, parameter.Type)))
            .GroupBy(static item => item.Symbol.StableKey, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First().Type, StringComparer.Ordinal);
        var body = RewriteBlock(function.Body, function.Body, types);
        var guarded = PowerShellRuntimeFreeResumptionFlow.FindGuardedBoundaries(function, body);
        if (guarded.Count == 0) return ReferenceEquals(body, function.Body)
            ? function : function.WithAnalyzedBody(body, function.Locals.ToArray());

        var guards = new List<PowerShellBoundLocal>();
        body = AddGuards(body, guarded, function, guards);
        return function.WithAnalyzedBody(body, function.Locals.Concat(guards)
            .OrderBy(static local => local.Symbol.StableKey, StringComparer.Ordinal).ToArray());
    }

    /// <summary>A pipeline function's clean block is lowered as a finally block, but PowerShell does not treat it as a handler.</summary>
    internal static bool IsLifecycleCleanup(PowerShellBoundTryStatement attempted, PowerShellBoundBlock functionBody)
        => attempted.Catches.Length == 0 && attempted.Span.Equals(functionBody.Span);

    private static PowerShellBoundBlock RewriteBlock(PowerShellBoundBlock block, PowerShellBoundBlock functionBody,
        IReadOnlyDictionary<string, PowerShellTypeFact> types)
    {
        var result = new List<PowerShellBoundStatement>();
        for (var index = 0; index < block.Statements.Length;)
        {
            var group = new List<PowerShellBoundStatement> { block.Statements[index++] };
            // One authored statement can bind to several consecutive statements. They fail and resume as one.
            while (index < block.Statements.Length && !ReturnsCollector(block.Statements[index]) &&
                   group.Any(member => Overlaps(member.Span, block.Statements[index].Span)))
                group.Add(block.Statements[index++]);

            var rewritten = group.Select(statement => RewriteNested(statement, functionBody, types)).ToArray();
            if (!group.Any(CanFail))
            {
                result.AddRange(rewritten);
                continue;
            }
            // Console input already has a boundary that resumes in the same way.
            if (rewritten.Length == 1 && rewritten[0] is PowerShellBoundStatementErrorBoundary { RuntimeFree: true } existing)
                rewritten = existing.Body.Statements.ToArray();
            result.Add(new PowerShellBoundStatementErrorBoundary(new PowerShellBoundBlock(group[0].Span, rewritten),
                string.Empty, string.Empty, runtimeFree: true, resumption: DescribeResumption(rewritten, types)));
        }
        return new PowerShellBoundBlock(block.Span, result.ToArray());
    }

    private static PowerShellBoundStatement RewriteNested(PowerShellBoundStatement statement, PowerShellBoundBlock functionBody,
        IReadOnlyDictionary<string, PowerShellTypeFact> types)
        => statement switch
        {
            PowerShellBoundTryStatement attempted when !IsLifecycleCleanup(attempted, functionBody) => new PowerShellBoundTryStatement(
                attempted.Span, attempted.Body, attempted.Catches.ToArray(),
                attempted.FinallyBlock is null ? null : RewriteBlock(attempted.FinallyBlock, functionBody, types),
                attempted.SuspendHostStopping),
            PowerShellBoundStatementErrorBoundary { RuntimeFree: true } => statement,
            _ => PowerShellBoundStatementRewriter.RewriteNestedBlocks(statement, nested => RewriteBlock(nested, functionBody, types))
        };

    private static PowerShellRuntimeFreeStatementResumption DescribeResumption(PowerShellBoundStatement[] statements,
        IReadOnlyDictionary<string, PowerShellTypeFact> types)
    {
        // A failure inside @() still yields the records collected before it, which one CLR expression cannot return.
        if (statements.SelectMany(PowerShellSemanticAnalyzer.EnumerateDirectExpressions).SelectMany(PowerShellSemanticAnalyzer.EnumerateExpressions)
            .OfType<PowerShellBoundArrayExpression>().Any(static array => array.Kind == PowerShellBoundArrayKind.CollectedExpression && array.Elements.Any(CanFail)))
            return new(null, PowerShellStrictMissingResult.Stop, CanContinue: false);
        switch (statements[0])
        {
            case PowerShellBoundReturnStatement { Expression: PowerShellBoundInvocationExpression }:
                return new(null, PowerShellStrictMissingResult.Propagate);
            case PowerShellBoundStreamWriteStatement { Message: PowerShellBoundInvocationExpression }
                when statements.Length == 1 || statements.Length == 2 && statements[1] is PowerShellBoundReturnStatement { Expression: null }:
                return new(null, PowerShellStrictMissingResult.Accept, MissingResultReturns: statements.Length == 2);
            case PowerShellBoundExpressionStatement { Expression: PowerShellBoundInvocationExpression } when statements.Length == 1:
                return new(null, PowerShellStrictMissingResult.Accept);
            case PowerShellBoundAssignmentStatement
                { Operation: PowerShellBoundMutationOperator.Assign, Value: PowerShellBoundInvocationExpression } assignment
                when statements.Length == 1 && types.TryGetValue(assignment.Target.StableKey, out var type) &&
                    (type.Provenance != PowerShellTypeFactProvenance.Explicit || IsNumeric(type.ClrType)):
                // Without output a numeric constraint converts null to zero. An unconstrained variable becomes null,
                // so the flow analysis rejects this route when a later read cannot represent that.
                return new(null, PowerShellStrictMissingResult.Accept, assignment.Target);
            default:
                return new(null, PowerShellStrictMissingResult.Stop);
        }
    }

    private static PowerShellBoundBlock AddGuards(PowerShellBoundBlock block, ISet<PowerShellBoundStatementErrorBoundary> guarded,
        PowerShellBoundFunction function, List<PowerShellBoundLocal> guards)
        => new(block.Span, block.Statements.Select(statement =>
        {
            var rewritten = PowerShellBoundStatementRewriter.RewriteNestedBlocks(statement, nested => AddGuards(nested, guarded, function, guards));
            if (statement is not PowerShellBoundStatementErrorBoundary boundary || !guarded.Contains(boundary)) return rewritten;

            var type = new PowerShellTypeFact(typeof(bool), PowerShellTypeFactProvenance.Inferred, "Records that the statement succeeded at least once.");
            var used = function.Locals.Select(static local => local.Symbol.Name)
                .Concat(function.Parameters.Select(static parameter => parameter.Symbol.Name))
                .Concat(guards.Select(static guard => guard.Symbol.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = Enumerable.Range(0, int.MaxValue).Select(static index => "__pf_completed_" + index).First(candidate => !used.Contains(candidate));
            var symbol = new PowerShellSymbolId(PowerShellSymbolKind.Local, function.Symbol.DocumentId, name, boundary.Span,
                function.Symbol.Name + "/statement/" + name);
            guards.Add(new PowerShellBoundLocal(symbol, type));
            var completed = new PowerShellBoundAssignmentStatement(boundary.Span, symbol,
                new PowerShellBoundLiteralExpression(boundary.Span, true, type, PowerShellValueState.Known));
            var body = ((PowerShellBoundStatementErrorBoundary)rewritten).Body;
            return new PowerShellBoundStatementErrorBoundary(new PowerShellBoundBlock(body.Span, body.Statements.Append(completed).ToArray()),
                boundary.SourcePath, boundary.SourceText, runtimeFree: true, resumption: boundary.Resumption! with
                {
                    CompletionGuard = symbol,
                    // A numeric constraint stores zero for a missing result, so only an unconstrained target must stop.
                    MissingResult = boundary.Resumption!.MissingResultTarget is { } target &&
                        function.Locals.Any(local => local.Symbol.StableKey == target.StableKey && local.Type.Provenance != PowerShellTypeFactProvenance.Explicit)
                        ? PowerShellStrictMissingResult.Stop
                        : boundary.Resumption.MissingResult
                });
        }).ToArray());

    private static bool Overlaps(SourceSpan left, SourceSpan right)
        => left.DocumentId == right.DocumentId && left.StartOffset < right.EndOffset && right.StartOffset < left.EndOffset;

    /// <summary>A pipeline function returns its collected records even when its last statement failed.</summary>
    private static bool ReturnsCollector(PowerShellBoundStatement statement)
        => statement is PowerShellBoundReturnStatement { Expression: { } value } &&
           PowerShellSemanticAnalyzer.EnumerateExpressions(value).OfType<PowerShellBoundClrInvocationExpression>().Any(IsCollectorOperation);

    private static bool CanFail(PowerShellBoundStatement statement)
        => statement switch
        {
            PowerShellBoundStatementErrorBoundary => true,
            PowerShellBoundTryStatement attempted => CanEscape(attempted),
            PowerShellBoundCommandRegionStatement or PowerShellBoundCommandCaptureStatement => true,
            PowerShellBoundIndexAssignmentStatement or PowerShellBoundClrMemberAssignmentStatement => true,
            PowerShellBoundStreamWriteStatement { Provider: not null } => true,
            PowerShellBoundAssignmentStatement assignment => CanFail(assignment.Value) ||
                assignment.Operation != PowerShellBoundMutationOperator.Assign && !IsTotalArithmetic(assignment.Value.Type.ClrType) ||
                assignment.IntegralSemantics != PowerShellIntegralMutationSemantics.None,
            PowerShellBoundForEachStatement { EnumerationKind: PowerShellForEachEnumerationKind.RuntimeFreeEnumerable } => true,
            _ => PowerShellSemanticAnalyzer.EnumerateDirectExpressions(statement).Any(CanFail)
        };

    private static bool CanEscape(PowerShellBoundTryStatement attempted)
        => !attempted.Catches.Any(static clause => clause.ExceptionTypes.Length == 0) && CanFailAnywhere(attempted.Body) ||
           attempted.Catches.Any(static clause => CanFailAnywhere(clause.Body));

    private static bool CanFailAnywhere(PowerShellBoundBlock block)
        => PowerShellSemanticAnalyzer.EnumerateStatements(block).Any(CanFail);

    /// <summary>Proves the operations that cannot fail. Everything else is assumed to.</summary>
    internal static bool CanFail(PowerShellBoundExpression expression)
        => expression switch
        {
            PowerShellBoundLiteralExpression or PowerShellBoundVariableExpression or PowerShellBoundParameterPresenceExpression => false,
            PowerShellBoundRuntimeStateExpression { Kind: PowerShellRuntimeStateIntrinsicKind.CaughtCommandErrorLine or
                PowerShellRuntimeStateIntrinsicKind.CaughtCommandErrorMessage or PowerShellRuntimeStateIntrinsicKind.CurrentLocalDateTime } => false,
            PowerShellBoundConversionExpression conversion => CanFail(conversion.Operand) ||
                !IsTotalConversion(conversion.Operand.Type.ClrType, conversion.Type.ClrType),
            PowerShellBoundUnaryExpression unary => CanFail(unary.Operand) ||
                unary.Operation is not (PowerShellBoundUnaryOperator.LogicalNot or PowerShellBoundUnaryOperator.Identity) &&
                !IsTotalArithmetic(unary.Type.ClrType),
            PowerShellBoundBinaryExpression binary => CanFail(binary.Left) || CanFail(binary.Right) || !IsTotalOperation(binary),
            PowerShellBoundInterpolatedStringExpression text => text.Parts.Any(static part => part.Expression is { } value &&
                (CanFail(value) || !PowerShellStableScalarTypePolicy.IsSupported(value.Type))),
            PowerShellBoundArrayExpression array => array.Elements.Any(CanFail),
            PowerShellBoundClrMemberExpression { MemberName: nameof(List<int>.Count), Receiver: { } receiver } when IsCollector(receiver.Type.ClrType) => false,
            PowerShellBoundClrMemberExpression { MemberName: nameof(Array.Length), Receiver: { } receiver,
                ReceiverBehavior: PowerShellClrReceiverBehavior.NormalizeNullCount } when typeof(Array).IsAssignableFrom(receiver.Type.ClrType) => CanFail(receiver),
            PowerShellBoundClrInvocationExpression invocation => invocation.Arguments.Any(CanFail) ||
                !IsCollectorOperation(invocation) &&
                !PowerShellClrPrimitiveInvocationPolicy.IsNonThrowing(invocation.DeclaringType, invocation.MemberName,
                    invocation.InvocationKind, invocation.Type.ClrType, invocation.ParameterTypes),
            _ => true
        };

    private static bool IsTotalOperation(PowerShellBoundBinaryExpression binary)
        => binary.Operation switch
        {
            PowerShellBoundBinaryOperator.Add or PowerShellBoundBinaryOperator.Subtract or PowerShellBoundBinaryOperator.Multiply =>
                binary.Type.ClrType == typeof(string) || IsTotalArithmetic(binary.Type.ClrType),
            PowerShellBoundBinaryOperator.Divide => IsTotalArithmetic(binary.Type.ClrType) &&
                IsTotalArithmetic(binary.Left.Type.ClrType) && IsTotalArithmetic(binary.Right.Type.ClrType),
            PowerShellBoundBinaryOperator.CoalesceString or
            PowerShellBoundBinaryOperator.Equal or PowerShellBoundBinaryOperator.NotEqual or
            PowerShellBoundBinaryOperator.NullEqual or PowerShellBoundBinaryOperator.NullNotEqual or
            PowerShellBoundBinaryOperator.EqualIgnoreCase or PowerShellBoundBinaryOperator.NotEqualIgnoreCase or
            PowerShellBoundBinaryOperator.EqualCaseSensitive or PowerShellBoundBinaryOperator.NotEqualCaseSensitive or
            PowerShellBoundBinaryOperator.LessThan or PowerShellBoundBinaryOperator.LessThanOrEqual or
            PowerShellBoundBinaryOperator.GreaterThan or PowerShellBoundBinaryOperator.GreaterThanOrEqual or
            PowerShellBoundBinaryOperator.LogicalAnd or PowerShellBoundBinaryOperator.LogicalOr or
            PowerShellBoundBinaryOperator.BitwiseAnd or PowerShellBoundBinaryOperator.BitwiseOr or
            PowerShellBoundBinaryOperator.BitwiseExclusiveOr => true,
            _ => false
        };

    private static bool IsTotalConversion(Type source, Type target)
        => source == target || target == typeof(object) || target == typeof(void) ||
           target == typeof(string) && PowerShellStableScalarTypePolicy.IsSupported(source) ||
           target == typeof(double) && IsNumeric(source) ||
           target == typeof(long) && (source == typeof(int) || source == typeof(short) || source == typeof(byte)) ||
           target == typeof(bool) && (IsNumeric(source) || source == typeof(string));

    private static bool IsTotalArithmetic(Type type) => type == typeof(double) || type == typeof(float) || type == typeof(string);

    private static bool IsNumeric(Type type)
        => type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(float) || type == typeof(decimal) ||
           type == typeof(short) || type == typeof(byte) || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);

    private static bool IsCollector(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    private static bool IsCollectorOperation(PowerShellBoundClrInvocationExpression invocation)
        => IsCollector(invocation.DeclaringType) && invocation.Receiver is null or PowerShellBoundVariableExpression &&
           invocation.MemberName is ".ctor" or nameof(List<int>.Add) or nameof(List<int>.ToArray) &&
           invocation.ParameterTypes.Length <= 1;
}
