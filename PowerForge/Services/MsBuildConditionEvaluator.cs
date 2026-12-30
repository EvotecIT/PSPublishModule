using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Evaluates MSBuild conditions whose properties were already expanded. Anything the text alone can't prove is
/// reported as unknown, so callers never mistake a guess for MSBuild's own answer.
/// </summary>
internal static class MsBuildConditionEvaluator
{
    internal static bool TryEvaluateSimpleMsBuildBooleanExpression(string expression, out bool result)
    {
        expression = TrimOuterConditionParentheses(expression.Trim());
        if (TrySplitTopLevelCondition(expression, "or", out string[] orParts))
        {
            bool hasUnknown = false;
            foreach (string part in orParts)
            {
                if (!TryEvaluateSimpleMsBuildBooleanExpression(part, out bool partResult))
                {
                    hasUnknown = true;
                    continue;
                }

                if (partResult)
                {
                    result = true;
                    return true;
                }
            }

            result = false;
            return !hasUnknown;
        }

        if (TrySplitTopLevelCondition(expression, "and", out string[] andParts))
        {
            bool hasUnknown = false;
            foreach (string part in andParts)
            {
                if (!TryEvaluateSimpleMsBuildBooleanExpression(part, out bool partResult))
                {
                    hasUnknown = true;
                    continue;
                }

                if (!partResult)
                {
                    result = false;
                    return true;
                }
            }

            result = true;
            return !hasUnknown;
        }

        if (expression.StartsWith("!", StringComparison.Ordinal) &&
            TryEvaluateSimpleMsBuildBooleanExpression(expression.Substring(1), out bool negated))
        {
            result = !negated;
            return true;
        }

        if (bool.TryParse(expression, out result))
            return true;

        Match comparison = Regex.Match(
            expression,
            "^\\s*(['\\\"])(.*?)\\1\\s*(==|!=)\\s*(['\\\"])(.*?)\\4\\s*$",
            RegexOptions.CultureInvariant);
        if (!comparison.Success)
        {
            result = false;
            return false;
        }

        if (ContainsUnresolvedBuildExpression(comparison.Groups[2].Value) ||
            ContainsUnresolvedBuildExpression(comparison.Groups[5].Value))
        {
            result = false;
            return false;
        }

        string left = comparison.Groups[2].Value;
        string right = comparison.Groups[5].Value;
        bool equal = string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        // Identical finite operands stay equal under MSBuild's supported
        // conversions. Escapes can change expression syntax, and NaN is not
        // reflexive under numeric comparison, so keep those cases unknown.
        if (equal && left.IndexOf('%') < 0 &&
            !IsMsBuildNaNValue(left))
        {
            result = comparison.Groups[3].Value == "==";
            return true;
        }

        // MSBuild may compare numbers, boolean aliases, and escaped values by their
        // converted value. A string comparison could incorrectly prove a condition
        // false and hide a target or a file input. Keep those cases unknown until
        // the full MSBuild comparison semantics can be reproduced here.
        if (HasPotentialMsBuildComparisonConversion(left, right))
        {
            result = false;
            return false;
        }

        result = comparison.Groups[3].Value == "==" ? equal : !equal;
        return true;
    }

    private static bool HasPotentialMsBuildComparisonConversion(string left, string right)
    {
        if (left.IndexOf('%') >= 0 || right.IndexOf('%') >= 0)
            return true;

        bool leftNumeric = HasPotentialMsBuildNumericValue(left);
        bool rightNumeric = HasPotentialMsBuildNumericValue(right);
        bool leftBoolean = IsMsBuildBooleanValue(left);
        bool rightBoolean = IsMsBuildBooleanValue(right);
        if (leftNumeric && (rightNumeric || rightBoolean ||
                            right.Trim().Equals("current", StringComparison.OrdinalIgnoreCase)) ||
            rightNumeric && (leftBoolean ||
                             left.Trim().Equals("current", StringComparison.OrdinalIgnoreCase)))
            return true;

        // Canonical true/false spellings have the same equality result as strings.
        if (leftBoolean && rightBoolean &&
            (!bool.TryParse(left.Trim(), out _) || !bool.TryParse(right.Trim(), out _)))
            return true;

        return false;
    }

    private static bool HasPotentialMsBuildNumericValue(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0)
            return false;
        if (trimmed.Equals("nan", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("infinity", StringComparison.OrdinalIgnoreCase))
            return true;
        char first = trimmed[0];
        return char.IsDigit(first) || first == '+' || first == '-' || first == '.';
    }

