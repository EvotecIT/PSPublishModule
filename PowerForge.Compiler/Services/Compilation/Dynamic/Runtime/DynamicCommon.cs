#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>The common parameters that keep what a command writes in a variable, such as -ErrorVariable.</summary>
internal static class Kept
{
    internal static readonly (string Name, string Alias, int Shortest)[] Names =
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

    /// <summary>Whether the name belongs to such a parameter, although the command has parameters of its own. A shortened name means those first.</summary>
    internal static string? Find(string text, IEnumerable<Parameter> own)
    {
        if (Find(text) is not { } name) return null;
        var whole = Names.Any(item => text.Equals(item.Name, StringComparison.OrdinalIgnoreCase) || text.Equals(item.Alias, StringComparison.OrdinalIgnoreCase));
        return own.Any(item => !item.Common && (item.Matches(text) || !whole && Parameter.Find(new[] { item }, text).Length > 0)) ? null : name;
    }

    /// <summary>Wraps a command whose arguments, or the defaults of the script, ask for such a variable.</summary>
    internal static Stage Watch(Scope scope, Stage stage, Arguments arguments, string command, Parameter[] own)
        => arguments.Keep(scope, command, own) is { } kept ? new WatchStage(scope, stage, kept) : stage;

    /// <summary>Does the same for a command that is compiled into the calling method.</summary>
    internal static Stage Inline(Scope scope, Stage stage, string command, Arguments? arguments = null)
    {
        if (arguments is null && !scope.Script.HasDefaults) return stage;
        Defaults.For(scope, command, CommandStage.Declared(command));
        if (stage is ForEachStage { HasBlocks: true } each) each.Complete(scope, command);
        if (Defaults.Has(scope, command, "InputObject", out var input)) stage = new GivenStage(scope, stage, input, Defaults.Has(scope, command, "ErrorAction", out var action) ? Ps.Preference(action) : null);
        return Watch(scope, stage, arguments ?? new Arguments(), command, System.Array.Empty<Parameter>());
    }
}

/// <summary>Runs a command on the input that the script has a default for. It takes no other input then.</summary>
internal sealed class GivenStage(Scope scope, Stage inner, object? input, string? action) : Stage
{
    internal override void Prepare()
    {
        inner.Next = new Passing(this);
        inner.HasInput = true;
        inner.Prepare();
    }

    protected override void Begin() => inner.Start();
    public override void Write(object? value) => scope.Script.Fail(scope, action, CommandStage.Unbound);

    protected override void End()
    {
        if (!HasInput) inner.Write(input);
        inner.Finish();
    }

    internal override void Abort() { if (!inner.Finished) inner.Abort(); }

