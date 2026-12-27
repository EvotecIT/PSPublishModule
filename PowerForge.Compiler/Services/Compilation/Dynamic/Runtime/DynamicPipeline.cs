#nullable enable
using System.Collections;
using System.Globalization;

namespace PowerForge.Generated.Dynamic;

/// <summary>Where a statement writes its results.</summary>
internal abstract class Out
{
    public abstract void Write(object? value);

    /// <summary>Results go straight to the console, so a program may write there itself.</summary>
    internal virtual bool IsConsole => false;

    internal void WriteAll(object? value)
    {
        if (value is null or string) { Write(value); return; }
        foreach (var item in Ps.Items(value)) Write(item);
    }
}

internal interface ISink { void Flush(); }

/// <summary>Collects output for an assignment or an expression: nothing, one value, or an array.</summary>
internal sealed class Collector : Out
{
    private object? _first;
    private List<object?>? _items;
    private int _count;

    public override void Write(object? value)
    {
        if (_count++ == 0) _first = value;
        else (_items ??= new List<object?> { _first }).Add(value);
    }

    internal object? Result() => _count switch { 0 => PsNothing.Value, 1 => _first, _ => _items!.ToArray() };
    internal object?[] ToArray() => _count switch { 0 => System.Array.Empty<object?>(), 1 => new[] { _first }, _ => _items!.ToArray() };
}

/// <summary>One command in a running pipeline.</summary>
internal abstract class Stage : Out
{
    internal Out Next { get; set; } = null!;
    internal bool HasInput { get; set; }
    internal bool Started { get; private set; }
    internal bool Finished { get; private set; }

    internal void Start()
    {
        if (Started) return;
        Started = true;
        Begin();
    }

    internal void Finish()
    {
        Start();
        Finished = true;
        End();
    }

    /// <summary>Binds the arguments. Every command does this before the first one starts.</summary>
    internal virtual void Prepare() { }
    protected virtual void Begin() { }
    protected virtual void End() { }

    /// <summary>Cleans up a command that an error, or a later command with enough input, keeps from finishing.</summary>
    internal virtual void Abort() { }

    /// <summary>Starts a command when the one before it already writes something while it starts itself.</summary>
    internal sealed class Entrance(Stage stage) : Out
    {
        public override void Write(object? value) { stage.Start(); stage.Write(value); }
    }
}

internal static class Pipe
{
    internal static void Run(Out output, Action<Out>? source, params Stage[] stages)
    {
        for (var index = 0; index < stages.Length; index++)
        {
            stages[index].Next = index + 1 < stages.Length ? new Stage.Entrance(stages[index + 1]) : output;
            stages[index].HasInput = index > 0 || source is not null;
        }
        var from = 0;
        try
        {
            foreach (var stage in stages) stage.Prepare();
            try
            {
                foreach (var stage in stages) stage.Start();
                for (var index = 0; index + 1 < stages.Length; index++) stages[index].Next = stages[index + 1];
                source?.Invoke(stages[0]);
            }
            catch (PsStopPipeline stop) when (System.Array.IndexOf(stages, stop.Owner) >= 0) { from = System.Array.IndexOf(stages, stop.Owner); }
            for (var index = from; index < stages.Length; index++)
            {
                try { if (!stages[index].Finished) stages[index].Finish(); }
                // The commands before the one that has enough input do not finish.
                catch (PsStopPipeline stop) when (System.Array.IndexOf(stages, stop.Owner) >= index) { index = System.Array.IndexOf(stages, stop.Owner) - 1; }
            }
        }
        finally
        {
            foreach (var stage in stages) if (!stage.Finished) stage.Abort();
        }
    }

    internal static object? Capture(Action<Out> body)
    {
        var collector = new Collector();
        try { body(collector); }
        catch (PsLeaving leaving) { leaving.Items.InsertRange(0, collector.ToArray()); throw; }
        return collector.Result();
    }

    internal static object?[] CaptureArray(Action<Out> body)
    {
        var collector = new Collector();
        try { body(collector); }
        // A list that is not finished is lost.
        catch (PsLeaving leaving) { leaving.Items.Clear(); throw; }
        return collector.ToArray();
    }
}

/// <summary>Where-Object with a condition compiled into the calling code.</summary>
internal sealed class WhereStage(Cell item, Func<bool> test) : Stage
{
    public override void Write(object? value)
    {
        var (before, assigned) = (item.Assigned ? item.Raw() : null, item.Assigned);
        item.Set(value);
        bool keep;
        try { keep = test(); }
        finally { item.Restore(before, assigned); }
        if (keep) Next.Write(value);
    }
}

