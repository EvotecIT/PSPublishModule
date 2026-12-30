#nullable enable
using System.Collections;
using System.Globalization;

namespace PowerForge.Generated.Dynamic;

/// <summary>One variable in one scope. An unset cell reads the caller's variable, as PowerShell's dynamic scoping does.</summary>
internal sealed class Cell(Scope owner, string name)
{
    private object? _value;
    private Type? _type;
    private Action<object?>? _check;
    internal bool Assigned { get; private set; }

    internal object? Get() => Ps.N(Raw());

    /// <summary>Keeps the difference between null and a command that returned nothing, which a pipeline needs.</summary>
    internal object? Raw() => Assigned ? _value : owner.Inherited(name, out var found) is var value && !found && owner.Strict >= 1
        ? throw new RuntimeException($"The variable '${name}' cannot be retrieved because it has not been set.") : value;

    /// <summary>Reads without the strict mode check, for the runtime's own needs.</summary>
    internal object? Peek() => Ps.N(Assigned ? _value : owner.Inherited(name, out _));

    /// <summary>What a compound assignment such as += starts from in code with a scope of its own: nothing, when only a caller has the variable.</summary>
    internal object? Local() => Assigned ? Ps.N(_value) : null;

    /// <summary>What $local: and $script: read: this scope's own variable, never one of a caller.</summary>
    internal object? Own() => Ps.N(OwnRaw());

    internal object? OwnRaw() => Assigned ? _value : owner.Strict >= 1 ? throw new RuntimeException($"The variable '${name}' cannot be retrieved because it has not been set.") : null;

    internal object? Set(object? value)
    {
        if (_type is not null) value = Ps.Convert(value, _type);
        if (_check is not null)
        {
            try { _check(Ps.N(value)); }
            catch (RuntimeException error) { throw new RuntimeException($"The variable cannot be validated because the value {Ps.Str(value)} is not a valid value for the {name} variable.", error); }
        }
        _value = value;
        Assigned = true;
        return _value;
    }

    /// <summary>Gives a variable a type while it is still null, which most types do not accept later.</summary>
    internal void Declare(Type type) => Accept(type, null);

    /// <summary>Stores what a caller gave for a parameter, which is already converted and checked.</summary>
    internal void Accept(Type? type, object? value) { _type = type; Restore(value, true); }

    /// <summary>The validation attributes of a parameter also apply to what the function assigns to it.</summary>
    internal void Guard(Action<object?> check) => _check = check;

    /// <summary>Forgets the type and the checks that a parameter with this name had before, as when code is dot-sourced again.</summary>
    internal void Free() => (_type, _check) = (null, null);

    internal object? Constrain(Type type, object? value)
    {
        value = Ps.Convert(value, type);
        _type = type;
        return Set(value);
    }

    internal void Restore(object? value, bool assigned) { _value = value; Assigned = assigned; }
}

internal sealed class Scope(Scope? parent, Script script, string? module = null, bool file = false)
{
    private readonly Scope? _home = module is null ? parent?.Home : null;
    private readonly Scope? _top = module is null && !file ? parent?.Top : null;

    /// <summary>The top scope of the program or module this code belongs to.</summary>
    internal Scope Home => _home ?? this;

    /// <summary>Where $script: variables live: the top scope of the script file or module that is running.</summary>
    internal Scope Top => _top ?? this;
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
    /// <summary>The module whose own scope this is.</summary>
    internal string? Module { get; } = module;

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

    /// <summary>An alias finds its target when it is used, which can be another alias or a built-in command.</summary>
    /// <param name="scope">Where it is defined: global, script, local, or how many scopes further out.</param>
    /// <param name="create">New-Alias without -Force, which keeps an alias that exists.</param>
    internal Stage Aliased(string name, string target, string scope = "local", bool create = false, string? action = null) => new ValueStage(() =>
    {
        if (create && (DynamicCommandTable.Aliases.ContainsKey(name) || Defines(name) && Function(name).IsAlias)) Script.Fail(this, action, $"The alias is not allowed, because an alias with the name '{name}' already exists.");
        else
        {
            At(scope).Define(name, new PsFunction(name, target) { Home = Home });
        }
        return PsNothing.Value;
    });

