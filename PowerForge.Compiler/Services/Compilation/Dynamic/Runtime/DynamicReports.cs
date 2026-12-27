#nullable enable
using System.Collections;
using System.IO.Compression;
using System.Net;

namespace PowerForge.Generated.Dynamic;

internal sealed partial class CommandStage
{
    private void ToHtml()
    {
        if (Has("InputObject")) foreach (var item in Inputs()) AddRow(item);
        void Lines(string parameter) { if (Has(parameter)) foreach (var line in Ps.Items(this[parameter])) Next.Write(Ps.Str(line)); }
        if (!On("Fragment"))
        {
            Next.Write("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\"  \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\">");
            Next.Write("<html xmlns=\"http://www.w3.org/1999/xhtml\">");
            Next.Write("<head>");
            // A script that writes the head itself also writes the title.
            if (Has("Head")) Lines("Head"); else Next.Write($"<title>{(Has("Title") ? WebUtility.HtmlEncode(Ps.Str(this["Title"])) : "HTML TABLE")}</title>");
            if (Has("CssUri")) Next.Write($"<link rel=\"stylesheet\" type=\"text/css\" href=\"{Ps.Str(this["CssUri"])}\" />");
            Next.Write("</head><body>");
            Lines("Body");
        }
        Lines("PreContent");
        Next.Write("<table>");
        for (var index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            if (AsList)
            {
                if (index > 0) Next.Write("<tr><td><hr></td></tr>");
                foreach (var (name, value) in row) Next.Write($"<tr><td>{name}:</td><td>{value}</td></tr>");
                continue;
            }
            if (index == 0)
            {
                Next.Write($"<colgroup>{string.Concat(row.Select(static _ => "<col/>"))}</colgroup>");
                Next.Write($"<tr>{string.Concat(row.Select(static cell => $"<th>{cell.Name}</th>"))}</tr>");
            }
            Next.Write($"<tr>{string.Concat(row.Select(static cell => $"<td>{cell.Value}</td>"))}</tr>");
        }
        Next.Write("</table>");
        Lines("PostContent");
        if (!On("Fragment")) Next.Write("</body></html>");
    }