/// <summary>ForEach-Object with its blocks compiled into the calling code.</summary>
internal sealed class ForEachStage(Cell item, Action<Out>? begin, Action<Out> process, Action<Out>? end) : Stage
{
    /// <summary>It runs script blocks, not a member of each item.</summary>
    internal bool HasBlocks { get; init; }

    /// <summary>Fills in the blocks that the call leaves out and the script has a default for.</summary>
    internal void Complete(Scope scope, string command)
    {
        if (begin is null && Defaults.Block(scope, command, "Begin") is { } first) begin = output => first.Here(scope, null, output);
        if (end is null && Defaults.Block(scope, command, "End") is { } last) end = output => last.Here(scope, null, output);
    }

    protected override void Begin() => begin?.Invoke(Next);

    public override void Write(object? value)
    {
        var (before, assigned) = (item.Assigned ? item.Raw() : null, item.Assigned);
        item.Set(value);
        try { process(Next); }
        finally { item.Restore(before, assigned); }
    }

    protected override void End()
    {
        if (!HasInput) process(Next);
        end?.Invoke(Next);
    }
}

/// <summary>A built-in command. It binds its arguments first, then receives pipeline input.</summary>
internal sealed partial class CommandStage(string name, Scope scope, Arguments arguments) : Stage
{
    internal static Stage Run(string name, Scope scope, Arguments arguments) => Kept.Watch(scope, new CommandStage(name, scope, arguments), arguments, name, Declared(name));

    /// <summary>The lines of the files that a switch statement reads.</summary>
    internal static IEnumerable<object?> Lines(object? files) => Ps.Items(files).SelectMany(static file => File.ReadLines(Full(Ps.Str(file))));

    private static readonly Dictionary<string, Parameter[]> Parsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<object?> _items = new();
    private Dictionary<string, object?> _bound = null!;
    private string? _pipeline;
    private bool _fromPipeline;
    private int _seen;

    internal static Parameter[] Declared(string name)
    {
        if (Parsed.TryGetValue(name, out var ready)) return ready;
        var result = new List<Parameter>();
        foreach (var part in DynamicCommandTable.Commands[name].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = part.TrimEnd('!', '|', '+', '*', '=');
            var at = text.IndexOf('@');
            var names = (at < 0 ? text : text[..at]).Split('/');
            result.Add(new Parameter(names[0])
            {
                Aliases = names[1..],
                Switch = part.Contains('!'), Pipeline = part.Contains('|'), Remaining = part.Contains('*'), Mandatory = part.Contains('+'), Validate = part.Contains('=') ? static (_, name, value) => Checks.NotEmpty(name, value) : null,
                Position = at < 0 ? int.MaxValue : int.Parse(text[(at + 1)..], CultureInfo.InvariantCulture)
            });
        }
        result.AddRange(Kept.Common.Where(common => !result.Any(item => item.Matches(common.Name))).ToArray());
        return Parsed[name] = result.ToArray();
    }

    /// <summary>Without this check, a selection that turned out empty could stand for everything there is.</summary>
    private static string? Refused(object? value) => value switch
    {
        null => "null",
        string text => text.Length == 0 ? "an empty string" : null,
        System.Collections.IList { Count: 0 } => "an empty array",
        System.Collections.IList items => items.Cast<object?>().Select(static item => Ps.N(item) is null ? "null" : item is "" ? "an empty string" : null).FirstOrDefault(static reason => reason is not null),
        _ => null
    };

    private object? this[string parameter] => _bound.TryGetValue(parameter, out var value) ? value : null;
    private bool Has(string parameter) => _bound.ContainsKey(parameter);
    private bool On(string parameter) => Ps.Truth(this[parameter]);
    private int Number(string parameter) => (int)Ps.Convert(this[parameter], typeof(int));
    private void Fail(Exception error) => Fail(error.Message, error);
    private void Fail(string message, Exception? inner = null) => scope.Script.Fail(scope, Has("ErrorAction") ? Ps.Preference(this["ErrorAction"]) : null, message, inner);

