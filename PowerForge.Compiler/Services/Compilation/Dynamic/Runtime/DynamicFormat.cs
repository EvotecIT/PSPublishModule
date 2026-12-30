#nullable enable
using System.Collections;
using System.Globalization;

namespace PowerForge.Generated.Dynamic;

/// <summary>Output of a formatting command. Whatever shows it decides how wide it can be.</summary>
internal sealed class PsFormatted(Action<ConsoleSink> write)
{
    internal Action<ConsoleSink> Write { get; } = write;
    public override string ToString() => "Microsoft.PowerShell.Commands.Internal.Format.FormatStartData";
}

/// <summary>
/// Writes results as PowerShell does. The first object with properties decides the layout, and later objects follow it.
/// The first rows of a table are held back, because its column widths depend on them.
/// </summary>
internal sealed class ConsoleSink(TextWriter writer, int width = 0) : Out, ISink
{
    private enum Kind { Plain, Custom, Entries, Guid, Date, File, Path, Row, View }

    /// <summary>The first result after this time shows a table that is held back. It still counts for the width of the columns.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(300);

    private readonly List<(string Text, string[]? Cells)> _held = new();
    private readonly System.Diagnostics.Stopwatch _waiting = new();
    private readonly int _width = width > 0 ? width : Width() - 1;
    private Kind _kind;
    /// <summary>The rows of the current table are held back.</summary>
    private bool _table;
    private Column[]? _columns;
    private bool[] _right = System.Array.Empty<bool>();
    /// <summary>The width of the columns, once it is known.</summary>
    private int[]? _sizes;
    private string? _folder;
    private Type? _row;
    /// <summary>The table of the WMI class that was shown first.</summary>
    private string? _view;

    /// <summary>This is the program's own console, or what stands in for it.</summary>
    internal bool Shown { get; init; }
    internal override bool IsConsole => Shown;

    public override void Write(object? value)
    {
        if (value is null or PsNothing or IDictionary { Count: 0 }) return;
        if (value is PsFormatted ready) { Flush(); ready.Write(this); return; }
        if (value is IDictionary pairs and not (Hashtable or System.Collections.Specialized.OrderedDictionary)) { foreach (var pair in PSCustomObject.Entries(pairs)) Write(pair); return; }
        if (value is IList items) { foreach (var item in items) Write(item); return; }
        var kind = KindOf(value);
        if (_columns is not null && (_view is null || kind == Kind.View && ((CimInstance)value).Schema.Table == _view)) { Cells(kind, value); return; }
        // Something else than the rows of a WMI class does not wait for its table.
        if (_table) Settle();
        if (kind == Kind.Plain) { writer.WriteLine(Text(value)); return; }
        if (_kind == Kind.Plain) Start(kind, value);
        else if (kind == Kind.View && (_kind != Kind.View || ((CimInstance)value).Schema.Table != _view)) { if (_kind != Kind.Custom) writer.WriteLine(); List(value); return; }
        else if (kind == Kind.Custom && (_kind != Kind.Custom || value is TimeSpan != (_row == typeof(TimeSpan))) || value is PsFileHash && value.GetType() != _row) { writer.WriteLine(); List(value); return; }
        // PowerShell lists every property of a value that does not fit the layout of the first one.
        else if (kind != _kind || kind == Kind.Row && value.GetType() != _row) throw Unsupported(value);
        if (_columns is not null) Cells(kind, value); else Row(value);
    }

    private string Text(object value) => (Shown && value is PsMessage message ? message.Prefix : "") + Line(value);

