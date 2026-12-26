#nullable enable
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace PowerForge.Generated.Dynamic;

internal static partial class Ps
{
    private static readonly Regex Written = new(@"^(?<sign>[+-]?)(?:0x(?<hex>[0-9a-f]+)|0b(?<bits>[01]+)|(?<whole>\d[\d,]*)|(?<real>(?:\d[\d,]*\.\d*|\.\d+|\d[\d,]*(?=e))(?:e[+-]?\d+)?))(?<kind>ul|us|uy|[ulsydn])?(?<unit>[kmgtp]b)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Reads text as PowerShell reads a number in a script, with 0x, a type suffix and units such as 1.5kb. Null when it is not a number.</summary>
    private static object? Scan(string text, bool unsigned = false)
    {
        if (Written.Match(text.Trim()) is not { Success: true } match) return null;
        string Part(string name) => match.Groups[name].Value.ToLowerInvariant();
        var (kind, factor) = (Part("kind"), Part("unit") is { Length: > 0 } unit ? BigInteger.Pow(1024, "kmgtp".IndexOf(unit[0]) + 1) : BigInteger.One);
        var negative = Part("sign") == "-";
        if (match.Groups["real"].Success)
        {
            var real = Part("real").Replace(",", "");
            if (kind == "d" && decimal.TryParse(real, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact)) return (negative ? -exact : exact) * (decimal)factor;
            var value = double.Parse(real, NumberStyles.Float, CultureInfo.InvariantCulture) * (double)factor;
            return Suffixed(kind, negative ? -value : value);
        }
        BigInteger whole;
        // Sixteen hexadecimal digits are a long, whatever they come to.
        var wide = kind.Length == 0 && factor.IsOne && (match.Groups["hex"].Length == 16 || match.Groups["bits"].Length == 64);
        if (match.Groups["hex"].Success)
        {
            var digits = Part("hex");
            // As many digits as the type has, with the highest bit set, are a negative number, unless the target has no sign.
            var full = kind switch { "y" => digits.Length == 2, "s" => digits.Length == 4, "l" => digits.Length == 16, "n" => false, _ => digits.Length is 8 or 16 };
            whole = BigInteger.Parse((unsigned || !full || kind.StartsWith('u') ? "0" : "") + digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        else if (match.Groups["bits"].Success)
        {
            var bits = Part("bits");
            whole = bits.Aggregate(BigInteger.Zero, static (value, bit) => value * 2 + (bit - '0'));
            if (!unsigned && !kind.StartsWith('u') && kind != "n" && bits.Length is 8 or 16 or 32 or 64 && bits[0] == '1') whole -= BigInteger.One << bits.Length;
        }
        else whole = BigInteger.Parse(Part("whole").Replace(",", ""), CultureInfo.InvariantCulture);
        whole *= negative ? -factor : factor;
        return Suffixed(wide && whole >= long.MinValue && whole <= long.MaxValue ? "l" : kind, whole);
    }

    /// <summary>A number as a script writes it, or null.</summary>
    internal static object? Literal(string text) => Scan(text);

    private static object? Suffixed(string kind, object value)
    {
        var whole = value is BigInteger given ? given : (BigInteger?)null;
        if (kind.Length == 0)
        {
            if (whole is not { } number) return value;
            return number >= int.MinValue && number <= int.MaxValue ? (int)number : number >= long.MinValue && number <= long.MaxValue ? (long)number
                : number >= (BigInteger)decimal.MinValue && number <= (BigInteger)decimal.MaxValue ? (decimal)number : (object)(double)number;
        }
        try
        {
            var exact = whole ?? new BigInteger(Math.Round((double)value));
            return kind switch
            {
                "l" => (long)exact, "s" => (short)exact, "y" => (sbyte)exact, "us" => (ushort)exact, "uy" => (byte)exact, "ul" => (ulong)exact,
                "u" => exact <= uint.MaxValue ? (object)(uint)exact : (ulong)exact, "n" => exact, _ => (decimal)exact
            };
        }
        catch (OverflowException) { return null; }
    }
}
