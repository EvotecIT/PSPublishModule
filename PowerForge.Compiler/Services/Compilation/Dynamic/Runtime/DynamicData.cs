#nullable enable
using System.Collections;
using System.Globalization;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>Reads a PowerShell data file: a table with values that need no code to run.</summary>
internal sealed class DataReader(string text, bool limited = false)
{
    /// <summary>The file is not valid at all.</summary>
    internal sealed class Broken : Exception;
    /// <summary>The file has code.</summary>
    internal sealed class Code : Exception;

    /// <summary>A table has more entries than PowerShell reads without being told to.</summary>
    internal sealed class Large : Exception;

    private const string Quotes = "'\u2018\u2019\u201A\u201B", DoubleQuotes = "\"\u201C\u201D\u201E";
    private int _at;

    internal Hashtable Read()
    {
        Space(true);
        if (!Next("@{")) throw new Broken();
        var result = Table();
        Between();
        return _at == text.Length ? result : throw new Code();
    }

    private char Here => _at < text.Length ? text[_at] : '\0';
    private bool Next(string wanted) => string.CompareOrdinal(text, _at, wanted, 0, wanted.Length) == 0;

    /// <summary>Skips what has no meaning. The end of a line separates entries.</summary>
    private void Space(bool lines)
    {
        while (_at < text.Length)
        {
            if (Next("<#")) { _at = text.IndexOf("#>", _at, StringComparison.Ordinal) is >= 0 and var end ? end + 2 : throw new Broken(); }
            else if (Here == '#') while (_at < text.Length && Here != '\n') _at++;
            else if (Here == '`' && _at + 1 < text.Length && text[_at + 1] is '\r' or '\n') { _at++; if (Here == '\r') _at++; if (Here == '\n') _at++; }
            else if (Here is '\r' or '\n' ? lines : char.IsWhiteSpace(Here)) _at++;
            else return;
        }
    }

    private void Between()
    {
        do { Space(true); } while (Here == ';' && _at++ >= 0);
    }

    private Hashtable Table()
    {
        _at += 2;
        // PowerShell compares the names in a data file as the current language does, unlike those of other tables.
        var result = new Hashtable(StringComparer.CurrentCultureIgnoreCase);
        for (Between(); Here != '}'; Between())
        {
            var key = Quotes.Contains(Here) || DoubleQuotes.Contains(Here) ? Value() : Bare();
            Space(false);
            if (Here != '=') throw new Broken();
            _at++;
            Space(true);
            if (key is null || result.ContainsKey(key)) throw new Broken();
            result[key] = List();
            Space(false);
            if (Here is not (';' or '}' or '\r' or '\n')) throw _at >= text.Length ? new Broken() : new Code();
        }
        _at++;
        return limited && result.Count > 500 ? throw new Large() : result;
    }

    /// <summary>A key without quotes. One that is a number stays a number.</summary>
    private object Bare()
    {
        if (Here is '$' or '(' or '@') throw new Code();
        if (char.IsDigit(Here) || Here is '.' or '+' or '-') return Number() ?? throw new Broken();
        var word = Word();
        return word.Length > 0 && !char.IsDigit(word[0]) && word.All(static item => char.IsLetterOrDigit(item) || item == '_') ? word : throw new Broken();
    }

    /// <summary>A number with any signs in front of it, or null for something else.</summary>
    private object? Number()
    {
        var negative = false;
        while (Here is '+' or '-')
        {
            var sign = Here;
            _at++;
            // Two of the same without a space between them are another operator.
            if (Here == sign) throw new Broken();
            negative ^= sign == '-';
            Space(false);
        }
        return Ps.Literal((negative ? "-" : "") + Word());
    }

    private string Word()
    {
        var start = _at;
        while (_at < text.Length && !char.IsWhiteSpace(Here) && Here is not (',' or ';' or '}' or ')' or '=' or '#' or '(' or '{' or '\'' or '"')) _at++;
        return text[start.._at];
    }

    /// <summary>One value, or several with commas between them.</summary>
    private object? List()
    {
        var first = Value();
        Space(false);
        if (Here != ',') return first;
        var items = new List<object?> { first };
        while (Here == ',') { _at++; Space(true); items.Add(Value()); Space(false); }
        return items.ToArray();
    }

