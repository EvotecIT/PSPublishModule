#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>What [CmdletBinding()] says about a function or script.</summary>
internal sealed class Binding(string defaultSet = "")
{
    internal string DefaultSet { get; } = defaultSet;
    internal bool Advanced { get; init; }
    internal bool ShouldProcess { get; init; }
    internal int Impact { get; init; } = 2;
}

/// <summary>What one [Parameter()] attribute says about a parameter in one parameter set.</summary>
internal sealed class ParameterSet(string name)
{
    internal const string All = "__AllParameterSets";
    internal string Name { get; } = name;
    internal bool Mandatory { get; init; }
    internal int Position { get; init; } = int.MaxValue;
    internal bool Pipeline { get; init; }
    internal bool ByName { get; init; }
    internal bool Remaining { get; init; }
}

/// <summary>One declared parameter of a function, script or built-in command.</summary>
internal sealed class Parameter(string name)
{
    internal string Name { get; } = name;
    internal string[] Aliases { get; init; } = System.Array.Empty<string>();
    internal Type? Type { get; init; }
    internal bool Switch { get; init; }
    /// <summary>Every command has it, so a shortened name means one of the command's own parameters first.</summary>
    internal bool Common { get; init; }
    internal bool Mandatory { get; init; }
    internal int Position { get; init; } = int.MaxValue;
    internal bool Pipeline { get; init; }
    internal bool ByName { get; init; }
    internal bool Remaining { get; init; }
    internal bool AllowNull { get; init; }
    internal bool AllowEmptyString { get; init; }
    internal bool AllowEmptyCollection { get; init; }
    /// <summary>What to use instead of a parameter that is only kept for older callers.</summary>
    internal string? Obsolete { get; init; }
    internal ParameterSet[]? Sets { get; init; }
    internal Func<Scope, object?>? Default { get; init; }
    internal Action<Scope, string, object?>? Validate { get; init; }
    internal bool Matches(string text) => Name.Equals(text, StringComparison.OrdinalIgnoreCase) || Aliases.Contains(text, StringComparer.OrdinalIgnoreCase);

    /// <summary>The parameters a name can mean: itself, or the beginning of longer ones.</summary>
    internal static Parameter[] Find(IEnumerable<Parameter> parameters, string text)
    {
        if (parameters.Where(item => item.Matches(text)).ToArray() is { Length: > 0 } exact) return exact;
        var found = parameters.Where(item => item.Aliases.Prepend(item.Name).Any(name => name.StartsWith(text, StringComparison.OrdinalIgnoreCase))).ToArray();
        return found.Length > 1 && found.Where(static item => !item.Common).ToArray() is { Length: 1 } own ? own : found;
    }

    internal ParameterSet? Of(string set) => Sets?.FirstOrDefault(item => item.Name.Equals(set, StringComparison.OrdinalIgnoreCase)) ?? Sets?.FirstOrDefault(static item => item.Name == ParameterSet.All);

    /// <summary>The parameter as the chosen set describes it. Outside the set it only has its default value.</summary>
    internal Parameter In(string set)
    {
        if (Sets is null) return this;
        var chosen = Of(set) ?? new ParameterSet(set);
        return new Parameter(Name)
        {
            Aliases = Aliases, Type = Type, Switch = Switch, AllowNull = AllowNull, AllowEmptyString = AllowEmptyString, AllowEmptyCollection = AllowEmptyCollection, Default = Default, Validate = Validate, Obsolete = Obsolete,
            Mandatory = chosen.Mandatory, Position = chosen.Position, Pipeline = chosen.Pipeline, ByName = chosen.ByName, Remaining = chosen.Remaining
        };
    }

    internal bool Accepts(object? value, bool convert)
    {
        if (Type is null || Type.IsInstanceOfType(value)) return true;
        if (!convert) return false;
        try { Ps.Convert(value, Type); return true; }
        catch (RuntimeException) { return false; }
    }
}