    /// <summary>Adds to the current table. A row shows what the object held when it was written, although the table can appear later.</summary>
    private void Cells(Kind kind, object value)
    {
        // Reading a value can run code of the script, so that happens once.
        Grid? grid = null;
        try { if (kind != Kind.Plain) grid = Read(new[] { Readable(value) }, _columns!, false); }
        // Without a first row there is no table, and whatever comes next starts anew.
        catch when (_table && _held.Count == 0) { (_kind, _columns, _view, _sizes, _table) = (Kind.Plain, null, null, null, false); throw; }
        var rows = grid?.Rows ?? new (string Text, string[]? Cells)[] { (Text(value), null) };
        // Only the line above the table does not wait.
        if (_table && _held.Count == 0) { _right = grid!.Right; writer.WriteLine(); }
        if (!_table) { foreach (var row in rows) writer.WriteLine(row.Cells is { } cells ? Line(cells, _sizes!, _right) : row.Text); return; }
        _held.AddRange(rows);
        if (_waiting.Elapsed >= Patience) Settle();
    }

    /// <summary>An object of which every column can be read by name.</summary>
    private static object Readable(object value)
    {
        if (value is System.Xml.XmlNode or System.Data.DataRow)
        {
            var shown = new PSCustomObject();
            foreach (var name in Listed(value)) shown[name] = Members.Get(value, name);
            return shown;
        }
        if (value is PSCustomObject or CimInstance || !IsCustom(value)) return value;
        var copy = new PSCustomObject();
        foreach (var name in Members.Names(value)) copy[name] = Members.Get(value, name);
        return copy;
    }

    private void Start(Kind kind, object value)
    {
        (_kind, _row) = (kind, value.GetType());
        _view = (value as CimInstance)?.Schema.Table;
        if (_view is not null || kind == Kind.Custom && Listed(value).Count() <= 4)
        {
            var layout = _view ?? (value as PSCustomObject)?.Table;
            _columns = layout is not null ? Columns(layout) : Listed(value).Select(static name => new Column(name, item => Members.Has(item, name) ? Members.Get(item, name) : null)).ToArray();
            _sizes = layout is not null ? Sizes(layout, _width) : null;
            _table = true;
            _waiting.Restart();
            return;
        }
        if (kind != Kind.File) writer.WriteLine();
        var header = kind switch { Kind.Entries => "Name".PadRight(31) + "Value", Kind.Guid => "Guid", Kind.Path => "Path", Kind.Row => value is IRow row ? row.Header : Processes.Header, _ => null };
        if (header is null) return;
        writer.WriteLine(header);
        writer.WriteLine(System.Text.RegularExpressions.Regex.Replace(header, "[^ ]", "-"));
    }

    /// <summary>Writes the rows so far. Later ones keep the width of the columns.</summary>
    private void Settle()
    {
        _sizes = Table(new(_columns!.Select(static column => column.Name).ToArray(), _right, _held.ToArray(), false), System.Array.Empty<string>(), first: false, last: false, sizes: _sizes);
        _held.Clear();
        _table = false;
    }

    /// <summary>The columns of a layout: a name, a property when that differs, and a width. An arrow aligns the column to the right.</summary>
    internal static Column[] Columns(string view) => view.TrimStart('*').Split(',').Select(static item => item.Split(':')[0].Split('=')).Select(static item => new Column(item[0].TrimStart('>'), row => Members.Get(row, item[^1].TrimStart('>')), Right: item[0][0] == '>')).ToArray();

    /// <summary>Columns without a width of their own share the room that is left. Null when they are as wide as their content.</summary>
    internal static int[]? Sizes(string view, int width)
    {
        if (view[0] == '*') return null;
        var sizes = view.Split(',').Select(static item => item.Split(':') is { Length: 2 } parts ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0).ToArray();
        var (open, left) = (sizes.Count(static size => size == 0), width - sizes.Sum() - sizes.Length + 1);
        for (var (index, seen) = (0, 0); index < sizes.Length; index++) if (sizes[index] == 0) sizes[index] = Math.Max(1, left / open + (seen++ < left % open ? 1 : 0));
        return sizes;
    }