    private object? Value()
    {
        if (_at >= text.Length) throw new Broken();
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (Next("@{")) return Table();
        if (Next("@(")) return Items();
        if (Here == '@' && _at + 1 < text.Length && (Quotes.Contains(text[_at + 1]) || DoubleQuotes.Contains(text[_at + 1]))) return Block();
        if (Quotes.Contains(Here)) return Quoted(Quotes, plain: true);
        if (DoubleQuotes.Contains(Here)) return Quoted(DoubleQuotes, plain: false);
        if (Here == '$') return Known();
        if (Here == '(')
        {
            _at++; Space(true);
            var inside = List();
            Space(true);
            if (Here != ')') throw new Code();
            _at++;
            return inside;
        }
        return Number() ?? throw new Code();
    }

    private object?[] Items()
    {
        _at += 2;
        var items = new List<object?>();
        for (Between(); Here != ')'; Between())
        {
            if (_at >= text.Length) throw new Broken();
            // A list keeps its items apart, unlike a list with a comma in front.
            if (List() is var value && value is object?[] several) items.AddRange(several); else items.Add(value);
            Space(false);
            if (Here is not (';' or ')' or '\r' or '\n')) throw new Code();
        }
        _at++;
        return items.ToArray();
    }

    /// <summary>The only variables whose value is certain.</summary>
    private object? Known()
    {
        foreach (var (name, value) in new (string, object?)[] { ("$true", Ps.True), ("$false", Ps.False), ("$null", null) })
            if (string.Compare(text, _at, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0 && (_at + name.Length >= text.Length || !char.IsLetterOrDigit(text[_at + name.Length]) && text[_at + name.Length] is not ('_' or ':' or '.' or '[')))
            {
                _at += name.Length;
                return value;
            }
        throw new Code();
    }

    private string Quoted(string marks, bool plain)
    {
        _at++;
        var result = new StringBuilder();
        while (true)
        {
            if (_at >= text.Length) throw new Broken();
            if (marks.Contains(Here))
            {
                _at++;
                if (_at >= text.Length || !marks.Contains(Here)) return result.ToString();
                result.Append(Here);
                _at++;
            }
            else Take(result, plain);
        }
    }