/// <summary>The arguments of one call, in source order.</summary>
internal sealed class Arguments
{
    private const string Ambiguous = "Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.";
    private readonly List<(string? Name, object? Value, bool Paired)> _items = new();
    private readonly HashSet<int> _splatted = new();
    internal Arguments Value(object? value) { _items.Add((null, Ps.N(value), false)); return this; }
    internal Arguments Named(string name) { _items.Add((name, null, false)); return this; }
    internal Arguments Pair(string name, object? value) { _items.Add((name, Ps.N(value), true)); return this; }

    internal Arguments Splat(object? value)
    {
        if (value is IDictionary table) foreach (DictionaryEntry entry in table) { _splatted.Add(_items.Count); Pair(Ps.Str(entry.Key), entry.Value); }
        else foreach (var item in Ps.Loop(value)) Value(item);
        return this;
    }

    /// <summary>What -ErrorVariable and the like were given, which $PSBoundParameters shows as well.</summary>
    internal List<(string Name, object? Variable)>? Watched { get; private set; }

    /// <summary>Takes the parameters out that keep output in a variable, and adds those that the script has a default for.</summary>
    internal List<(string Name, object? Variable)>? Keep(Scope scope, string command, Parameter[] own)
    {
        var found = new List<(string Name, object? Variable, bool Splatted)>();
        for (var index = 0; index < _items.Count; index++)
        {
            if (_items[index].Name is not { } text || Kept.Find(text, own) is not { } name) continue;
            var (paired, splatted) = (_items[index].Paired, _splatted.Contains(index));
            if (!paired && (index + 1 >= _items.Count || _items[index + 1].Name is not null)) throw new RuntimeException($"Missing an argument for parameter '{name}'. Specify a parameter of type 'System.String' and try again.");
            if (found.Any(item => item.Name == name && item.Splatted == splatted)) throw new RuntimeException(Twice(name));
            found.Add((name, paired ? _items[index].Value : _items[index + 1].Value, splatted));
            var count = paired ? 1 : 2;
            _items.RemoveRange(index, count);
            var left = _splatted.Where(item => item != index).Select(item => item > index ? item - count : item).ToArray();
            _splatted.Clear();
            _splatted.UnionWith(left);
            index--;
        }
        // A parameter written in the call wins over the same one in a splatted table, and both win over a default.
        var result = found.Where(item => !item.Splatted || !found.Any(other => other.Name == item.Name && !other.Splatted)).Select(static item => (item.Name, item.Variable)).ToList();
        foreach (var (name, given) in Defaults.Watched(scope, command, own)) if (!result.Any(other => other.Name == name)) result.Add((name, Defaults.Value(given)));
        return Watched = result.Count == 0 ? null : result;
    }

    private static string Twice(string name) => $"Cannot bind parameter because parameter '{name}' is specified more than once. To provide multiple values to parameters that can accept multiple values, use the array syntax. For example, \"-parameter value1,value2,value3\".";

    internal Dictionary<string, object?> Bind(string command, IReadOnlyList<Parameter> parameters, out List<object?> rest, bool strict = true, List<(Parameter Parameter, object? Given)>? defaults = null)
        => Bind(command, parameters, new Binding(), strict, false, out rest, out _, defaults);