    internal override void Prepare()
    {
        var declared = Declared(name);
        _bound = arguments.Bind(name, declared, out _);
        Defaults.Fill(scope, name, declared, _bound);
        foreach (var item in declared)
            if ((item.Mandatory || item.Validate is not null) && _bound.TryGetValue(item.Name, out var value))
            {
                if (item.Mandatory && Refused(Ps.N(value)) is { } reason) throw new RuntimeException($"Cannot bind argument to parameter '{item.Name}' because it is {reason}.");
                item.Validate?.Invoke(scope, item.Name, Ps.N(value));
            }
        _pipeline = declared.FirstOrDefault(static item => item.Pipeline)?.Name;
        // Another way of naming the same thing leaves no place for input either.
        _fromPipeline = _pipeline is not null && !Has(_pipeline) && !(_pipeline == "Path" && Has("LiteralPath")) && !(name == "Start-Sleep" && Has("Milliseconds")) && !(name == "Select-String" && (Has("Path") || Has("LiteralPath")));
    }

    protected override void Begin()
    {
        if (name == "ForEach-Object") Steps();
        if (name == "Select-Object")
            foreach (var limit in new[] { "First", "Last", "Skip", "SkipLast", "Index" }.Where(Has))
                if (((int[])Ps.Convert(this[limit], typeof(int[]))).Where(static item => item < 0).Take(1).ToArray() is [var low])
                    throw new RuntimeException($"Cannot validate argument on parameter '{limit}'. The {low} argument is less than the minimum allowed range of 0. Supply an argument that is greater than or equal to 0 and then try the command again.");
        if (name == "Select-Object" && (Has("Index") && (Has("First") || Has("Last") || Has("Skip") || Has("SkipLast")) || Has("SkipLast") && (Has("First") || Has("Last")))) throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
        if (name == "Select-Object" && Has("First") && Number("First") == 0 && !Has("Last")) _seen = -1;
    }

    public override void Write(object? value)
    {
        if (!_fromPipeline)
        {
            if (name == "Invoke-Command") _items.Add(value);
            else if (name is not ("Measure-Command" or "Clear-Host")) Fail(Unbound);
        }
        // Without a name these would answer with everything there is.
        else if (value is null or "" && name is ("Get-Service" or "Get-Variable" or "Get-Command"))
            Fail("Cannot validate argument on parameter 'Name'. The argument is null or empty. Provide an argument that is not null or empty, and then try the command again.");
        else if (value is null && name is ("Get-Process" or "Get-PSDrive" or "Get-Date" or "Get-CimInstance" or "Get-Content" or "Remove-Variable")) Fail(Unbound);
        else if (value is null && name is ("Join-Path" or "Split-Path" or "Stop-Process" or "Wait-Process")) Fail($"Cannot bind argument to parameter '{_pipeline}' because it is null.");
        else Accept(value);
    }

    private PsScriptBlock[] _steps = System.Array.Empty<PsScriptBlock>();
    private PsScriptBlock? _last;

    /// <summary>Of several blocks, the first runs before the input. The last runs after it, when there are more than two and -End gives none.</summary>
    private void Steps()
    {
        var blocks = new[] { this["Begin"] }.Concat(Ps.Array(this["Process"]).SelectMany(Ps.Array)).Where(static item => item is not null)
            .Select(static item => item as PsScriptBlock ?? throw RuntimeException.Unsupported($"ForEach-Object needs a script block here in a compiled script, not a value of type [{Ps.TypeName(item!.GetType())}].")).ToList();
        _last = this["End"] as PsScriptBlock;
        if (_last is null && blocks.Count > 2) { _last = blocks[^1]; blocks.RemoveAt(blocks.Count - 1); }
        if (blocks.Count > 1) { blocks[0].Here(scope, null, Next); blocks.RemoveAt(0); }
        _steps = blocks.ToArray();
    }

    private void Accept(object? value)
    {
        switch (name)
        {
            case "Where-Object": if (Ps.Truth(Ps.N(((PsScriptBlock)this["FilterScript"]!).Here(scope, value)))) Next.Write(value); break;
            case "ForEach-Object": foreach (var step in _steps) step.Here(scope, value, Next); break;
            case "Select-Object" when !Whole: Select(value); break;
            case "Out-Null": break;
            case "Sort-Object" or "Group-Object" or "Measure-Object" or "Select-Object" or "Out-String" or "ConvertFrom-Json" or "ConvertTo-Json" or "Set-Content" or "Add-Content" or "Out-File" or "Format-Table" or "Format-List"
                or "Compare-Object" or "Set-Variable" or "New-Variable" or "Get-Random" or "Compress-Archive" or "Join-String": _items.Add(value); break;
            case "ConvertTo-Csv" or "Export-Csv": _items.Add(Row(value)); break;
            case "ConvertTo-Html": AddRow(value); break;
            case "Tee-Object": Tee(value); break;
            case "Get-Unique": Unique(value); break;
            default: Single(value); break;
        }
    }

