#nullable enable
using System.Collections;
using System.Globalization;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>Reads comma-separated text the way PowerShell does, which is more lenient than most readers.</summary>
internal sealed class CsvReader(TextReader source, char delimiter)
{
    /// <summary>Turns the text into objects. The header is read first, unless the caller has one already.</summary>
    internal IEnumerable<object> Read(string[]? given, Action<string[]> found, Action<string> warn)
    {
        // The first line can name the type of the objects.
        if (source.Peek() == '#') source.ReadLine();
        var header = given;
        while (header is null && source.Peek() >= 0)
        {
            var names = Record();
            while (names.Count > 1 && names[^1].Length == 0) names.RemoveAt(names.Count - 1);
            if (names.Count > 0 && names[0].StartsWith("#Fields: ", StringComparison.Ordinal)) { names[0] = names[0][9..]; header = names.ToArray(); }
            else if (names.Count == 0 || !names[0].StartsWith('#')) header = names.ToArray();
        }
        if (header is null) yield break;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in header) if (name.Length > 0 && !used.Add(name)) throw new RuntimeException($"The member \"{name}\" is already present.");
        found(header);
        var warned = given is not null;
        while (Record() is { Count: > 0 } values)
        {
            if (values.Count == 1 && values[0].Length == 0) continue;
            var result = new PSCustomObject();
            var unnamed = 1;
            for (var index = 0; index < header.Length; index++)
            {
                var name = header[index].Length > 0 ? header[index] : "H" + unnamed++;
                result[name] = index < values.Count ? values[index] : null;
            }
            if (unnamed > 1 && !warned) { warned = true; warn("One or more headers were not specified. Default names starting with \"H\" have been used in place of any missing headers."); }
            yield return result;
        }
    }

    private List<string> Record()
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        void Add() { result.Add(current.ToString()); current.Clear(); }
        while (source.Read() is >= 0 and var code)
        {
            var letter = (char)code;
            if (quoted)
            {
                if (letter != '"') { current.Append(letter); continue; }
                if (source.Peek() == '"') { source.Read(); current.Append('"'); continue; }
                quoted = false;
                // Whatever follows the closing quote still belongs to the value.
                var ended = Rest(current, trim: true);
                Add();
                if (ended) return result;
            }
            else if (letter == delimiter) Add();
            else if (letter == '"' && current.Length == 0) quoted = true;
            else if (letter == '"' || letter is ' ' or '\t' && current.Length > 0)
            {
                current.Append(letter);
                var ended = Rest(current, trim: letter != '"');
                Add();
                if (ended) return result;
            }
            else if (letter is ' ' or '\t') continue;
            else if (IsBreak(letter)) { Add(); return result; }
            else current.Append(letter);
        }
        if (current.Length > 0) Add();
        return result;
    }

    /// <summary>Reads up to the next delimiter. True when the line ends first.</summary>
    private bool Rest(StringBuilder current, bool trim)
    {
        var rest = new StringBuilder();
        var ended = true;
        while (source.Read() is >= 0 and var code)
        {
            var letter = (char)code;
            if (letter == delimiter) { ended = false; break; }
            if (IsBreak(letter)) break;
            rest.Append(letter);
        }
        var text = rest.ToString();
        current.Append(trim && text.All(static letter => letter is ' ' or '\t') ? "" : text);
        return ended;
    }

    private bool IsBreak(char letter)
    {
        if (letter == '\r' && source.Peek() == '\n') source.Read();
        return letter is '\r' or '\n';
    }
}

internal sealed partial class CommandStage
{
    private string[]? _header;

    private char Delimiter()
    {
        if (On("UseCulture")) return CultureInfo.CurrentCulture.TextInfo.ListSeparator[0];
        if (!Has("Delimiter")) return ',';
        return Ps.Str(this["Delimiter"]) is { Length: 1 } text ? text[0] : throw new RuntimeException("Cannot process argument transformation on parameter 'Delimiter'. The delimiter must be one character.");
    }

    private void Parse(TextReader source, bool keep)
    {
        var given = Has("Header") ? Ps.Items(this["Header"]).Select(Ps.Str).ToArray() : _header;
        if (Has("Header")) Checks.NotEmpty("Header", this["Header"]);
        foreach (var row in new CsvReader(source, Delimiter()).Read(given, found => { if (keep) _header = found; }, warning => Stream("WarningPreference", "Continue", RedirectStage.Warnings, warning))) Next.Write(row);
    }

    private void FromCsv(object? value)
    {
        if (value is null) throw new RuntimeException("Cannot bind argument to parameter 'InputObject' because it is null.");
        using var source = new StringReader(string.Join(Environment.NewLine, Ps.Items(value).Select(Ps.Str)));
        Parse(source, keep: true);
    }

