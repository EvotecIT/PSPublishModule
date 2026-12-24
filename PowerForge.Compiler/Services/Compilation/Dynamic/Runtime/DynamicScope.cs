#nullable enable
using System.Collections;
using System.Globalization;

namespace PowerForge.Generated.Dynamic;

/// <summary>One variable in one scope. An unset cell reads the caller's variable, as PowerShell's dynamic scoping does.</summary>
internal sealed class Cell(Scope owner, string name)
{
    private object? _value;
    private Type? _type;
    internal bool Assigned { get; private set; }

    internal object? Get() => Ps.N(Raw());

    /// <summary>Keeps the difference between null and a command that returned nothing, which a pipeline needs.</summary>
    internal object? Raw() => Assigned ? _value : owner.Inherited(name, out var found) is var value && !found && owner.Strict >= 1
        ? throw new RuntimeException($"The variable '${name}' cannot be retrieved because it has not been set.") : value;

    /// <summary>Reads without the strict mode check, for the runtime's own needs.</summary>
    internal object? Peek() => Ps.N(Assigned ? _value : owner.Inherited(name, out _));

    internal object? Set(object? value)
    {
        _value = _type is null ? value : Ps.Convert(value, _type);
        Assigned = true;
        return _value;
    }

    internal object? Constrain(Type type, object? value)
    {
        value = Ps.Convert(value, type);
        _type = type;
        return Set(value);
    }

    internal void Restore(object? value, bool assigned) { _value = value; Assigned = assigned; }
}

internal sealed class Scope(Scope? parent, Script script, string? module = null)
{
    private readonly Scope? _home = module is null ? parent?.Home : null;

    /// <summary>The top scope of the script or module this code belongs to, where its $script: variables live.</summary>
    internal Scope Home => _home ?? this;
    internal Scope? Caller { get; private init; }

    /// <summary>
    /// Opens a scope for code of the given script or module. It sees the variables of the callers that belong there too,
    /// but not those of a function in another module.
    /// </summary>
    internal static Scope Enter(Scope home, Scope caller)
        => new(Current(home, caller), home.Script) { Caller = caller };

    /// <summary>The innermost running scope that belongs to the given script or module.</summary>
    internal static Scope Current(Scope home, Scope caller)
    {
        for (var scope = caller; scope is not null; scope = scope.Caller ?? scope.Parent)
            if (scope.Home == home) return scope;
        return home;
    }

    private readonly Dictionary<string, Cell> _cells = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, PsFunction>? _functions;
    internal Script Script { get; } = script;
    internal Scope? Parent { get; } = parent;

    internal Cell Cell(string name)
    {
        if (!_cells.TryGetValue(name, out var cell)) _cells[name] = cell = new Cell(this, name);
        return cell;
    }

    internal object? Inherited(string name, out bool found)
    {
        found = true;
        for (var scope = Parent; scope is not null; scope = scope.Parent)
            if (scope._cells.TryGetValue(name, out var cell) && cell.Assigned) return cell.Raw();
        found = false;
        return null;
    }

    private int? _strict;

    /// <summary>The Set-StrictMode version in force here: this scope's own, or the caller's in the same script or module. 0 is off.</summary>
    internal int Strict
    {
        get
        {
            for (var scope = this; scope is not null && scope.Home == Home; scope = scope.Parent) if (scope._strict is { } level) return level;
            return 0;
        }
        set => _strict = value;
    }

    internal PsInvocation? Invocation { get; set; }

    internal bool Knows(string name)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
            if (scope._cells.TryGetValue(name, out var cell) && cell.Assigned) return true;
        return false;
    }

    internal void Define(string name, PsFunction function)
    {
        function.Home ??= Home;
        (_functions ??= new(StringComparer.OrdinalIgnoreCase))[name] = function;
    }

    internal void Alias(string name, string target) => Define(name, Function(target));

    internal bool Defines(string name)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
            if (scope._functions?.ContainsKey(name) == true) return true;
        return false;
    }

    internal PsFunction Function(string name)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
            if (scope._functions?.TryGetValue(name, out var function) == true) return function;
        throw new RuntimeException(NativeStage.NotFound(name));
    }
}

/// <summary>State shared by the whole script: the root scope, error handling and output streams.</summary>
internal sealed class Script
{
    internal Script(ISink output)
    {
        Root = new Scope(null, this);
        Output = output;
        foreach (var name in new[] { "ErrorActionPreference", "WarningPreference", "ProgressPreference" }) Root.Cell(name).Set("Continue");
        foreach (var name in new[] { "VerbosePreference", "DebugPreference", "InformationPreference" }) Root.Cell(name).Set("SilentlyContinue");
        Root.Cell("ConfirmPreference").Set("High");
        Root.Cell("WhatIfPreference").Set(Ps.False);
        Root.Cell("PSNativeCommandUseErrorActionPreference").Set(Ps.False);
    }
    internal Scope Root { get; }