    /// <summary>One character of a text, or what it stands for.</summary>
    private void Take(StringBuilder result, bool plain)
    {
        if (!plain && Here == '`' && _at + 1 < text.Length)
        {
            var next = text[_at + 1];
            if (next == 'u' && _at + 2 < text.Length && text[_at + 2] == '{' && text.IndexOf('}', _at) is > 0 and var end && int.TryParse(text.AsSpan(_at + 3, end - _at - 3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                result.Append(char.ConvertFromUtf32(code));
                _at = end + 1;
                return;
            }
            result.Append(next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', 'e' => '\u001b', _ => next });
            _at += 2;
        }
        else if (!plain && Here == '$' && _at + 1 < text.Length && (char.IsLetterOrDigit(text[_at + 1]) || text[_at + 1] is '_' or '(' or '{' or '$' or '?' or '^')) result.Append(Ps.Str(Known()));
        else { result.Append(Here); _at++; }
    }

    /// <summary>A text over several lines, between @' and '@.</summary>
    private string Block()
    {
        var marks = Quotes.Contains(text[_at + 1]) ? Quotes : DoubleQuotes;
        _at += 2;
        while (Here is ' ' or '\t') _at++;
        if (Here == '\r') _at++;
        if (Here != '\n') throw new Broken();
        _at++;
        var result = new StringBuilder();
        for (var first = true; ; first = false)
        {
            var start = _at;
            if (Here == '\r' && !first) _at++;
            if ((first || Here == '\n' && ++_at > 0) && _at + 1 < text.Length && marks.Contains(Here) && text[_at + 1] == '@') { _at += 2; return result.ToString(); }
            _at = start;
            if (_at >= text.Length) throw new Broken();
            // At least one character is taken, so that the next line break is seen.
            do Take(result, marks == Quotes); while (_at < text.Length && Here is not ('\r' or '\n'));
        }
    }
}

internal sealed partial class CommandStage
{
    private void ImportData()
    {
        foreach (var item in Ps.Items(Has("LiteralPath") ? this["LiteralPath"] : this["Path"]))
        {
            var given = Ps.Str(item);
            var files = Has("LiteralPath") || !IsPattern(given) ? new List<string> { Full(given) } : Find(given, false, true).Select(static found => found.FullName).ToList();
            if (files.Count == 0 || !File.Exists(files[0])) { Fail(new ItemNotFoundException($"Cannot find path '{given}' because it does not exist.")); continue; }
            foreach (var file in files)
                try { Next.Write(new DataReader(File.ReadAllText(file), !On("SkipLimitCheck")).Read()); }
                catch (DataReader.Broken) { Fail($"The file '{file}' could not be parsed as a PowerShell Data File."); }
                catch (DataReader.Code) { throw new RuntimeException($"The file '{file}' has something other than plain values, which a compiled script doesn't read."); }
                catch (InsufficientExecutionStackException) { throw new RuntimeException($"The file '{file}' has values nested too deeply to read."); }
                catch (DataReader.Large) { throw new RuntimeException($"The file '{file}' has a table with more than 500 entries. Use -SkipLimitCheck to read it anyway."); }
        }
    }

    /// <summary>ConvertFrom-StringData: a line for each name and its value.</summary>
    private void FromStringData(object? value)
    {
        var delimiter = Has("Delimiter") ? Ps.Str(this["Delimiter"])[0] : '=';
        var result = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Ps.Str(value).Split('\n').Select(static line => line.Trim()))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var at = line.IndexOf(delimiter);
            if (at <= 0) throw new RuntimeException($"Data line '{line}' is not in 'name=value' format. ");
            var name = line[..at].Trim();
            if (result.ContainsKey(name)) throw new RuntimeException($"Data item '{name}' in line '{line}' is already defined. ");
            result[name] = Unescaped(line[(at + 1)..].Trim());
        }
        Next.Write(result);

        static string Unescaped(string text)
        {
            try { return System.Text.RegularExpressions.Regex.Unescape(text); }
            catch (ArgumentException error) { throw new RuntimeException(error.Message, error); }
        }
    }

    private void JoinStrings()
    {
        var separator = Ps.Str(Has("Separator") ? this["Separator"] : scope.Holder("OFS")?.Peek());
        var quote = On("SingleQuote") ? "'" : On("DoubleQuote") ? "\"" : "";
        var parts = Inputs().Where(static item => Ps.N(item) is not null).Select(item =>
        {
            var found = Has("Property") ? Property(item, this["Property"]).Value : item;
            return Has("FormatString") ? string.Format(CultureInfo.InvariantCulture, Ps.Str(this["FormatString"]), Ps.N(found)) : quote + Ps.Str(found) + quote;
        });
        Next.Write(Ps.Str(this["OutputPrefix"]) + string.Join(separator, parts) + Ps.Str(this["OutputSuffix"]));
    }

    private void TimeZones(object? value)
    {
        if (On("ListAvailable")) { foreach (var zone in TimeZoneInfo.GetSystemTimeZones()) Next.Write(zone); return; }
        if (!Has("Id") && value is null) { Next.Write(TimeZoneInfo.Local); return; }
        foreach (var wanted in Ps.Items(Has("Id") ? this["Id"] : value).Select(Ps.Str))
        {
            var found = Has("Id")
                ? TimeZoneInfo.TryFindSystemTimeZoneById(wanted, out var one) ? new[] { one } : System.Array.Empty<TimeZoneInfo>()
                : TimeZoneInfo.GetSystemTimeZones().Where(zone => Ps.Wildcard(wanted).IsMatch(zone.StandardName) || Ps.Wildcard(wanted).IsMatch(zone.DaylightName)).ToArray();
            if (found.Length == 0) Fail($"The time zone {(Has("Id") ? "ID" : "name")} '{wanted}' was not found on the local computer.");
            foreach (var zone in found) Next.Write(zone);
        }
    }

    /// <summary>The updates of Windows, whose dates arrive as text.</summary>
    private void Updates()
    {
        var all = Wmi.Query(@"root\cimv2", "SELECT * FROM Win32_QuickFixEngineering").Select(static item =>
        {
            var result = new PSCustomObject();
            foreach (var name in new[] { "Description", "FixComments", "HotFixID", "InstallDate", "InstalledBy", "InstalledOn", "Name", "ServicePackInEffect", "Status" }) result[name] = Members.Get(item, name);
            result["InstalledOn"] = DateTime.TryParse(Ps.Str(result["InstalledOn"]), CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var day) ? day : null;
            return result;
        }).ToArray();
        if (Has("Description")) all = all.Where(item => Ps.Items(this["Description"]).Any(wanted => Ps.Wildcard(Ps.Str(wanted)).IsMatch(Ps.Str(item["Description"])))).ToArray();
        if (!Has("Id")) { foreach (var item in all) Next.Write(item); return; }
        foreach (var id in Ps.Items(this["Id"]).Select(Ps.Str))
        {
            var found = all.Where(item => Ps.Str(item["HotFixID"]).Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (found.Length == 0) Fail("Cannot find the requested hotfix on the 'localhost' computer. Verify the input and run the command again.");
            foreach (var item in found) Next.Write(item);
        }
    }
}
