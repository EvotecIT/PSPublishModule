#nullable enable
using System.Buffers;
using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerForge.Generated.Dynamic;

/// <summary>ConvertFrom-Json and ConvertTo-Json, without reflection-based serialization.</summary>
internal static class Json
{
    // PowerShell turns only complete ISO timestamps into dates.
    private static readonly Regex Timestamp = new(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?(Z|[+-]\d\d:?\d\d)?$", RegexOptions.CultureInvariant);
    private static readonly Regex OldTimestamp = new(@"^/Date\((-?\d+)\)/$", RegexOptions.CultureInvariant);

    internal static object? Read(string text, bool asTable, int depth)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = depth });
        try
        {
            reader.Read();
            var result = Value(ref reader, asTable);
            while (reader.Read()) { }
            return result;
        }
        catch (JsonException error) { throw new RuntimeException("Conversion from JSON failed with error: " + error.Message, error); }
    }

    private static object? Value(ref Utf8JsonReader reader, bool asTable)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True: return Ps.True;
            case JsonTokenType.False: return Ps.False;
            case JsonTokenType.String: return Text(reader.GetString()!);
            case JsonTokenType.Number:
                var number = Encoding.ASCII.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan);
                if (number.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0) return double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
                return long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? (object)whole : BigInteger.Parse(number, CultureInfo.InvariantCulture);
            case JsonTokenType.StartArray:
                var items = new List<object?>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) items.Add(Value(ref reader, asTable));
                return items.ToArray();
            case JsonTokenType.StartObject:
                // Tables made from JSON tell keys with different casing apart.
                var table = asTable ? new OrderedDictionary() : null;
                var result = asTable ? null : new PSCustomObject();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    var name = reader.GetString()!;
                    reader.Read();
                    var value = Value(ref reader, asTable);
                    if (table is not null) { table[name] = value; continue; }
                    if (name.Length == 0) throw new RuntimeException("The provided JSON includes a property whose name is an empty string, this is only supported using the -AsHashTable switch.");
                    if (result!.Has(name) && !result.Names.Contains(name, StringComparer.Ordinal))
                        throw new RuntimeException($"Cannot convert the JSON string because it contains keys with different casing. Please use the -AsHashTable switch instead. The key that was attempted to be added to the existing key '{result.Names.First(existing => existing.Equals(name, StringComparison.OrdinalIgnoreCase))}' was '{name}'.");
                    result[name] = value;
                }
                return (object?)table ?? result;
            default: return null;
        }
    }

    private static object Text(string text)
    {
        if (text.Length >= 19 && text[4] == '-' && Timestamp.Match(text) is { Success: true } found)
        {
            var style = found.Groups[2].Value == "Z" ? DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal : DateTimeStyles.RoundtripKind;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, style, out var date)) return date;
        }
        if (text.StartsWith("/Date(", StringComparison.Ordinal) && OldTimestamp.Match(text) is { Success: true } old)
            return DateTime.UnixEpoch.AddMilliseconds(long.Parse(old.Groups[1].Value, CultureInfo.InvariantCulture));
        return text;
    }

    internal static string Write(object? value, int depth, bool compress, bool enumNames, string escape, Action<string> warn)
    {
        var writer = new Writer(depth, compress, enumNames, escape);
        writer.Value(value, 0);
        if (writer.Truncated) warn($"Resulting JSON is truncated as serialization has exceeded the set depth of {depth}.");
        return writer.ToString();
    }

    private sealed class Writer(int depth, bool compress, bool enumNames, string escape)
    {
        private readonly StringBuilder _text = new();
        internal bool Truncated { get; private set; }
        public override string ToString() => _text.ToString();

        internal void Value(object? value, int level)
        {
            switch (value)
            {
                case null or PsNothing: _text.Append("null"); return;
                case string or char or Guid or Uri: Quote(value.ToString()!); return;
                case bool flag: _text.Append(flag ? "true" : "false"); return;
                case Enum: if (enumNames) Quote(value.ToString()!); else _text.Append(((IFormattable)value).ToString("D", CultureInfo.InvariantCulture)); return;
                case DateTime date: Quote(date.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture)); return;
                case DateTimeOffset date: Quote(date.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)); return;
                case double number when !double.IsFinite(number): Quote(number.ToString(CultureInfo.InvariantCulture)); return;
                case float number when !float.IsFinite(number): Quote(number.ToString(CultureInfo.InvariantCulture)); return;
                case double or float or decimal:
                    var written = ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
                    _text.Append(written).Append(written.IndexOfAny(new[] { '.', 'E' }) < 0 ? ".0" : "");
                    return;
                case BigInteger or sbyte or byte or short or ushort or int or uint or long or ulong: _text.Append(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture)); return;
            }
            if (value is not (IDictionary or PSCustomObject or IEnumerable or TimeSpan or Version) && !UserTypes.Shows(value))
                throw RuntimeException.Unsupported($"Converting [{Ps.TypeName(value.GetType())}] to JSON is not supported in a compiled script. Select the properties to convert first.");
            if (level > depth) { Truncated = true; Quote(Ps.Str(value)); return; }
            switch (value)
            {
                case IDictionary table:
                    if (table.Keys.Cast<object>().Any(static key => key is not string)) throw new RuntimeException($"The type '{Ps.TypeName(value.GetType())}' is not supported for serialization or deserialization of a dictionary. Keys must be strings.");
                    Block('{', '}', table.Keys.Cast<object>(), level, key => Pair((string)key!, table[key!], level));
                    return;
                case PSCustomObject custom: Block('{', '}', custom.Names, level, name => Pair(name, custom[name], level)); return;
                case IEnumerable items: Block('[', ']', items.Cast<object?>(), level, item => Value(item, level + 1)); return;
                default: Block('{', '}', Members.Names(value, hidden: true), level, name => Pair(name, Members.Get(value, name), level)); return;
            }
        }

        private void Pair(string name, object? value, int level) { Quote(name); _text.Append(compress ? ":" : ": "); Value(value, level + 1); }

        private void Block<T>(char open, char close, IEnumerable<T> items, int level, Action<T> write)
        {
            _text.Append(open);
            var any = false;
            foreach (var item in items)
            {
                if (any) _text.Append(',');
                any = true;
                Line(level + 1);
                write(item);
            }
            if (any) Line(level);
            _text.Append(close);
        }

        private void Line(int level) { if (!compress) _text.Append(Environment.NewLine).Append(' ', level * 2); }

        private void Quote(string text)
        {
            _text.Append('"');
            foreach (var letter in text)
                switch (letter)
                {
                    case '"': _text.Append("\\\""); break;
                    case '\\': _text.Append("\\\\"); break;
                    case '\b': _text.Append("\\b"); break;
                    case '\f': _text.Append("\\f"); break;
                    case '\n': _text.Append("\\n"); break;
                    case '\r': _text.Append("\\r"); break;
                    case '\t': _text.Append("\\t"); break;
                    default:
                        if (letter < ' ' || letter is '\u0085' or '\u2028' or '\u2029' || escape == "EscapeNonAscii" && letter > '\u007e' || escape == "EscapeHtml" && (letter is '<' or '>' or '&' or '\''))
                            _text.Append("\\u").Append(((int)letter).ToString("x4", CultureInfo.InvariantCulture));
                        else _text.Append(letter);
                        break;
                }
            _text.Append('"');
        }
    }
}

