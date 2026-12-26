#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>The common parameters that keep what a command writes in a variable, such as -ErrorVariable.</summary>
internal static class Kept
{
    private static readonly (string Name, string Alias, int Shortest)[] Names =
        { ("ErrorVariable", "ev", 6), ("WarningVariable", "wv", 8), ("InformationVariable", "iv", 12), ("OutVariable", "ov", 4), ("PipelineVariable", "pv", 9) };

    /// <summary>The parameter that a name in a call means: itself, its alias, or a beginning that fits no other parameter.</summary>
    internal static string? Find(string text)
    {
        foreach (var (name, alias, shortest) in Names)
            if (text.Equals(alias, StringComparison.OrdinalIgnoreCase) || text.Length >= shortest && name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }

    /// <summary>The common parameters of every command, which only matter to some of them.</summary>
    internal static readonly Parameter[] Common =
    {
        new("ErrorAction") { Aliases = new[] { "ea" }, Common = true }, new("WarningAction") { Aliases = new[] { "wa" }, Common = true }, new("InformationAction") { Aliases = new[] { "infa" }, Common = true },
        new("ProgressAction") { Aliases = new[] { "proga" }, Common = true }, new("OutBuffer") { Aliases = new[] { "ob" }, Common = true },
        new("Verbose") { Aliases = new[] { "vb" }, Switch = true, Common = true }, new("Debug") { Aliases = new[] { "db" }, Switch = true, Common = true }
    };

    /// <summary>Wraps a command whose arguments ask for such a variable.</summary>
    internal static Stage Watch(Scope scope, Stage stage, Arguments arguments)
        => arguments.Keep() is { } kept ? new WatchStage(scope, stage, kept) : stage;
}

/// <summary>What is written to one stream while a command runs.</summary>
internal sealed record Watched(int Stream, ArrayList Found);

/// <summary>Runs a command and keeps what it writes. What the next command writes is not part of that.</summary>
internal sealed class WatchStage(Scope scope, Stage inner, List<(string Name, object? Variable)> kept) : Stage
{
    private Watched[] _inside = null!;
    private Watched[] _outside = null!;
    private ArrayList? _results;
    private Cell? _each;
    /// <summary>The error comes from a later command.</summary>
    private bool _foreign;

    internal override void Prepare()
    {
        var own = new List<Watched>();
        foreach (var (name, variable) in kept)
        {
            var text = Ps.Str(variable);
            var adds = text.StartsWith('+');
            if (adds) text = text[1..];
            var cell = text.IndexOf(':') is > 0 and var colon ? scope.At(text[..colon]).Cell(text[(colon + 1)..]) : scope.Cell(text);
            if (name == "PipelineVariable") { _each = cell; continue; }
            var list = adds && cell.Assigned ? cell.Peek() as ArrayList ?? new ArrayList(Ps.Array(cell.Peek())) : new ArrayList();
            cell.Set(list);
            if (name == "OutVariable") _results = list;
            else own.Add(new(name switch { "ErrorVariable" => RedirectStage.Errors, "WarningVariable" => RedirectStage.Warnings, _ => RedirectStage.Information }, list));
        }
        _inside = own.Count == 0 ? scope.Script.Watching : scope.Script.Watching.Concat(own).ToArray();
        inner.Next = new Leaving(this);
        inner.HasInput = HasInput;
        Within(inner.Prepare);
    }

    protected override void Begin() => Within(inner.Start);
    public override void Write(object? value) => Within(() => inner.Write(value));

    protected override void End()
    {
        try { Within(inner.Finish); }
        finally { _each?.Restore(null, false); }
    }

    internal override void Abort()
    {
        try { if (!inner.Finished) inner.Abort(); }
        finally { _each?.Restore(null, false); }
    }

    private void Within(Action run)
    {
        var script = scope.Script;
        _outside = script.Watching;
        script.Watching = _inside;
        try { run(); }
        catch (PsStopPipeline stop) when (stop.Owner == inner) { throw new PsStopPipeline(this); }
        // An error that ends a command is one of its errors as well. A function reports its own.
        catch (RuntimeException error) when (!_foreign && !error.IsKept && inner is CommandStage) { error.IsKept = true; script.Keep(RedirectStage.Errors, Script.Record(error)); throw; }
        finally { script.Watching = _outside; }
    }

    private sealed class Leaving(WatchStage stage) : Out
    {
        internal override bool IsConsole => stage._results is null && stage._each is null && stage.Next.IsConsole;

        public override void Write(object? value)
        {
            stage._results?.Add(value);
            stage._each?.Set(value);
            var script = stage.Script;
            var inside = script.Watching;
            script.Watching = stage._outside;
            try { stage.Next.Write(value); }
            catch { stage._foreign = true; throw; }
            finally { script.Watching = inside; }
        }
    }

    private Script Script => scope.Script;
}

/// <summary>$PSDefaultParameterValues: values for parameters that a call leaves out.</summary>
internal static class Defaults
{
    internal static void Apply(Scope scope, string command, IReadOnlyList<Parameter> parameters, Dictionary<string, object?> bound)
    {
        if (!scope.Script.HasDefaults || scope.Holder("PSDefaultParameterValues")?.Peek() is not IDictionary { Count: > 0 } table) return;
        foreach (DictionaryEntry entry in table) if (Ps.Str(entry.Key).Equals("Disabled", StringComparison.OrdinalIgnoreCase) && Ps.Truth(entry.Value)) return;
        foreach (DictionaryEntry entry in table)
        {
            var key = Ps.Str(entry.Key).Trim();
            if (key.LastIndexOf(':') is not (> 0 and var colon)) continue;
            var wanted = key[..colon].Trim().Trim('\'', '"');
            if (!wanted.Equals(command, StringComparison.OrdinalIgnoreCase) && !Ps.Truth(Ps.Like(command, wanted, false, false))) continue;
            var found = Parameter.Find(parameters, key[(colon + 1)..].Trim());
            if (found.Length != 1 || bound.ContainsKey(found[0].Name)) continue;
            var value = Ps.N(entry.Value is PsScriptBlock block ? block.Capture() : entry.Value);
            bound[found[0].Name] = found[0].Switch ? Ps.Box(Ps.Truth(value)) : value;
        }
    }
}

/// <summary>$ExecutionContext, as far as scripts use it to work with paths and variables.</summary>
internal sealed class PsEngine(Scope scope)
{
    public PsSessionState SessionState { get; } = new(scope);
}

internal sealed class PsSessionState(Scope scope)
{
    public PsPathCalls Path { get; } = new();
    public PsVariableCalls PSVariable { get; } = new(scope);
    public string LanguageMode => "FullLanguage";
}

internal sealed class PsPathCalls
{
    public PsPathInfo CurrentLocation => new(Environment.CurrentDirectory);
    public PsPathInfo CurrentFileSystemLocation => CurrentLocation;
    public string GetUnresolvedProviderPathFromPSPath(string path) => CommandStage.Full(path);
    public string Combine(string parent, string child) => System.IO.Path.Combine(parent, child.TrimStart('\\', '/'));
}

internal sealed class PsVariableCalls(Scope scope)
{
    public object? GetValue(string name) => scope.Holder(name)?.Peek();
    public object? GetValue(string name, object? defaultValue) => scope.Holder(name) is { } cell ? cell.Peek() : defaultValue;
    public void Set(string name, object? value) => scope.Cell(name).Set(value);
    public void Remove(string name) => scope.Holder(name)?.Restore(null, false);
}
