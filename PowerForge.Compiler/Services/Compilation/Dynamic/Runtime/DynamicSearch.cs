#nullable enable
using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PowerForge.Generated.Dynamic;

/// <summary>What Select-String returns.</summary>
internal sealed class PsMatchInfo : IRow
{
    private const string Stream = "InputStream";
    public bool IgnoreCase { get; init; }
    public ulong LineNumber { get; init; }
    public string Line { get; init; } = "";
    public string Filename => Path == Stream ? Stream : System.IO.Path.GetFileName(Path);
    public string Path { get; init; } = Stream;
    public string Pattern { get; init; } = "";
    public Match[] Matches { get; init; } = System.Array.Empty<Match>();

    public string RelativePath(string directory)
        => Path != Stream && System.IO.Path.GetRelativePath(directory, Path) is var relative && !relative.StartsWith("..", StringComparison.Ordinal) ? relative : Path;

    public override string ToString() => Path == Stream ? Line : $"{Path}:{LineNumber}:{Line}";
    string? IRow.Header => null;
    string IRow.Row() => Path == Stream ? Line : $"{RelativePath(Environment.CurrentDirectory)}:{LineNumber}:{Line}";
}

internal sealed partial class CommandStage
{
    private bool _done;

    // Select-String

    private void Search(object? value)
    {
        if (!Has("Pattern")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: Pattern.");
        var texts = Ps.Items(this["Pattern"]).Select(Ps.Str).ToArray();
        var options = On("CaseSensitive") ? RegexOptions.None : RegexOptions.IgnoreCase;
        Regex[]? patterns;
        try { patterns = On("SimpleMatch") ? null : texts.Select(text => new Regex(text, options)).ToArray(); }
        catch (ArgumentException error) { throw new RuntimeException($"The string {texts[0]} is not a valid regular expression: {error.Message}", error); }

        PsMatchInfo? Try(string line, int number, string? path)
        {
            for (var index = 0; index < texts.Length; index++)
            {
                var matches = System.Array.Empty<Match>();
                var hit = patterns is null ? line.Contains(texts[index], On("CaseSensitive") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                    : (matches = On("AllMatches") ? patterns[index].Matches(line).ToArray() : patterns[index].Match(line) is { Success: true } one ? new[] { one } : matches).Length > 0;
                if (hit) return On("NotMatch") ? null : Result(index, matches);
            }
            // With -NotMatch, a line counts when none of the patterns is in it.
            return On("NotMatch") ? Result(0, System.Array.Empty<Match>()) : null;
            PsMatchInfo Result(int index, Match[] matches) => new() { IgnoreCase = !On("CaseSensitive"), Line = line, LineNumber = (ulong)number, Pattern = texts[index], Matches = matches, Path = path ?? "InputStream" };
        }
        void Found(PsMatchInfo match)
        {
            Next.Write(On("Quiet") && !On("List") ? Ps.True : On("Raw") ? match.Line : match);
        }

        if (_done) return;
        if (Has("InputObject") || _fromPipeline && HasInput && value is not FileInfo)
        {
            var given = Has("InputObject") ? this["InputObject"] : value;
            // What another search found is searched by its line, and stays as it is. A list given by name is one text.
            var earlier = given as PsMatchInfo;
            if (Try(earlier?.Line ?? Ps.Str(given), ++_seen, null) is { } match) { _done = On("Quiet"); Found(earlier ?? match); }
            return;
        }
        if (value is not FileInfo && !Has("LiteralPath") && !Has("Path")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: Path.");
        var encoding = Files.Encoding(this["Encoding"]);
        var answered = false;
        foreach (var (path, literal) in Paths(value is FileInfo ? value : this["Path"]))
            foreach (var file in Find(path, literal, false).OfType<FileInfo>())
            {
                if (answered) return;
                Attempt(() =>
                {
                    var number = 0;
                    PsMatchInfo? only = null;
                    foreach (var line in File.ReadLines(file.FullName, encoding))
                    {
                        if (Try(line, ++number, file.FullName) is not { } match) continue;
                        if (On("Quiet") || On("List")) { only = match; break; }
                        Found(match);
                    }
                    // The file is closed by now, so the next command can change or remove it.
                    if (only is null) return;
                    answered = On("Quiet");
                    Found(only);
                });
            }
        if (On("Quiet") && !answered) Next.Write(On("List") ? null : Ps.False);
    }

    // Compare-Object

    private sealed record Entry(object? Item, object?[] Keys);

    private void Compare()
    {
        var given = HasInput && _fromPipeline ? _items.ToArray() : this["DifferenceObject"] is { } other ? Ps.Array(other) : throw new RuntimeException("Cannot bind argument to parameter 'DifferenceObject' because it is null.");
        var known = this["ReferenceObject"] is { } first ? Ps.Array(first) : throw new RuntimeException("Cannot bind argument to parameter 'ReferenceObject' because it is null.");
        var wanted = Has("Property") ? Ps.Array(this["Property"]) : null;
        Entry Read(object? item) => new(item, wanted is null ? new[] { item } : wanted.Select(property => Property(item, property).Value).ToArray());
        var references = new Queue<Entry>(known.Select(Read));
        var window = Has("SyncWindow") ? Number("SyncWindow") : int.MaxValue;
        var (missing, added) = (new List<Entry>(), new List<Entry>());
        bool Match(Entry a, Entry b) => a.Keys.Zip(b.Keys).All(pair => Alike(pair.First, pair.Second, On("CaseSensitive")));
        Entry? Take(Entry entry, List<Entry> waiting)
        {
            var at = waiting.FindIndex(item => Match(item, entry));
            if (at < 0) return null;
            var found = waiting[at];
            waiting.RemoveAt(at);
            return found;
        }
        void Send(Entry entry, string side)
        {
            if (side == "==" ? !On("IncludeEqual") && !On("ExcludeDifferent") : On("ExcludeDifferent")) return;
            var result = new PSCustomObject();
            if (wanted is null) result["InputObject"] = entry.Item;
            else for (var index = 0; index < wanted.Length; index++) result[wanted[index] is string label ? Label(entry.Item, label) : Property(entry.Item, wanted[index]).Name] = entry.Keys[index];
            result["SideIndicator"] = side;
            Next.Write(result);
        }
        void Wait(Entry entry, List<Entry> waiting, string side)
        {
            if (window <= 0) { Send(entry, side); return; }
            while (waiting.Count >= window) { Send(waiting[0], side); waiting.RemoveAt(0); }
            waiting.Add(entry);
        }
        // Both lists are read side by side, so the order of the results depends on how far apart equal items are.
        void Step(Entry? difference)
        {
            references.TryDequeue(out var reference);
            if (reference is not null && difference is not null && Match(reference, difference)) { Send(reference, "=="); return; }
            if (difference is not null && Take(difference, missing) is { } known) { Send(known, "=="); difference = null; }
            if (reference is not null && Take(reference, added) is not null) { Send(reference, "=="); reference = null; }
            if (difference is not null) Wait(difference, added, "=>");
            if (reference is not null) Wait(reference, missing, "<=");
        }
        foreach (var item in given) Step(Read(item));
        while (references.Count > 0) Step(null);
        foreach (var entry in added) Send(entry, "=>");
        foreach (var entry in missing) Send(entry, "<=");
    }

    /// <summary>Objects that have no order of their own are compared by their text, so two custom objects are always alike.</summary>
    private static bool Alike(object? left, object? right, bool sensitive)
    {
        (left, right) = (Ps.N(left), Ps.N(right));
        if (left is null || right is null) return left is null && right is null;
        if (left is string or bool or char or Enum || Ps.IsNumber(left) || left is IComparable && left.GetType() == right.GetType()) return Ps.Same(left, right, sensitive);
        static string Written(object value) => value is PSCustomObject ? "" : value is string or IFormattable ? Ps.Str(value) : value.ToString() ?? "";
        return string.Compare(Written(left), Written(right), CultureInfo.CurrentCulture, sensitive ? CompareOptions.None : CompareOptions.IgnoreCase) == 0;
    }
}