internal sealed partial class CommandStage
{
    /// <summary>Everything the command received, by argument or through the pipeline.</summary>
    private IReadOnlyList<object?> Inputs() => _pipeline is not null && Has(_pipeline) ? Ps.Array(this[_pipeline]) : _items;

    private void FromJson()
    {
        var lines = new List<string>();
        foreach (var item in Inputs())
            if (item is null) Fail("Cannot bind argument to parameter 'InputObject' because it is null.");
            else lines.Add(Ps.Str(item));
        if (lines.All(string.IsNullOrWhiteSpace)) return;
        var (table, depth) = (On("AsHashtable"), Has("Depth") ? Number("Depth") : 1024);
        if (lines.Count > 1)
        {
            // Several lines are one document unless the first line is complete on its own.
            object? first;
            try { first = Json.Read(lines[0], table, depth); }
            catch (RuntimeException) { lines = new List<string> { string.Join("\n", lines) }; first = null; }
            if (lines.Count > 1) { Send(first); foreach (var line in lines.Skip(1)) if (!string.IsNullOrWhiteSpace(line)) Send(Json.Read(line, table, depth)); return; }
        }
        Send(Json.Read(lines[0], table, depth));

        void Send(object? value) { if (On("NoEnumerate")) Next.Write(value); else Next.WriteAll(value); }
    }

    private void ToJson()
    {
        if (_fromPipeline && _items.Count == 0) return;
        var value = !_fromPipeline ? this["InputObject"] : _items.Count == 1 && !On("AsArray") ? _items[0] : _items.ToArray();
        if (!_fromPipeline && On("AsArray")) value = new[] { value };
        var escape = Has("EscapeHandling") ? new[] { "Default", "EscapeNonAscii", "EscapeHtml" }.FirstOrDefault(known => known.Equals(Ps.Str(this["EscapeHandling"]), StringComparison.OrdinalIgnoreCase)) : "Default";
        if (escape is null) throw new RuntimeException($"Cannot convert value \"{Ps.Str(this["EscapeHandling"])}\" for parameter 'EscapeHandling'.");
        Next.Write(Json.Write(value, Has("Depth") ? Number("Depth") : 2, On("Compress"), On("EnumsAsStrings"), escape, text => Stream("WarningPreference", "Continue", RedirectStage.Warnings, text)));
    }
}
