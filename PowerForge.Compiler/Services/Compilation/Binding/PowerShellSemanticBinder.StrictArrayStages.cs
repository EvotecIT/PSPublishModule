using System.Management.Automation.Language;
using PowerForge.Generated.Runtime;

namespace PowerForge;

internal sealed partial class PowerShellSemanticBinder
{
    private static PowerShellBoundExpression BindFileSequence(SourceSpan span, PowerShellBoundExpression path,
        Type element, string method, bool force, string include, string exclude)
    {
        var arguments = new List<PowerShellBoundExpression> { path,
            new PowerShellBoundLiteralExpression(path.Span, force, StrictPipelineType(typeof(bool)), PowerShellValueState.Known) };
        if (include.Length != 0 || exclude.Length != 0)
        {
            method = nameof(PowerShellStrictFileSystemReader.ReadFilteredFiles);
            foreach (var suffixes in new[] { include, exclude })
                arguments.Add(new PowerShellBoundLiteralExpression(span, suffixes, StrictPipelineType(typeof(string)), PowerShellValueState.Known));
        }
        return new PowerShellBoundClrInvocationExpression(span, typeof(PowerShellStrictFileSystemReader), method,
            PowerShellClrInvocationKind.StaticMethod, null, PowerShellClrReceiverBehavior.None, arguments.ToArray(),
            arguments.Select(argument => argument.Type.ClrType).ToArray(), StrictPipelineType(typeof(IEnumerable<>).MakeGenericType(element)));
    }

    private sealed record StrictLengthFilter(PowerShellBoundBinaryOperator Operator, int Threshold);
    private sealed record StrictSort(bool Descending, bool Unique);

    // Keep the author's Object[] storage. Only rebuild a pipeline-local vector
    // when the initializer is still current and consists of immutable literals.
    private static PowerShellBoundArrayExpression? TrySpecializeLiteralArray(PowerShellBoundArrayExpression literals)
    {
        if (literals.Elements.Length == 0) return null;
        var type = literals.Elements[0].Type.ClrType;
        if (!PowerShellStableScalarTypePolicy.IsSupported(type) ||
            !literals.Elements.All(item => item is PowerShellBoundLiteralExpression { Value: not null } &&
                item.Type.ClrType == type)) return null;
        return new PowerShellBoundArrayExpression(literals.Span, type.MakeArrayType(),
            PowerShellBoundArrayKind.Literal, literals.Elements.ToArray());
    }

    private static PowerShellBoundExpression BindLengthComparison(
        PowerShellBoundVariableExpression record, SourceSpan span, StrictLengthFilter filter)
    {
        // Where-Object sees a missing property on a null record. It compares
        // below every integer, including zero, unlike an empty string length.
        var matchesNull = filter.Operator is PowerShellBoundBinaryOperator.NotEqual or
            PowerShellBoundBinaryOperator.LessThan or PowerShellBoundBinaryOperator.LessThanOrEqual;
        var boolean = StrictPipelineType(typeof(bool));
        var nullValue = new PowerShellBoundLiteralExpression(span, null, record.Type, PowerShellValueState.Null);
        var guard = new PowerShellBoundBinaryExpression(span, matchesNull
            ? PowerShellBoundBinaryOperator.NullEqual : PowerShellBoundBinaryOperator.NullNotEqual, record, nullValue, boolean);
        var comparison = new PowerShellBoundBinaryExpression(span, filter.Operator,
            BindStrictPipelineProperty(record, span, nameof(string.Length))!, StrictIntLiteral(span, filter.Threshold), boolean);
        return new PowerShellBoundBinaryExpression(span, matchesNull
            ? PowerShellBoundBinaryOperator.LogicalOr : PowerShellBoundBinaryOperator.LogicalAnd, guard, comparison, boolean);
    }

    private sealed record StrictTextFilter(string Property, PowerShellBoundBinaryOperator Operator, string Value);