    private void Row(object value)
    {
        switch (value)
        {
            case IDictionary table:
                foreach (DictionaryEntry entry in table) writer.WriteLine(Fit(FirstLine(Show(entry.Key)), 30).PadRight(31) + Fit(FirstLine(Seen(entry.Value)), _width - 31));
                break;
            case FileSystemInfo file: File(file); break;
            case Microsoft.Win32.RegistryKey key: Key(key); break;
            case IRow row: writer.WriteLine(Fit(row.Row(), _width)); break;
            case System.Diagnostics.Process process: writer.WriteLine(Fit(Processes.Row(process), _width)); break;
            case PsPathInfo path: writer.WriteLine(Fit(path.Path, _width)); break;
            default: if (KindOf(value) == Kind.Custom) List(value); else writer.WriteLine(Line(value)); break;
        }
    }

    private void File(FileSystemInfo item)
    {
        // PowerShell shows owners and permissions instead on other systems.
        if (!OperatingSystem.IsWindows()) throw Unsupported(item);
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.FullName)) ?? "";
        if (folder != _folder)
        {
            writer.WriteLine();
            writer.WriteLine("    Directory: " + folder);
            writer.WriteLine();
            writer.WriteLine("Mode                 LastWriteTime         Length Name");
            writer.WriteLine("----                 -------------         ------ ----");
            _folder = folder;
        }
        var time = item.LastWriteTime;
        var date = string.Format(CultureInfo.CurrentCulture, "{0,10} {1,8}", time.ToString("d", CultureInfo.CurrentCulture), time.ToString("t", CultureInfo.CurrentCulture));
        writer.WriteLine($"{Files.Mode(item),-7} {date,26} {(item is FileInfo file ? file.Length.ToString(CultureInfo.CurrentCulture) : ""),14} {item.Name}{(item.LinkTarget is { } target ? " -> " + target : "")}");
    }

    private void Key(Microsoft.Win32.RegistryKey key)
    {
        var folder = key.Name.LastIndexOf('\\') is > 0 and var cut ? key.Name[..cut] : "";
        if (folder != _folder)
        {
            writer.WriteLine();
            writer.WriteLine("    Hive: " + folder);
            writer.WriteLine();
            writer.WriteLine("Name                           Property");
            writer.WriteLine("----                           --------");
            _folder = folder;
        }
        var names = key.GetValueNames();
        var longest = names.Select(static name => name.Length == 0 ? 9 : name.Length).DefaultIfEmpty().Max();
        var lines = names.Select(name => (name.Length == 0 ? "(default)" : name).PadRight(longest) + " : " + (key.GetValue(name) is System.Collections.IList list ? "{" + string.Join(", ", list.Cast<object?>().Take(4).Select(Show)) + (list.Count > 4 ? "…" : "") + "}" : Show(key.GetValue(name)))).ToArray();
        writer.WriteLine(Fit(Keys.Leaf(key), 30).PadRight(31) + Fit(FirstLine(lines.FirstOrDefault() ?? ""), _width - 31));
        foreach (var line in lines.Skip(1)) writer.WriteLine(new string(' ', 31) + Fit(FirstLine(line), _width - 31));
    }

    public void Flush()
    {
        if (_table) Settle();
        if (_columns is not null || _kind is not (Kind.Plain or Kind.Custom)) writer.WriteLine();
        (_kind, _columns, _folder, _view, _sizes) = (Kind.Plain, null, null, null, null);
        writer.Flush();
    }

    private static Kind KindOf(object value) => value switch
    {
        PSCustomObject { Count: 0 } => Kind.Plain,
        PSCustomObject => Kind.Custom,
        IDictionary => Kind.Entries,
        Guid => Kind.Guid,
        DateTime => Kind.Date,
        FileSystemInfo or Microsoft.Win32.RegistryKey => Kind.File,
        PsPathInfo => Kind.Path,
        IRow or System.Diagnostics.Process => Kind.Row,
        TimeSpan or System.Data.DataRow => Kind.Custom,
        System.Xml.XmlNode node => XmlNodes.Names(node).Any() ? Kind.Custom : throw Unsupported(value),
        PsWebResponse => Kind.Custom,
        CimInstance managed => managed.Schema.Is("Win32_PingStatus") ? throw Unsupported(value) : managed.Schema.Table is null ? Kind.Custom : Kind.View,
        System.Security.SecureString or string or bool or char or Enum or System.Numerics.BigInteger or PsErrorRecord or PsScriptBlock or PsMessage => Kind.Plain,
        _ when IsPair(value) => Kind.Custom,
        _ when UserTypes.Shows(value) => Members.Names(value).Any() ? Kind.Custom : Kind.Plain,
        _ => Ps.IsNumber(value) ? Kind.Plain : throw Unsupported(value)
    };

    private static RuntimeException Unsupported(object value)
        => RuntimeException.Unsupported($"Displaying an object of type [{Ps.TypeName(value.GetType())}] here is not supported in a compiled script yet. Select the properties to show or convert it to text first.");

    /// <summary>The properties to show. Of an XML element, only what it contains.</summary>
    internal static IEnumerable<string> Listed(object value) => value is System.Xml.XmlNode node ? XmlNodes.Names(node) : value is CimInstance managed ? managed.Listed : (value as IRow)?.Listed ?? Members.Names(value);

    /// <summary>One entry of a generic dictionary.</summary>
    private static bool IsPair(object value) => value.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

    internal static bool IsPlain(object value) => value is not PSCustomObject && KindOf(value) == Kind.Plain;
    /// <summary>The value has properties to show, and no layout of its own.</summary>
    internal static bool IsCustom(object value) => value is PSCustomObject or CimInstance || IsPair(value) || UserTypes.Shows(value) && KindOf(value) == Kind.Custom;
    internal int Room => _width;
    internal void Plain(string text) => writer.WriteLine(text);

    internal static string Line(object value) => value switch
    {
        PSCustomObject { Count: 0 } => "",
        PsErrorRecord { Plain: false } => "Error: " + value,
        DateTime date => date.ToString("F", CultureInfo.CurrentCulture),
        IFormattable number => Ps.Text(number, CultureInfo.CurrentCulture),
        _ => Ps.Str(value)
    };

    internal static string FirstLine(string text) => text.IndexOfAny(new[] { '\r', '\n' }) is >= 0 and var end ? text[..end] + "…" : text;
    /// <summary>In the room of one character, the first one of the text says more than a sign that something is missing.</summary>
    private static string Fit(string text, int size) => text.Length <= size ? text : size == 1 ? text[..1] : text[..Math.Max(0, size - 1)] + "…";

    internal static string Show(object? value) => value switch
    {
        null => "",
        PSCustomObject or string or bool => Ps.Str(value),
        ServiceController service => service.ServiceName,
        IDictionary table => "{" + string.Join(", ", Ps.Pairs(table).Take(4).Select(static entry => $"[{Show(entry.Key)}, {Show(entry.Value)}]")) + (table.Count > 4 ? "…}" : "}"),
        IEnumerable items => "{" + string.Join(", ", items.Cast<object?>().Take(4).Select(Show)) + (items.Cast<object?>().Skip(4).Any() ? "…}" : "}"),
        IFormattable number => Ps.Text(number, CultureInfo.CurrentCulture),
        _ => Ps.Str(value)
    };

    /// <summary>The text of a value on the screen. It stays empty when code of the script fails to make it, but what a compiled script can't do is still an error.</summary>
    private static string Seen(object? value)
    {
        try { return Show(value); }
        catch (Exception error) when (error is not (PsExit or PsLeaving or PsStopPipeline or RuntimeException { IsUnsupported: true })) { return ""; }
    }

    /// <summary>One column of a table, or one line of a list.</summary>
    internal sealed record Column(string Name, Func<object, object?> Read, string? Format = null, bool? Right = null);

    private static string Cell(Column column, object? value, bool table)
    {
        if (column.Format is { } format && value is not null)
            return format.Contains("{0") ? string.Format(CultureInfo.CurrentCulture, format, value) : value is IFormattable custom ? custom.ToString(format, CultureInfo.CurrentCulture) : Seen(value);
        // Tables show fractions with two decimals.
        return table && value is (double or float or decimal) ? ((IFormattable)value).ToString("F", CultureInfo.CurrentCulture) : Seen(value);
    }

    /// <summary>The properties PowerShell lists by default.</summary>
    private static readonly string[] Spans = { "Days", "Hours", "Minutes", "Seconds", "Milliseconds", "Ticks", "TotalDays", "TotalHours", "TotalMinutes", "TotalSeconds", "TotalMilliseconds" };
    /// <summary>All of them, for a time span that follows something else.</summary>
    private static readonly string[] Everything = { "Ticks", "Days", "Hours", "Milliseconds", "Microseconds", "Nanoseconds", "Minutes", "Seconds", "TotalDays", "TotalHours", "TotalMilliseconds", "TotalMicroseconds", "TotalNanoseconds", "TotalMinutes", "TotalSeconds" };

    private void List(object row) => List(Read(row, (row is TimeSpan ? _row == typeof(TimeSpan) ? Spans : Everything : Listed(row)).Select(name => new Column(name, item => Members.Get(item, name))).ToArray()));

    internal void Blank() => writer.WriteLine();

    /// <summary>The names and values to show, read when the script formats them.</summary>
    internal static (string Name, string Text)[] Read(object row, IReadOnlyList<Column> columns) => columns.Select(column => (column.Name, Cell(column, column.Read(row), false))).ToArray();

    internal void List((string Name, string Text)[] columns)
    {
        if (columns.Length == 0) return;
        var label = columns.Max(static column => column.Name.Length);
        foreach (var column in columns)
        {
            var lines = Wrap(column.Text, _width - label - 3);
            writer.WriteLine(column.Name.PadRight(label) + " : " + string.Join(Environment.NewLine + new string(' ', label + 3), lines));
        }
        writer.WriteLine();
    }

    private static List<string> Wrap(string text, int size)
    {
        var lines = new List<string>();
        // PowerShell keeps words together in these languages only.
        var words = System.Globalization.CultureInfo.CurrentCulture.TwoLetterISOLanguageName is "de" or "en" or "es" or "fr" or "it" or "pt";
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (words && size > 0 && line.Length > size) { WrapWords(line, size, lines); continue; }
            var rest = line;
            while (size > 0 && rest.Length > size) { lines.Add(rest[..size]); rest = rest[size..]; }
            lines.Add(rest);
        }
        return lines;
    }

    /// <summary>A word takes the space after it along, so it moves to the next line when that space doesn't fit.</summary>
    private static void WrapWords(string text, int size, List<string> lines)
    {
        var line = new System.Text.StringBuilder();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOfAny(new[] { ' ', '\t', '\u00AD', '\u00A0', '\u2011' }, start);
            var word = end < 0 ? text[start..] : text[start..end];
            // A soft hyphen shows only where the line breaks after it. A space or hyphen that should not break is lost, also in PowerShell.
            if (end >= 0) word += text[end] switch { ' ' => " ", '\t' => "\t", '\u00AD' when word.Length + 1 == size - line.Length => "-", _ => "" };
            start = end < 0 ? text.Length : end + 1;
            if (word.Length <= size && word.Length > size - line.Length) { lines.Add(line.ToString()); line.Clear(); }
            foreach (var letter in word)
            {
                if (line.Length == size) { lines.Add(line.ToString()); line.Clear(); }
                line.Append(letter);
            }
        }
        lines.Add(line.ToString());
    }

    /// <summary>What a table shows, read when the script formats it. A row without cells is a plain value, which is written as it is.</summary>
    internal sealed record Grid(string[] Names, bool[] Right, (string Text, string[]? Cells)[] Rows, bool Wrap);

    internal static Grid Read(IEnumerable<object> rows, IReadOnlyList<Column> columns, bool wrap)
    {
        // A dictionary fills one row per entry.
        var lines = rows.SelectMany(static row => row is IDictionary table ? PSCustomObject.Entries(table) : new[] { row }).ToArray();
        // Reading a value can run code of the script, so that happens once.
        var values = lines.Select(row => KindOf(row) == Kind.Plain ? null : columns.Select(column => column.Read(row)).ToArray()).ToArray();
        var first = Array.FindIndex(values, static row => row is not null);
        return new(columns.Select(static column => column.Name).ToArray(),
            columns.Select((column, index) => column.Right ?? (first >= 0 && lines[first] is not PSCustomObject { Entry: true } && values[first]![index] is var value && (value is bool or char or Enum || Ps.IsNumber(value)))).ToArray(),
            lines.Select((row, index) => values[index] is not { } found ? (Line(row), null) : ("", columns.Select((column, place) => Cell(column, found[place], true) is var text && wrap ? text : FirstLine(text)).ToArray())).ToArray<(string, string[]?)>(), wrap);
    }

    /// <summary>Writes a table between blank lines.</summary>
    /// <param name="sizes">The width of the columns, when it does not follow from their content.</param>
    internal int[]? Table(Grid grid, IReadOnlyList<string> heading, bool header = true, bool first = true, bool last = true, int[]? sizes = null)
    {
        // Plain values before the first row with columns come before the table.
        var lines = grid.Rows;
        var start = 0;
        while (start < lines.Length && lines[start].Cells is null) writer.WriteLine(lines[start++].Text);
        if (start == lines.Length) return sizes;
        lines = lines[start..];
        var (columns, right, wrap) = (grid.Names, grid.Right, grid.Wrap);
        if (columns.Length == 0) { writer.WriteLine(); return sizes; }
        var cells = lines.Select(static line => line.Cells).ToArray();
        var widths = new List<int>();
        var room = _width;
        // A table that is too wide keeps its first columns whole, shortens the next one and drops the rest.
        for (var column = 0; column < columns.Length && room > 0; column++)
        {
            var wanted = Math.Max(columns[column].Length, cells.Where(static row => row is not null).Max(row => row![column].Length));
            if (sizes is not null) wanted = sizes[column];
            widths.Add(Math.Min(wanted, room));
            room -= wanted + 1;
        }
        string Line(IEnumerable<string> texts) => ConsoleSink.Line(texts, widths, right);
        if (first) writer.WriteLine();
        foreach (var line in heading) writer.WriteLine(line);
        if (header)
        {
            // Unlike values, headers that are too long continue on the next line.
            var names = widths.Select((size, column) => Wrap(columns[column], size)).ToArray();
            for (var line = 0; line < names.Max(static name => name.Count); line++) writer.WriteLine(Line(names.Select(name => line < name.Count ? name[line] : "")).TrimEnd());
            writer.WriteLine(Line(widths.Select((size, column) => new string('-', Math.Min(size, columns[column].Length)))));
        }
        for (var index = 0; index < lines.Length; index++)
        {
            if (cells[index] is not { } row) { writer.WriteLine(lines[index].Text); continue; }
            if (!wrap) { writer.WriteLine(Line(row)); continue; }
            var parts = row.Take(widths.Count).Select((text, column) => Wrap(text, widths[column])).ToArray();
            var tall = parts.Max(static part => part.Count);
            for (var line = 0; line < tall; line++)
            {
                var text = Line(parts.Select(part => line < part.Count ? part[line] : ""));
                var kept = text.TrimEnd();
                // A row of one line keeps the spaces of its last value, and an empty line among several columns is one space.
                if (tall == 1) kept = right[widths.Count - 1] ? text : kept.PadRight(text.Length - (widths.Count < right.Length ? widths[^1] - parts[^1][0].Length : 0));
                else if (kept.Length == 0 && widths.Count > 1) kept = " ";
                writer.WriteLine(kept);
            }
        }
        if (last) writer.WriteLine();
        return widths.ToArray();
    }

    /// <summary>One line of a table.</summary>
    private static string Line(IEnumerable<string> texts, IReadOnlyList<int> widths, bool[] right) => string.Join(" ", texts.Take(widths.Count).Select((text, column) =>
    {
        // A number keeps its last digits.
        var fitted = right[column] && text.Length > widths[column] ? widths[column] == 1 ? text[^1..] : "…" + text[(text.Length - widths[column] + 1)..] : Fit(text, widths[column]);
        return right[column] ? fitted.PadLeft(widths[column]) : column == right.Length - 1 ? fitted : fitted.PadRight(widths[column]);
    }));

    internal static int Width()
    {
        try { return Console.IsOutputRedirected || Console.WindowWidth <= 0 ? PsHost.Unseen.Buffer.Width : Console.WindowWidth; }
        catch (IOException) { return PsHost.Unseen.Buffer.Width; }
    }

    /// <summary>The width of a text or file. PowerShell asks .NET for it, which knows no width when the output of a Windows program goes elsewhere or there is no terminal at all.</summary>
    internal static int TextWidth()
    {
        try { return Console.WindowWidth is > 0 and var width ? width : 120; }
        catch (IOException) { return 120; }
    }

    /// <summary>The text PowerShell would show for these results.</summary>
    /// <param name="broken">False leaves out the line ends between the items, but not those inside a text.</param>
    internal static string Render(IEnumerable<object?> items, int width = 0, bool broken = true)
    {
        using var writer = broken ? new StringWriter() : new Unbroken();
        var console = new ConsoleSink(writer, width > 0 ? width : TextWidth());
        foreach (var item in items) console.Write(item);
        console.Flush();
        return writer.ToString();
    }

    private sealed class Unbroken : StringWriter
    {
        public override void WriteLine() { }
        public override void WriteLine(string? value) => Write(value);
    }
}