    private static bool IsMsBuildNaNValue(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.StartsWith("+", StringComparison.Ordinal) ||
            trimmed.StartsWith("-", StringComparison.Ordinal))
            trimmed = trimmed.Substring(1);
        return trimmed.Equals("nan", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMsBuildBooleanValue(string value)
    {
        string trimmed = value.Trim();
        while (trimmed.StartsWith("!", StringComparison.Ordinal))
            trimmed = trimmed.Substring(1).TrimStart();
        return trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("on", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("off", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("no", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TrySplitTopLevelCondition(
        string expression,
        string conditionOperator,
        out string[] parts)
    {
        var results = new List<string>();
        int partStart = 0;
        int depth = 0;
        char quote = '\0';
        for (int index = 0; index < expression.Length; index++)
        {
            char character = expression[index];
            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                continue;
            }

            if (character == '\'' || character == '"')
            {
                quote = character;
                continue;
            }
            if (character == '(')
            {
                depth++;
                continue;
            }
            if (character == ')')
            {
                if (depth == 0)
                {
                    parts = Array.Empty<string>();
                    return false;
                }
                depth--;
                continue;
            }
            if (depth != 0 ||
                index + conditionOperator.Length > expression.Length ||
                !expression.Substring(index, conditionOperator.Length).Equals(
                    conditionOperator,
                    StringComparison.OrdinalIgnoreCase) ||
                !IsConditionOperatorBoundary(expression, index - 1) ||
                !IsConditionOperatorBoundary(expression, index + conditionOperator.Length))
            {
                continue;
            }

            results.Add(expression.Substring(partStart, index - partStart));
            index += conditionOperator.Length - 1;
            partStart = index + 1;
        }

        if (quote != '\0' || depth != 0 || results.Count == 0)
        {
            parts = Array.Empty<string>();
            return false;
        }

        results.Add(expression.Substring(partStart));
        parts = results.ToArray();
        return true;
    }

    private static bool IsConditionOperatorBoundary(string expression, int index)
        => index < 0 ||
           index >= expression.Length ||
           !(char.IsLetterOrDigit(expression[index]) || expression[index] == '_');

    internal static string TrimOuterConditionParentheses(string expression)
    {
        while (expression.Length >= 2 && expression[0] == '(' && expression[expression.Length - 1] == ')')
        {
            int depth = 0;
            char quote = '\0';
            bool wrapsEntireExpression = true;
            for (int index = 0; index < expression.Length; index++)
            {
                char character = expression[index];
                if (quote != '\0')
                {
                    if (character == quote)
                        quote = '\0';
                    continue;
                }

                if (character == '\'' || character == '"')
                {
                    quote = character;
                    continue;
                }
                if (character == '(')
                    depth++;
                else if (character == ')' && --depth == 0 && index != expression.Length - 1)
                {
                    wrapsEntireExpression = false;
                    break;
                }
            }

            if (!wrapsEntireExpression || depth != 0 || quote != '\0')
                break;
            expression = expression.Substring(1, expression.Length - 2).Trim();
        }

        return expression;
    }

    internal static bool ContainsUnresolvedBuildExpression(string value)
    {
        value = DecodeMsBuildEscapes(value);
        return value.IndexOf("$(", StringComparison.Ordinal) >= 0 ||
               value.IndexOf("@(", StringComparison.Ordinal) >= 0 ||
               value.IndexOf("%(", StringComparison.Ordinal) >= 0;
    }

    internal static string DecodeMsBuildEscapes(string value)
    {
        if (value.IndexOf('%') < 0)
            return value;
        var decoded = new System.Text.StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] == '%' && index + 2 < value.Length &&
                TryReadHex(value[index + 1], out int high) &&
                TryReadHex(value[index + 2], out int low))
            {
                decoded.Append((char)((high << 4) | low));
                index += 2;
            }
            else
            {
                decoded.Append(value[index]);
            }
        }
        return decoded.ToString();

        bool TryReadHex(char character, out int result)
        {
            if (character >= '0' && character <= '9')
            {
                result = character - '0';
                return true;
            }
            if (character >= 'a' && character <= 'f')
            {
                result = character - 'a' + 10;
                return true;
            }
            if (character >= 'A' && character <= 'F')
            {
                result = character - 'A' + 10;
                return true;
            }
            result = 0;
            return false;
        }
    }
}
