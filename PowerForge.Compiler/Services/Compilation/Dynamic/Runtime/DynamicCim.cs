#nullable enable
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PowerForge.Generated.Dynamic;

/// <summary>An error that WMI reports.</summary>
internal sealed class CimException(string message, Exception inner) : Exception(message, inner);

/// <summary>One object of WMI. Its values are converted when a script reads them, because most scripts need only a few.</summary>
internal sealed class CimInstance
{
    private readonly Dictionary<string, object?> _read = new(StringComparer.OrdinalIgnoreCase);
    private object? _values;

    private readonly string[]? _keys;

    /// <param name="source">The object of the scripting library.</param>
    /// <param name="schema">Its class.</param>
    /// <param name="keys">The names of its keys, when the object itself doesn't know them.</param>
    internal CimInstance(object source, CimSchema schema, string[]? keys = null) => (Source, Schema, _keys) = (source, schema, keys);

    internal object Source { get; }
    internal CimSchema Schema { get; }
    internal string Path => Ps.Str(Wmi.Get(Wmi.Get(Source, "Path_")!, "Path"));
    internal string RelativePath => Ps.Str(Wmi.Get(Wmi.Get(Source, "Path_")!, "RelPath"));

    /// <summary>What PowerShell adds to every object of WMI.</summary>
    private static readonly string[] Common = { "PSComputerName", "CimClass", "CimInstanceProperties", "CimSystemProperties" };

    /// <summary>The short names that PowerShell adds to a process.</summary>
    private static readonly Dictionary<string, string> Process = new(StringComparer.OrdinalIgnoreCase) { ["ProcessName"] = "Name", ["Handles"] = "HandleCount", ["VM"] = "VirtualSize", ["WS"] = "WorkingSetSize", ["Path"] = "ExecutablePath" };

    private bool IsProcess => Schema.Is("Win32_Process");
    internal IEnumerable<string> Names => (IsProcess ? Process.Keys : Enumerable.Empty<string>()).Concat(Schema.Names).Concat(Common);
    /// <summary>What a list shows.</summary>
    internal IEnumerable<string> Listed => Schema.Listed ?? Names.Where(static name => name == "PSComputerName" || !Common.Contains(name));

    internal bool Has(string name) => Schema.Types.ContainsKey(name) || Common.Contains(name, StringComparer.OrdinalIgnoreCase) || IsProcess && Process.ContainsKey(name);

    internal object? Get(string name)
    {
        if (_read.TryGetValue(name, out var ready)) return ready;
        if (Schema.Types.TryGetValue(name, out var type))
        {
            // A query for some of the properties leaves the others empty.
            object? value = null;
            try { value = Wmi.Get(Wmi.Call(_values ??= Wmi.Get(Source, "Properties_")!, "Item", name)!, "Value"); }
            catch (COMException error) when (error.HResult == Wmi.NotFound) { }
            value = Schema.Is("Win32_QuickFixEngineering") && name.Equals("InstalledOn", StringComparison.OrdinalIgnoreCase)
                ? DateTime.TryParse(Ps.Str(value), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null
                : Schema.Read(value, type);
            return _read[name] = value;
        }
        if (IsProcess && Process.TryGetValue(name, out var full)) return Get(full);
        return name.ToLowerInvariant() switch
        {
            "cimclass" => new CimClass(Schema),
            "ciminstanceproperties" => new CimProperties(this),
            "cimsystemproperties" => new CimSystemProperties(Schema.Space, Ps.Str(Wmi.Get(Wmi.Get(Source, "Path_")!, "Server")), Schema.Name),
            _ => null
        };
    }