    internal Dictionary<string, object?> Bind(string command, IReadOnlyList<Parameter> parameters, Binding binding, bool strict, bool hasInput, out List<object?> rest, out string set, List<(Parameter Parameter, object? Given)>? defaults = null)
    {
        var bound = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<object?>();
        // Every value without a parameter, in order. Those set aside go to $args and never fill a parameter.
        var unnamed = new List<(object? Value, bool Aside)>();
        for (var index = 0; index < _items.Count; index++)
        {
            var (name, value, paired) = _items[index];
            if (name is null) { loose.Add(value); unnamed.Add((value, false)); continue; }
            var matches = Parameter.Find(parameters, name);
            if (matches.Length == 0 && !strict)
            {
                // A simple function takes an unknown parameter together with the value after it.
                unnamed.Add((paired ? $"-{name}:" : "-" + name, true));
                if (paired) unnamed.Add((value, true));
                if (index + 1 < _items.Count && _items[index + 1].Name is null) unnamed.Add((_items[++index].Value, true));
                continue;
            }
            if (matches.Length != 1) throw new RuntimeException(matches.Length == 0
                ? $"A parameter cannot be found that matches parameter name '{name}'."
                : $"Parameter cannot be processed because the parameter name '{name}' is ambiguous.");
            var parameter = matches[0];
            // A parameter written in the call wins over the same one in a splatted table.
            if (_splatted.Contains(index) && _items.Where((item, place) => item.Name is not null && !_splatted.Contains(place)).Any(item => Parameter.Find(parameters, item.Name!) is { Length: 1 } own && own[0] == parameter)) continue;
            if (bound.ContainsKey(parameter.Name)) throw new RuntimeException(Twice(parameter.Name));
            if (parameter.Switch) { if (paired && value is not (bool or null))
                    throw new RuntimeException($"Cannot process argument transformation on parameter '{parameter.Name}'. Cannot convert value \"{value.GetType()}\" to type \"System.Management.Automation.SwitchParameter\". Boolean parameters accept only Boolean values and numbers, such as $True, $False, 1 or 0.");
                bound[parameter.Name] = paired ? Ps.Box(value is true) : Ps.True; continue; }
            if (!paired)
            {
                if (index + 1 >= _items.Count || _items[index + 1].Name is not null) throw new RuntimeException($"Missing an argument for parameter '{parameter.Name}'.");
                value = _items[++index].Value;
            }
            bound[parameter.Name] = value;
        }
        var sets = parameters.Where(static item => item.Sets is not null).SelectMany(static item => item.Sets!).Select(static item => item.Name)
            .Where(static item => item != ParameterSet.All).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (binding.DefaultSet.Length > 0 && !sets.Contains(binding.DefaultSet, StringComparer.OrdinalIgnoreCase)) sets.Add(binding.DefaultSet);
        set = sets.Count == 0 ? ParameterSet.All : Choose(sets, parameters, binding.DefaultSet, hasInput, bound, loose, defaults ?? new());
        var chosen = set;
        parameters = parameters.Select(item => item.In(chosen)).ToArray();
        var open = new Queue<Parameter>(parameters.Where(item => item.Position != int.MaxValue && !item.Remaining && !bound.ContainsKey(item.Name)
            // Giving -LiteralPath leaves no place for -Path, so the first value belongs to the next parameter.
            && !(item.Name is "Path" or "FilePath" && bound.ContainsKey("LiteralPath") && DynamicCommandTable.Commands.ContainsKey(command))).OrderBy(static item => item.Position));
        rest = new List<object?>();
        foreach (var value in loose)
            if (open.Count > 0) bound[open.Dequeue().Name] = value;
            else rest.Add(value);
        if (unnamed.Any(static item => item.Aside))
        {
            var filled = unnamed.Count(static item => !item.Aside) - rest.Count;
            rest = unnamed.Where(item => item.Aside || filled-- <= 0).Select(static item => item.Value).ToList();
        }
        if (rest.Count > 0 && parameters.FirstOrDefault(static item => item.Remaining) is { } remaining) { bound[remaining.Name] = rest.Count == 1 && remaining.Pipeline ? rest[0] : rest.ToArray(); rest = new(); }
        if (rest.Count > 0 && strict) throw new RuntimeException($"A positional parameter cannot be found that accepts argument '{Ps.Str(rest[0])}'.");
        foreach (var (parameter, given) in defaults ?? new())
            if (!bound.ContainsKey(parameter.Name) && (parameter.Sets is null || parameter.Of(set) is not null)) bound[parameter.Name] = Defaults.Value(parameter, given);
        return bound;
    }