internal sealed partial class CommandStage
{
    /// <summary>Format-Table and Format-List.</summary>
    private void Layout(bool table)
    {
        var rows = Inputs().Where(static item => item is not (null or PsNothing or IDictionary { Count: 0 })).Select(static item => item!).ToList();
        if (rows.Count == 0) return;
        if (!Has("Property") && (table ? rows[0] is TimeSpan : rows[0] is FileSystemInfo or IRow { Listed: null } or PsPathInfo or System.Diagnostics.Process))
            throw RuntimeException.Unsupported($"{name} without the properties to show is not supported for [{Ps.TypeName(rows[0].GetType())}] in a compiled script. Name the properties with -Property.");
        // Without fixed widths, services are a table like any other.
        var services = table && On("AutoSize") && !Has("Property") && rows[0] is ServiceController;
        if (!services && !Has("Property") && rows[0] is not IDictionary && !ConsoleSink.IsCustom(rows[0]) && (table || rows[0] is not IRow)) { Next.Write(new PsFormatted(console => { foreach (var row in rows) console.Write(row); console.Flush(); })); return; }
        if (!table || rows[0] is not (Hashtable or System.Collections.Specialized.OrderedDictionary)) rows = rows.SelectMany(static row => row is IDictionary entries ? PSCustomObject.Entries(entries) : new[] { row }).ToList();
        var (wrap, header) = (On("Wrap"), !On("HideTableHeaders"));
        if (!table)
        {
            // A plain value has no properties to list, so it is written as it is.
            var lists = rows.Select(row => ConsoleSink.IsPlain(row) ? (ConsoleSink.Line(row), System.Array.Empty<(string, string)>()) : ("", ConsoleSink.Read(row, Columns(row, int.MaxValue)))).ToArray<(string Text, (string, string)[] Values)>();
            Next.Write(new PsFormatted(console =>
            {
                var started = false;
                foreach (var (text, values) in lists)
                {
                    if (text.Length > 0) { console.Plain(text); continue; }
                    if (!started) console.Blank();
                    started = true;
                    console.List(values);
                }
                if (!started && lists.All(static item => item.Text.Length == 0)) console.Blank();
            }));
            return;
        }
        if (!Has("Property") && !Has("GroupBy") && (rows[0] is CimInstance managed ? managed.Schema.Table : (rows[0] as PSCustomObject)?.Table) is { } view)
        {
            var known = ConsoleSink.Read(rows, ConsoleSink.Columns(view), wrap);
            Next.Write(new PsFormatted(console => console.Table(known, System.Array.Empty<string>(), header, sizes: On("AutoSize") ? null : ConsoleSink.Sizes(view, console.Room))));
            return;
        }
        if (!Has("GroupBy"))
        {
            var grid = ConsoleSink.Read(rows, services ? ConsoleSink.Columns("Status,Name,DisplayName") : Columns(rows.FirstOrDefault(static row => !ConsoleSink.IsPlain(row)) ?? rows[0], 10), wrap);
            Next.Write(new PsFormatted(console => console.Table(grid, System.Array.Empty<string>(), header)));
            return;
        }
        var groups = new List<(ConsoleSink.Grid Grid, string[] Heading)>();
        for (var (start, index) = (0, 1); index <= rows.Count; index++)
        {
            var (label, value, _) = Property(rows[start], this["GroupBy"]);
            if (index < rows.Count && Ps.Same(Property(rows[index], this["GroupBy"]).Value, value)) continue;
            groups.Add((ConsoleSink.Read(rows.GetRange(start, index - start), Columns(rows[start], 10), wrap), new[] { $"   {label}: {Ps.Str(value)}", "" }));
            start = index;
        }
        Next.Write(new PsFormatted(console => { for (var index = 0; index < groups.Count; index++) console.Table(groups[index].Grid, groups[index].Heading, header, last: index == groups.Count - 1); }));
    }