    public override string ToString()
    {
        var caption = Schema.Types.ContainsKey("Caption") ? Get("Caption") as string : null;
        var keys = new List<string>();
        foreach (var name in _keys ?? Wmi.Items(Wmi.Get(Wmi.Get(Source, "Path_")!, "Keys")!).Select(static key => Ps.Str(Wmi.Get(key, "Name"))))
        {
            keys.Add(Get(name) switch { null => name, CimInstance => name + " = ...", string text => $"{name} = \"{text}\"", var value => $"{name} = {Ps.Str(value)}" });
        }
        return Schema.Name + (caption is null ? "" : ": " + caption) + (keys.Count == 0 ? "" : $" ({string.Join(", ", keys)})");
    }
}

internal sealed class CimClass(CimSchema schema)
{
    public string CimClassName => schema.Name;
    public override string ToString() => $"{schema.Space}:{schema.Name}";
}

internal sealed class CimSystemProperties(string space, string server, string name)
{
    public string Namespace => space;
    public string ServerName => server;
    public string ClassName => name;
    public string? Path => null;
    public override string ToString() => "Microsoft.Management.Infrastructure.CimSystemProperties";
}

internal sealed class CimProperties(CimInstance owner) : IEnumerable
{
    public CimProperty? this[string name] => owner.Schema.Names.FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found ? new CimProperty(owner, found) : null;
    public IEnumerator GetEnumerator() => owner.Schema.Names.Select(name => new CimProperty(owner, name)).ToArray().GetEnumerator();
    public override string ToString() => "Microsoft.Management.Infrastructure.Internal.Data.CimPropertiesCollection";
}

internal sealed class CimProperty(CimInstance owner, string name)
{
    public string Name => name;
    public object? Value => owner.Get(name);
    public override string ToString() => Value switch { null => name, string text => $"{name} = \"{text}\"", CimInstance => name + " = ...", var value => $"{name} = {Ps.Str(value)}" };
}

/// <summary>The properties of a class of WMI, and how PowerShell shows its objects.</summary>
internal sealed class CimSchema
{
    private static readonly Dictionary<string, CimSchema> Known = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _services;
    private readonly string[] _family;

    private CimSchema(object services, string space, string name)
    {
        (_services, Space) = (services, space);
        var definition = Wmi.Call(services, "Get", name)!;
        Name = Ps.Str(Wmi.Get(Wmi.Get(definition, "Path_")!, "Class"));
        _family = new[] { Name }.Concat(Ps.Items(Wmi.Get(definition, "Derivation_")).Select(Ps.Str)).ToArray();
        var properties = Wmi.Items(Wmi.Get(definition, "Properties_")!).Select(static item => (Name: Ps.Str(Wmi.Get(item, "Name")), Type: System.Convert.ToInt32(Wmi.Get(item, "CIMType"), CultureInfo.InvariantCulture), Origin: Ps.Str(Wmi.Get(item, "Origin")))).ToArray();
        Types = properties.ToDictionary(static item => item.Name, static item => item.Type, StringComparer.OrdinalIgnoreCase);
        // PowerShell starts with what the class inherits.
        Names = properties.OrderByDescending(item => Array.FindIndex(_family, known => known.Equals(item.Origin, StringComparison.OrdinalIgnoreCase))).ThenBy(static item => item.Name, StringComparer.OrdinalIgnoreCase).Select(static item => item.Name).ToArray();
        if (!space.Equals("root/cimv2", StringComparison.OrdinalIgnoreCase)) return;
        Listed = _family.Select(static item => CimLayouts.Lists.GetValueOrDefault(item)).FirstOrDefault(static item => item is not null)?.Split(',');
        Table = _family.Select(static item => CimLayouts.Tables.GetValueOrDefault(item)).FirstOrDefault(static item => item is not null);
    }

    internal static CimSchema Of(object services, string space, string name)
    {
        var key = space + ":" + name;
        lock (Known) return Known.TryGetValue(key, out var ready) ? ready : Known[key] = new CimSchema(services, space, name);
    }