    /// <summary>Select-Object has to see every item before it can write the first.</summary>
    private bool Whole => Has("Last") && !Has("First") || On("Unique");

    /// <summary>What Select-Object -SkipLast holds back until something follows it.</summary>
    private Queue<object?>? _late;
    private HashSet<int>? _places;

    private void Select(object? value)
    {
        if (_seen < 0) throw new PsStopPipeline(this);
        var position = _seen++;
        var skip = Has("Skip") ? Number("Skip") : 0;
        if (position < skip) return;
        if (Has("Last"))
        {
            // With both, the first ones go on at once and the last ones when there is nothing left.
            if (position - skip >= Number("First"))
            {
                (_late ??= new()).Enqueue(value);
                if (_late.Count > Number("Last")) _late.Dequeue();
                return;
            }
            Next.WriteAllOrOne(Project(value), Has("ExpandProperty"));
            if (Number("Last") == 0 && position - skip + 1 >= Number("First")) throw new PsStopPipeline(this);
            return;
        }
        if (Has("SkipLast"))
        {
            (_late ??= new()).Enqueue(value);
            if (_late.Count <= Number("SkipLast")) return;
            value = _late.Dequeue();
        }
        if (Has("Index"))
        {
            _places ??= ((int[])Ps.Convert(this["Index"], typeof(int[]))).ToHashSet();
            if (_places.Contains(position)) Next.WriteAllOrOne(Project(value), Has("ExpandProperty"));
            if (position >= _places.DefaultIfEmpty(-1).Max()) throw new PsStopPipeline(this);
            return;
        }
        Next.WriteAllOrOne(Project(value), Has("ExpandProperty"));
        if (Has("First") && position - skip + 1 >= Number("First")) throw new PsStopPipeline(this);
    }

    protected override void End()
    {
        // Input that a command has no use for doesn't make it run, except for those that do their work at the end.
        if (HasInput && !_fromPipeline && name is not ("Invoke-Command" or "Measure-Command" or "Clear-Host" or "New-Object" or "New-Guid" or "Get-Host" or "Set-StrictMode" or "Write-Color")) return;
        // A value given by name is one object, also when it is a list.
        if (name is "Where-Object" or "ForEach-Object" or "Select-Object" or "Sort-Object" or "Group-Object" or "Measure-Object" or "Tee-Object" or "Get-Unique" && (Has("InputObject") || name == "ForEach-Object" && !HasInput))
        {
            try { Accept(this["InputObject"]); }
            catch (PsStopPipeline stop) when (stop.Owner == this) { }
        }
        switch (name)
        {
            case "Sort-Object": Sort(); return;
            case "Group-Object": Group(); return;
            case "Measure-Object": Measure(); return;
            case "ForEach-Object": _last?.Here(scope, null, Next); return;
            case "Out-String": Next.Write(ConsoleSink.Render(Inputs(), Has("Width") ? Number("Width") : 0)); return;
            case "ConvertFrom-Json": FromJson(); return;
            case "ConvertTo-Json": ToJson(); return;
            case "Set-Content" or "Add-Content": WriteContent(name == "Add-Content"); return;
            case "Out-File": OutFile(); return;
            case "Format-Table" or "Format-List": Layout(name == "Format-Table"); return;
            case "Compare-Object": Compare(); return;
            case "Wait-Process": WaitProcesses(); return;
            case "ConvertTo-Csv" or "Export-Csv": ToCsv(name == "Export-Csv"); return;
            case "Set-Variable" or "New-Variable": SetVariables(name == "New-Variable"); return;
            case "Get-Random": Chance(); return;
            case "Join-String": JoinStrings(); return;
            case "ConvertTo-Html": ToHtml(); return;
            case "Tee-Object": EndTee(); return;
            case "Get-Unique": return;
            case "Compress-Archive": Pack(); return;
            case "Out-Host" or "Out-Default": if (Has("InputObject")) ToHost(this["InputObject"]); _host?.Flush(); return;
            case "Where-Object" or "Out-Null": return;
            case "Select-Object":
                if (!Whole)
                {
                    while (Has("Last") && _late is { Count: > 0 }) Next.WriteAllOrOne(Project(_late.Dequeue()), Has("ExpandProperty"));
                    return;
                }
                var chosen = _items.AsEnumerable();
                if (Has("Skip")) chosen = Has("Last") && !Has("First") ? chosen.SkipLast(Number("Skip")) : chosen.Skip(Number("Skip"));
                if (Has("SkipLast")) chosen = chosen.SkipLast(Number("SkipLast"));
                if (Has("Index")) { var places = ((int[])Ps.Convert(this["Index"], typeof(int[]))).ToHashSet(); chosen = chosen.Where((_, place) => places.Contains(place)); }
                if (Has("First")) chosen = chosen.Take(Number("First")).Concat(Has("Last") ? chosen.Skip(Number("First")).TakeLast(Number("Last")) : Enumerable.Empty<object?>());
                else if (Has("Last")) chosen = chosen.TakeLast(Number("Last"));
                var results = chosen.Select(Project).SelectMany(item => Has("ExpandProperty") && item is not PsNothing ? Ps.Items(item) : new[] { item }).ToList();
                if (On("Unique")) results = Distinct(results.Where(static item => item is not null), sensitive: true);
                foreach (var item in results) if (item is not PsNothing) Next.Write(item);
                return;
        }
        if (HasInput && _fromPipeline) return;
        if (_pipeline is not null && Has(_pipeline)) Single(this[_pipeline]);
        else Single(null);
    }

