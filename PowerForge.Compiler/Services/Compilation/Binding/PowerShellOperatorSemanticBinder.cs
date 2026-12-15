using System.Management.Automation.Language;

namespace PowerForge;

/// <summary>Binds the conservative direct-CLR operator subset once, before lowering.</summary>
internal static partial class PowerShellOperatorSemanticBinder
{
    internal static PowerShellBoundExpression? BindBinary(
        ParsedSourceDocument document,
        BinaryExpressionAst syntax,
        SourceSpan span,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        string? targetFramework = null,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None)
    {
        var operation = syntax.Operator.ToString();
        if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) &&
            operation is "Ilike" or "Clike" or "Inotlike" or "Cnotlike" or
                "Match" or "Imatch" or "Cmatch" or "Notmatch" or "Inotmatch" or "Cnotmatch" or
                "Isplit" or "Csplit" or "Ireplace" or "Creplace" or "DotDot" or "As" or "Ias")
        {
            var nativeLeft = bindOperand(syntax.Left);
            var nativeRight = bindOperand(syntax.Right);
            var operatorSpan = operation == "DotDot"
                ? span
                : PowerShellSourceParser.GetSpan(document, syntax.ErrorPosition);
            return nativeLeft is null || nativeRight is null ? null : BindNativeBinary(span, operation, nativeLeft, nativeRight, capabilities,
                operatorSpan, PowerShellSourceParser.GetSourceLines(document, operatorSpan));
        }
        if (operation == "DotDot" && capabilities == PowerShellCompilationCapabilities.TypedExecutable &&
            IsLiteralInt32Range(syntax))
        {
            if (!IsRangeSequence(syntax))
            {
                diagnostics.Add(new PowerShellSemanticDiagnostic("PSB2703",
                    "A specialized range requires sequence consumption without observing the PowerShell Object[] container.", span));
                return null;
            }
            var start = bindOperand(syntax.Left);
            var end = bindOperand(syntax.Right);
            if (start is null || end is null) return null;
            return new PowerShellBoundClrInvocationExpression(span, typeof(Generated.Runtime.PowerShellStrictRange),
                nameof(Generated.Runtime.PowerShellStrictRange.Create), PowerShellClrInvocationKind.StaticMethod, null,
                PowerShellClrReceiverBehavior.None, new[] { start, end }, new[] { typeof(int), typeof(int) },
                new PowerShellTypeFact(typeof(int[]), PowerShellTypeFactProvenance.Inferred, "Closed Int32 range."));
        }
        if (operation is "Is" or "IsNot")
            return BindTypeTest(document, syntax, span, operation == "IsNot", bindOperand, diagnostics, targetFramework, capabilities);
        if (operation is "Match" or "Imatch" or "Cmatch" or "Notmatch" or "Inotmatch" or "Cnotmatch")
            return BindRegexMatch(syntax, span, operation, bindOperand, diagnostics);
        if (operation is "Replace" or "Ireplace" or "Creplace")
            return BindRegexReplace(syntax, span, operation, bindOperand, diagnostics);
        if (operation is "Ilike" or "Clike" or "Inotlike" or "Cnotlike")
            return BindWildcard(syntax, span, operation, bindOperand, diagnostics);
        if (operation is "Icontains" or "Ccontains" or "Inotcontains" or "Cnotcontains" or
            "Iin" or "Cin" or "Inotin" or "Cnotin")
            return BindMembership(syntax, span, operation, bindOperand, diagnostics, capabilities);
        if (operation is "Isplit" or "Csplit")
            return BindStringSplit(syntax, span, operation, bindOperand, diagnostics);
        if (operation == "Join")
            return BindStringJoin(document, syntax, span, bindOperand, diagnostics, capabilities);
        if (operation is "As" or "Ias")
        {
            diagnostics.Add(new PowerShellSemanticDiagnostic(
                PowerShellCompilationFeatureIds.ForOperator("as"),
                "Operator '-as' requires PowerShell language-conversion runtime semantics and is not supported by the typed compiler.",
                span));
            return null;
        }

        var left = bindOperand(syntax.Left);
        var right = bindOperand(syntax.Right);
        if (left is null || right is null) return null;
        var leftType = left.Type.ClrType;
        var rightType = right.Type.ClrType;
        if (operation == "QuestionQuestion" && capabilities == PowerShellCompilationCapabilities.TypedExecutable)
        {
            if (left is PowerShellBoundLiteralExpression { Value: null } &&
                PowerShellStableScalarTypePolicy.IsSupported(rightType))
                return right;
            if (leftType == typeof(string) && rightType == typeof(string) && right is PowerShellBoundLiteralExpression or PowerShellBoundVariableExpression)
                return new PowerShellBoundBinaryExpression(span, PowerShellBoundBinaryOperator.CoalesceString,
                    left, right, new PowerShellTypeFact(typeof(string), PowerShellTypeFactProvenance.Inferred,
                        "String null coalescing evaluates the fallback only for null."));
            diagnostics.Add(new PowerShellSemanticDiagnostic(PowerShellCompilationFeatureIds.ForOperator("questionquestion"),
                "Strict ?? requires two strings or a null literal and a stable scalar fallback.", span));
            return null;
        }
        if (operation == "Plus" && leftType == typeof(string) && left.ValueState == PowerShellValueState.Known &&
            rightType != typeof(void) && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            return Binary(span, PowerShellBoundBinaryOperator.NativeStringConcatenate, left, right, typeof(string));
        if (BindNativeBinary(span, operation, left, right, capabilities) is { } nativeBinary) return nativeBinary;
        if (operation == "Format")
            return PowerShellFormatSemanticBinder.Bind(span, left, right, capabilities, diagnostics);
        if (PowerShellNumericUnionPolicy.BindBinary(span, operation, left, right) is { } numericUnion)
            return numericUnion;

        if (operation == "Plus" && leftType.IsArray)
        {
            if (leftType.GetArrayRank() != 1 || rightType.IsArray && rightType.GetArrayRank() != 1)
                return Reject(diagnostics, span, "PSB2218", "Typed array concatenation supports one-dimensional arrays only.");
            if (rightType == typeof(void))
                return Reject(diagnostics, span, "PSB2219", "A void expression cannot participate in typed array concatenation.");
            var enumerateRight = rightType.IsArray ||
                                 (rightType != typeof(string) && typeof(System.Collections.IList).IsAssignableFrom(rightType));
            return new PowerShellBoundArrayConcatenationExpression(span, left, right, enumerateRight);
        }

        if (operation is "And" or "Or")
        {
            left = BindTruthiness(left, capabilities, diagnostics, span, "PSB2201", $"Operator '-{operation.ToLowerInvariant()}' requires Boolean operands on the typed compilation path.");
            right = BindTruthiness(right, capabilities, diagnostics, span, "PSB2201", $"Operator '-{operation.ToLowerInvariant()}' requires Boolean operands on the typed compilation path.");
            if (left is null || right is null) return null;
            return Binary(span, operation == "And" ? PowerShellBoundBinaryOperator.LogicalAnd : PowerShellBoundBinaryOperator.LogicalOr, left, right, typeof(bool));
        }

        if (operation is "Band" or "Bor" or "Bxor")
        {
            if (!PowerShellClrTypeSemantics.IsIntegral(leftType) || leftType != rightType)
                return Reject(diagnostics, span, "PSB2202", $"Operator '-{operation.ToLowerInvariant()}' requires integral operands of the same static type.");
            var bound = operation switch
            {
                "Band" => PowerShellBoundBinaryOperator.BitwiseAnd,
                "Bor" => PowerShellBoundBinaryOperator.BitwiseOr,
                _ => PowerShellBoundBinaryOperator.BitwiseExclusiveOr
            };
            return Binary(span, bound, left, right, PowerShellClrTypeSemantics.PromoteIntegral(leftType));
        }

        if (operation is "Shl" or "Shr")
        {
            if (!PowerShellClrTypeSemantics.IsIntegral(leftType) || !PowerShellClrTypeSemantics.IsIntegral(rightType))
                return Reject(diagnostics, span, "PSB2203", $"Operator '-{operation.ToLowerInvariant()}' requires integral operands.");
            return Binary(span, operation == "Shl" ? PowerShellBoundBinaryOperator.ShiftLeft : PowerShellBoundBinaryOperator.ShiftRight, left, right, PowerShellClrTypeSemantics.PromoteIntegral(leftType));
        }

        if (operation is "Plus" or "Minus" or "Multiply" or "Divide" or "Rem")
        {
            if (operation == "Plus" && leftType == typeof(string) && rightType == typeof(string))
                return Binary(span, PowerShellBoundBinaryOperator.Add, left, right, typeof(string));
            if (!PowerShellClrTypeSemantics.IsNumeric(leftType) || !PowerShellClrTypeSemantics.IsNumeric(rightType))
                return Reject(diagnostics, span, "PSB2204", $"Arithmetic operator '{syntax.Operator}' requires two numeric operands of known compatible types.");
            if ((leftType == typeof(decimal)) != (rightType == typeof(decimal)))
                return Reject(diagnostics, span, "PSB2205", "Mixed decimal and non-decimal arithmetic relies on PowerShell coercion and is not supported.");
            var preserveArithmeticErrors = capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors);
            if (leftType == typeof(decimal) && !preserveArithmeticErrors && PowerShellRuntimeExceptionCatchPolicy.Contains(syntax))
                return Reject(diagnostics, span, "PSB2216", "Decimal arithmetic inside a RuntimeException catch requires PowerShell arithmetic-error wrapping.");
            if (operation == "Rem" && PowerShellClrTypeSemantics.IsIntegral(leftType) && leftType == rightType)
            {
                if (!preserveArithmeticErrors && PowerShellRuntimeExceptionCatchPolicy.Contains(syntax))
                    return Reject(diagnostics, span, "PSB2216", "Integral remainder inside a RuntimeException catch requires PowerShell divide-by-zero error wrapping.");
                var integralType = PowerShellClrTypeSemantics.PromoteIntegral(leftType);
                return Binary(span, PowerShellBoundBinaryOperator.IntegralRemainder,
                    WidenArithmeticOperand(left, integralType), WidenArithmeticOperand(right, integralType), integralType, preserveArithmeticErrors);
            }
            if (operation == "Divide" && PowerShellClrTypeSemantics.IsIntegral(leftType) && PowerShellClrTypeSemantics.IsIntegral(rightType))
                return Reject(diagnostics, span, "PSB2206", "PowerShell integral division changes runtime result type based on the quotient and is not supported by one static CLR return type.");
            if (operation != "Divide" && PowerShellClrTypeSemantics.IsIntegral(leftType) && PowerShellClrTypeSemantics.IsIntegral(rightType))
            {
                if (PowerShellInt32RangePolicy.TryBindArithmetic(span, operation, left, right, out var boundedArithmetic))
                    return boundedArithmetic;
                if (PowerShellNumericUnionPolicy.BindBinary(span, operation, left, right, allowInt32Operands: true) is { } promotedArithmetic)
                    return promotedArithmetic;
                return Reject(diagnostics, span, "PSB2207", "Unconstrained integral arithmetic can promote on overflow in PowerShell; use an explicitly typed accumulator with compound assignment.");
            }
            // PowerShell evaluates floating arithmetic in Double, including two Single
            // operands. Widen before the operation so rounding cannot occur in Single.
            var resultType = leftType == typeof(decimal) ? typeof(decimal) : typeof(double);
            left = WidenArithmeticOperand(left, resultType);
            right = WidenArithmeticOperand(right, resultType);
            var bound = operation switch
            {
                "Plus" => PowerShellBoundBinaryOperator.Add,
                "Minus" => PowerShellBoundBinaryOperator.Subtract,
                "Multiply" => PowerShellBoundBinaryOperator.Multiply,
                "Divide" => PowerShellBoundBinaryOperator.Divide,
                _ => PowerShellBoundBinaryOperator.Remainder
            };
            return Binary(span, bound, left, right, resultType, preserveArithmeticErrors && resultType == typeof(decimal));
        }

        if (operation is "Ieq" or "Ceq" or "Ine" or "Cne" or "Ilt" or "Clt" or "Ile" or "Cle" or "Igt" or "Cgt" or "Ige" or "Cge")
        {
            var equality = operation is "Ieq" or "Ceq" or "Ine" or "Cne";
            var relational = operation is "Ilt" or "Clt" or "Ile" or "Cle" or "Igt" or "Cgt" or "Ige" or "Cge";
            if (!equality &&
                ((left.ValueState == PowerShellValueState.Null && Nullable.GetUnderlyingType(leftType) is null && PowerShellClrTypeSemantics.IsNonNullableValueType(rightType)) ||
                 (right.ValueState == PowerShellValueState.Null && Nullable.GetUnderlyingType(rightType) is null && PowerShellClrTypeSemantics.IsNonNullableValueType(leftType))))
                return Reject(diagnostics, span, "PSB2209", "Relational comparison of a non-nullable CLR value with $null requires PowerShell runtime semantics.");
            if (equality && (left.ValueState == PowerShellValueState.Null || right.ValueState == PowerShellValueState.Null))
            {
                var comparedValue = left.ValueState == PowerShellValueState.Null ? right : left;
                var comparedValueIsLeft = right.ValueState == PowerShellValueState.Null;
                if (!PowerShellNullComparisonSemanticPolicy.IsScalar(comparedValue.Type.ClrType, comparedValueIsLeft))
                    return Reject(diagnostics, span, "PSB2208", "PowerShell comparison can become element-wise when the left operand's runtime value is a collection; this statically typed left operand is not proven scalar.");
                return Binary(
                    span,
                    operation is "Ieq" or "Ceq" ? PowerShellBoundBinaryOperator.NullEqual : PowerShellBoundBinaryOperator.NullNotEqual,
                    left,
                    right,
                    typeof(bool));
            }
            if (leftType.IsArray || rightType.IsArray)
                return Reject(diagnostics, span, "PSB2208", "PowerShell array comparison is element-wise and is not supported by the scalar typed compiler.");
            if (equality && leftType.IsEnum && rightType == typeof(string))
            {
                var hostedOperation = operation switch
                {
                    "Ieq" => PowerShellBoundBinaryOperator.PowerShellEqualIgnoreCase,
                    "Ine" => PowerShellBoundBinaryOperator.PowerShellNotEqualIgnoreCase,
                    "Ceq" => PowerShellBoundBinaryOperator.PowerShellEqualCaseSensitive,
                    _ => PowerShellBoundBinaryOperator.PowerShellNotEqualCaseSensitive
                };
                return Binary(
                    span,
                    hostedOperation,
                    left,
                    right,
                    typeof(bool));
            }
            // Double represents every value of these integral types exactly. PowerShell
            // compares this mixed numeric pair in Double in either operand order.
            if (leftType == typeof(double) && IsExactlyRepresentableDoubleIntegral(rightType) ||
                rightType == typeof(double) && IsExactlyRepresentableDoubleIntegral(leftType))
            {
                left = WidenArithmeticOperand(left, typeof(double));
                right = WidenArithmeticOperand(right, typeof(double));
                leftType = rightType = typeof(double);
            }
            var liftedEquality = equality && IsNullableUnderlyingPair(leftType, rightType);
            var leftNumericType = Nullable.GetUnderlyingType(leftType) ?? leftType;
            if (leftType != rightType &&
                PowerShellClrTypeSemantics.IsIntegral(leftNumericType) &&
                PowerShellClrTypeSemantics.IsIntegral(rightType) &&
                PowerShellClrTypeSemantics.CanAssign(leftNumericType, rightType))
            {
                right = new PowerShellBoundConversionExpression(
                    right.Span,
                    new PowerShellTypeFact(
                        leftType,
                        PowerShellTypeFactProvenance.Inferred,
                        "PowerShell comparison converts the right integral operand to the left operand's static integral type using one exact CLR-safe widening conversion, lifted when the left operand is nullable."),
                    right);
                rightType = leftType;
            }
            var nullableRelational = relational &&
                                     (Nullable.GetUnderlyingType(leftType) is not null || Nullable.GetUnderlyingType(rightType) is not null);
            if (nullableRelational && !TryNormalizeNullableRelationalOperands(ref left, ref right, ref leftType, ref rightType))
                return Reject(diagnostics, span, "PSB2217", "Nullable relational comparison requires one exact integral or decimal underlying type and PowerShell's sign-sensitive null ordering; floating-point, narrowing, nullable-right widening, and dynamic coercion remain unsupported.");
            if (leftType != rightType && !liftedEquality && !nullableRelational && left.ValueState != PowerShellValueState.Null && right.ValueState != PowerShellValueState.Null)
                return Reject(diagnostics, span, "PSB2210", "Comparison operands must have the same static CLR type on the conservative compilation path.");
            var equalityType = Nullable.GetUnderlyingType(leftType) is { } nullableLeftType &&
                               (PowerShellClrTypeSemantics.IsIntegral(nullableLeftType) || nullableLeftType == typeof(decimal))
                ? nullableLeftType
                : leftType;
            if (equality && leftType == rightType && leftType != typeof(string) &&
                left.ValueState != PowerShellValueState.Null && right.ValueState != PowerShellValueState.Null &&
                !PowerShellCSharpOperatorPolicy.SupportsEquality(equalityType))
                return Reject(diagnostics, span, "PSB2216", $"Equality comparison for CLR type '{leftType.FullName}' has no supported static CLR equality operator.");
            if (relational && leftType == typeof(string) && rightType == typeof(string))
                return Reject(diagnostics, span, "PSB2211", "PowerShell string relational comparison uses culture-aware runtime semantics and is not supported by the typed compiler.");
            var leftRelationalType = Nullable.GetUnderlyingType(leftType) ?? leftType;
            var rightRelationalType = Nullable.GetUnderlyingType(rightType) ?? rightType;
            if (relational &&
                !(capabilities == PowerShellCompilationCapabilities.TypedExecutable && leftType == typeof(DateTime) && rightType == typeof(DateTime)) &&
                !(PowerShellClrTypeSemantics.IsNumeric(leftRelationalType) && PowerShellClrTypeSemantics.IsNumeric(rightRelationalType)) &&
                !(leftRelationalType == typeof(char) && rightRelationalType == typeof(char)))
                return Reject(diagnostics, span, "PSB2212", $"Relational comparison for CLR type '{leftType.FullName}' is not supported by the conservative compiler.");
            var bound = operation switch
            {
                "Ieq" when leftType == typeof(string) => PowerShellBoundBinaryOperator.EqualIgnoreCase,
                "Ine" when leftType == typeof(string) => PowerShellBoundBinaryOperator.NotEqualIgnoreCase,
                "Ceq" when leftType == typeof(string) => PowerShellBoundBinaryOperator.EqualCaseSensitive,
                "Cne" when leftType == typeof(string) => PowerShellBoundBinaryOperator.NotEqualCaseSensitive,
                "Ieq" or "Ceq" => PowerShellBoundBinaryOperator.Equal,
                "Ine" or "Cne" => PowerShellBoundBinaryOperator.NotEqual,
                "Ilt" or "Clt" when nullableRelational => PowerShellBoundBinaryOperator.NullOrderedLessThan,
                "Ile" or "Cle" when nullableRelational => PowerShellBoundBinaryOperator.NullOrderedLessThanOrEqual,
                "Igt" or "Cgt" when nullableRelational => PowerShellBoundBinaryOperator.NullOrderedGreaterThan,
                "Ige" or "Cge" when nullableRelational => PowerShellBoundBinaryOperator.NullOrderedGreaterThanOrEqual,
                "Ilt" or "Clt" => PowerShellBoundBinaryOperator.LessThan,
                "Ile" or "Cle" => PowerShellBoundBinaryOperator.LessThanOrEqual,
                "Igt" or "Cgt" => PowerShellBoundBinaryOperator.GreaterThan,
                _ => PowerShellBoundBinaryOperator.GreaterThanOrEqual
            };
            return Binary(span, bound, left, right, typeof(bool));
        }

        var featureName = operation.StartsWith("I", StringComparison.Ordinal) && operation.Length > 1
            ? operation.Substring(1)
            : operation;
        diagnostics.Add(new PowerShellSemanticDiagnostic(
            PowerShellCompilationFeatureIds.ForOperator(featureName),
            $"Operator '-{featureName.ToLowerInvariant()}' has no typed semantic binder for this target.",
            span));
        return null;
    }

    private static bool IsNullableUnderlyingPair(Type left, Type right)
        => Nullable.GetUnderlyingType(left) == right || Nullable.GetUnderlyingType(right) == left;

    private static bool TryNormalizeNullableRelationalOperands(
        ref PowerShellBoundExpression left,
        ref PowerShellBoundExpression right,
        ref Type leftType,
        ref Type rightType)
    {
        var leftUnderlying = Nullable.GetUnderlyingType(leftType);
        var rightUnderlying = Nullable.GetUnderlyingType(rightType);
        var underlyingType = leftUnderlying ?? rightUnderlying;
        if (underlyingType is null ||
            (!PowerShellClrTypeSemantics.IsIntegral(underlyingType) && underlyingType != typeof(decimal)) ||
            (leftUnderlying ?? leftType) != underlyingType ||
            (rightUnderlying ?? rightType) != underlyingType)
            return false;

        var nullableType = typeof(Nullable<>).MakeGenericType(underlyingType);
        if (leftType != nullableType)
        {
            left = LiftNullableRelationalOperand(left, nullableType);
            leftType = nullableType;
        }
        if (rightType != nullableType)
        {
            right = LiftNullableRelationalOperand(right, nullableType);
            rightType = nullableType;
        }
        return true;
    }

    private static PowerShellBoundExpression LiftNullableRelationalOperand(PowerShellBoundExpression operand, Type nullableType)
        => new PowerShellBoundConversionExpression(
            operand.Span,
            new PowerShellTypeFact(
                nullableType,
                PowerShellTypeFactProvenance.Inferred,
                "PowerShell nullable ordering lifts the exact non-nullable operand without changing its value."),
            operand);

    private static PowerShellBoundExpression? BindTypeTest(
        ParsedSourceDocument document,
        BinaryExpressionAst syntax,
        SourceSpan span,
        bool negate,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        string? targetFramework,
        PowerShellCompilationCapability capabilities)
    {
        if (syntax.Right is not TypeExpressionAst typeExpression ||
            typeExpression.TypeName.GetReflectionType() is not { } targetType ||
            !PowerShellCompilationParameterTypePolicy.CanUseInMethod(targetType, targetFramework, capabilities))
        {
            if (!capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
                return Reject(diagnostics, span, "PSB2220", "The right operand of '-is' or '-isnot' must be one statically resolvable CLR type on the target surface.");
            var value = bindOperand(syntax.Left);
            if (value is null) return null;
            var target = syntax.Right is TypeExpressionAst ? null : bindOperand(syntax.Right);
            if (syntax.Right is not TypeExpressionAst && target is null) return null;
            return new PowerShellBoundNativeTypeTestExpression(span, value, target,
                (syntax.Right as TypeExpressionAst)?.TypeName.FullName,
                PowerShellSourceParser.GetSpan(document, syntax.Right.Extent), negate);
        }
        var operand = bindOperand(syntax.Left);
        return operand is null ? null : new PowerShellBoundTypeTestExpression(span, operand, targetType, negate, capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors));
    }

    private static PowerShellBoundExpression? BindRegexMatch(
        BinaryExpressionAst syntax,
        SourceSpan span,
        string operation,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        if (PowerShellAutomaticVariableObservationPolicy.Observes(syntax, "Matches"))
            return Reject(diagnostics, span, "PSB2221", "Regex matching whose $Matches automatic-variable state is observed requires PowerShell runtime semantics.");
        var input = bindOperand(syntax.Left);
        var pattern = bindOperand(syntax.Right);
        if (input is null || pattern is null) return null;
        if (input.Type.ClrType != typeof(string) || pattern.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2222", $"Operator '-{operation.ToLowerInvariant()}' requires scalar String operands.");
        return new PowerShellBoundRegexExpression(
            span,
            operation.Contains("not", StringComparison.OrdinalIgnoreCase) ? PowerShellBoundRegexOperation.NotMatch : PowerShellBoundRegexOperation.Match,
            input,
            pattern,
            null,
            !operation.StartsWith("C", StringComparison.Ordinal));
    }

    private static PowerShellBoundExpression? BindRegexReplace(
        BinaryExpressionAst syntax,
        SourceSpan span,
        string operation,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var input = bindOperand(syntax.Left);
        if (input is null) return null;
        if (input.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2223", $"Operator '-{operation.ToLowerInvariant()}' requires a scalar String input.");

        PowerShellBoundExpression? pattern;
        PowerShellBoundExpression? replacement;
        if (syntax.Right is ArrayLiteralAst { Elements.Count: 2 } arguments)
        {
            pattern = bindOperand(arguments.Elements[0]);
            replacement = bindOperand(arguments.Elements[1]);
        }
        else
        {
            pattern = bindOperand(syntax.Right);
            replacement = new PowerShellBoundLiteralExpression(span, string.Empty, new PowerShellTypeFact(typeof(string), PowerShellTypeFactProvenance.Literal, "Omitted regex replacement binds to the empty string."), PowerShellValueState.Known);
        }
        if (pattern is null || replacement is null) return null;
        if (pattern.Type.ClrType != typeof(string) || replacement.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2224", $"Operator '-{operation.ToLowerInvariant()}' requires a String pattern and optional String replacement.");
        return new PowerShellBoundRegexExpression(
            span,
            PowerShellBoundRegexOperation.Replace,
            input,
            pattern,
            replacement,
            !operation.StartsWith("C", StringComparison.Ordinal));
    }

    private static PowerShellBoundExpression? BindWildcard(
        BinaryExpressionAst syntax,
        SourceSpan span,
        string operation,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var input = bindOperand(syntax.Left);
        var pattern = bindOperand(syntax.Right);
        if (input is null || pattern is null) return null;
        if (input.Type.ClrType != typeof(string) || pattern.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2225", $"Operator '-{operation.ToLowerInvariant()}' requires scalar String operands.");
        return new PowerShellBoundWildcardExpression(
            span,
            input,
            pattern,
            ignoreCase: operation.StartsWith("I", StringComparison.Ordinal),
            negate: operation.Contains("not", StringComparison.OrdinalIgnoreCase));
    }

    private static PowerShellBoundExpression? BindMembership(
        BinaryExpressionAst syntax,
        SourceSpan span,
        string operation,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellCompilationCapability capabilities)
    {
        var collectionOnRight = operation.EndsWith("in", StringComparison.OrdinalIgnoreCase);
        var collection = bindOperand(collectionOnRight ? syntax.Right : syntax.Left);
        var candidate = bindOperand(collectionOnRight ? syntax.Left : syntax.Right);
        if (collection is null || candidate is null) return null;
        var left = collectionOnRight ? candidate : collection;
        var right = collectionOnRight ? collection : candidate;
        if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            return new PowerShellBoundMembershipExpression(span, left, right, typeof(object), collectionOnRight,
                operation.StartsWith("I", StringComparison.Ordinal), operation.Contains("not", StringComparison.OrdinalIgnoreCase),
                usesNativeInvocation: true);
        if (capabilities.HasFlag(PowerShellCompilationCapability.PowerShellStatementErrors))
            return new PowerShellBoundMembershipExpression(span, left, right, typeof(object), collectionOnRight,
                operation.StartsWith("I", StringComparison.Ordinal), operation.Contains("not", StringComparison.OrdinalIgnoreCase),
                usesCommandHostInvocation: true);
        var collectionType = collection.Type.ClrType;
        if (!collectionType.IsArray || collectionType.GetArrayRank() != 1)
            return Reject(diagnostics, span, "PSB2226", $"Operator '-{operation.ToLowerInvariant()}' requires a statically typed one-dimensional array on its collection side.");
        var elementType = collectionType.GetElementType()!;
        if (candidate.Type.ClrType != elementType && !PowerShellClrTypeSemantics.CanAssign(elementType, candidate.Type.ClrType))
            return Reject(diagnostics, span, "PSB2227", $"Operator '-{operation.ToLowerInvariant()}' requires a candidate assignable to array element type '{elementType.FullName}'.");
        return new PowerShellBoundMembershipExpression(
            span,
            left,
            right,
            elementType,
            collectionOnRight,
            ignoreCase: operation.StartsWith("I", StringComparison.Ordinal),
            negate: operation.Contains("not", StringComparison.OrdinalIgnoreCase));
    }

    private static PowerShellBoundExpression? BindStringSplit(
        BinaryExpressionAst syntax,
        SourceSpan span,
        string operation,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics)
    {
        var input = bindOperand(syntax.Left);
        var pattern = bindOperand(syntax.Right);
        if (input is null || pattern is null) return null;
        if (input.Type.ClrType != typeof(string) || pattern.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2228", $"Operator '-{operation.ToLowerInvariant()}' requires scalar String operands.");
        return new PowerShellBoundStringSplitExpression(span, input, pattern, operation == "Isplit");
    }

    // PowerShell stores range values in Object[]. The generated Int32[] is
    // interchangeable only when the caller observes individual elements.
    private static bool IsRangeSequence(BinaryExpressionAst range)
    {
        static bool Consumed(Ast node) =>
            node.Parent is CommandExpressionAst { Parent: PipelineAst pipeline } &&
            pipeline.Parent is NamedBlockAst or StatementBlockAst or ForEachStatementAst;

        if (Consumed(range) || range.Parent is IndexExpressionAst index && ReferenceEquals(index.Index, range))
            return true;
        if (range.Parent is not CommandExpressionAst { Parent: AssignmentStatementAst
                { Operator: TokenKind.Equals, Left: VariableExpressionAst variable, Parent: NamedBlockAst block } } ||
            !variable.VariablePath.IsUnqualified || block.Parent is not ScriptBlockAst body) return false;
        // All named blocks of a function share one invocation scope.
        return body.FindAll(node => node is VariableExpressionAst other && !ReferenceEquals(other, variable) &&
            other.VariablePath.UserPath.Split(':').Last().Equals(variable.VariablePath.UserPath, StringComparison.OrdinalIgnoreCase),
            searchNestedScriptBlocks: true).All(Consumed);
    }

    internal static bool IsLiteralInt32Range(Ast? expression) =>
        expression is BinaryExpressionAst { Operator: TokenKind.DotDot,
            Left: ConstantExpressionAst { Value: int first }, Right: ConstantExpressionAst { Value: int last } } &&
        Math.Abs((long)last - first) < int.MaxValue;

    private static PowerShellBoundExpression? BindStringJoin(
        ParsedSourceDocument document,
        BinaryExpressionAst syntax,
        SourceSpan span,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellCompilationCapability capabilities)
    {
        var values = bindOperand(syntax.Left);
        var separator = bindOperand(syntax.Right);
        if (values is null || separator is null) return null;
        if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            return new PowerShellBoundStringJoinExpression(span, values, separator, document.Path,
                PowerShellSourceParser.GetSourceLines(document, span));
        if (values.Type.ClrType != typeof(string[]) || separator.Type.ClrType != typeof(string))
            return Reject(diagnostics, span, "PSB2229", "Operator '-join' requires a String array and scalar String separator.");
        return new PowerShellBoundStringJoinExpression(span, values, separator);
    }

    internal static PowerShellBoundExpression? BindUnary(
        ParsedSourceDocument document,
        UnaryExpressionAst syntax,
        SourceSpan span,
        Func<Ast, PowerShellBoundExpression?> bindOperand,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        PowerShellCompilationCapability capabilities = PowerShellCompilationCapability.None)
    {
        var operation = syntax.TokenKind.ToString();
        if (operation is "PlusPlus" or "MinusMinus" or "PostfixPlusPlus" or "PostfixMinusMinus") return null;
        var operand = bindOperand(syntax.Child);
        if (operand is null) return null;
        var type = operand.Type.ClrType;
        if (capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding) && operation is "Plus" or "Minus" or "Bnot")
            return Unary(span, operation switch {
                "Plus" => PowerShellBoundUnaryOperator.NativeIdentity,
                "Minus" => PowerShellBoundUnaryOperator.NativeNegate,
                _ => PowerShellBoundUnaryOperator.NativeBitwiseNot
            }, operand, typeof(object));
        if (operation == "Join" && capabilities.HasFlag(PowerShellCompilationCapability.NativeFunctionBinding))
            return new PowerShellBoundStringJoinExpression(span, operand,
                new PowerShellBoundLiteralExpression(span, string.Empty,
                    new PowerShellTypeFact(typeof(string), PowerShellTypeFactProvenance.Literal, "Unary join has no separator operand."),
                    PowerShellValueState.Known), document.Path, PowerShellSourceParser.GetSourceLines(document, span), isUnary: true);
        if (operation is "Not" or "Exclaim")
        {
            operand = BindTruthiness(operand, capabilities, diagnostics, span, "PSB2213", "Typed logical negation requires a Boolean operand.");
            if (operand is null) return null;
            return Unary(span, PowerShellBoundUnaryOperator.LogicalNot, operand, typeof(bool));
        }
        if (operation == "Bnot")
        {
            if (!PowerShellClrTypeSemantics.IsIntegral(type)) return Reject(diagnostics, span, "PSB2214", "Typed bitwise negation requires an integral operand.");
            return Unary(span, PowerShellBoundUnaryOperator.BitwiseNot, operand, PowerShellClrTypeSemantics.PromoteIntegral(type));
        }
        if (operation is "Plus" or "Minus")
        {
            if (!PowerShellClrTypeSemantics.IsNumeric(type) || PowerShellClrTypeSemantics.IsIntegral(type)) return null;
            if (type == typeof(float))
            {
                type = typeof(double);
                operand = WidenArithmeticOperand(operand, type);
            }
            if (type == typeof(double))
            {
                var zero = new PowerShellBoundLiteralExpression(span, 0d,
                    new PowerShellTypeFact(typeof(double), PowerShellTypeFactProvenance.Literal, "PowerShell unary floating arithmetic starts with zero."),
                    PowerShellValueState.Known);
                return Binary(span, operation == "Plus" ? PowerShellBoundBinaryOperator.Add : PowerShellBoundBinaryOperator.Subtract,
                    zero, operand, type);
            }
            return Unary(span, operation == "Plus" ? PowerShellBoundUnaryOperator.Identity : PowerShellBoundUnaryOperator.Negate, operand, type);
        }
        return null;
    }

    private static PowerShellBoundExpression Binary(
        SourceSpan span,
        PowerShellBoundBinaryOperator operation,
        PowerShellBoundExpression left,
        PowerShellBoundExpression right,
        Type type,
        bool preserveStatementErrors = false)
        => new PowerShellBoundBinaryExpression(
            span,
            operation,
            left,
            right,
            Fact(
                type,
                PowerShellBoundBinaryExpression.RequiresPowerShellLanguageRuntime(operation)
                    ? $"Operator '{operation}' selects the public PowerShell language-operator runtime."
                    : $"Operator '{operation}' selects a direct CLR operation."), preserveStatementErrors);

    private static PowerShellBoundExpression Unary(SourceSpan span, PowerShellBoundUnaryOperator operation, PowerShellBoundExpression operand, Type type)
        => new PowerShellBoundUnaryExpression(span, operation, operand, Fact(type, $"Operator '{operation}' selects a direct CLR operation."));

    private static PowerShellTypeFact Fact(Type type, string explanation)
        => new(type, PowerShellTypeFactProvenance.Inferred, explanation);

    internal static PowerShellBoundExpression? BindClosedTruth(PowerShellBoundExpression operand)
    {
        var result = Fact(typeof(bool), "Closed PowerShell scalar or array truth conversion.");
        if (operand is PowerShellBoundLiteralExpression { Value: null })
            return new PowerShellBoundLiteralExpression(operand.Span, false, result, PowerShellValueState.Known);
        var type = operand.Type.ClrType;
        if (type.IsArray && type.GetArrayRank() == 1) type = type.GetElementType()!;
        if (type != typeof(string) && type != typeof(bool) && type != typeof(double) &&
            type != typeof(float) && type != typeof(decimal) && type != typeof(sbyte) && type != typeof(byte) &&
            type != typeof(short) && type != typeof(ushort) && type != typeof(int) && type != typeof(uint) &&
            type != typeof(long) && type != typeof(ulong)) return null;
        return new PowerShellBoundClrInvocationExpression(operand.Span, typeof(Generated.Runtime.PowerShellStrictTruth),
            nameof(Generated.Runtime.PowerShellStrictTruth.IsTrue), PowerShellClrInvocationKind.StaticMethod,
            null, PowerShellClrReceiverBehavior.None, new[] { operand }, new[] { typeof(object) }, result);
    }

    private static PowerShellBoundExpression? BindTruthiness(
        PowerShellBoundExpression expression,
        PowerShellCompilationCapability capabilities,
        ICollection<PowerShellSemanticDiagnostic> diagnostics,
        SourceSpan span,
        string code,
        string message)
    {
        if (expression.Type.ClrType == typeof(bool)) return expression;
        if (!capabilities.HasFlag(PowerShellCompilationCapability.PowerShellLanguageConversions))
            return BindClosedTruth(expression) ?? Reject(diagnostics, span, code, message);
        return new PowerShellBoundConversionExpression(
            expression.Span,
            new PowerShellTypeFact(typeof(bool), PowerShellTypeFactProvenance.Inferred, "PowerShell-hosted truthiness selects one Boolean result."),
            expression,
            usePowerShellTruthiness: true);
    }

    private static bool IsExactlyRepresentableDoubleIntegral(Type type)
        => type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) ||
           type == typeof(ushort) || type == typeof(int) || type == typeof(uint);

    private static PowerShellBoundExpression WidenArithmeticOperand(PowerShellBoundExpression operand, Type type)
        => operand.Type.ClrType == type ? operand : new PowerShellBoundConversionExpression(
            operand.Span,
            Fact(type, "PowerShell arithmetic selects this exact CLR operand representation before evaluation."),
            operand);

    private static PowerShellBoundExpression? Reject(ICollection<PowerShellSemanticDiagnostic> diagnostics, SourceSpan span, string code, string message)
    {
        diagnostics.Add(new PowerShellSemanticDiagnostic(code, message, span));
        return null;
    }
}