    /// <summary>Picks the parameter set the arguments belong to. Values without a name are bound here, because their types take part in the choice.</summary>
    private static string Choose(List<string> sets, IReadOnlyList<Parameter> parameters, string preferred, bool hasInput, Dictionary<string, object?> bound, List<object?> loose, List<(Parameter Parameter, object? Given)> defaults)
    {
        void Keep(Parameter parameter) { if (parameter.Sets is not null) sets.RemoveAll(set => parameter.Of(set) is null); }
        foreach (var parameter in parameters) if (bound.ContainsKey(parameter.Name)) Keep(parameter);
        if (sets.Count == 0) throw new RuntimeException(Ambiguous);
        int Place(Parameter parameter, string set) => parameter.Sets is null ? parameter.Position : parameter.Of(set) is { Remaining: false } found ? found.Position : int.MaxValue;
        while (loose.Count > 0)
        {
            var value = loose[0];
            var open = sets.SelectMany(set => parameters.Where(item => !bound.ContainsKey(item.Name) && !item.Remaining && Place(item, set) != int.MaxValue).Select(item => (Parameter: item, Set: set, Place: Place(item, set)))).ToList();
            if (open.Count == 0) break;
            var first = open.Min(static item => item.Place);
            var here = open.Where(item => item.Place == first).OrderBy(item => item.Set.Equals(preferred, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
            // An argument that already has the right type wins over one that needs converting, and the default set wins within each.
            var match = here.Select(static item => item.Parameter).FirstOrDefault(item => item.Accepts(value, false)) ?? here.Select(static item => item.Parameter).FirstOrDefault(item => item.Accepts(value, true)) ?? here[0].Parameter;
            bound[match.Name] = value;
            Keep(match);
            loose.RemoveAt(0);
        }
        // Defaults take part in the choice when they fit together. Otherwise they wait until there is a set.
        var able = defaults.Where(item => item.Parameter.Sets is not null && !bound.ContainsKey(item.Parameter.Name) && sets.Any(set => item.Parameter.Of(set) is not null)).ToArray();
        if (able.Length > 0 && sets.Any(set => able.All(item => item.Parameter.Of(set) is not null)))
            foreach (var (parameter, given) in able) { bound[parameter.Name] = Defaults.Value(parameter, given); Keep(parameter); }
        if (sets.Count == 1) return sets[0];
        if (hasInput)
        {
            var receiving = sets.Where(set => parameters.Any(item => item.Sets?.Any(entry => entry.Name.Equals(set, StringComparison.OrdinalIgnoreCase) && (entry.Pipeline || entry.ByName)) == true && !bound.ContainsKey(item.Name))).ToArray();
            if (receiving.Length == 1) return receiving[0];
            if (receiving.Length > 1) throw RuntimeException.Unsupported("Choosing a parameter set from pipeline input is not supported in a compiled script. Name the parameter instead.");
        }
        if (sets.Contains(preferred, StringComparer.OrdinalIgnoreCase)) return preferred;
        var complete = sets.Where(set => !parameters.Any(item => item.Sets is not null && item.Of(set) is { Mandatory: true } && !bound.ContainsKey(item.Name))).ToArray();
        return complete.Length == 1 ? complete[0] : throw new RuntimeException(Ambiguous);
    }
}

/// <summary>$MyInvocation: how the running function or script was called.</summary>
internal sealed class PsInvocation(string name, string? path, string caller, Hashtable bound, object?[] rest)
{
    /// <summary>How a script file was called: its path as written, or a dot.</summary>
    internal string? Called { get; init; }

    public PsCommandInfo MyCommand { get; } = new(name, path);
    public string InvocationName => Called ?? path ?? name;
    public Hashtable BoundParameters { get; } = bound;
    public object?[] UnboundArguments { get; } = rest;
    public string PSCommandPath => caller;
    public string ScriptName => caller;
    public string PSScriptRoot => caller.Length == 0 ? "" : Path.GetDirectoryName(caller)!;
}

/// <summary>$MyInvocation.MyCommand.</summary>
internal sealed class PsCommandInfo(string name, string? path, string? kind = null) : IRow
{
    public string Name { get; } = name;
    public string? Path { get; } = path;
    public string Definition => Path ?? throw RuntimeException.Unsupported("The text of a function is not available in a compiled script.");
    public string CommandType => kind ?? (Path is null ? "Function" : "ExternalScript");
    public string Source { get; init; } = kind == "Alias" ? "" : path ?? "";
    public Version? Version { get; init; }
    string? IRow.Header => $"{"CommandType",-15} {"Name",-50} {"Version",-10} Source";
    string IRow.Row() => $"{CommandType,-15} {(CommandType == "Alias" ? $"{Name} -> {Definition}" : Name),-50} {Version,-10} {Source}";
    public override string ToString() => Name;
}

/// <summary>$PSCmdlet in a function or script with [CmdletBinding()].</summary>
internal sealed class PsCmdlet(Scope scope, Binding binding, string set, PsInvocation invocation, Out output)
{
    public string ParameterSetName => set;
    public PsSessionState SessionState => new(scope);
    public PsInvocation MyInvocation => invocation;

    /// <summary>Calls run here, not through reflection, so that their errors keep their own message.</summary>
    internal object? Call(string method, object?[] arguments)
    {
        var text = arguments.Length > 0 ? Ps.Str(arguments[0]) : "";
        switch (method.ToLowerInvariant(), arguments.Length)
        {
            case ("shouldprocess", 1): return Ps.Box(Should(Operation(invocation.MyCommand.Name, text)));
            case ("shouldprocess", 2): return Ps.Box(Should(Operation(Ps.Str(arguments[1]), text)));
            case ("shouldprocess", 3): return Ps.Box(Should(text));
            case ("writeobject", 1): output.WriteAllOrOne(arguments[0], false); break;
            case ("writeobject", 2): output.WriteAllOrOne(arguments[0], Ps.Truth(arguments[1])); break;
            case ("writeverbose", 1): Say("VerbosePreference", RedirectStage.Verbose, text); break;
            case ("writewarning", 1): Say("WarningPreference", RedirectStage.Warnings, text); break;
            case ("writedebug", 1): Say("DebugPreference", RedirectStage.Debug, text); break;
            case ("writeerror", 1) when arguments[0] is PsErrorRecord record: scope.Script.Fail(scope, null, record.Exception.Message, record.Exception, record.By(invocation.MyCommand.Name)); break;
            case ("getunresolvedproviderpathfrompspath", 1): return CommandStage.Full(text);
            case ("throwterminatingerror", 1) when arguments[0] is PsErrorRecord record: throw new RuntimeException(record.Exception.Message, record.Exception) { Thrown = scope.Script.Keep(RedirectStage.Errors, record.By(invocation.MyCommand.Name)), Leaves = scope, IsKept = true };
            default: throw RuntimeException.Unsupported($"$PSCmdlet.{method} with {arguments.Length} argument(s) is not supported in a compiled script.");
        }
        return PsNothing.Value;
    }

    internal static string Operation(string action, string target) => $"Performing the operation \"{action}\" on target \"{target}\".";

    private void Say(string preference, int stream, string text)
    {
        var setting = Ps.Preference(scope.Cell(preference).Peek());
        if (stream == RedirectStage.Warnings) scope.Script.Keep(stream, new PsWarningRecord(text));
        if (setting.Equals("Continue", StringComparison.OrdinalIgnoreCase)) scope.Script.Say(stream, text);
        else if (setting.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw scope.Script.Stopped(preference, stream, text);
    }

    /// <summary>Shows a change that is not made. This is only for the console and cannot be redirected.</summary>
    internal static void Preview(string text) => Console.Out.WriteLine("What if: " + text);

    /// <summary>False under -WhatIf. A change that needs a confirmation stops the script instead of going ahead.</summary>
    private bool Should(string text)
    {
        var preview = Ps.Truth(scope.Cell("WhatIfPreference").Peek());
        if (!binding.ShouldProcess) return preview ? throw RuntimeException.Unsupported($"{invocation.MyCommand.Name} needs [CmdletBinding(SupportsShouldProcess)] to work with -WhatIf in a compiled script.") : true;
        if (preview) { Preview(text); return false; }
        if (Confirms(scope, binding.Impact)) throw RuntimeException.Unsupported($"{text} A compiled script does not ask for confirmation. Use -Confirm:$false to go ahead.");
        Say("VerbosePreference", RedirectStage.Verbose, text);
        return true;
    }

    /// <summary>True when $ConfirmPreference asks for a confirmation of changes with this impact.</summary>
    internal static bool Confirms(Scope scope, int impact)
        => Ps.Preference(scope.Cell("ConfirmPreference").Peek()).ToLowerInvariant() switch { "none" or "" => false, "low" => impact >= 1, "medium" => impact >= 2, _ => impact >= 3 };
}