    private static List<object?> Distinct(IEnumerable<object?> items, bool sensitive)
    {
        var result = new List<object?>();
        foreach (var item in items)
            if (!result.Any(existing => existing is PSCustomObject a && item is PSCustomObject b
                ? a.Names.SequenceEqual(b.Names, StringComparer.OrdinalIgnoreCase) && a.Names.All(key => Ps.Same(a[key], b[key], sensitive)) : Ps.Same(existing, item, sensitive))) result.Add(item);
        return result;
    }

    /// <summary>Reads a property given by name, or computed by a script block or an expression table.</summary>
    private static (string Name, object? Value, bool? Descending) Property(object? item, object? wanted)
    {
        if (wanted is PsScriptBlock block) return (block.ToString().Trim(), block.WithItem(item), null);
        if (wanted is IDictionary table)
        {
            object? Key(params string[] keys) => keys.Where(table.Contains).Select(key => table[key]).FirstOrDefault();
            var expression = Key("Expression", "e");
            var value = expression is PsScriptBlock code ? code.WithItem(item) : Read(item, Ps.Str(expression));
            return (Ps.Str(Key("Name", "n", "Label", "l") ?? expression), value, table.Contains("Descending") ? Ps.Truth(table["Descending"]) : table.Contains("Ascending") ? !Ps.Truth(table["Ascending"]) : null);
        }
        var name = Ps.Str(wanted);
        if (item is null || !WildcardChars(name)) return (name, Read(item, name), null);
        var matches = Matching(item, name);
        if (matches.Length > 1) throw RuntimeException.Unsupported($"'{name}' names several properties here, which is not supported in a compiled script. Name the properties instead.");
        return matches.Length == 0 ? (name, null, null) : (matches[0], Read(item, matches[0]), null);
    }

    private object? Project(object? item)
    {
        if (Has("ExpandProperty"))
        {
            var property = Ps.Str(this["ExpandProperty"]);
            if (item is not null && WildcardChars(property) && Matching(item, property) is { Length: > 0 } matches)
            {
                if (matches.Length > 1) { Fail("Multiple properties cannot be expanded."); return PsNothing.Value; }
                property = matches[0];
            }
            if (Members.Has(item, property))
            {
                var expanded = Members.Get(item, property);
                // Nothing is written for null.
                if (expanded is null) return PsNothing.Value;
                if (expanded is IList list && list.Contains(null)) expanded = list.Cast<object?>().Where(static value => value is not null).ToArray();
                if (Has("Property") || Has("ExcludeProperty")) Attach(expanded, (PSCustomObject)Shape(item)!);
                return expanded;
            }
            Fail($"Property \"{property}\" cannot be found.");
            return PsNothing.Value;
        }
        return Shape(item);
    }