    /// <summary>Exported module functions that were not compiled, because the script never calls them by name.</summary>
    internal HashSet<string> Omitted { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal ISink Output { get; }
    internal string Folder { get; init; } = AppContext.BaseDirectory;

    /// <summary>The executable stands in for the script file that $PSCommandPath names.</summary>
    internal string File { get; } = Environment.ProcessPath ?? "";

    /// <summary>Counts the try and catch bodies being run, across functions. An error inside one goes to its handler.</summary>
    internal int TryDepth { get; set; }

    /// <summary>Reports a failed statement so the script continues with the next one. False lets the error propagate.</summary>
    internal bool Resume(Exception error, Scope scope, int depth)
    {
        if (error is PsExit or PsStopPipeline || depth > 0 || error is RuntimeException { Terminating: true }) return false;
        if (error is RuntimeException { Leaves: { } left }) for (var inner = scope; inner is not null; inner = inner.Caller ?? inner.Parent) if (inner == left) return false;
        var preference = Ps.Str(scope.Cell("ErrorActionPreference").Peek());
        if (preference.Equals("Stop", StringComparison.OrdinalIgnoreCase)) return false;
        if (!preference.Equals("SilentlyContinue", StringComparison.OrdinalIgnoreCase) && !preference.Equals("Ignore", StringComparison.OrdinalIgnoreCase)) ReportError(error.Message);
        return true;
    }

    internal static void ReportError(string message) => Console.Error.WriteLine("Error: " + message);

    /// <summary>A command's own error: reported by default, thrown when the caller asked for Stop.</summary>
    internal void Fail(Scope scope, string? action, string message, Exception? inner = null)
    {
        var preference = action ?? Ps.Str(scope.Cell("ErrorActionPreference").Peek());
        if (preference.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw new RuntimeException(message, inner) { Terminating = TryDepth == 0 };
        if (!preference.Equals("SilentlyContinue", StringComparison.OrdinalIgnoreCase) && !preference.Equals("Ignore", StringComparison.OrdinalIgnoreCase)) ReportError(message);
    }

    internal Exception Throw(object? value) => value switch
    {
        PsErrorRecord record => record.Exception is RuntimeException { Terminating: true } ? record.Exception : new RuntimeException(record.Exception.Message, record.Exception) { Terminating = true, Thrown = record },
        Exception error => new RuntimeException(error.Message, error) { Terminating = true, Thrown = error },
        _ => new RuntimeException(value is null ? "ScriptHalted" : Ps.Str(value), null) { Terminating = true, Thrown = value ?? "ScriptHalted" }
    };

    /// <summary>Finds the exception a typed catch matches, looking inside the wrapper PowerShell puts around .NET errors.</summary>
    internal static Exception? Match(Exception error, params Type[] types)
    {
        if (error is PsExit or PsStopPipeline) return null;
        for (var current = error; current is not null; current = current.InnerException)
            if (types.Any(type => type.IsInstanceOfType(current))) return current;
        return null;
    }

    internal static bool CanCatch(Exception error) => error is not (PsExit or PsStopPipeline);

    internal static PsErrorRecord Record(Exception error)
        => error is RuntimeException { Thrown: PsErrorRecord record } ? record
            : new PsErrorRecord(error is RuntimeException { Thrown: Exception thrown } ? thrown : error, (error as RuntimeException)?.Thrown);

    internal static object? Variable(string name) => name.ToLowerInvariant() switch
    {
        "true" => Ps.True, "false" => Ps.False, "null" => null,
        "iswindows" => Ps.Box(OperatingSystem.IsWindows()), "islinux" => Ps.Box(OperatingSystem.IsLinux()), "ismacos" => Ps.Box(OperatingSystem.IsMacOS()),
        "iscoreclr" => Ps.True, "pid" => Environment.ProcessId, "pwd" => Environment.CurrentDirectory,
        "home" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "psculture" => CultureInfo.CurrentCulture.Name, "psuiculture" => CultureInfo.CurrentUICulture.Name,
        _ => throw new RuntimeException($"The automatic variable '{name}' is not supported.")
    };
}

internal delegate void Body(Scope scope, Out output);

/// <summary>A function written in the script.</summary>
internal sealed class PsFunction(string name, Parameter[] parameters, Binding binding, Body? begin, Body? process, Body? end)
{
    internal string Name { get; } = name;
    internal Scope? Home { get; set; }
    internal Stage Call(Scope caller, Arguments arguments) => new FunctionStage(this, caller, arguments);

    internal static void Assign(Scope scope, string command, Parameter parameter, object? value)
    {
        if (parameter.Type is not null) value = scope.Cell(parameter.Name).Constrain(parameter.Type, Converted(command, parameter, value));
        else scope.Cell(parameter.Name).Set(value);
        if (parameter.Mandatory && !parameter.AllowEmpty && (value is null || value is string { Length: 0 } || value is IList { Count: 0 }))
            throw new RuntimeException($"Cannot bind argument to parameter '{parameter.Name}' because it is {(value is null ? "null" : value is string ? "an empty string" : "an empty array")}.");
        parameter.Validate?.Invoke(scope, parameter.Name, scope.Cell(parameter.Name).Peek());
    }

    private static object? Converted(string command, Parameter parameter, object? value)
    {
        try { return Ps.Convert(value, parameter.Type!); }
        catch (RuntimeException error) { throw new RuntimeException($"Cannot process argument transformation on parameter '{parameter.Name}'. {error.Message}", error.InnerException); }
    }

    /// <summary>Binds the arguments of a function or script and fills in its scope. Returns the parameters as the chosen set describes them.</summary>
    internal static Parameter[] Enter(Scope scope, string command, string? path, Parameter[] parameters, Binding binding, Arguments arguments, bool hasInput, bool strict, Out output)
    {
        var known = binding.Advanced ? parameters.Concat((binding.ShouldProcess ? Common.Concat(Changing) : Common).Where(common => !parameters.Any(own => own.Matches(common.Name)))).ToArray() : parameters;
        var bound = arguments.Bind(command, known, binding, strict, hasInput, out var rest, out var set);
        var extra = bound.Where(pair => !parameters.Any(item => item.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var (key, value) in extra)
        {
            bound.Remove(key);
            var (preference, setting) = key switch
            {
                "Verbose" or "Debug" => (key + "Preference", Ps.Truth(value) ? "Continue" : "SilentlyContinue"),
                "WhatIf" => ("WhatIfPreference", Ps.Box(Ps.Truth(value))),
                "Confirm" => ("ConfirmPreference", Ps.Truth(value) ? "Low" : "None"),
                "ErrorAction" => ("ErrorActionPreference", value),
                _ => (key.Replace("Action", "") + "Preference", value)
            };
            scope.Cell(preference).Set(setting);
        }
        parameters = parameters.Select(item => item.In(set)).ToArray();
        var missing = parameters.Where(item => item.Mandatory && !bound.ContainsKey(item.Name) && !(hasInput && (item.Pipeline || item.ByName))).Select(static item => item.Name).ToArray();
        if (missing.Length > 0) throw new RuntimeException($"Cannot process command because of one or more missing mandatory parameters: {string.Join(" ", missing)}.");
        Prepare(scope, command, parameters, bound, rest);
        var table = (Hashtable)scope.Cell("PSBoundParameters").Peek()!;
        foreach (var (key, value) in extra) table[key] = value;
        scope.Invocation = new PsInvocation(command, path, path is null ? scope.Script.File : "", table, rest.ToArray());
        if (binding.Advanced) scope.Cell("PSCmdlet").Set(new PsCmdlet(scope, binding, set, scope.Invocation, output));
        return parameters;
    }

    private static void Prepare(Scope scope, string command, Parameter[] parameters, Dictionary<string, object?> bound, List<object?> rest)
    {
        scope.Cell("args").Set(rest.ToArray());
        foreach (var parameter in parameters)
            if (bound.TryGetValue(parameter.Name, out var value)) Assign(scope, command, parameter, value);
        foreach (var parameter in parameters)
        {
            if (bound.ContainsKey(parameter.Name)) continue;
            var fallback = parameter.Default is { } factory ? factory(scope) : parameter.Switch ? Ps.False : null;
            if (parameter.Type is null || parameter.Default is null && !parameter.Type.IsValueType && parameter.Type != typeof(string)) scope.Cell(parameter.Name).Set(fallback);
            else if (parameter.Default is null && parameter.Type == typeof(string)) scope.Cell(parameter.Name).Constrain(typeof(string), "");
            else if (parameter.Default is null && parameter.Type.IsValueType && !Ps.IsNumeric(parameter.Type) && parameter.Type != typeof(bool)) scope.Cell(parameter.Name).Set(null);
            else scope.Cell(parameter.Name).Constrain(parameter.Type, fallback);
        }
        var table = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var name in bound.Keys) table[name] = scope.Cell(name).Peek();
        scope.Cell("PSBoundParameters").Set(table);
    }

    private sealed class FunctionStage(PsFunction function, Scope caller, Arguments arguments) : Stage
    {
        private readonly Scope _scope = Scope.Enter(function.Home ?? caller.Home, caller);
        private readonly List<object?> _input = new();
        private Parameter[] _fromPipeline = System.Array.Empty<Parameter>();
        private bool _received;

        internal override void Begin()
        {
            var declared = Enter(_scope, function.Name, null, function.Declared, function.Options, arguments, HasInput, function.Options.Advanced, Next);
            var bound = (Hashtable)_scope.Cell("PSBoundParameters").Peek()!;
            _fromPipeline = declared.Where(item => (item.Pipeline || item.ByName) && !bound.ContainsKey(item.Name)).ToArray();
            function.Begin?.Invoke(_scope, Next);
        }

        public override void Write(object? value)
        {
            _received = true;
            if (function.Process is null) { _input.Add(value); if (_fromPipeline.Length == 0) return; }
            var whole = _fromPipeline.FirstOrDefault(static item => item.Pipeline);
            var named = _fromPipeline.Where(item => item.ByName && value is not null && (item.Aliases.Append(item.Name)).Any(name => Members.Has(value, name))).ToArray();
            if (named.Length > 0)
                foreach (var item in named) Assign(_scope, function.Name, item, Members.Get(value, item.Aliases.Append(item.Name).First(name => Members.Has(value, name))));
            else if (whole is not null) Assign(_scope, function.Name, whole, value);
            else if (function.Options.Advanced && function.Process is not null)
                throw new RuntimeException("The input object cannot be bound to any parameters for the command either because the command does not take pipeline input or the input and its properties do not match any of the parameters that take pipeline input.");
            if (function.Process is null) return;
            _scope.Cell("_").Set(value);
            function.Process(_scope, Next);
        }

        internal override void End()
        {
            if (!HasInput && !_received) function.Process?.Invoke(_scope, Next);
            _scope.Cell("input").Set(_input.ToArray().GetEnumerator());
            function.End?.Invoke(_scope, Next);
        }
    }

    private static readonly Parameter[] Common =
    {
        new("ErrorAction") { Aliases = new[] { "ea" } }, new("WarningAction") { Aliases = new[] { "wa" } }, new("InformationAction") { Aliases = new[] { "infa" } },
        new("Verbose") { Aliases = new[] { "vb" }, Switch = true }, new("Debug") { Aliases = new[] { "db" }, Switch = true }
    };
    private static readonly Parameter[] Changing = { new("WhatIf") { Aliases = new[] { "wi" }, Switch = true }, new("Confirm") { Aliases = new[] { "cf" }, Switch = true } };
    private Parameter[] Declared { get; } = parameters;
    private Binding Options { get; } = binding;
    private Body? Begin { get; } = begin;
    private Body? Process { get; } = process;
    private Body? End { get; } = end;
}

/// <summary>A script block used as a value.</summary>
internal sealed class PsScriptBlock(Scope home, Parameter[] parameters, Body body, string text)
{
    internal Stage Call(Scope caller, Arguments arguments)
        => new PsFunction("", parameters, new Binding(), null, null, body) { Home = home.Home }.Call(caller, arguments);

    internal object? Capture(params object?[] arguments)
    {
        var call = new Arguments();
        foreach (var argument in arguments) call.Value(argument);
        var collector = new Collector();
        Pipe.Run(collector, null, Call(home, call));
        return Ps.N(collector.Result());
    }

    internal object? WithItem(object? item) => Ps.N(WithItemRaw(item));

    internal object? WithItemRaw(object? item)
    {
        var scope = new Scope(home, home.Script);
        scope.Cell("_").Set(item);
        var collector = new Collector();
        body(scope, collector);
        return collector.Result();
    }

    /// <summary>ForEach-Object and Where-Object run a block in the current scope, so that it can set the variables there.</summary>
    internal object? Here(Scope caller, object? item)
    {
        var scope = Scope.Current(home.Home, caller);
        var current = scope.Cell("_");
        var (assigned, before) = (current.Assigned, current.Assigned ? current.Peek() : null);
        foreach (var parameter in parameters) scope.Cell(parameter.Name).Set(null);
        current.Set(item);
        var collector = new Collector();
        try { body(scope, collector); }
        finally { current.Restore(before, assigned); }
        return collector.Result();
    }

    public override string ToString() => text;
}