    private sealed class Passing(Stage stage) : Out
    {
        internal override bool IsConsole => stage.Next.IsConsole;
        public override void Write(object? value) => stage.Next.Write(value);
    }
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
            var cell = scope.Named(text) ?? scope.Cell(text);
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
        catch (RuntimeException error) when (!_foreign && !error.IsKept && inner is CommandStage or ValueStage) { error.IsKept = true; script.Keep(RedirectStage.Errors, Script.Record(error)); throw; }
        finally { script.Watching = _outside; }
    }

    private sealed class Leaving(WatchStage stage) : Out
    {
        // A program that writes to the console itself leaves nothing for -OutVariable.
        internal override bool IsConsole => stage._each is null && stage.Next.IsConsole;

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
    /// <summary>The entries for a command, read before any of their blocks runs, because a block can change the table.</summary>
    private static (string Parameter, object? Given)[] Entries(Scope scope, string command) => scope.Script.HasDefaults ? Read(scope, command).ToArray() : System.Array.Empty<(string, object?)>();

    /// <summary>Each entry has the name of a parameter, and its value or the block that gives it.</summary>
    private static IEnumerable<(string Parameter, object? Given)> Read(Scope scope, string command)
    {
        if (scope.Holder("PSDefaultParameterValues")?.Peek() is not IDictionary { Count: > 0 } table) yield break;
        foreach (DictionaryEntry entry in table) if (Ps.Str(entry.Key).Equals("Disabled", StringComparison.OrdinalIgnoreCase) && Ps.Truth(entry.Value)) yield break;
        foreach (DictionaryEntry entry in table)
        {
            var key = Ps.Str(entry.Key).Trim();
            if (key.LastIndexOf(':') is not (> 0 and var colon)) continue;
            var wanted = key[..colon].Trim().Trim('\'', '"');
            if (wanted.Equals(command, StringComparison.OrdinalIgnoreCase) || Ps.Truth(Ps.Like(command, wanted, false, false))) yield return (key[(colon + 1)..].Trim().Trim('\'', '"'), entry.Value);
        }
    }

    internal static object? Value(object? given) => Ps.N(given is PsScriptBlock block ? block.Capture() : given);

    /// <summary>
    /// The entries that mean one parameter of a command. A name is never shortened, but it can be a pattern. PowerShell ignores
    /// a pattern that fits several names, and different values for the same parameter, with a warning that only the first look at them gives.
    /// </summary>
    internal static List<(string Name, Parameter? Parameter, object? Given)> Resolve(Scope scope, string command, IReadOnlyList<Parameter> parameters, bool warn = false)
    {
        var result = new List<(string Name, Parameter? Parameter, object? Given)>();
        var entries = Entries(scope, command);
        if (entries.Length == 0) return result;
        var names = new List<(string Text, string Name, Parameter? Parameter)>();
        void Add(string text, string name, Parameter? parameter) { if (!names.Any(item => item.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) names.Add((text, name, parameter)); }
        foreach (var parameter in parameters.Concat(Kept.Common.Where(common => !parameters.Any(own => own.Matches(common.Name)))))
            foreach (var text in parameter.Aliases.Prepend(parameter.Name)) Add(text, parameter.Name, parameter);
        foreach (var (name, alias, _) in Kept.Names) { Add(name, name, null); Add(alias, name, null); }

        var spoilt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (text, given) in entries)
        {
            var pattern = text.AsSpan().IndexOfAny("*?[") >= 0;
            var found = names.Where(item => pattern ? Ps.Truth(Ps.Like(item.Text, text, false, false)) : item.Text.Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (found.Length == 0) continue;
            if (found.Length > 1)
            {
                if (warn) scope.Script.Warn(scope, $"The following name or alias defined in $PSDefaultParameterValues for this cmdlet resolves to multiple parameters: {text}. The default has been ignored.");
                continue;
            }
            var name = found[0].Name;
            var earlier = result.FindIndex(item => item.Name == name);
            if (earlier < 0) result.Add((name, found[0].Parameter, given));
            else if (!Equals(result[earlier].Given, given))
            {
                spoilt.Add(name);
                if (warn) scope.Script.Warn(scope, $"Multiple different default values are defined in $PSDefaultParameterValues for the parameter matching the following name or alias: {(pattern ? text : name)}. These defaults have been ignored.");
            }
        }
        result.RemoveAll(item => spoilt.Contains(item.Name));
        return result;
    }

    /// <summary>The defaults for the parameters that a command declares.</summary>
    internal static List<(Parameter Parameter, object? Given)> For(Scope scope, string command, IReadOnlyList<Parameter> parameters)
        => Resolve(scope, command, parameters, warn: true).Where(item => item.Parameter is not null && parameters.Contains(item.Parameter)).Select(static item => (item.Parameter!, item.Given)).ToList();

    /// <summary>
    /// Parameters of built-in commands that each say in their own way what to work on or how. A call has one of them at most.
    /// The first of a group wins when several have a default.
    /// </summary>
    private static readonly (string Commands, string[] Names)[] Rivals =
    {
        ("*", new[] { "Path", "FilePath", "LiteralPath" }),
        ("Select-String", new[] { "Path", "LiteralPath", "InputObject" }),
        ("Select-Xml", new[] { "Path", "LiteralPath", "Xml", "Content" }),
        ("Get-FileHash", new[] { "Path", "LiteralPath", "InputStream" }),
        ("Tee-Object", new[] { "FilePath", "LiteralPath", "Variable" }),
        ("Get-Process", new[] { "Name", "Id", "InputObject" }), ("Wait-Process", new[] { "Name", "Id", "InputObject" }), ("Stop-Process", new[] { "Id", "Name", "InputObject" }),
        ("Get-Service", new[] { "Name", "DisplayName", "InputObject" }), ("Start-Service", new[] { "InputObject", "Name", "DisplayName" }), ("Stop-Service", new[] { "InputObject", "Name", "DisplayName" }), ("Restart-Service", new[] { "InputObject", "Name", "DisplayName" }),
        ("Suspend-Service", new[] { "InputObject", "Name", "DisplayName" }), ("Resume-Service", new[] { "InputObject", "Name", "DisplayName" }),
        ("Set-Service", new[] { "Name", "InputObject" }),
        ("Get-CimInstance", new[] { "ClassName", "InputObject", "Query" }),
        ("Get-TimeZone", new[] { "Name", "Id", "ListAvailable" }), ("Get-HotFix", new[] { "Id", "Description" }),
        ("Start-Sleep", new[] { "Seconds", "Milliseconds" }), ("Get-Date", new[] { "Format", "UFormat" }), ("Split-Path", new[] { "Parent", "Leaf", "LeafBase", "Extension" }),
        ("Get-Random", new[] { "Maximum", "InputObject" }), ("Get-Random", new[] { "Minimum", "InputObject" }),
        ("*-Csv", new[] { "Delimiter", "UseCulture" }), ("Join-String", new[] { "SingleQuote", "DoubleQuote", "FormatString" }), ("Invoke-*", new[] { "Method", "CustomMethod" })
    };

    /// <summary>Gives a built-in command the defaults that don't compete with what the call says.</summary>
    internal static void Fill(Scope scope, string command, IReadOnlyList<Parameter> parameters, Dictionary<string, object?> bound)
    {
        var all = For(scope, command, parameters);
        if (all.Count == 0) return;
        var called = bound.Keys.ToArray();
        var groups = Rivals.Where(item => Ps.Wildcard(item.Commands).IsMatch(command)).Select(static item => item.Names).ToArray();
        foreach (var (parameter, given) in all)
        {
            if (bound.ContainsKey(parameter.Name)) continue;
            var beaten = groups.Any(names => System.Array.IndexOf(names, parameter.Name) is >= 0 and var place
                && (names.Any(name => called.Contains(name, StringComparer.OrdinalIgnoreCase)) || names.Take(place).Any(name => all.Any(item => item.Parameter.Name == name))));
            if (!beaten) bound[parameter.Name] = Value(parameter, given);
        }
    }

    internal static object? Value(Parameter parameter, object? given) => parameter.Switch ? Ps.Box(Ps.Truth(Value(given))) : Value(given);

    /// <summary>The defaults for -OutVariable and the like. A block among them only runs when its value is used.</summary>
    internal static IEnumerable<(string Name, object? Given)> Watched(Scope scope, string command, Parameter[] own)
        => Resolve(scope, command, own).Where(static item => item.Parameter is null).Select(static item => (item.Name, item.Given));

    /// <summary>The default for one parameter of a command that is compiled into the calling method.</summary>
    internal static bool Has(Scope scope, string command, string parameter, out object? value)
    {
        foreach (var (name, _, given) in Resolve(scope, command, CommandStage.Declared(command)))
            if (name == parameter) { value = Value(given); return true; }
        value = null;
        return false;
    }

    internal static PsScriptBlock? Block(Scope scope, string command, string parameter) => Has(scope, command, parameter, out var value) ? value as PsScriptBlock : null;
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
    public object? GetValue(string name) => GetValue(name, null);
    public object? GetValue(string name, object? defaultValue)
    {
        if (Find(name) is { Assigned: true } cell) return cell.Peek() ?? defaultValue;
        var bare = Bare(name);
        if (Script.IsAutomatic(bare)) return Script.Variable(bare) ?? defaultValue;
        return Script.IsMissing(bare) ? throw RuntimeException.Unsupported($"The automatic variable '{bare}' is not supported here in a compiled script.") : defaultValue;
    }

    public void Set(string name, object? value)
    {
        if (Script.IsAutomatic(Bare(name))) throw new RuntimeException($"Cannot overwrite variable {Bare(name)} because it is read-only or constant.");
        (scope.Named(name) ?? scope.Cell(name)).Set(value);
    }

    public void Remove(string name)
    {
        if (Script.IsAutomatic(Bare(name))) throw new RuntimeException($"Cannot remove variable {Bare(name)} because it is constant or read-only.");
        if (Find(name) is not { } cell) return;
        cell.Free();
        cell.Restore(null, false);
    }

    private static string Bare(string name) => name[(name.IndexOf(':') + 1)..];
    private Cell? Find(string name) => scope.Named(name) ?? scope.Holder(name);
}