    /// <summary>The scope that a -Scope parameter names: global, script, local, or how many scopes further out.</summary>
    internal Scope At(string scope)
    {
        var into = scope.ToLowerInvariant() switch { "global" => Script.Root, "script" => Top, "local" => this, _ => null };
        if (into is not null) return into;
        if (!int.TryParse(scope, out var levels) || levels < 0) throw new RuntimeException($"The scope '{scope}' is not valid. Use Global, Script, Local or a number.");
        into = this;
        while (levels-- > 0) into = into.Parent ?? throw new RuntimeException($"The scope number '{scope}' exceeds the number of active scopes.");
        return into;
    }

    /// <summary>The variable that a name reads here, or null when there is none.</summary>
    internal Cell? Holder(string name)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
            if (scope._cells.TryGetValue(name, out var cell) && cell.Assigned) return cell;
        return null;
    }

    /// <summary>The variable of the scope that a name such as script:count asks for, or null for a name without a scope.</summary>
    internal Cell? Named(string name) => name.IndexOf(':') is > 0 and var colon ? At(name[..colon]).Cell(name[(colon + 1)..]) : null;

    internal void Alias(string name, string target) => Define(name, new PsFunction(name, target));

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
        throw new CommandNotFoundException(NativeStage.NotFound(name));
    }
}

/// <summary>State shared by the whole script: the root scope, error handling and output streams.</summary>
internal sealed class Script
{
    internal Script(ISink output)
    {
        Active = Root = new Scope(null, this);
        Output = output;
        foreach (var name in new[] { "ErrorActionPreference", "WarningPreference", "ProgressPreference" }) Root.Cell(name).Set("Continue");
        foreach (var name in new[] { "VerbosePreference", "DebugPreference", "InformationPreference" }) Root.Cell(name).Set("SilentlyContinue");
        Root.Cell("ConfirmPreference").Set("High");
        Root.Cell("WhatIfPreference").Set(Ps.False);
        Root.Cell("PSNativeCommandUseErrorActionPreference").Set(Ps.False);
        Root.Cell("PSNativeCommandArgumentPassing").Set(OperatingSystem.IsWindows() ? "Windows" : "Standard");
    }
    internal Scope Root { get; }

    /// <summary>The scope whose code is running. <see cref="Running"/> keeps it up to date.</summary>
    internal Scope Active { get; set; }