    internal string Name { get; }
    internal string Space { get; }
    internal string[] Names { get; }
    internal Dictionary<string, int> Types { get; }
    internal string[]? Listed { get; }
    internal string? Table { get; }
    internal bool Is(string name) => Array.Exists(_family, item => item.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal object? Read(object? value, int type)
    {
        if (value is null or DBNull) return null;
        if (value is Array many)
        {
            // An array has the type of its items, also when it is empty.
            var result = Array.CreateInstance(type switch { 2 => typeof(short), 3 => typeof(int), 4 => typeof(float), 5 => typeof(double), 11 => typeof(bool), 16 => typeof(sbyte), 17 => typeof(byte), 18 => typeof(ushort), 19 => typeof(uint), 20 => typeof(long), 21 => typeof(ulong), 103 => typeof(char), 101 => typeof(DateTime), 13 or 102 => typeof(CimInstance), _ => typeof(string) }, many.Length);
            for (var index = 0; index < many.Length; index++) result.SetValue(Read(many.GetValue(index), type), index);
            return result;
        }
        var culture = CultureInfo.InvariantCulture;
        long Whole() => System.Convert.ToInt64(value, culture);
        // COM hands unsigned numbers over as signed ones, and long ones as text.
        return type switch
        {
            2 => unchecked((short)Whole()), 3 => unchecked((int)Whole()), 4 => System.Convert.ToSingle(value, culture), 5 => System.Convert.ToDouble(value, culture), 11 => Ps.Box((bool)value),
            16 => unchecked((sbyte)Whole()), 17 => unchecked((byte)Whole()), 18 => unchecked((ushort)Whole()), 19 => unchecked((uint)Whole()), 20 => Whole(), 21 => ulong.Parse(Ps.Str(value), culture), 103 => (char)unchecked((ushort)Whole()),
            101 => Time(Ps.Str(value)), 102 => Referred(Ps.Str(value)), 13 => Wmi.Wrap(_services, Space, value),
            _ => value
        };
    }

    /// <summary>Another object, of which only its keys are known.</summary>
    private object Referred(string path)
    {
        var parts = Wmi.New("WbemScripting.SWbemObjectPath");
        Wmi.Set(parts, "Path", path);
        var schema = Of(_services, Space, Ps.Str(Wmi.Get(parts, "Class")));
        var empty = Wmi.Call(Wmi.Call(_services, "Get", schema.Name)!, "SpawnInstance_")!;
        var keys = Wmi.Items(Wmi.Get(parts, "Keys")!).ToArray();
        foreach (var key in keys) Wmi.Set(Wmi.Call(Wmi.Get(empty, "Properties_")!, "Item", Ps.Str(Wmi.Get(key, "Name")))!, "Value", Wmi.Get(key, "Value"));
        return new CimInstance(empty, schema, keys.Select(static key => Ps.Str(Wmi.Get(key, "Name"))).ToArray());
    }

    /// <summary>Reads 20261224183000.000000+060, whose last part is the distance to UTC in minutes, or a length of time that ends in :000.</summary>
    internal static object? Time(string text)
    {
        if (text.Length != 25) return null;
        int Part(int start, int length, int missing = 0) => int.TryParse(text.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : missing;
        if (text[21] == ':') return new TimeSpan(Part(0, 8), Part(8, 2), Part(10, 2), Part(12, 2)) + TimeSpan.FromMicroseconds(Part(15, 6));
        try
        {
            var time = new DateTime(Part(0, 4, 1), Part(4, 2, 1), Part(6, 2, 1), Part(8, 2), Part(10, 2), Part(12, 2)).AddMicroseconds(Part(15, 6));
            return text[21] is '+' or '-' && int.TryParse(text.AsSpan(21), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var minutes) ? DateTime.SpecifyKind(time.AddMinutes(-minutes), DateTimeKind.Utc).ToLocalTime() : time;
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>The value as WMI takes it for an argument.</summary>
    internal static object? Written(object? value, int type)
    {
        value = Ps.N(value);
        if (value is null) return DBNull.Value;
        if (value is IList many) return Ps.Array(many).Select(item => Written(item, type)).ToArray();
        T To<T>() => (T)Ps.Convert(value, typeof(T));
        return type switch
        {
            2 => To<short>(), 3 => To<int>(), 4 => To<float>(), 5 => To<double>(), 11 => To<bool>(), 16 => (short)To<sbyte>(), 17 => To<byte>(), 18 => (int)To<ushort>(), 19 => unchecked((int)To<uint>()),
            20 => To<long>().ToString(CultureInfo.InvariantCulture), 21 => To<ulong>().ToString(CultureInfo.InvariantCulture), 103 => (short)To<char>(),
            101 => value switch
            {
                TimeSpan span => $"{span.Days:00000000}{span:hhmmss}.{span.Ticks % TimeSpan.TicksPerSecond / 10:000000}:000",
                string text when Time(text) is not null => text,
                _ => To<DateTime>().ToUniversalTime().ToString("yyyyMMddHHmmss.ffffff", CultureInfo.InvariantCulture) + "+000"
            },
            102 => value is CimInstance other ? other.Path : Ps.Str(value),
            13 => value is CimInstance inside ? inside.Source : throw new RuntimeException("This method needs an object of WMI."),
            _ => Ps.Str(value)
        };
    }
}

/// <summary>Reaches WMI through its scripting library, which is part of Windows.</summary>
internal static class Wmi
{
    internal const int NotFound = unchecked((int)0x80041002);
    private static readonly Dictionary<string, object> Spaces = new(StringComparer.OrdinalIgnoreCase);

    internal static object New(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name) ?? throw new RuntimeException("WMI is not available on this computer."))!;
    internal static object? Get(object target, string name) => Invoke(target, name, BindingFlags.GetProperty);
    internal static void Set(object target, string name, object? value) => Invoke(target, name, BindingFlags.SetProperty, value);
    internal static object? Call(object target, string name, params object?[] arguments) => Invoke(target, name, BindingFlags.InvokeMethod | BindingFlags.GetProperty, arguments);
    internal static IEnumerable<object> Items(object set) => ((IEnumerable)set).Cast<object>();

    private static object? Invoke(object target, string name, BindingFlags kind, params object?[] arguments)
    {
        try { return target.GetType().InvokeMember(name, kind, null, target, arguments, CultureInfo.InvariantCulture) is var result && result is DBNull ? null : result; }
        catch (TargetInvocationException error) when (error.InnerException is COMException inner) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw(); throw; }
    }

    internal static object Services(string space)
    {
        lock (Spaces) return Spaces.TryGetValue(space, out var ready) ? ready : Spaces[space] = Call(New("WbemScripting.SWbemLocator"), "ConnectServer", ".", space.Replace('/', '\\'))!;
    }

    internal static CimInstance Wrap(object services, string space, object source) => new(source, CimSchema.Of(services, space, Ps.Str(Get(Get(source, "Path_")!, "Class"))));

    /// <summary>The results as they arrive.</summary>
    internal static IEnumerable<CimInstance> Query(string space, string text)
    {
        var services = Services(space);
        // Without waiting for the whole result. It cannot be forward only, because .NET asks for the enumerator twice.
        var set = Call(services, "ExecQuery", text, "WQL", 16)!;
        IEnumerator? items = null;
        while (true)
        {
            // The enumerator hides why a query failed. Counting its results tells.
            try { if (!(items ??= ((IEnumerable)set).GetEnumerator()).MoveNext()) yield break; }
            catch (Exception error) when (error is NullReferenceException or COMException) { Get(set, "Count"); throw; }
            if (items.Current is not { } found) { Get(set, "Count"); continue; }
            yield return Wrap(services, space, found);
        }
    }
}

internal sealed partial class CommandStage
{
    private string Space => Has("Namespace") ? Ps.Str(this["Namespace"]).Replace('\\', '/') : "root/cimv2";

    /// <summary>Reports an error of WMI as PowerShell does, and goes on.</summary>
    private void Managed(Action body)
    {
        try { body(); }
        catch (COMException error)
        {
            // Asking for a class that does not exist is answered differently from a query about it.
            var message = error.HResult == Wmi.NotFound && Has("ClassName") ? "Invalid class " : error.Message;
            Fail(message, new CimException(message, error));
        }
    }

    private void GetInstances(object? value)
    {
        // The first argument can also be an object.
        if (Has("ClassName") && this["ClassName"] is CimInstance) { value = this["ClassName"]; _bound.Remove("ClassName"); }
        if (Has("Query") && (Has("ClassName") || Has("Filter") || Has("Property")) || Has("ClassName") && (value is not null || Has("InputObject"))) throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
        if (value is not null)
        {
            foreach (var item in Ps.Items(value))
            {
                var known = item as CimInstance ?? throw new RuntimeException(Unbound);
                Managed(() => Next.Write(Wmi.Wrap(Wmi.Services(known.Schema.Space), known.Schema.Space, Wmi.Call(Wmi.Services(known.Schema.Space), "Get", known.RelativePath)!)));
            }
            return;
        }
        if (!Has("Query") && !Has("ClassName")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: ClassName.");
        var text = Has("Query") ? Ps.Str(this["Query"]) : $"select {(Has("Property") ? string.Join(", ", Ps.Items(this["Property"]).Select(Ps.Str)) : "*")} from {Ps.Str(this["ClassName"])}{(Has("Filter") ? " where " + Ps.Str(this["Filter"]) : "")}";
        Managed(() => { foreach (var item in Wmi.Query(Space, text)) Next.Write(item); });
    }

    private void GetAssociated(object? value)
    {
        foreach (var item in Ps.Items(value))
        {
            var known = item as CimInstance ?? throw new RuntimeException(Unbound);
            var conditions = (Has("Association") ? $" AssocClass = {Ps.Str(this["Association"])}" : "") + (Has("ResultClassName") ? $" ResultClass = {Ps.Str(this["ResultClassName"])}" : "");
            Managed(() => { foreach (var found in Wmi.Query(Has("Namespace") ? Space : known.Schema.Space, $"associators of {{{known.RelativePath}}}{(conditions.Length > 0 ? " where" + conditions : "")}")) Next.Write(found); });
        }
    }

    private void InvokeMethod(object? value)
    {
        NoPreview();
        if (!Has("MethodName")) throw new RuntimeException("Cannot process command because of one or more missing mandatory parameters: MethodName.");
        // The first argument is a class or an object.
        if (Has("ClassName") && this["ClassName"] is not string) { value = this["ClassName"]; _bound.Remove("ClassName"); }
        if (Has("ClassName") && Has("InputObject")) throw new RuntimeException("Parameter set cannot be resolved using the specified named parameters. One or more parameters issued cannot be used together or an insufficient number of parameters were provided.");
        if (Has("Query")) Managed(() => { foreach (var item in Wmi.Query(Space, Ps.Str(this["Query"])).ToArray()) Run(item.Schema.Space, item.RelativePath, item.Schema.Name); });
        else if (Has("ClassName")) Managed(() => Run(Space, Ps.Str(this["ClassName"]), Ps.Str(this["ClassName"])));
        else foreach (var item in Ps.Items(value)) { var known = item as CimInstance ?? throw new RuntimeException(Unbound); Managed(() => Run(known.Schema.Space, known.RelativePath, known.Schema.Name)); }

        void Run(string space, string path, string type)
        {
            var services = Wmi.Services(space);
            var wanted = Ps.Str(this["MethodName"]);
            var definition = Wmi.Call(services, "Get", type)!;
            var method = Wmi.Items(Wmi.Get(definition, "Methods_")!).FirstOrDefault(item => Ps.Str(Wmi.Get(item, "Name")).Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (method is null) { Fail($"Method \"{wanted}\" not found"); return; }
            var input = Wmi.Get(method, "InParameters") is { } declared ? Wmi.Call(declared, "SpawnInstance_") : null;
            var places = input is null ? new Dictionary<string, object>() : Wmi.Items(Wmi.Get(input, "Properties_")!).ToDictionary(static item => Ps.Str(Wmi.Get(item, "Name")), StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry argument in this["Arguments"] as IDictionary ?? new Hashtable())
            {
                if (!places.TryGetValue(Ps.Str(argument.Key), out var place)) { Fail($"Invalid parameter \"{Ps.Str(argument.Key)}\""); return; }
                Wmi.Set(place, "Value", CimSchema.Written(argument.Value, System.Convert.ToInt32(Wmi.Get(place, "CIMType"), CultureInfo.InvariantCulture)));
            }
            var output = Wmi.Call(services, "ExecMethod", input is null ? new object?[] { path, wanted } : new[] { path, wanted, input });
            var schema = CimSchema.Of(services, space, type);
            var result = new PSCustomObject();
            foreach (var item in output is null ? System.Array.Empty<object>() : Wmi.Items(Wmi.Get(output, "Properties_")!).OrderBy(static item => Ps.Str(Wmi.Get(item, "Name")), StringComparer.OrdinalIgnoreCase).ToArray())
                result[Ps.Str(Wmi.Get(item, "Name"))] = schema.Read(Wmi.Get(item, "Value"), System.Convert.ToInt32(Wmi.Get(item, "CIMType"), CultureInfo.InvariantCulture));
            result["PSComputerName"] = null;
            Next.Write(result);
        }
    }
}