    /// <summary>Adds the other selected properties to what was expanded. PowerShell adds them to the object itself, not to a copy.</summary>
    private void Attach(object? expanded, PSCustomObject others)
    {
        foreach (var target in Ps.Items(expanded))
        {
            if (target is null) continue;
            // Excluding alone adds what is left, which nobody asked for by name.
            if (target is not PSCustomObject && !Has("Property")) continue;
            if (target is not PSCustomObject custom) throw RuntimeException.Unsupported($"Select-Object -Property with -ExpandProperty is not supported for a value of type [{Ps.TypeName(target.GetType())}] in a compiled script. Select a computed property instead.");
            foreach (var added in others.Names.ToArray())
                if (custom.Has(added)) Fail($"The property cannot be processed because the property \"{added}\" already exists."); else custom[added] = others[added];
        }
    }

    private static string[] Matching(object item, string pattern) => Ps.Wildcard(pattern) is var wildcard ? Members.Names(item).Where(name => wildcard.IsMatch(name)).ToArray() : System.Array.Empty<string>();

    private object? Shape(object? item)
    {
        var excluded = Has("ExcludeProperty") ? Ps.Array(this["ExcludeProperty"]).Select(static text => Ps.Wildcard(Ps.Str(text))).ToArray() : null;
        if (!Has("Property") && excluded is null) return item;
        var result = new PSCustomObject();
        foreach (var wanted in Has("Property") ? Ps.Array(this["Property"]) : new object?[] { "*" })
        {
            if (wanted is string text && WildcardChars(text))
            {
                var pattern = Ps.Wildcard(text);
                if (item is null) continue;
                foreach (var name in Members.Names(item)) if (pattern.IsMatch(name)) result[name] = Members.Get(item, name);
                continue;
            }
            var (label, value, _) = Property(item, wanted);
            if (item is not null && wanted is string) label = Label(item, label);
            result[label] = value;
        }
        if (excluded is not null) foreach (var name in result.Names.ToArray()) if (excluded.Any(pattern => pattern.IsMatch(name))) result.Remove(name);
        return result;
    }

    private static int Order(object? left, object? right)
    {
        if (left is string a && right is string b) return string.Compare(a, b, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        if (left is null || right is null) return left is null ? right is null ? 0 : -1 : 1;
        try { return Ps.Compare(left, right); }
        catch (RuntimeException) { return string.Compare(Ps.Str(left), Ps.Str(right), CultureInfo.CurrentCulture, CompareOptions.IgnoreCase); }
    }

    private void Sort()
    {
        var wanted = Has("Property") ? Ps.Array(this["Property"]) : null;
        var descending = On("Descending");
        var rows = _items.Where(static item => item is not null).Select(item => (Item: item, Keys: wanted is null ? new[] { (Value: item, Down: descending) }
            : wanted.Select(property => { var (_, value, down) = Property(item, property); return (Value: value, Down: down ?? descending); }).ToArray())).ToList();
        int Compare((object? Value, bool Down)[] left, (object? Value, bool Down)[] right)
        {
            for (var index = 0; index < left.Length; index++)
                if (Order(left[index].Value, right[index].Value) is var order && order != 0) return left[index].Down ? -order : order;
            return 0;
        }
        var sorted = rows.OrderBy(static row => row.Keys, Comparer<(object? Value, bool Down)[]>.Create(Compare)).ToList();
        for (var index = 0; index < sorted.Count; index++)
            if (!On("Unique") || index == 0 || Compare(sorted[index - 1].Keys, sorted[index].Keys) != 0) Next.Write(sorted[index].Item);
    }

    /// <summary>PowerShell compares lists and tables by the text of their type, so two of the same type are always alike.</summary>
    private static bool Alike(object? left, object? right)
        => left is IEnumerable and not string && right is IEnumerable and not string ? left.GetType() == right.GetType() : Ps.Same(left, right);

    /// <summary>A key as the name of its group shows it.</summary>
    private static string GroupName(object? key) => key switch
    {
        IDictionary => Ps.Str(key),
        IList list => "{" + string.Join(", ", list.Cast<object?>().Select(GroupName)) + "}",
        IFormattable value => Ps.Text(value, CultureInfo.CurrentCulture),
        _ => Ps.Str(key)
    };

    private void Group()
    {
        var wanted = Has("Property") ? Ps.Array(this["Property"]) : null;
        var groups = new List<(object?[] Key, List<object?> Items)>();
        foreach (var item in _items.Where(static item => item is not null))
        {
            var key = wanted is null ? new[] { item } : wanted.Select(property => Property(item, property).Value).ToArray();
            var found = groups.FirstOrDefault(group => group.Key.Zip(key).All(static pair => Alike(pair.First, pair.Second)));
            if (found.Items is null) groups.Add((key, new List<object?> { item })); else found.Items.Add(item);
        }
        groups = groups.OrderBy(static group => group.Key, Comparer<object?[]>.Create(static (a, b) => a.Zip(b).Select(static pair => Order(pair.First, pair.Second)).FirstOrDefault(static order => order != 0))).ToList();
        if (On("AsHashTable"))
        {
            if (wanted?.Length > 1 && !On("AsString")) throw new RuntimeException("The command cannot be run because using the AsHashTable parameter with more than one property requires adding the AsString parameter.");
            var table = new Hashtable(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, items) in groups) table[On("AsString") ? string.Join(", ", key.Select(Ps.Str)) : key[0] ?? ""] = items.ToArray();
            Next.Write(table);
            return;
        }
        foreach (var (key, items) in groups)
        {
            var text = wanted is null && key[0] is IList ? Ps.Str(key[0]) : string.Join(", ", key.Select(GroupName));
            var bare = On("NoElement");
            Next.Write(new PSCustomObject
            {
                Table = bare ? ">Count:5,Name:25" : ">Count:5,Name:25,Group",
                ["Values"] = new ArrayList(key), ["Count"] = Ps.Box(items.Count), ["Group"] = bare ? System.Array.Empty<object?>() : items.ToArray(), ["Name"] = text
            });
        }
    }