    private readonly List<(string Name, string Value)[]> _rows = new();
    private object?[]? _shown;
    private bool AsList => Has("As") && Ps.Str(this["As"]).Equals("List", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads what a row of ConvertTo-Html shows when the object arrives, because it can change afterwards. The first object decides the columns.</summary>
    private void AddRow(object? row)
    {
        if (row is null or PsNothing) return;
        if (row is System.Collections.Specialized.OrderedDictionary && !Has("Property")) throw RuntimeException.Unsupported("ConvertTo-Html with an ordered dictionary is not supported in a compiled script. Convert it to [pscustomobject] first.");
        static string Safe(object? value) => WebUtility.HtmlEncode(value is null ? "" : value is IFormattable number and not Enum ? Ps.Text(number, System.Globalization.CultureInfo.CurrentCulture) : Ps.Str(value));
        var columns = AsList ? null : _shown;
        columns ??= Has("Property")
            ? Ps.Array(this["Property"]).SelectMany(wanted => wanted is string text && IsPattern(text) ? Members.Names(row).Where(name => Ps.Wildcard(text).IsMatch(name)).Cast<object?>() : new object?[] { wanted is string plain ? Label(row, plain) : wanted }).ToArray()
            : row is string ? new object?[] { "Length" } : row is IDictionary table ? table.Keys.Cast<object>().Select(Ps.Str).ToArray() : Ps.IsNumber(row) ? new object?[] { "*" } : Members.Names(row).ToArray();
        _shown ??= columns;
        _rows.Add(columns.Select(wanted => wanted is "*" ? ("*", Safe(row)) : Property(row, wanted) is var found ? (Safe(found.Name), Safe(found.Value)) : default).ToArray());
    }

    private StreamWriter? _copy;
    private ConsoleSink? _copied;
    /// <summary>-WhatIf on the calling function, so there is no file.</summary>
    private bool _shows;
    private object? _previous;
    private bool _any;

    /// <summary>Passes each value on as it arrives, so that a later command can stop the ones before.</summary>
    private void Tee(object? value)
    {
        if (Has("Variable")) _items.Add(value);
        else if (Has("FilePath") || Has("LiteralPath"))
        {
            if (_copied is null && !_shows && !(_shows = !Goes("Output to File", Ps.Str(Has("FilePath") ? this["FilePath"] : this["LiteralPath"])))) NoQuestion();
            if (!_shows) try
            {
                _copied ??= new ConsoleSink(_copy = new StreamWriter(Full(Ps.Str(Has("FilePath") ? this["FilePath"] : this["LiteralPath"])), On("Append"), Files.Encoding(this["Encoding"])), ConsoleSink.TextWidth());
                _copied.Write(value);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RuntimeException(error.Message, error); }
        }
        Next.Write(value);
    }

    private void EndTee()
    {
        CloseCopy();
        // Without input, the variable keeps what it had.
        if (Has("Variable") && _items.Count > 0) scope.Cell(Ps.Str(this["Variable"])).Set(_items.Count == 1 ? _items[0] : _items.ToArray());
    }

    private void CloseCopy()
    {
        try { _copied?.Flush(); }
        finally { _copy?.Dispose(); (_copied, _copy) = (null, null); }
    }

    internal override void Abort() => CloseCopy();

    private void Unique(object? value)
    {
        var ignore = On("CaseInsensitive");
        // PowerShell never treats null as a repetition, and lets the later value decide how the two are compared.
        if (_any && _previous is not null && (On("AsString")
                ? string.Equals(Ps.Str(value), Ps.Str(_previous), ignore ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture)
                : Ps.Same(value, _previous, sensitive: !ignore))) return;
        (_any, _previous) = (true, value);
        Next.Write(value);
    }

    private void Pack()
    {
        NoPreview();
        var target = Full(Ps.Str(this["DestinationPath"]));
        if (!Path.HasExtension(target)) target += ".zip";
        var sources = (HasInput && _fromPipeline ? _items : Ps.Items(Has("LiteralPath") ? this["LiteralPath"] : this["Path"]))
            .SelectMany(item => item is FileSystemInfo known ? new[] { known } : Find(Ps.Str(item), Has("LiteralPath"), true).Where(entry => Has("LiteralPath") || !IsPattern(Ps.Str(item)) || !Hidden(entry)).ToArray()).ToList();
        if (sources.Count == 0) return;
        if (File.Exists(target) && !On("Force") && !On("Update")) { Fail($"The archive file {target} already exists. Use the -Update parameter to update the existing archive file or use the -Force parameter to overwrite the existing archive file."); return; }
        var level = Has("CompressionLevel") ? (CompressionLevel)Ps.Convert(this["CompressionLevel"], typeof(CompressionLevel)) : CompressionLevel.Optimal;
        static bool Hidden(FileSystemInfo item) => (item.Attributes & FileAttributes.Hidden) != 0;
        // PowerShell reports a hidden file that is named, and still adds it.
        foreach (var source in sources) if (source is FileInfo && Hidden(source)) Fail($"Could not find item {source.FullName}.");
        // Hidden files and folders inside a folder are left out, and so are linked folders, which could lead back here. An empty folder is only kept inside another one.
        var found = new List<(string Name, string? File)>();
        void Add(FileSystemInfo item, string folder, bool inside)
        {
            var name = folder + item.Name;
            if (item is FileInfo) { if (!item.FullName.Equals(target, Files.Comparison)) found.Add((name, item.FullName)); return; }
            var children = Files.Children(item.FullName).Where(static child => child is not DirectoryInfo { LinkTarget: not null }).OrderBy(static child => child is DirectoryInfo).ToArray();
            if (children.Length == 0 && inside) found.Add((name + "/", null));
            foreach (var child in children) if (!Hidden(child)) Add(child, name + "/", true);
        }
        var packed = false;
        Attempt(() =>
        {
            foreach (var source in sources) Add(source, "", false);
            if (!On("Update")) File.Delete(target);
            if (found.Count == 0) return;
            using var archive = ZipFile.Open(target, On("Update") ? ZipArchiveMode.Update : ZipArchiveMode.Create);
            foreach (var (name, file) in found)
            {
                if (On("Update")) archive.GetEntry(name)?.Delete();
                if (file is null) archive.CreateEntry(name); else archive.CreateEntryFromFile(file, name, level);
            }
            packed = true;
        });
        if (packed && On("PassThru")) Next.Write(new FileInfo(target));
    }

    private void Unpack(object? value)
    {
        NoPreview();
        foreach (var (path, literal) in Paths(value))
        {
            var archive = Find(path, literal, true, $"The path '{path.Replace("{", "{{").Replace("}", "}}")}' either does not exist or is not a valid file system path.").FirstOrDefault();
            if (archive is null) continue;
            var folder = Full(Has("DestinationPath") ? Ps.Str(this["DestinationPath"]) : Path.GetFileNameWithoutExtension(archive.Name));
            Attempt(() =>
            {
                Directory.CreateDirectory(folder);
                using var source = ZipFile.OpenRead(archive.FullName);
                foreach (var entry in source.Entries)
                {
                    var file = Path.GetFullPath(Path.Combine(folder, entry.FullName));
                    if (!file.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException($"The archive has a file that would be written outside '{folder}': {entry.FullName}");
                    // A link inside the folder could lead anywhere.
                    for (var place = file; place.Length > folder.Length; place = Path.GetDirectoryName(place)!)
                        if (new FileInfo(place).LinkTarget is not null) throw new IOException($"The archive has a file that would be written through the link '{place}': {entry.FullName}");
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(file); continue; }
                    if (File.Exists(file) && !On("Force"))
                    {
                        Fail($"Failed to create file '{file}' while expanding the archive file '{archive.FullName}' contents as the file '{file}' already exists. Use the -Force parameter if you want to overwrite the existing directory '{file}' contents when expanding the archive file.");
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    entry.ExtractToFile(file, On("Force"));
                    if (On("PassThru")) Next.Write(new FileInfo(file));
                }
            });
        }
    }

    private void OpenItems(object? value)
    {
        NoQuestion();
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, literal, true))
            {
                if (!Goes("Invoke Item", $"Item: {item.FullName}")) continue;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.FullName) { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception error) { Fail(error.Message, error); }
            }
    }
}
