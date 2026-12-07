namespace PowerForge;

internal sealed partial class PowerShellBoundCSharpBackend
{
    private static string EmitNativeTypeConstraint(Type? type)
        => type is null ? "null" : "typeof(" + PowerShellCSharpSymbolRenderer.TypeName(type) + ")";

    private string EmitNativeMember(PowerShellLoweredNativeMemberExpression member)
        => member.NameExpression is null
            ? "__nativeFunction.ReadMember(" + EmitExpression(member.Receiver!) + ", " + PowerShellCSharpLiteral.QuoteString(member.Name!) + ")"
            : "__nativeFunction.ReadDynamicMember(" +
              (member.Receiver is null ? EmitNativeTypeConstraint(member.LiteralTargetType) : EmitExpression(member.Receiver)) + ", " +
              EmitExpression(member.NameExpression) + ", " + (member.IsStatic ? "true" : "false") + ")";

    private string EmitNativeIndex(PowerShellLoweredNativeIndexExpression index)
    {
        var receiver = EmitExpression(index.Receiver);
        var constraints = EmitNativeTypeConstraint(index.TargetConstraint) + ", " + EmitNativeTypeConstraint(index.IndexConstraint);
        if (index.Arguments.Count == 1)
            return $"__nativeFunction.ReadSingleIndex({receiver}, {EmitExpression(index.Arguments[0])}, {constraints})";
        var arguments = string.Join(", ", index.Arguments.Select(EmitExpression));
        return $"__nativeFunction.ReadIndex({receiver}, new object[] {{ {arguments} }}, {constraints})";
    }

    private string EmitNativeInvocation(PowerShellLoweredNativeInvocationExpression invocation)
    {
        if (invocation.AuthoredInvocation is { } authored)
            return $"__nativeFunction.InvokeAuthoredMember({QuotePortableSourcePath(authored.Path)}, " +
                   $"{_nativeSourceDocuments.Reference(authored.Document)}, {invocation.Span.StartOffset}, " +
                   $"{invocation.Span.EndOffset}, __statementErrors.NativePositionSink)";
        if (!invocation.IsStatic && invocation.Receiver is not null &&
            invocation.TargetConstraint is null && invocation.References.Count == 0 &&
            invocation.Arguments.Count <= 1 && invocation.ArgumentConstraints.All(static constraint => constraint is null))
        {
            var receiver = EmitExpression(invocation.Receiver);
            var name = PowerShellCSharpLiteral.QuoteString(invocation.Name);
            return invocation.Arguments.Count == 0
                ? $"__nativeFunction.InvokeMember({receiver}, {name})"
                : $"__nativeFunction.InvokeMember({receiver}, {name}, {EmitExpression(invocation.Arguments[0])})";
        }
        var arguments = "new object[] { " + string.Join(", ", invocation.Arguments.Select(EmitExpression)) + " }";
        var hasReferences = invocation.References.Count > 0;
        if (hasReferences)
        {
            var operands = _getTemporaryIdentifier("nativeReferenceOperands");
            var receiver = invocation.Receiver is null ? EmitNativeTypeConstraint(invocation.LiteralTargetType) : EmitExpression(invocation.Receiver);
            // Acquire the receiver before arguments, and let the native binder mutate real variable cells.
            // There is no synthetic value-copy writeback or second constraint application.
            return "__statementErrors.EvaluateNativeInvocation(() => new object[] { " + receiver + ", " + arguments + " }, " +
                operands + " => __nativeFunction.InvokeMember(" + operands + "[0], " + PowerShellCSharpLiteral.QuoteString(invocation.Name) +
                ", " + (invocation.IsStatic ? "true" : "false") + ", (object[])" + operands + "[1], " +
                EmitNativeTypeConstraint(invocation.TargetConstraint) + ", new global::System.Type[] { " +
                string.Join(", ", invocation.ArgumentConstraints.Select(EmitNativeTypeConstraint)) + " }))";
        }
        return "__nativeFunction.InvokeMember(" +
           (invocation.Receiver is null ? EmitNativeTypeConstraint(invocation.LiteralTargetType) : EmitExpression(invocation.Receiver)) +
           ", " + PowerShellCSharpLiteral.QuoteString(invocation.Name) + ", " + (invocation.IsStatic ? "true" : "false") +
           ", " + arguments + ", " +
           EmitNativeTypeConstraint(invocation.TargetConstraint) + ", new global::System.Type[] { " +
           string.Join(", ", invocation.ArgumentConstraints.Select(EmitNativeTypeConstraint)) + " })";
    }
}