    private void ImportCsv(object? value)
    {
        var encoding = Files.Encoding(this["Encoding"]);
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, literal, true, "Could not find file '{0}'."))
                Attempt(() =>
                {
                    using var source = new StreamReader(item.FullName, encoding);
                    Parse(source, keep: false);
                });
    }

    private string[]? _columns;

    /// <summary>One row as it was when it arrived. The script can change the object afterwards.</summary>
    private sealed record CsvRow(object Source, Dictionary<string, string?> Values)
    {
        internal string? this[string name] => Values.TryGetValue(name, out var value) ? value : Field(Source, name);
    }

    private CsvRow? Row(object? item)
    {
        if (Ps.N(item) is not { } row) return null;
        _columns ??= Fields(row);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in _columns) values[column] = Field(row, column);
        return new CsvRow(row, values);
    }

    /// <summary>ConvertTo-Csv and Export-Csv.</summary>
    private void ToCsv(bool export)
    {
        if (export) NoQuestion();
        if (!HasInput && !Has("InputObject")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: InputObject.");
        var rows = new List<CsvRow>();
        foreach (var item in Has("InputObject") ? new object?[] { Row(this["InputObject"]) } : (IEnumerable<object?>)_items)
            if (item is CsvRow row) rows.Add(row); else Fail("Cannot bind argument to parameter 'InputObject' because it is null.");
        var delimiter = Delimiter();
        var quotes = Has("UseQuotes") ? Ps.Str(this["UseQuotes"]).ToLowerInvariant() : "always";
        if (quotes is not ("always" or "never" or "asneeded")) throw new RuntimeException($"Cannot process argument transformation on parameter 'UseQuotes'. Unable to match the identifier name {Ps.Str(this["UseQuotes"])} to a valid enumerator name. Specify one of the following enumerator names and try again: Never, Always, AsNeeded.");
        string Quoted(string? text) => text is null ? "" : quotes == "never" || quotes == "asneeded" && text.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) < 0 ? text : '"' + text.Replace("\"", "\"\"") + '"';
        string Line(IEnumerable<string?> values) => string.Join(delimiter, values.Select(Quoted));

        var columns = _columns ?? System.Array.Empty<string>();
        var names = columns;
        if (!export)
        {
            if (names.Length == 0) return;
            if (!On("NoHeader")) Next.Write(Line(names));
            foreach (var row in rows) if (Line(names.Select(name => row[name])) is { Length: > 0 } line) Next.Write(line);
            return;
        }
        if (!Has("Path") && !Has("LiteralPath")) throw new RuntimeException("You must specify either the -Path or -LiteralPath parameters, but not both.");
        var written = Ps.Str(Has("LiteralPath") ? this["LiteralPath"] : this["Path"]);
        if (!Goes("Export-Csv", written)) return;
        var file = Full(written);
        if (On("NoClobber") && !On("Append") && File.Exists(file)) { Fail($"The file '{file}' already exists."); return; }
        Attempt(() =>
        {
            var encoding = Files.Encoding(this["Encoding"]);
            var header = !On("NoHeader");
            if (On("Append") && new FileInfo(file) is { Exists: true, Length: > 0 })
            {
                // New rows follow the columns that the file already has.
                using (var source = new StreamReader(file, encoding)) { new CsvReader(source, delimiter).Read(null, found => names = found, static _ => { }).FirstOrDefault(); encoding = source.CurrentEncoding; }
                if (encoding is UTF8Encoding) encoding = new UTF8Encoding(false);
                header = false;
                if (!On("Force") && rows.Count > 0 && names.FirstOrDefault(name => !columns.Contains(name, StringComparer.OrdinalIgnoreCase)) is { } missing)
                {
                    Fail($"Cannot append CSV content to the following file: {written}. The appended object does not have a property that corresponds to the following column: {missing}. To continue with mismatched properties, add the -Force parameter, and then retry the command.");
                    return;
                }
            }
            var lines = new StringBuilder();
            if (header && names.Length > 0) lines.Append(Line(names)).Append(Environment.NewLine);
            if (names.Length > 0) foreach (var row in rows) lines.Append(Line(names.Select(name => row[name]))).Append(Environment.NewLine);
            Save(file, lines.ToString(), encoding, On("Append"));
        });
    }

    private static string[] Fields(object row) => row switch
    {
        IDictionary table => table.Keys.Cast<object>().Select(Ps.Str).ToArray(),
        string => new[] { "Length" },
        DateTime => throw RuntimeException.Unsupported("Writing the properties of a date as CSV is not supported in a compiled script. Select the properties to write first."),
        _ => Ps.IsNumber(row) || row is bool or char or Enum ? System.Array.Empty<string>() : row is CimInstance ? Members.Names(row).Where(static name => !name.StartsWith("Cim", StringComparison.Ordinal)).ToArray() : Members.Names(row).ToArray()
    };

    /// <summary>Numbers and dates are written as this computer's settings say, which is what PowerShell does here.</summary>
    private static string? Field(object row, string name)
    {
        var value = row is IDictionary table ? table.Keys.Cast<object>().FirstOrDefault(key => Ps.Str(key).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } key ? table[key] : null : Members.Get(row, name);
        return Ps.N(value) switch
        {
            null => null,
            string text => text,
            Enum or PSCustomObject => Ps.Str(value),
            IFormattable number => Ps.Text(number, CultureInfo.CurrentCulture),
            IEnumerable => value!.GetType().ToString(),
            _ => Ps.Str(value)
        };
    }
}