    private static StrictTextFilter? DescribeTextFilter(CommandAst command)
    {
        var args = command.CommandElements;
        var index = args.Count == 5 && args[1] is CommandParameterAst { Argument: null } parameter &&
            parameter.ParameterName.Equals("Property", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        if (args.Count != index + 3 || args[index] is not StringConstantExpressionAst property ||
            args[index + 1] is not CommandParameterAst { Argument: null } comparison ||
            args[index + 2] is not StringConstantExpressionAst value) return null;
        PowerShellBoundBinaryOperator? operation = comparison.ParameterName.ToLowerInvariant() switch
        {
            "eq" => PowerShellBoundBinaryOperator.EqualIgnoreCase,
            "ne" => PowerShellBoundBinaryOperator.NotEqualIgnoreCase,
            "ceq" => PowerShellBoundBinaryOperator.EqualCaseSensitive,
            "cne" => PowerShellBoundBinaryOperator.NotEqualCaseSensitive,
            _ => null
        };
        return operation.HasValue ? new(property.Value, operation.Value, value.Value) : null;
    }

    private static StrictLengthFilter? DescribeLengthFilter(CommandAst command)
    {
        var elements = command.CommandElements;
        if (elements.Count == 2 && elements[1] is StringConstantExpressionAst flag &&
            flag.Value.Equals(nameof(string.Length), StringComparison.OrdinalIgnoreCase))
            return new(PowerShellBoundBinaryOperator.GreaterThan, 0);
        if (elements.Count != 4 || elements[1] is not StringConstantExpressionAst property ||
            !property.Value.Equals(nameof(string.Length), StringComparison.OrdinalIgnoreCase) ||
            elements[2] is not CommandParameterAst { Argument: null } comparison ||
            elements[3] is not ConstantExpressionAst { Value: int threshold }) return null;
        PowerShellBoundBinaryOperator? operation = comparison.ParameterName.ToLowerInvariant() switch
        {
            "eq" => PowerShellBoundBinaryOperator.Equal,
            "ne" => PowerShellBoundBinaryOperator.NotEqual,
            "gt" => PowerShellBoundBinaryOperator.GreaterThan,
            "ge" => PowerShellBoundBinaryOperator.GreaterThanOrEqual,
            "lt" => PowerShellBoundBinaryOperator.LessThan,
            "le" => PowerShellBoundBinaryOperator.LessThanOrEqual,
            _ => null
        };
        return operation.HasValue ? new(operation.Value, threshold) : null;
    }

    // Avoid constructing a PowerShell measure-info object when the only
    // observer is a direct projection of the requested numeric property.
    private enum StrictMeasurement { Count, Sum, Minimum, Maximum, Average }

    private StrictMeasurement? ExpandedMeasurement(PipelineAst pipeline, CommandAst measure, ISet<string> localFunctions)
    {
        var operation = measure.CommandElements.Count switch
        {
            1 => StrictMeasurement.Count,
            2 when measure.CommandElements[1] is CommandParameterAst { Argument: null } option =>
                option.ParameterName.ToLowerInvariant() switch
                {
                    "sum" => StrictMeasurement.Sum,
                    "minimum" => StrictMeasurement.Minimum,
                    "maximum" => StrictMeasurement.Maximum,
                    "average" => StrictMeasurement.Average,
                    _ => (StrictMeasurement?)null
                },
            _ => (StrictMeasurement?)null
        };
        var count = pipeline.PipelineElements.Count;
        return operation.HasValue && count >= 3 && ReferenceEquals(pipeline.PipelineElements[count - 2], measure) &&
           pipeline.PipelineElements[count - 1] is CommandAst
           {
               InvocationOperator: TokenKind.Unknown, Redirections.Count: 0, CommandElements.Count: 3
           } select &&
           _commandResolver.Resolve(select, localFunctions, PowerShellCompilationCapabilities.TypedExecutable) is
               { IsProvider: true, Contract.ProviderId: "powerforge.command.projection.select-object" } &&
           select.CommandElements[1] is CommandParameterAst { Argument: null } expand &&
           expand.ParameterName.Equals("ExpandProperty", StringComparison.OrdinalIgnoreCase) &&
           select.CommandElements[2] is StringConstantExpressionAst property &&
           property.Value.Equals(operation.Value.ToString(), StringComparison.OrdinalIgnoreCase) ? operation : null;
    }

    private static StrictSort? DescribeSort(CommandAst command)
    {
        var descending = false;
        var unique = false;
        foreach (var argument in command.CommandElements.Skip(1))
        {
            if (argument is not CommandParameterAst { Argument: null } parameter) return null;
            switch (parameter.ParameterName.ToLowerInvariant())
            {
                case "descending" when !descending: descending = true; break;
                case "unique" when !unique: unique = true; break;
                default: return null;
            }
        }
        return new(descending, unique);
    }

    private static PowerShellBoundExpression BindStrictSort(PowerShellBoundExpression input, SourceSpan span, StrictSort sort)
    {
        PowerShellBoundExpression Flag(bool value) =>
            new PowerShellBoundLiteralExpression(span, value, StrictPipelineType(typeof(bool)), PowerShellValueState.Known);
        return new PowerShellBoundClrInvocationExpression(span, typeof(PowerShellStrictPipelineOperations),
            nameof(PowerShellStrictPipelineOperations.SortInt32), PowerShellClrInvocationKind.StaticMethod, null,
            PowerShellClrReceiverBehavior.None, new[] { input, Flag(sort.Descending), Flag(sort.Unique) },
            new[] { typeof(int[]), typeof(bool), typeof(bool) }, StrictPipelineType(typeof(int[])));
    }
}
