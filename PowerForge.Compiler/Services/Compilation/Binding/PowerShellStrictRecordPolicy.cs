using System.Collections;
using System.Management.Automation.Language;
using System.Text.Json;
using PowerForge.Generated.Runtime;

namespace PowerForge;

/// <summary>Proves that only the named scalar fields of an immutable local record are observable.</summary>
internal static class PowerShellStrictRecordPolicy
{
    internal sealed record Field(string Name, object Value);
    internal sealed record Shape(PowerShellTypeFact Type, Field[][] Rows);

    internal static bool TryDescribe(Ast syntax, IEnumerable<string> functions, out Shape shape)
    {
        shape = null!;
        if (syntax is PipelineAst { PipelineElements.Count: 2 } pair && pair.PipelineElements[1] is CommandAst stage)
            syntax = stage;
        if (syntax is not (CommandAst or ArrayLiteralAst or HashtableAst or ConvertExpressionAst)) return false;
        if (syntax is CommandAst)
        {
            if (syntax.Parent is not PipelineAst { PipelineElements.Count: 1 or 2 } pipeline ||
                PowerShellCommandRegionSemanticBinder.IsBackground(pipeline)) return false;
        }
        else if (syntax.Parent is not CommandExpressionAst { Redirections.Count: 0 }) return false;
        if (syntax.Parent.Parent is not AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } target,
                Parent: NamedBlockAst or StatementBlockAst
            } assignment)
            return false;

        Field[][] rows;
        if (syntax is CommandAst command)
        {
            if (!TryReadJson(command, functions, out var fields)) return false;
            rows = new[] { fields };
        }
        else
        {
            var elements = syntax is ArrayLiteralAst array ? array.Elements.Cast<Ast>().ToArray() : new[] { syntax };
            rows = new Field[elements.Length][];
            for (var index = 0; index < elements.Length; index++)
            {
                if (!TryReadLiteral(elements[index], out var row)) return false;
                rows[index] = row;
            }
        }
        if (rows.Length == 0 || rows[0].Length == 0) return false;
        var properties = new Dictionary<string, PowerShellTypeFact>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in rows[0])
        {
            if (properties.ContainsKey(field.Name)) return false;
            properties.Add(field.Name, Scalar(field.Value.GetType()));
        }
        foreach (var row in rows)
            if (row.Length != properties.Count ||
                row.Select(static field => field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != row.Length ||
                row.Any(field => !properties.TryGetValue(field.Name, out var type) || type.ClrType != field.Value.GetType()))
                return false;

        var many = syntax is ArrayLiteralAst;
        if (!HasOnlyFieldReads(assignment, target, properties, many)) return false;
        shape = new Shape(new PowerShellTypeFact(many ? typeof(Hashtable[]) : typeof(Hashtable),
            PowerShellTypeFactProvenance.Inferred, "Only scalar fields of the local are read.",
            properties, PowerShellDictionaryValueKind.ClosedRecord), rows);
        return true;
    }

    private static bool HasOnlyFieldReads(AssignmentStatementAst assignment, VariableExpressionAst target,
        Dictionary<string, PowerShellTypeFact> fields, bool many)
    {
        var scope = assignment.Parent;
        while (scope.Parent is not null && scope is not ScriptBlockAst) scope = scope.Parent;
        var read = false;
        foreach (VariableExpressionAst variable in scope.FindAll(static item => item is VariableExpressionAst, true))
        {
            if (ReferenceEquals(variable, target) ||
                !variable.VariablePath.UserPath.Equals(target.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase))
                continue;
            if (variable.Extent.StartOffset < assignment.Extent.EndOffset ||
                variable.Parent is not MemberExpressionAst { Static: false, Member: StringConstantExpressionAst key } member ||
                member is InvokeMemberExpressionAst || !fields.ContainsKey(key.Value) ||
                member.Parent is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst { PipelineElements.Count: 1 } reader } ||
                !ReferenceEquals(reader.Parent, assignment.Parent) && reader.Parent is not ReturnStatementAst ||
                reader.Parent is ReturnStatementAst returned && !ReferenceEquals(returned.Parent, assignment.Parent))
                return false;
            // Members of the collection itself take precedence over member enumeration.
            if (many && (typeof(object[]).GetMember(key.Value, System.Reflection.BindingFlags.IgnoreCase |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Length != 0 ||
                key.Value.Equals("Count", StringComparison.OrdinalIgnoreCase) ||
                key.Value.Equals("Item", StringComparison.OrdinalIgnoreCase)))
                return false;
            read = true;
        }
        return read;
    }

    internal static PowerShellBoundExpression? BindOutput(ConvertExpressionAst syntax, SourceSpan span,
        Func<ExpressionAst, PowerShellBoundExpression?> bindValue)
    {
        if (syntax.Parent is not CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst { PipelineElements.Count: 1 } pipeline } ||
            PowerShellCommandRegionSemanticBinder.IsBackground(pipeline) ||
            (pipeline.Parent is ReturnStatementAst ? pipeline.Parent : pipeline) is not StatementAst { Parent: NamedBlockAst block } statement ||
            !ReferenceEquals(block.Statements.LastOrDefault(), statement) ||
            !syntax.Type.TypeName.FullName.Equals("PSCustomObject", StringComparison.OrdinalIgnoreCase) ||
            syntax.Child is not HashtableAst { KeyValuePairs.Count: >= 1 and <= 4 } table)
            return null;

        var names = new List<PowerShellBoundExpression>();
        var values = new List<PowerShellBoundExpression>();
        foreach (var pair in table.KeyValuePairs)
        {
            if (pair.Item1 is not StringConstantExpressionAst key || !ValidName(key.Value) ||
                pair.Item2 is not PipelineAst { PipelineElements.Count: 1 } value ||
                value.GetPureExpression() is not (ConstantExpressionAst or VariableExpressionAst) ||
                bindValue(value.GetPureExpression()) is not { } field ||
                (field.Type.ClrType != typeof(string) && field.Type.ClrType != typeof(int) && field.Type.ClrType != typeof(bool)))
                return null;
            names.Add(new PowerShellBoundLiteralExpression(span, key.Value, Scalar(typeof(string)), PowerShellValueState.Known));
            values.Add(field);
        }
        var arguments = new PowerShellBoundExpression[]
        {
            new PowerShellBoundArrayExpression(span, typeof(string[]), PowerShellBoundArrayKind.Literal, names.ToArray()),
            new PowerShellBoundArrayExpression(span, typeof(object[]), PowerShellBoundArrayKind.Literal, values.ToArray())
        };
        return new PowerShellBoundClrInvocationExpression(span, typeof(PowerShellStrictProjectionRecord), ".ctor",
            PowerShellClrInvocationKind.Constructor, null, PowerShellClrReceiverBehavior.None, arguments,
            new[] { typeof(string[]), typeof(object[]) }, Scalar(typeof(PowerShellStrictProjectionRecord)));
    }

    private static bool TryReadLiteral(Ast syntax, out Field[] fields)
    {
        fields = Array.Empty<Field>();
        if (syntax is ConvertExpressionAst conversion && PowerShellObjectConstructionPolicy.IsLiteral(conversion) &&
            conversion.Type.TypeName.FullName.Equals("PSCustomObject", StringComparison.OrdinalIgnoreCase))
            syntax = conversion.Child;
        if (syntax is not HashtableAst table) return false;
        var row = new List<Field>();
        foreach (var pair in table.KeyValuePairs)
        {
            if (pair.Item1 is not StringConstantExpressionAst key || !ValidName(key.Value) ||
                pair.Item2 is not PipelineAst { PipelineElements.Count: 1 } value ||
                value.GetPureExpression() is not ConstantExpressionAst { Value: string or int } item)
                return false;
            row.Add(new Field(key.Value, item.Value));
        }
        fields = row.ToArray();
        return true;
    }

    private static bool TryReadJson(CommandAst command, IEnumerable<string> functions, out Field[] fields)
    {
        fields = Array.Empty<Field>();
        var name = command.GetCommandName();
        if (name is null || functions.Contains(name, StringComparer.OrdinalIgnoreCase) ||
            !(name.Equals("ConvertFrom-Json", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("Microsoft.PowerShell.Utility\\ConvertFrom-Json", StringComparison.OrdinalIgnoreCase)) ||
            command.InvocationOperator != TokenKind.Unknown || command.Redirections.Count != 0)
            return false;
        var pipeline = (PipelineAst)command.Parent;
        var json = pipeline.PipelineElements.Count == 2 && ReferenceEquals(pipeline.PipelineElements[1], command) &&
            command.CommandElements.Count == 1 && pipeline.PipelineElements[0] is CommandExpressionAst { Redirections.Count: 0 } source
                ? source.Expression as StringConstantExpressionAst
                : pipeline.PipelineElements.Count == 1 && command.CommandElements.Count == 3 &&
                  command.CommandElements[1] is CommandParameterAst { Argument: null } parameter &&
                  parameter.ParameterName.Equals("InputObject", StringComparison.OrdinalIgnoreCase)
                    ? command.CommandElements[2] as StringConstantExpressionAst
                    : null;
        if (json is null) return false;

        var row = new List<Field>();
        try
        {
            using var document = JsonDocument.Parse(json.Value);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!ValidName(property.Name)) return false;
                if (property.Value.ValueKind == JsonValueKind.String &&
                    !property.Value.TryGetDateTime(out _) && !property.Value.GetString()!.StartsWith("/Date(", StringComparison.Ordinal))
                    row.Add(new Field(property.Name, property.Value.GetString()!));
                else if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt64(out var number))
                    row.Add(new Field(property.Name, number));
                else if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    row.Add(new Field(property.Name, property.Value.GetBoolean()));
                else return false;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
        fields = row.ToArray();
        return true;
    }

    private static bool ValidName(string name) => name.Length > 0 && name.All(static ch => char.IsLetterOrDigit(ch) || ch == '_') &&
        !name.StartsWith("PS", StringComparison.OrdinalIgnoreCase);

    internal static PowerShellBoundExpression Bind(Shape shape, SourceSpan span)
    {
        var rows = shape.Rows.Select(row => (PowerShellBoundExpression)new PowerShellBoundDictionaryExpression(
            span, Scalar(typeof(Hashtable)), PowerShellBoundDictionaryKind.ObjectDictionary,
            row.Select(field => new PowerShellBoundDictionaryEntry(Literal(field.Name), Literal(field.Value))).ToArray())).ToArray();
        return shape.Type.ClrType.IsArray
            ? new PowerShellBoundArrayExpression(span, shape.Type.ClrType, PowerShellBoundArrayKind.Literal, rows)
            : rows[0];

        PowerShellBoundLiteralExpression Literal(object value) =>
            new(span, value, Scalar(value.GetType()), PowerShellValueState.Known);
    }

    internal static PowerShellBoundExpression Read(PowerShellBoundVariableExpression record, string name, SourceSpan span)
    {
        var type = record.Type.KnownProperties[name].ClrType;
        var many = record.Type.ClrType.IsArray;
        var method = many
            ? type == typeof(string) ? nameof(PowerShellStrictRecord.ProjectString) : nameof(PowerShellStrictRecord.ProjectInt32)
            : type == typeof(string) ? nameof(PowerShellStrictRecord.ReadString)
            : type == typeof(long) ? nameof(PowerShellStrictRecord.ReadInt64)
            : type == typeof(bool) ? nameof(PowerShellStrictRecord.ReadBoolean)
            : nameof(PowerShellStrictRecord.ReadInt32);
        return new PowerShellBoundClrInvocationExpression(span, typeof(PowerShellStrictRecord), method,
            PowerShellClrInvocationKind.StaticMethod, null, PowerShellClrReceiverBehavior.None,
            new PowerShellBoundExpression[] { record, new PowerShellBoundLiteralExpression(span, name, Scalar(typeof(string)), PowerShellValueState.Known) },
            new[] { record.Type.ClrType, typeof(string) }, Scalar(many ? type.MakeArrayType() : type));
    }

    private static PowerShellTypeFact Scalar(Type type) => new(type, PowerShellTypeFactProvenance.Literal, "A closed record field.");
}
