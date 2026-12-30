#nullable enable
using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace PowerForge.Generated.Dynamic;

internal static partial class Ps
{
    internal static object? Add(object? left, object? right)
    {
        if (left is int a && right is int b)
        {
            var sum = (long)a + b;
            return sum is >= int.MinValue and <= int.MaxValue ? Box((int)sum) : (double)sum;
        }
        if (left is double x && right is double y) return x + y;
        if (left is string text) return text + Worded(right);
        if (left is null or PsNothing) return N(right);
        if (left is char letter) return right is string or char ? letter + Str(right) : Arithmetic('+', left, right);
        if (left is IDictionary first)
        {
            if (right is not IDictionary second) throw new RuntimeException("A hash table can only be added to another hash table.");
            var merged = first is System.Collections.Specialized.OrderedDictionary ? (IDictionary)new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase) : new Hashtable(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in first) merged.Add(entry.Key, entry.Value);
            foreach (DictionaryEntry entry in second) merged.Add(entry.Key, entry.Value);
            return merged;
        }
        if (left is IEnumerable) return Array(left).Concat(right is null ? new object?[] { null } : Items(right)).ToArray();
        return Arithmetic('+', left, right);
    }

    internal static object? Subtract(object? left, object? right)
        => left is int a && right is int b && (long)a - b is >= int.MinValue and <= int.MaxValue and var value ? Box((int)value) : Arithmetic('-', left, right);

    internal static object? Multiply(object? left, object? right)
    {
        if (left is int a && right is int b)
        {
            var product = (long)a * b;
            return product is >= int.MinValue and <= int.MaxValue ? Box((int)product) : (double)product;
        }
        if (left is null) return null;
        if (left is string text) return string.Concat(Enumerable.Repeat(text, (int)Convert(right, typeof(int))));
        if (left is IList list) return Enumerable.Repeat(Array(list), (int)Convert(right, typeof(int))).SelectMany(static items => items).ToArray();
        return Arithmetic('*', left, right);
    }

    internal static object? Divide(object? left, object? right) => Arithmetic('/', left, right);
    internal static object? Remainder(object? left, object? right)
        => left is int a && right is int b && b > 0 ? Box(a % b) : Arithmetic('%', left, right);

    /// <summary>An enum value on the left stays one, also when the enum has no name for the result.</summary>
    private static object OfEnum(char operation, Enum left, object? right)
    {
        var type = left.GetType();
        static object Plain(Enum value) => System.Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
        if (right is string text && !IsNumber(Scan(text.Trim()))) right = Convert(text, type);
        if (right is Enum other) right = Plain(other);
        if (right is double or float or decimal) throw new RuntimeException($"Unable to cast object of type '{type}' to type '{right.GetType()}'.");
        var result = Arithmetic(operation, Plain(left), right);
        if (result is int || result is long or uint or ulong && Enum.GetUnderlyingType(type) is var under && (under == typeof(long) || under == typeof(uint) || under == typeof(ulong))) return Enum.ToObject(type, result);
        throw new RuntimeException($"Unable to cast object of type '{result?.GetType()}' to type '{type}'.");
    }

    private static object Arithmetic(char operation, object? left, object? right)
    {
        if (left is Enum named) return OfEnum(operation, named, right);
        if (left is DateTime date && operation is '+' or '-' && left is DateTime start)
        {
            if (operation == '-' && right is DateTime end) return start - end;
            if (right is TimeSpan span) return operation == '+' ? start + span : start - span;
        }
        if (left is TimeSpan one && right is TimeSpan two && operation is '+' or '-' && left is TimeSpan) return operation == '+' ? (TimeSpan)left + (TimeSpan)right! : (TimeSpan)left - (TimeSpan)right!;
        // Types such as DateTimeOffset and BigInteger bring their own operators.
        if ((HasOperators(left) ? left : HasOperators(right) ? right : null) is { } owner && Members.CountStatic(owner.GetType(), OperatorName(operation)) > 0)
        {
            // Text could convert to several of the types an operator accepts, so PowerShell refuses to choose.
            if ((left is string || right is string) && Members.CountStatic(owner.GetType(), OperatorName(operation)) > 1)
                throw new RuntimeException($"Multiple ambiguous overloads found for \"{OperatorName(operation)}\" and the argument count: \"2\".");
            return Members.CallStatic(owner.GetType(), OperatorName(operation), left, right)!;
        }
        var a = Number(left, operation, left, right);
        var b = Number(right, operation, left, right);
        if (a is decimal || b is decimal)
        {
            var x = System.Convert.ToDecimal(a, CultureInfo.InvariantCulture);
            var y = System.Convert.ToDecimal(b, CultureInfo.InvariantCulture);
            if (y == 0 && operation is '/' or '%' && y == 0) throw Zero();
            return operation switch { '+' => x + y, '-' => x - y, '*' => x * y, '/' => x / y, _ => x % y };
        }
        if (a is double or float || b is double or float) return Real(operation, ToReal(a), ToReal(b));
        if (a is ulong or uint || b is ulong or uint)
        {
            var (first, second) = (new BigInteger(System.Convert.ToDecimal(a, CultureInfo.InvariantCulture)), new BigInteger(System.Convert.ToDecimal(b, CultureInfo.InvariantCulture)));
            var wide = a is ulong || b is ulong;
            // A negative number next to one without a sign needs a type that holds both.
            if (wide && (first < 0 || second < 0)) return Arithmetic(operation, (decimal)first, (decimal)second);
            if (wide || first >= 0 && second >= 0 && a is not long && b is not long)
            {
                if (second == 0 && operation is '/' or '%' && second == 0) throw Zero();
                if (operation == '/' && first % second != 0) return ToReal(a) / ToReal(b);
                var result = operation switch { '+' => first + second, '-' => first - second, '*' => first * second, '/' => first / second, _ => first % second };
                return result < 0 || result > (wide ? ulong.MaxValue : uint.MaxValue) ? (double)result : wide ? (ulong)result : (object)(uint)result;
            }
        }
        var m = System.Convert.ToInt64(a, CultureInfo.InvariantCulture);
        var n = System.Convert.ToInt64(b, CultureInfo.InvariantCulture);
        if (operation is '/' or '%')
        {
            if (n == 0) throw Zero();
            if (n == -1) return operation == '%' ? Fit(0, a, b) : m == long.MinValue ? -(double)m : Fit(-m, a, b);
            if (operation == '/' && m % n != 0) return (double)m / n;
            return Fit(operation == '/' ? m / n : m % n, a, b);
        }
        try
        {
            return Fit(checked(operation switch { '+' => m + n, '-' => m - n, _ => m * n }), a, b);
        }
        catch (OverflowException)
        {
            return Real(operation, m, n);
        }
    }

    /// <summary>What ++ and -- do. Unlike + and -, they take only numbers, and nothing counts as zero.</summary>
    internal static object? Step(object? value, int by)
    {
        value = N(value);
        if (value is not null && !IsNumber(value) && value is not Enum) throw new RuntimeException($"The '{(by > 0 ? "++" : "--")}' operator works only on numbers. The operand is a '{value.GetType()}'.");
        if (value is Enum) return Enum.ToObject(value.GetType(), Step(System.Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture), by)!);
        return by > 0 ? Add(value, Box(1)) : Subtract(value, Box(1));
    }

    private static bool HasOperators(object? value) => value is not (null or PsNothing or string or bool or char or Enum) && !IsNumber(value);
    private static string OperatorName(char operation) => operation switch { '+' => "op_Addition", '-' => "op_Subtraction", '*' => "op_Multiply", '/' => "op_Division", _ => "op_Modulus" };

    private static object Fit(long value, object a, object b)
        => a is long || b is long || a is uint || b is uint ? value : value is >= int.MinValue and <= int.MaxValue ? Box((int)value) : (double)value;

    private static object Real(char operation, double x, double y)
        => operation switch { '+' => x + y, '-' => x - y, '*' => x * y, '/' => x / y, _ => x % y };

    private static double ToReal(object value) => System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
    private static RuntimeException Zero() => new("Attempted to divide by zero.", new DivideByZeroException());

    private static object Number(object? value, char operation, object? left, object? right)
    {
        if (value is null or PsNothing) return Box(0);
        if (IsNumber(value)) return value;
        if (value is bool flag) return Box(flag ? 1 : 0);
        if (value is char letter) return Box((int)letter);
        if (value is Enum) return Box((int)Convert(value, typeof(int)));
        if (value is string text)
        {
            var trimmed = text.Trim();
            if (trimmed.Length == 0) return Box(0);
            if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var small)) return small;
            return Scan(trimmed) ?? Convert(text, typeof(int));
        }
        throw new RuntimeException($"Method invocation failed because [{TypeName((left ?? right)!.GetType())}] does not contain a method named '{OperatorName(operation)}'.");
    }

    /// <summary>The entries of any dictionary. A cast doesn't do, because generic ones enumerate pairs of their own.</summary>
    internal static IEnumerable<DictionaryEntry> Pairs(IDictionary table) { foreach (DictionaryEntry entry in table) yield return entry; }

    internal static object? Negate(object? value) => value is double real ? -real : Subtract(Box(0), value);
    internal static object? Plus(object? value) => Add(Box(0), value);

    internal static object Range(object? left, object? right)
    {
        // A digit as text is a number, a digit as [char] is a letter.
        static char? Letter(object? value) => value is char letter ? letter : value is string { Length: 1 } text && !char.IsDigit(text[0]) ? text[0] : null;
        if (Letter(left) is { } from && Letter(right) is { } to)
            return Steps(from, to).Select(static value => (object?)(char)value).ToArray();
        static int End(object? value)
        {
            try { return (int)Convert(value, typeof(int)); }
            catch (RuntimeException error) when (value is string text) { throw new RuntimeException($"The input string '{text}' was not in a correct format.", error); }
        }
        return Steps(End(left), End(right)).Select(static value => (object?)Box(value)).ToArray();
    }

    internal static IEnumerable<int> Steps(int from, int to)
    {
        for (long value = from; from <= to ? value <= to : value >= to; value += from <= to ? 1 : -1) yield return (int)value;
    }

    // Comparisons

    /// <summary>Whether a value belongs to a clause of a switch statement. PowerShell compares the text of both, except when the clause is null.</summary>
    internal static bool Case(object? value, object? clause, bool sensitive)
    {
        if (value is int a && clause is int b) return a == b;
        value = N(value); clause = N(clause);
        if (clause is null) return value is null;
        return string.Equals(Worded(value), Worded(clause), sensitive ? StringComparison.InvariantCulture : StringComparison.InvariantCultureIgnoreCase);
    }

    internal static bool Same(object? left, object? right, bool sensitive = false)
    {
        if (left is int a && right is int b) return a == b;
        left = N(left); right = N(right);
        if (left is null || right is null) return left is null && right is null;
        if (left is string text) return string.Equals(text, Worded(right), sensitive ? StringComparison.InvariantCulture : StringComparison.InvariantCultureIgnoreCase);
        if (left is char letter && right is string or char) return string.Equals(letter.ToString(), Str(right), sensitive ? StringComparison.InvariantCulture : StringComparison.InvariantCultureIgnoreCase);
        if (left is bool flag) return flag == Truth(right);
        if (IsNumber(left)) return TryOther(right, left, out var number) && Order(left, number) == 0;
        if (left.Equals(right)) return true;
        if (left is IDictionary or PSCustomObject or PsScriptBlock) return false;
        try { return left.Equals(Convert(right, left.GetType())); }
        catch (RuntimeException) { return false; }
    }

    private static bool TryOther(object? value, object like, out object number)
    {
        number = 0;
        if (IsNumber(value)) { number = value!; return true; }
        if (value is bool or char or Enum) { number = Number(value, '+', value, value); return true; }
        if (value is System.Numerics.BigInteger)
        {
            try { number = Convert(value, like.GetType()); return true; }
            catch (RuntimeException) { return false; }
        }
        if (value is not string text) return false;
        if (text.Trim().Length == 0) { number = 0; return true; }
        try { number = like is int or long ? Number(text, '+', text, text) : Convert(text, like.GetType()); return true; }
        catch (RuntimeException) { return false; }
    }

    private static int Order(object a, object b)
        => a is double or float || b is double or float ? ToReal(a).CompareTo(ToReal(b))
            : System.Convert.ToDecimal(a, CultureInfo.InvariantCulture).CompareTo(System.Convert.ToDecimal(b, CultureInfo.InvariantCulture));

    /// <summary>NaN is not equal to anything, and neither smaller nor larger. Commands such as Sort-Object still give it a place.</summary>
    private static bool Unordered(object? left, object? right, bool numeric = true)
        => left is not int && (left is double.NaN or float.NaN || numeric && left is double or float && right is string text && text.Trim().Equals("NaN", StringComparison.OrdinalIgnoreCase)) || right is double.NaN or float.NaN && IsNumber(N(left));

    private static bool Equal(object? left, object? right, bool sensitive) => Same(left, right, sensitive) && !Unordered(left, right);

    /// <summary>Compares for an operator: -1, 0 or 1, or null when no order exists.</summary>
    private static int? Place(object? left, object? right, bool sensitive) => Compare(left, right, sensitive) is var order && right is not null && Unordered(left, right) ? null : order;

    internal static int Compare(object? left, object? right, bool sensitive = false)
    {
        if (left is int a && right is int b) return a.CompareTo(b);
        left = N(left); right = N(right);
        if (left is null) return right is null ? 0 : IsNumber(right) && Order(right, 0) < 0 ? 1 : -1;
        if (left is string text) return Text(text, Str(right), sensitive);
        if (right is null) return IsNumber(left) && Order(left, 0) < 0 ? -1 : 1;
        if (IsNumber(left))
        {
            if (TryOther(right, left, out var number)) return Order(left, number);
            throw new RuntimeException($"Could not compare \"{Str(left)}\" to \"{Str(right)}\". Error: \"Cannot convert value \"{Str(right)}\" to type \"{TypeName(left.GetType())}\".\"");
        }
        if (left is IComparable comparable) return comparable.CompareTo(Convert(right, left.GetType()));
        throw new RuntimeException($"Cannot compare \"{Str(left)}\" because it is not IComparable.");
    }

    private static int Text(string left, string right, bool sensitive)
        => CultureInfo.InvariantCulture.CompareInfo.Compare(left, right, sensitive ? CompareOptions.None : CompareOptions.IgnoreCase);

    private static bool IsList(object? value) => value is IEnumerable and not string and not IDictionary;

    /// <summary>A list on the left filters its items; anything else answers true or false.</summary>
    private static object Filter(object? left, Func<object?, bool> test)
        => IsList(left) ? Items(left).Where(test).ToArray() : Box(test(left));

    internal static bool EqTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Eq(left, right, sensitive)) : Equal(left, right, sensitive);
    internal static bool NeTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Ne(left, right, sensitive)) : !Equal(left, right, sensitive);
    internal static bool LtTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Lt(left, right, sensitive)) : Place(left, right, sensitive) < 0;
    internal static bool LeTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Le(left, right, sensitive)) : Place(left, right, sensitive) <= 0;
    internal static bool GtTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Gt(left, right, sensitive)) : Place(left, right, sensitive) > 0;
    internal static bool GeTrue(object? left, object? right, bool sensitive = false) => IsList(left) ? Truth(Ge(left, right, sensitive)) : Place(left, right, sensitive) >= 0;

    internal static object Eq(object? left, object? right, bool sensitive = false) => Filter(left, item => Equal(item, right, sensitive));
    internal static object Ne(object? left, object? right, bool sensitive = false) => Filter(left, item => !Equal(item, right, sensitive));
    internal static object Lt(object? left, object? right, bool sensitive = false) => Filter(left, item => Place(item, right, sensitive) < 0);
    internal static object Le(object? left, object? right, bool sensitive = false) => Filter(left, item => Place(item, right, sensitive) <= 0);
    internal static object Gt(object? left, object? right, bool sensitive = false) => Filter(left, item => Place(item, right, sensitive) > 0);
    internal static object Ge(object? left, object? right, bool sensitive = false) => Filter(left, item => Place(item, right, sensitive) >= 0);

    internal static object Like(object? left, object? right, bool sensitive, bool negate)
    {
        var pattern = Wildcard(Str(right), sensitive);
        // A list gives back the text of the items that were compared, not the items.
        return IsList(left) ? Items(left).Select(Str).Where(text => pattern.IsMatch(text) != negate).ToArray<object?>() : Box(pattern.IsMatch(Str(left)) != negate);
    }

    internal static Regex Wildcard(string pattern, bool sensitive = false)
    {
        var builder = new System.Text.StringBuilder("^");
        for (var index = 0; index < pattern.Length; index++)
        {
            var letter = pattern[index];
            if (letter == '`' && index + 1 < pattern.Length) builder.Append(Regex.Escape(pattern[++index].ToString()));
            else if (letter == '*') builder.Append(".*");
            else if (letter == '?') builder.Append('.');
            else if (letter == '[') index = Class(pattern, index, builder);
            else builder.Append(Regex.Escape(letter.ToString()));
        }
        return new Regex(builder.Append(@"\z").ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant | (sensitive ? RegexOptions.None : RegexOptions.IgnoreCase));
    }

    /// <summary>Translates [a-z] and returns the position of its end. Only ranges have a meaning inside, and a bracket that comes first is a letter.</summary>
    private static int Class(string pattern, int start, System.Text.StringBuilder builder)
    {
        RuntimeException Invalid() => new($"The specified wildcard character pattern is not valid: {pattern}");
        var letters = new List<(char Letter, bool Dash)>();
        var index = start + 1;
        for (; index < pattern.Length && (pattern[index] != ']' || letters.Count == 0); index++)
        {
            var escaped = pattern[index] == '`' && index + 1 < pattern.Length;
            if (escaped) index++;
            letters.Add((pattern[index], !escaped && pattern[index] == '-'));
        }
        if (index >= pattern.Length) throw Invalid();
        static string Code(char letter) => "\\u" + ((int)letter).ToString("X4", CultureInfo.InvariantCulture);
        builder.Append('[');
        for (var place = 0; place < letters.Count; place++)
        {
            builder.Append(Code(letters[place].Letter));
            if (place + 2 >= letters.Count || !letters[place + 1].Dash) continue;
            if (letters[place + 2].Letter < letters[place].Letter) throw Invalid();
            builder.Append('-').Append(Code(letters[place + 2].Letter));
            place += 2;
        }
        builder.Append(']');
        return index;
    }

    internal static Regex Pattern(object? value, bool sensitive)
    {
        if (value is Regex ready) return ready;
        try { return new Regex(Str(value), sensitive ? RegexOptions.None : RegexOptions.IgnoreCase); }
        catch (ArgumentException error) { throw new RuntimeException("parsing error: " + error.Message, error); }
    }

    internal static object Match(object? left, object? right, bool sensitive, bool negate, Cell matches)
    {
        var pattern = Pattern(right, sensitive);
        if (IsList(left)) return Filter(left, item => pattern.IsMatch(Str(item)) != negate);
        var match = pattern.Match(Worded(left));
        if (match.Success)
        {
            var groups = new Hashtable(StringComparer.OrdinalIgnoreCase);
            foreach (var name in pattern.GetGroupNames())
                if (match.Groups[name].Success) groups[int.TryParse(name, out var number) ? Box(number) : name] = match.Groups[name].Value;
            matches.Set(groups);
        }
        return Box(match.Success != negate);
    }

    internal static object Replace(object? left, object? right, bool sensitive)
    {
        var parts = right is IList ? Array(right) : new[] { right };
        var pattern = Pattern(parts.Length > 0 ? parts[0] : "", sensitive);
        string Apply(object? item) => parts.Length > 1 && parts[1] is PsScriptBlock block
            ? pattern.Replace(Str(item), match => Str(block.WithItem(match)))
            : pattern.Replace(Str(item), parts.Length > 1 ? Str(parts[1]) : "");
        return IsList(left) ? Items(left).Select(item => (object?)Apply(item)).ToArray() : Apply(left);
    }

    internal static object Split(object? left, object? right, bool sensitive)
    {
        var parts = right is IList ? Array(right) : new[] { right };
        var limit = parts.Length > 1 ? (int)Convert(parts[1], typeof(int)) : 0;
        var options = parts.Length > 2 ? Str(parts[2]) : "";
        if (options.Length != 0 && !options.Equals("SimpleMatch", StringComparison.OrdinalIgnoreCase)) throw RuntimeException.Unsupported($"The split option '{options}' is not supported in a compiled script.");
        var pattern = Pattern(options.Length == 0 ? parts[0] : Regex.Escape(Str(parts[0])), sensitive);
        // A negative limit counts the parts from the end.
        if (limit < 0) (pattern, limit) = (new Regex(pattern.ToString(), pattern.Options | RegexOptions.RightToLeft), -limit);
        return Items(left).SelectMany(item => limit > 0 ? pattern.Split(Str(item), limit) : pattern.Split(Str(item))).Cast<object?>().ToArray();
    }

    internal static object SplitWords(object? value)
        => Items(value).SelectMany(static item => Str(item).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Cast<object?>().ToArray();

    internal static object Join(object? left, object? right) => left is null ? "" : left is IFormattable or PSCustomObject ? Str(left) : string.Join(Str(right), Items(left).Select(static item => item is Type type ? Worded(type) : item is IFormattable number and not Enum ? Text(number, CultureInfo.CurrentCulture) : Element(item)));
    /// <summary>-in works out its left side first, although the list is on the right.</summary>
    internal static bool In(object? left, object? right, bool sensitive = false) => Contains(right, left, sensitive);
    internal static bool Contains(object? left, object? right, bool sensitive = false) => (left is null ? new object?[] { null } : Items(left)).Any(item => Equal(item, right, sensitive));

    internal static object Format(object? left, object? right)
    {
        try { return string.Format(CultureInfo.CurrentCulture, Str(left), right is IList ? Array(right)! : new[] { right }); }
        catch (FormatException error) { throw new RuntimeException("Error formatting a string: " + error.Message, error); }
    }

    internal static bool Is(object? value, object? type) => TypeNamed(type, "-is").IsInstanceOfType(N(value));

    /// <summary>The right side of -is and -as can also be the name of a type.</summary>
    private static Type TypeNamed(object? type, string sign) => type as Type ?? (N(type) is { } name ? (Type)Convert(name, typeof(Type)) : throw new RuntimeException($"The right operand of '{sign}' must be a type."));

    internal static object? As(object? value, object? type)
    {
        var target = TypeNamed(type, "-as");
        try { return Convert(value, target); }
        catch (RuntimeException) { return null; }
    }

    internal static object Bits(char operation, object? left, object? right)
    {
        if (left is Enum)
        {
            var type = left.GetType();
            if (operation is '<' or '>') throw new RuntimeException($"The binary operator {(operation == '<' ? "LeftShift" : "RightShift")} is not defined for the types '{type}' and 'System.Int32'.");
            var x = Mask(left);
            var y = Mask(right is string text && !long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? Convert(text, type) : right);
            return Enum.ToObject(type, operation switch { '&' => x & y, '|' => x | y, _ => x ^ y });
        }
        var a = Whole(left); var b = Whole(right);
        if (a is ulong or uint && operation is '<' or '>' && a is ulong or uint)
        {
            var places = (int)Convert(b, typeof(int));
            return a is ulong wide ? operation == '<' ? wide << places : wide >> places : operation == '<' ? (uint)a << places : (object)((uint)a >> places);
        }
        if (operation is not ('<' or '>') && (a is ulong || b is ulong || a is uint && b is uint or int || b is uint && a is int))
        {
            // A negative number takes part with its bits.
            static ulong Pattern(object value) => value switch { ulong wide => wide, uint single => single, int number => unchecked((ulong)number), _ => unchecked((ulong)(long)value) };
            var (x, y) = (Pattern(a), Pattern(b));
            var bits = operation switch { '&' => x & y, '|' => x | y, _ => x ^ y };
            return a is ulong || b is ulong ? bits : (object)unchecked((uint)bits);
        }
        if (operation is '<' or '>')
            return a is int number ? Box(operation == '<' ? number << (int)Convert(b, typeof(int)) : number >> (int)Convert(b, typeof(int)))
                : operation == '<' ? (long)a << (int)Convert(b, typeof(int)) : (long)a >> (int)Convert(b, typeof(int));
        if (a is int m && b is int n) return Box(operation switch { '&' => m & n, '|' => m | n, _ => m ^ n });
        var p = System.Convert.ToInt64(a, CultureInfo.InvariantCulture); var q = System.Convert.ToInt64(b, CultureInfo.InvariantCulture);
        return operation switch { '&' => p & q, '|' => p | q, _ => p ^ q };
    }

    /// <summary>The bits of an enum value or a number. A mask need not be a value that the enum knows.</summary>
    private static long Mask(object? value)
    {
        var number = value is Enum ? System.Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture) : Whole(value);
        return number is ulong wide ? unchecked((long)wide) : System.Convert.ToInt64(number, CultureInfo.InvariantCulture);
    }

    internal static object BitNot(object? value) => value is Enum ? Enum.ToObject(value.GetType(), ~Mask(value)) : Whole(value) switch { int number => Box(~number), ulong wide => ~wide, uint single => ~single, var other => ~(long)other };

    private static object Whole(object? value) => Number(value, '&', value, value) is var number && number is int or long or uint or ulong ? number
        : number is byte or short or sbyte or ushort ? (int)Convert(number, typeof(int)) : Convert(number, typeof(long));
}