    private List<ConsoleSink.Column> Columns(object first, int limit)
    {
        var result = new List<ConsoleSink.Column>();
        var hidden = first is FileSystemInfo or System.Diagnostics.Process;
        var names = hidden ? System.Array.Empty<string>() : first is IDictionary ? new[] { "Name", "Value" } : Members.Names(first).ToArray();
        if (!Has("Property")) return (first is IDictionary ? names : ConsoleSink.Listed(first)).Take(limit).Select(static name => new ConsoleSink.Column(name, item => Members.Get(item, name))).ToList();
        foreach (var wanted in Ps.Array(this["Property"]))
        {
            if (wanted is string text)
            {
                var found = WildcardChars(text) ? hidden ? throw RuntimeException.Unsupported("Name the properties to show instead of using a wildcard.") : names.Where(name => Ps.Wildcard(text).IsMatch(name)).ToArray()
                    : new[] { Label(first, text) };
                result.AddRange(found.Select(static name => new ConsoleSink.Column(name, item => Read(item, name))));
                continue;
            }
            object? Option(string key) => wanted is IDictionary table ? table.Keys.Cast<object>().FirstOrDefault(item => key.StartsWith(Ps.Str(item), StringComparison.OrdinalIgnoreCase)) is { } match ? table[match] : null : null;
            if (Option("Width") is not null) throw RuntimeException.Unsupported("A column width is not supported in a compiled script yet.");
            var align = Option("Alignment") is { } side ? Ps.Str(side) : null;
            if (align?.Equals("Center", StringComparison.OrdinalIgnoreCase) == true) throw RuntimeException.Unsupported("Centered columns are not supported in a compiled script yet.");
            result.Add(new(Property(first, wanted).Name, item => Property(item, wanted).Value, Option("FormatString") is { } format ? Ps.Str(format) : null, align is null ? null : align.Equals("Right", StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    /// <summary>A folder has no Length, although PowerShell answers 1 when a script asks for it directly.</summary>
    private static object? Read(object? item, string name) => item is FileSystemInfo && !Members.Has(item, name) ? null : Members.Get(item, name);

    /// <summary>The property's own spelling, which PowerShell shows whatever the script wrote.</summary>
    private static string Label(object? item, string name) => (item switch
    {
        null => null,
        FileSystemInfo => item.GetType().GetProperties().FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name,
        System.Diagnostics.Process => Processes.Names.Concat(item.GetType().GetProperties().Select(static property => property.Name)).FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)),
        IDictionary => new[] { "Name", "Value" }.FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)),
        _ => Members.Names(item).FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase))
    }) ?? name;
}