    private void Measure()
    {
        if (!Has("Property")) { var all = _items.Where(static item => item is not null).ToArray(); Measure(null, all, Numbers(all)); return; }
        // Each property that at least one object has gets a result, in the order in which they were asked for.
        var asked = Ps.Items(this["Property"]).ToArray();
        var found = new List<(string Name, List<object?> Values, int Place)>();
        foreach (var item in _items)
        {
            if (item is null) continue;
            var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var place = 0; place < asked.Length; place++)
            {
                if (asked[place] is PsScriptBlock block) { Add(block.ToString(), block.WithItem(item), place); continue; }
                var name = Ps.Str(asked[place]);
                if (WildcardChars(name)) foreach (var member in Members.Names(item).Where(member => Ps.Wildcard(name).IsMatch(member)).ToArray()) Add(member, Members.Get(item, member), place);
                else if (Members.Has(item, name)) Add(Written(item, name), Members.Get(item, name), place);
            }

            void Add(string name, object? value, int place)
            {
                if (!read.Add(name)) return;
                var index = found.FindIndex(known => known.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { index = found.Count; found.Add((name, new(), place)); }
                found[index].Values.Add(value);
            }
        }
        var results = found.Select(entry => (entry.Name, entry.Place, Values: entry.Values.ToArray(), Numbers: Numbers(entry.Values))).ToArray();
        // One value that is no number leaves the sums of all properties empty.
        var numeric = Array.TrueForAll(results, static result => result.Numbers is not null);
        for (var place = 0; place < asked.Length; place++)
        {
            foreach (var result in results.Where(result => result.Place == place)) Measure(result.Name, result.Values, numeric ? result.Numbers : null);
            if (scope.Strict >= 2 && _items.Count > 0 && asked[place] is not PsScriptBlock && Ps.Str(asked[place]) is var name && !WildcardChars(name) && !found.Exists(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                Fail($"Cannot process argument because the value of argument \"{name}\" is not valid. Change the value of the \"{name}\" argument and run the operation again.");
        }
    }

    /// <summary>Whether a name has wildcards. A character after a backtick is only itself.</summary>
    private static bool WildcardChars(string name)
    {
        for (var index = 0; index < name.Length; index++)
            if (name[index] == '`') index++; else if (name[index] is '*' or '?' or '[') return true;
        return false;
    }

    /// <summary>The name of a property as its object writes it.</summary>
    private static string Written(object item, string name) => (item switch
    {
        PSCustomObject custom => custom.Names,
        IDictionary table => table.Keys.Cast<object>().Select(Ps.Str),
        _ => item.GetType().GetProperties().Select(static member => member.Name)
    }).FirstOrDefault(member => member.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    /// <summary>The numbers to add up, or null when one of the values is no number.</summary>
    private double[]? Numbers(IReadOnlyCollection<object?> values)
    {
        if (!On("Sum") && !On("Average")) return System.Array.Empty<double>();
        var valid = new List<double>();
        foreach (var value in values)
            try { valid.Add((double)Ps.Convert(value, typeof(double))); }
            catch (RuntimeException) { Fail($"Input object \"{Ps.Str(value)}\" is not numeric."); }
        return valid.Count == values.Count ? valid.ToArray() : null;
    }

    private void Measure(string? property, object?[] values, double[]? numbers)
    {
        object? Real(bool wanted, Func<double[], double> compute) => wanted && numbers is { Length: > 0 } ? compute(numbers) : null;
        object? Edge(bool wanted, int direction) => wanted && values.Length > 0 ? values.Aggregate((best, value) => Order(value, best) * direction > 0 ? value : best) is var edge && Ps.IsNumber(edge) ? Ps.Convert(edge, typeof(double)) : edge : null;
        Next.Write(Ps.Object("Count", Ps.Box(values.Length), "Average", Real(On("Average"), static all => all.Average()), "Sum", Real(On("Sum"), static all => all.Sum()) ?? (On("Sum") && values.Length == 0 ? 0d : null),
            "Maximum", Edge(On("Maximum"), 1), "Minimum", Edge(On("Minimum"), -1), "StandardDeviation", null, "Property", property));
    }
}

internal static class OutExtensions
{
    internal static void WriteAllOrOne(this Out output, object? value, bool enumerate)
    {
        if (enumerate) output.WriteAll(value); else if (value is not PsNothing) output.Write(value);
    }
}

/// <summary>Drops everything, for output that a script sends to $null.</summary>
internal sealed class Discard : Out
{
    internal static readonly Discard Output = new();
    public override void Write(object? value) { }
}

internal static class Blocks
{
    /// <summary>Calls a function or built-in command that one scope knows, for the code of another.</summary>
    /// <param name="passed">The aliases that led here.</param>
    internal static Stage Call(Scope known, string name, Scope caller, Arguments arguments, HashSet<string>? passed = null)
    {
        if (DynamicCommandTable.Aliases.TryGetValue(name, out var target)) name = target;
        if (known.Defines(name) || !DynamicCommandTable.Commands.ContainsKey(name)) return known.Function(name).Call(caller, arguments, null, passed);
        return CommandStage.Run(DynamicCommandTable.Commands.Keys.First(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)), caller, arguments);
    }

    /// <summary>Dot-sources one of the files that a loop lists, with the variable of the loop set to that file.</summary>
    internal static void Load(Scope scope, Out output, PsFunction file, string item)
    {
        var cell = scope.Cell(item);
        var (before, assigned) = (cell.Assigned ? cell.Peek() : null, cell.Assigned);
        cell.Set(Files.Info(scope.Script.Place(file.File!)));
        try { Pipe.Run(output, null, file.Call(scope, new Arguments(), ".")); }
        finally { if (item == "_") cell.Restore(before, assigned); }
    }

    /// <summary>Works out an argument once, before the command that uses it for every input.</summary>
    internal static Stage Given(object? value, Func<object?, Stage> stage) => stage(value);

    /// <summary>Runs what follows the call operator: a script block, or the name of a function, command or program.</summary>
    internal static Stage Invoke(Scope scope, object? value, Func<Arguments> arguments, Func<NativeArguments> native)
    {
        var name = value is PsCommandInfo { CommandType: "Application" } found ? found.Path! : Ps.Str(value);
        if (value is PsScriptBlock || scope.Defines(name) || DynamicCommandTable.Aliases.ContainsKey(name) || DynamicCommandTable.Commands.ContainsKey(name))
            return value is PsScriptBlock block ? block.Call(scope, arguments()) : Call(scope, name, scope, arguments());
        if (name.Length == 0) throw new RuntimeException("The expression after '&' in a pipeline element produced an object that was not valid. It must result in a command name, a script block, or a CommandInfo object.");
        if (scope.Script.Omitted.Contains(name)) throw RuntimeException.Unsupported($"'{name}' was not compiled, because the script does not call it by name.");
        return new NativeStage(scope, name, native());
    }

    /// <summary>Runs what follows the dot operator in the current scope.</summary>
    internal static Stage Dot(Scope scope, object? value, Arguments arguments) => value is PsScriptBlock block ? block.Call(scope, arguments, ".")
        : scope.Defines(Ps.Str(value)) ? scope.Function(Ps.Str(value)).Call(scope, arguments, ".") : throw RuntimeException.Unsupported($"Dot-sourcing '{Ps.Str(value)}' is not supported in a compiled script, because it was not known when the script was compiled.");
}