    /// <summary>Exported module functions that were not compiled, because the script never calls them by name.</summary>
    internal HashSet<string> Omitted { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal ISink Output { get; }
    internal string Folder { get; init; } = AppContext.BaseDirectory;

    /// <summary>Where a script file that is part of the program would be, seen from the program.</summary>
    internal string Place(string file) => Path.GetFullPath(Path.Combine(Folder, file));

    /// <summary>Where each stream goes. Without a redirection, everything but results goes to the console.</summary>
    internal Out?[] Streams { get; set; } = new Out?[RedirectStage.Information + 1];

    /// <summary>The variables that keep what the running commands write.</summary>
    internal Watched[] Watching { get; set; } = System.Array.Empty<Watched>();

    internal T Keep<T>(int stream, T message)
    {
        foreach (var item in Watching) if (item.Stream == stream) item.Found.Add(message);
        return message;
    }

    /// <summary>The program uses $PSDefaultParameterValues.</summary>
    internal bool HasDefaults { get; private set; }
    internal void UseDefaults() { HasDefaults = true; Root.Cell("PSDefaultParameterValues").Set(new Hashtable(StringComparer.OrdinalIgnoreCase)); }

    /// <summary>The executable stands in for the script file that $PSCommandPath names.</summary>
    internal string File { get; } = Environment.ProcessPath ?? "";

    /// <summary>Counts the try and catch bodies being run, across functions. An error inside one goes to its handler.</summary>
    internal int TryDepth { get; set; }

    /// <summary>$?: whether the last statement went well.</summary>
    internal bool Ok { get; set; } = true;

    /// <summary>A command of the pipeline that is running reported an error.</summary>
    internal bool Failed { get; set; }

    /// <summary>Starts a pipeline and returns what the one around it has to say so far.</summary>
    internal bool Begin() { var before = Failed; Failed = false; return before; }

    /// <summary>A condition that ran a command has a value, which is all that counts.</summary>
    internal bool Fine(bool value) { Ok = true; return value; }

    /// <summary>Gives an error to the trap that fits. Returns false when the error goes on to whoever called this code.</summary>
    internal bool Trapped(Exception error, Scope scope, Out output, Trap[] traps)
    {
        Exception? found = null;
        var trap = traps.FirstOrDefault(item => (found = item.Type is null ? error : Match(error, item.Type)) is not null);
        // An error that no trap is for ends this code, and the script unless something further out handles it.
        if (trap is null) throw Throw(Record(error));
        var inner = new Scope(scope, this);
        inner.Cell("_").Set(Caught(found!, error));
        try { trap.Body(inner, output); }
        catch (PsFlow flow) when (!flow.HasLabel)
        {
            Ok = false;
            if (flow.Repeats) return true;
            throw Throw(Record(error));
        }
        Ok = false;
        var preference = Ps.Preference(scope.Cell("ErrorActionPreference").Peek()).ToLowerInvariant();
        if (preference == "stop") throw Throw(Record(error));
        if (preference is not ("silentlycontinue" or "ignore")) Report(error);
        return true;
    }

    /// <summary>Says whether the script continues after a failed statement. False lets the error propagate.</summary>
    internal bool Resume(Exception error, Scope scope, int depth)
    {
        if (error is PsExit or PsStopPipeline or PsLeaving || depth > 0 || error is RuntimeException { Terminating: true }) return false;
        if (error is RuntimeException { Leaves: { } left }) for (var inner = scope; inner is not null; inner = inner.Caller ?? inner.Parent) if (inner == left) return false;
        return !Ps.Preference(scope.Cell("ErrorActionPreference").Peek()).Equals("Stop", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reports a failed statement, after the redirections inside it have ended.</summary>
    internal void Report(Exception error, Scope scope)
    {
        Ok = false;
        var preference = Ps.Preference(scope.Cell("ErrorActionPreference").Peek()).ToLowerInvariant();
        if (preference != "ignore") Remember(error is RuntimeException { IsKept: true } ? Record(error) : Keep(RedirectStage.Errors, Record(error)));
        if (preference is not ("silentlycontinue" or "ignore")) Report(error);
    }

    internal void Report(Exception error)
    {
        if (Streams[RedirectStage.Errors] is { } target) target.Write(Record(error)); else Console.Error.WriteLine("Error: " + (error is RuntimeException { Thrown: PsErrorRecord record } ? record.ToString() : error.Message));
    }

    /// <summary>A warning about how a command is called. It isn't one of the command's own, so -WarningVariable doesn't keep it.</summary>
    internal void Warn(Scope scope, string text)
    {
        var setting = Ps.Preference(scope.Cell("WarningPreference").Peek());
        if (setting.Equals("Continue", StringComparison.OrdinalIgnoreCase)) Say(RedirectStage.Warnings, text);
        else if (setting.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw Stopped("WarningPreference", RedirectStage.Warnings, text);
    }

    /// <summary>Writes a message to its stream.</summary>
    internal void Say(int stream, object? value)
    {
        var text = Ps.Str(value);
        PsMessage message = stream switch { RedirectStage.Warnings => new PsWarningRecord(text), RedirectStage.Verbose => new PsVerboseRecord(text), RedirectStage.Debug => new PsDebugRecord(text), _ => new PsInformationRecord(text, value) };
        if (Streams[stream] is { } target) target.Write(message); else Console.Out.WriteLine(message.Prefix + text);
    }

    /// <summary>The error for a message that ends the command. All but information is still shown first.</summary>
    internal RuntimeException Stopped(string preference, int stream, object? value)
    {
        if (stream != RedirectStage.Information) Say(stream, value);
        return new($"The running command stopped because the preference variable \"{preference}\" or common parameter is set to Stop: {Ps.Str(value)}") { Terminating = TryDepth == 0 };
    }

    /// <summary>A command's own error: reported by default, thrown when the caller asked for Stop.</summary>
    internal void Fail(Scope scope, string? action, string message, Exception? inner = null, PsErrorRecord? record = null)
    {
        // An error that is an exception of its own keeps its type.
        var thrown = record ?? (object?)(inner?.Message == message ? inner : null);
        var preference = action ?? Ps.Preference(scope.Cell("ErrorActionPreference").Peek());
        if (preference.Equals("Stop", StringComparison.OrdinalIgnoreCase)) throw new RuntimeException(message, inner) { Terminating = TryDepth == 0, Thrown = thrown, IsKept = Watching.Length > 0 && Keep(RedirectStage.Errors, Record(new RuntimeException(message, inner) { Thrown = thrown })) is not null };
        Failed = true;
        if (preference.Equals("Ignore", StringComparison.OrdinalIgnoreCase)) return;
        var error = new RuntimeException(message, inner) { Thrown = thrown };
        Remember(Keep(RedirectStage.Errors, Record(error)));
        if (!preference.Equals("SilentlyContinue", StringComparison.OrdinalIgnoreCase)) Report(error);
    }

    /// <summary>$Error, with the latest error first.</summary>
    internal ArrayList Errors { get; } = new();

    private void Remember(PsErrorRecord record)
    {
        Errors.Insert(0, record);
        if (Errors.Count > 256) Errors.RemoveAt(256);
    }

    /// <summary>What a catch block gets as $_.</summary>
    internal PsErrorRecord Caught(Exception error, Exception? whole = null)
    {
        Ok = false;
        // A typed catch finds the exception inside the error, whose record says more.
        var record = whole is not null && Record(whole) is var outer && outer.Exception == error ? outer : Record(error);
        if ((whole ?? error) is not RuntimeException { IsKept: true }) Keep(RedirectStage.Errors, record);
        Remember(record);
        return record;
    }

    /// <summary>The error that the innermost catch handles. A throw without a value throws it again, whatever $_ holds by then.</summary>
    internal PsErrorRecord? Handled { get; set; }

    /// <summary>A throw statement.</summary>
    internal Exception Throws(object? value)
    {
        var error = Throw(value);
        if (Watching.Length > 0 && error is RuntimeException thrown) { Keep(RedirectStage.Errors, Record(thrown)); thrown.IsKept = true; }
        return error;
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
        if (error is PsExit or PsStopPipeline or PsLeaving) return null;
        for (var current = error; current is not null; current = current.InnerException)
            if (types.Any(type => type.IsInstanceOfType(current))) return current;
        return null;
    }

    internal static bool CanCatch(Exception error) => error is not (PsExit or PsStopPipeline or PsLeaving);

    internal static PsErrorRecord Record(Exception error)
        => error is RuntimeException { Thrown: PsErrorRecord record } ? record
            : new PsErrorRecord(error is RuntimeException { Thrown: Exception thrown } ? thrown : error, (error as RuntimeException)?.Thrown);

    /// <summary>The folders that Push-Location left.</summary>
    internal Stack<string> Locations { get; } = new();

    private static readonly HashSet<string> Automatic = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "IsWindows", "IsLinux", "IsMacOS", "IsCoreCLR", "PSEdition", "PID", "PWD", "HOME", "PSCulture", "PSUICulture" };
    private static readonly HashSet<string> Unavailable = new(StringComparer.OrdinalIgnoreCase)
        { "?", "$", "^", "Error", "Host", "ExecutionContext", "PSVersionTable", "OFS", "StackTrace", "PSHOME", "ShellId", "PROFILE", "PSStyle", "EnabledExperimentalFeatures", "MyInvocation", "PSScriptRoot", "PSCommandPath", "OutputEncoding", "PSBoundParameters", "PSCmdlet" };

    /// <summary>A variable that PowerShell sets and a script cannot change.</summary>
    internal static bool IsAutomatic(string name) => Automatic.Contains(name);
    /// <summary>A variable of PowerShell that a compiled script does not have.</summary>
    internal static bool IsMissing(string name) => Unavailable.Contains(name);

    internal static object? Variable(string name) => name.ToLowerInvariant() switch
    {
        "true" => Ps.True, "false" => Ps.False, "null" => null,
        "iswindows" => Ps.Box(OperatingSystem.IsWindows()), "islinux" => Ps.Box(OperatingSystem.IsLinux()), "ismacos" => Ps.Box(OperatingSystem.IsMacOS()),
        "iscoreclr" => Ps.True, "psedition" => "Core", "pid" => Environment.ProcessId, "pwd" => new PsPathInfo(Environment.CurrentDirectory),
        "home" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "psculture" => CultureInfo.CurrentCulture.Name, "psuiculture" => CultureInfo.CurrentUICulture.Name,
        _ => throw RuntimeException.Unsupported($"The automatic variable '{name}' is not supported.")
    };
}

internal delegate void Body(Scope scope, Out output);

/// <summary>A trap statement: the errors it is for, or null for all, and what it does.</summary>
internal sealed class Trap(Type? type, Body body)
{
    internal Type? Type { get; } = type;
    internal Body Body { get; } = body;
}

/// <summary>A function written in the script.</summary>
internal sealed class PsFunction(string name, Parameter[] parameters, Binding binding, Body? begin, Body? process, Body? end)
{
    private readonly string? _target;

    /// <summary>An alias for a function or a built-in command.</summary>
    internal PsFunction(string name, string target) : this(name, System.Array.Empty<Parameter>(), new Binding(), null, null, null) => _target = target;

    internal string Name { get; } = name;
    internal Scope? Home { get; set; }

    /// <summary>The script file this is, seen from the program's folder.</summary>
    internal string? File { get; init; }

    /// <param name="called">For a script file, its path as the script wrote it. A dot runs the code in the caller's scope.</param>
    /// <param name="passed">The aliases that led here. One that comes back to itself stands for nothing.</param>
    internal Stage Call(Scope caller, Arguments arguments, string? called = null, HashSet<string>? passed = null)
    {
        if (_target is null)
        {
            var stage = new FunctionStage(this, caller, arguments, called);
            return Options.Advanced ? Kept.Watch(caller, stage, arguments, Name, parameters) : stage;
        }
        passed ??= new(StringComparer.OrdinalIgnoreCase);
        return passed.Add(Name) ? Blocks.Call(Home ?? caller, _target, caller, arguments, passed) : throw new CommandNotFoundException(NativeStage.NotFound(passed.First()));
    }

    internal bool IsAlias => _target is not null;
    internal string? Target => _target;

    internal static void Assign(Scope scope, bool advanced, Parameter parameter, object? value)
    {
        if (parameter.Type is not null) value = Converted(advanced, parameter, value);
        if (parameter.Mandatory && Refused(parameter, value) is { } reason) throw new RuntimeException($"Cannot bind argument to parameter '{parameter.Name}' because it is {reason}.");
        parameter.Validate?.Invoke(scope, parameter.Name, value);
        scope.Cell(parameter.Name).Accept(parameter.Type, value);
    }

    /// <summary>What a mandatory parameter does not accept without one of the Allow attributes.</summary>
    private static string? Refused(Parameter parameter, object? value)
    {
        if (value is null) return parameter.AllowNull ? null : "null";
        if (parameter.Type is not { } type) return null;
        if (type == typeof(string)) return value is string { Length: 0 } && !parameter.AllowEmptyString ? "an empty string" : null;
        if (type.IsInterface || value is not IList items || type == typeof(object)) return null;
        if (items.Count == 0) return parameter.AllowEmptyCollection ? null : type.IsArray ? "an empty array" : "an empty collection";
        if (type.IsArray && type.GetElementType()!.IsValueType) return null;
        foreach (var item in items)
        {
            if (Ps.N(item) is null && !parameter.AllowNull) return "null";
            if (item is string { Length: 0 } && !parameter.AllowEmptyString && (type == typeof(string[]) || type == typeof(List<string>))) return "an empty string";
        }
        return null;
    }

    private static object? Converted(bool advanced, Parameter parameter, object? value)
    {
        try { return Fitting(advanced, parameter, value); }
        catch (RuntimeException error) { throw new RuntimeException($"Cannot process argument transformation on parameter '{parameter.Name}'. {error.Message}", error.IsUnsupported ? error : error.InnerException); }
    }

    private static object? Fitting(bool advanced, Parameter parameter, object? value)
    {
        // A parameter takes less than a cast does: no lists as text in an advanced function, and only numbers as a Boolean.
        if (parameter.Type == typeof(string) && advanced && value is Array) throw new RuntimeException("Cannot convert value to type System.String.");
        if (parameter.Type == typeof(bool) && value is not (bool or Enum) && !Ps.IsNumber(value))
            throw new RuntimeException($"Cannot convert value \"{(value is null ? "" : value.GetType())}\" to type \"System.Boolean\". Boolean parameters accept only Boolean values and numbers, such as $True, $False, 1 or 0.");
        return Ps.Convert(value, parameter.Type!);
    }

    /// <summary>Gives a parameter of a block a value as the ForEach method does, where PowerShell treats it like a variable.</summary>
    internal static void Give(Scope scope, Parameter parameter, object? value)
    {
        value = Ps.N(value);
        if (parameter.Switch && value is not bool) throw new RuntimeException($"Cannot convert the \"{Ps.Str(value)}\" value of type \"{(value is null ? "null" : Ps.TypeName(value.GetType()))}\" to type \"System.Management.Automation.SwitchParameter\".");
        if (parameter.Type is not null) value = Fitting(false, parameter, value);
        try { parameter.Validate?.Invoke(scope, parameter.Name, value); }
        catch (RuntimeException error) { throw new RuntimeException($"The attribute cannot be added because variable {parameter.Name} with value {Ps.Str(value)} would no longer be valid.", error); }
        scope.Cell(parameter.Name).Accept(parameter.Type, value);
    }

    /// <summary>Binds the arguments of a function or script and fills in its scope. Returns the parameters as the chosen set describes them.</summary>
    internal static Parameter[] Enter(Scope scope, string command, string? path, Parameter[] parameters, Binding binding, Arguments arguments, bool hasInput, bool strict, Out output, string? called = null)
    {
        var known = binding.Advanced ? parameters.Concat((binding.ShouldProcess ? Kept.Common.Concat(Changing) : Kept.Common).Where(common => !parameters.Any(own => own.Matches(common.Name)))).ToArray() : parameters;
        var bound = arguments.Bind(command, known, binding, strict, hasInput, out var rest, out var set, binding.Advanced ? Defaults.For(scope, command, known) : null);
        var extra = bound.Where(pair => !parameters.Any(item => item.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var (key, value) in extra)
        {
            bound.Remove(key);
            if (key == "OutBuffer") continue;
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
        Prepare(scope, binding.Advanced, parameters, bound, rest);
        var table = (Hashtable)scope.Cell("PSBoundParameters").Peek()!;
        foreach (var (key, value) in extra) table[key] = value;
        foreach (var (name, variable) in arguments.Watched ?? new()) table[name] = variable;
        foreach (var item in parameters) if (item.Obsolete is { } instead && bound.ContainsKey(item.Name)) scope.Script.Warn(scope, $"Parameter '{item.Name}' is obsolete. {instead}");
        scope.Invocation = new PsInvocation(command, path, path is null ? scope.Script.File : "", table, rest.ToArray()) { Called = called };
        if (binding.Advanced) scope.Cell("PSCmdlet").Set(new PsCmdlet(scope, binding, set, scope.Invocation, output));
        return parameters;
    }

    private static void Prepare(Scope scope, bool advanced, Parameter[] parameters, Dictionary<string, object?> bound, List<object?> rest)
    {
        scope.Cell("args").Set(rest.ToArray());
        foreach (var parameter in parameters) scope.Cell(parameter.Name).Free();
        foreach (var parameter in parameters)
            if (bound.TryGetValue(parameter.Name, out var value)) Assign(scope, advanced, parameter, value);
        Fill(scope, parameters.Where(item => !bound.ContainsKey(item.Name)));
        foreach (var parameter in parameters)
            if (parameter.Validate is { } check) scope.Cell(parameter.Name).Guard(value => check(scope, parameter.Name, value));
        var table = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (var name in bound.Keys) table[name] = scope.Cell(name).Peek();
        scope.Cell("PSBoundParameters").Set(table);
    }

    /// <summary>Gives parameters without an argument their default value, or what their type starts with.</summary>
    internal static void Fill(Scope scope, IEnumerable<Parameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            var fallback = parameter.Default is { } factory ? factory(scope) : parameter.Switch ? Ps.False : null;
            var cell = scope.Cell(parameter.Name);
            if (parameter.Type is null) cell.Set(fallback);
            else if (parameter.Default is not null || parameter.Switch || Ps.IsNumeric(parameter.Type) || parameter.Type == typeof(bool)) cell.Constrain(parameter.Type, fallback);
            else if (parameter.Type == typeof(string)) cell.Constrain(typeof(string), "");
            else cell.Declare(parameter.Type);
        }
    }

    private sealed class FunctionStage(PsFunction function, Scope caller, Arguments arguments, string? called) : Stage
    {
        /// <summary>What dot-sourced code has of its own, although it shares the scope of its caller.</summary>
        private static readonly string[] Own = { "args", "input", "PSBoundParameters", "PSCmdlet", "_" };
        private readonly bool _dotted = called == "." && (function.Home ?? caller.Home) == caller.Home;
        private readonly Scope _scope = called == "." && (function.Home ?? caller.Home) == caller.Home ? caller
            : function.File is not null ? new Scope(caller, caller.Script, file: true) : Scope.Enter(function.Home ?? caller.Home, caller);
        private (object? Value, bool Assigned)[]? _kept;
        private PsInvocation? _invocation;
        private bool _left;
        private readonly List<object?> _input = new();
        private Parameter[] _fromPipeline = System.Array.Empty<Parameter>();
        private (object? Value, bool Assigned)[] _defaults = System.Array.Empty<(object?, bool)>();
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
        private Hashtable _bound = null!;
        private bool _received;

        internal override void Prepare()
        {
            if (_dotted) (_kept, _invocation) = (Own.Select(name => (_scope.Cell(name).Assigned ? _scope.Cell(name).Peek() : null, _scope.Cell(name).Assigned)).ToArray(), _scope.Invocation);
            Parameter[] declared = null!;
            Running.In(_scope, Next, next => declared = Enter(_scope, function.Name, function.File is { } file ? _scope.Script.Place(file) : null, function.Declared, function.Options, arguments, HasInput, function.Options.Advanced, next, called));
            _bound = (Hashtable)_scope.Cell("PSBoundParameters").Peek()!;
            if (!HasInput) return;
            _fromPipeline = declared.Where(item => (item.Pipeline || item.ByName) && !_bound.ContainsKey(item.Name)).ToArray();
            _defaults = _fromPipeline.Select(item => (_scope.Cell(item.Name).Peek(), _scope.Cell(item.Name).Assigned)).ToArray();
        }

        protected override void Begin()
        {
            _scope.Cell("input").Set(System.Array.Empty<object?>().GetEnumerator());
            Leave(function.Begin);
        }

        /// <summary>Runs a part of the code. In a script file, exit ends only that file, unless it is dot-sourced.</summary>
        private void Leave(Body? part)
        {
            if (part is null || _left) return;
            try { Running.In(_scope, Next, next => part(_scope, next)); }
            catch (PsExit exit) when (function.File is not null && !_dotted)
            {
                _left = true;
                _scope.Script.Root.Cell("LASTEXITCODE").Set(Ps.Box(exit.Code));
            }
        }

        internal override void Abort() => Restore();

        private void Restore()
        {
            if (_kept is null) return;
            for (var index = 0; index < Own.Length; index++) _scope.Cell(Own[index]).Restore(_kept[index].Value, _kept[index].Assigned);
            _scope.Invocation = _invocation;
            _kept = null;
        }

        public override void Write(object? value)
        {
            _received = true;
            if (function.Options.Advanced)
            {
                // A value that does not fit is reported, and the next one gets its turn.
                try { if (Bind(value) is { } problem) { _scope.Script.Fail(_scope, null, problem); return; } }
                catch (RuntimeException error) { _scope.Script.Fail(_scope, null, error.Message, error); return; }
            }
            if (function.Process is null) { _input.Add(value); return; }
            _scope.Cell("_").Set(value);
            _scope.Cell("input").Set(new[] { value }.GetEnumerator());
            Leave(function.Process);
        }

        /// <summary>Gives one input to every parameter that takes it, whole or by property, and first in the type it already has. Returns why it does not fit.</summary>
        private string? Bind(object? value)
        {
            // What the previous input set does not carry over to this one.
            for (var index = 0; index < _fromPipeline.Length; index++)
            {
                if (!_taken.Remove(_fromPipeline[index].Name)) continue;
                _scope.Cell(_fromPipeline[index].Name).Restore(_defaults[index].Value, _defaults[index].Assigned);
            }
            foreach (var item in _fromPipeline)
            {
                var name = item.ByName && value is not null ? item.Aliases.Prepend(item.Name).FirstOrDefault(name => Members.Has(value, name)) : null;
                var part = name is null ? null : Members.Get(value, name);
                var taken = item.Pipeline && item.Accepts(value, false) ? value : name is not null && item.Accepts(part, false) ? part
                    : item.Pipeline && item.Accepts(value, true) ? value : name is not null ? part : PsNothing.Value;
                if (taken is PsNothing) continue;
                Assign(_scope, true, item, taken);
                _taken.Add(item.Name);
                // $PSBoundParameters keeps what earlier inputs set, as in PowerShell.
                _bound[item.Name] = _scope.Cell(item.Name).Peek();
            }
            if (_taken.Count == 0)
                return "The input object cannot be bound to any parameters for the command either because the command does not take pipeline input or the input and its properties do not match any of the parameters that take pipeline input.";
            var missing = _fromPipeline.Where(item => item.Mandatory && !_taken.Contains(item.Name)).Select(static item => item.Name).ToArray();
            return missing.Length == 0 ? null : "The input object cannot be bound because it did not contain the information required to bind all mandatory parameters:  " + string.Join(" ", missing);
        }

        protected override void End()
        {
            // An error or exit also gives the caller its own values back.
            try
            {
                if (!HasInput && !_received) Leave(function.Process);
                _scope.Cell("input").Set(_input.ToArray().GetEnumerator());
                Leave(function.End);
            }
            finally { Restore(); }
        }
    }

    private static readonly Parameter[] Changing = { new("WhatIf") { Aliases = new[] { "wi" }, Switch = true, Common = true }, new("Confirm") { Aliases = new[] { "cf" }, Switch = true, Common = true } };
    private Parameter[] Declared { get; } = parameters;
    private Binding Options { get; } = binding;
    private Body? Begin { get; } = begin;
    private Body? Process { get; } = process;
    private Body? End { get; } = end;
}

/// <summary>A script block used as a value.</summary>
internal sealed class PsScriptBlock(Scope home, Parameter[] parameters, Binding binding, Body? end, string text)
{
    internal Body? Begin { get; init; }
    internal Body? Process { get; init; }

    /// <summary>The one part of a block that is not run as a command. A command runs each part at its time.</summary>
    private Body Only => Begin is null && (Process is null || end is null) ? Process ?? end ?? (static (_, _) => { })
        : throw new RuntimeException("The script block cannot be invoked because it contains more than one clause. The Invoke() method can only be used on script blocks that contain a single clause.");

    internal Stage Call(Scope caller, Arguments arguments, string? called = null)
        => new PsFunction("", parameters, binding, Begin, Process, end) { Home = home.Home }.Call(caller, arguments, called);

    /// <summary>The Invoke method always returns a list, with each result as one item.</summary>
    internal System.Collections.ObjectModel.Collection<object?> Invoke(object?[] arguments)
    {
        try { return new(Collect(arguments).ToArray().Select(Ps.N).ToList()); }
        catch (RuntimeException error) { throw new MethodInvocationException("Invoke", arguments.Length, error); }
    }

    internal object? Capture(params object?[] arguments) => Ps.N(Collect(arguments).Result());

    /// <summary>Runs the block as a member of an object, which is $this.</summary>
    internal object? On(object self, params object?[] arguments)
    {
        var around = new Scope(Running.For(home), home.Script);
        around.Cell("this").Set(self);
        return Ps.N(Collect(arguments, around).Result());
    }

    private Collector Collect(object?[] arguments, Scope? around = null)
    {
        _ = Only;
        var call = new Arguments();
        foreach (var argument in arguments) call.Value(argument);
        var collector = new Collector();
        Pipe.Run(collector, null, Call(around ?? Running.For(home), call));
        return collector;
    }

    internal object? WithItem(object? item) => Ps.N(WithItemRaw(item));

    internal object? WithItemRaw(object? item)
    {
        var scope = new Scope(Running.For(home), home.Script);
        scope.Cell("_").Set(item);
        var collector = new Collector();
        Running.In(scope, collector, output => { PsFunction.Fill(scope, parameters); Only(scope, output); });
        return collector.Result();
    }

    /// <summary>ForEach-Object and Where-Object run a block in the current scope, so that it can set the variables there.</summary>
    internal object? Here(Scope caller, object? item)
    {
        var collector = new Collector();
        Here(caller, item, collector);
        return collector.Result();
    }

    /// <summary>The ForEach method also gives the block arguments, in the order of its parameters. $args has the rest.</summary>
    internal void Here(Scope caller, object? item, Out output, object?[]? arguments = null)
    {
        var scope = Scope.Current(home.Home, caller);
        var current = scope.Cell("_");
        var (assigned, before) = (current.Assigned, current.Assigned ? current.Peek() : null);
        // A variable of this scope with the name of a parameter keeps what the block leaves in it, without the type. A new one is gone afterwards.
        var own = parameters.Length == 0 ? System.Array.Empty<(Cell Cell, bool Kept)>() : parameters.Select(item => (Cell: scope.Cell(item.Name), Kept: scope.Cell(item.Name).Assigned)).ToArray();
        var rest = scope.Cell("args");
        var (had, others) = (rest.Assigned, rest.Assigned ? rest.Peek() : null);
        current.Set(item);
        try
        {
            foreach (var (cell, _) in own) cell.Free();
            arguments ??= System.Array.Empty<object?>();
            rest.Set(arguments.Skip(parameters.Length).ToArray());
            var given = Math.Min(parameters.Length, arguments.Length);
            for (var index = 0; index < given; index++) PsFunction.Give(scope, parameters[index], arguments[index]);
            PsFunction.Fill(scope, parameters.Skip(given));
            Running.In(scope, output, next => Only(scope, next));
        }
        finally
        {
            foreach (var (cell, kept) in own) { cell.Free(); if (!kept) cell.Restore(null, false); }
            rest.Restore(others, had);
            current.Restore(before, assigned);
        }
    }

    public override string ToString() => text;
}
