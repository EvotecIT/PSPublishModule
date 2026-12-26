#nullable enable
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace PowerForge.Generated.Dynamic;

/// <summary>Reads properties and calls methods on values whose type is only known while the script runs.</summary>
/// <remarks>Native builds keep the members of every type the script names, and of the types common commands return.</remarks>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The build roots the reachable types.")]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The build roots the reachable types.")]
[UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "The build roots the reachable types.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The build roots the reachable types.")]
internal static partial class Members
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase | BindingFlags.FlattenHierarchy;
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase | BindingFlags.FlattenHierarchy;
    private static readonly ConcurrentDictionary<(Type, string, bool), MemberInfo?> Properties = new();
    private static readonly ConcurrentDictionary<(Type, string, bool), MethodInfo[]> Methods = new();

    internal static object? Get(object? target, string name)
    {
        switch (target)
        {
            case null or PsNothing: return IsCount(name) ? Ps.Box(0) : null;
            case PSCustomObject custom when custom.Has(name): return custom[name];
            case IDictionary table when table.Contains(name): return table[name];
            case not (IDictionary or string) when name.Equals("PSObject", StringComparison.OrdinalIgnoreCase): return new PsObjectView(target);
            case string text when name.Equals("Length", StringComparison.OrdinalIgnoreCase): return Ps.Box(text.Length);
            case ICollection list when name.Equals("Count", StringComparison.OrdinalIgnoreCase): return Ps.Box(list.Count);
            case System.Xml.XmlNode node when XmlNodes.Get(node, name, out var part): return part;
            case PsWebResponse response when name.Equals("BaseResponse", StringComparison.OrdinalIgnoreCase): return response.GetBaseResponse();
            case System.Data.DataRow row when row.Table.Columns.Contains(name): return row[name];
            case CimInstance managed: return managed.Has(name) || !IsCount(name) ? managed.Get(name) : Ps.Box(1);
            case { } when Com.Is(target): return Com.Get(target, name);
            case FileSystemInfo item when Files.Member(item, name, out var added): return added;
            case not (PSCustomObject or IDictionary or string) when Added(target, name, out var extra): return extra;
            case PsPathInfo when name.Equals("Drive", StringComparison.OrdinalIgnoreCase) || name.Equals("Provider", StringComparison.OrdinalIgnoreCase): throw RuntimeException.Unsupported($"The property '{name}' of a path is not supported in a compiled script.");
            case PsScriptBlock when !name.Equals("Count", StringComparison.OrdinalIgnoreCase): throw RuntimeException.Unsupported($"The script block member '{name}' is not supported in a compiled script.");
        }
        if (Find(target.GetType(), name, false) is { } member) return Read(member, target);
        if (target is IEnumerator and not IEnumerable) target = Ps.Items(target).ToArray();
        if (target is IEnumerable items and not (string or IDictionary or System.Xml.XmlNode))
        {
            var values = new List<object?>();
            foreach (var item in items)
                if (Has(item, name) || item is PSCustomObject || item is not null && IsCount(name))
                {
                    var value = Get(item, name);
                    if (value is null) values.Add(null); else values.AddRange(Ps.Loop(value));
                }
            return values.Count switch { 0 => null, 1 => values[0], _ => values.ToArray() };
        }
        if (IsCount(name)) return Ps.Box(1);
        if (target is bool && name.Equals("IsPresent", StringComparison.OrdinalIgnoreCase)) return target;
        if (name.Equals("PSObject", StringComparison.OrdinalIgnoreCase)) return new PsObjectView(target);
        // The runtime's own objects have fewer members than PowerShell's. A missing one must not read as null.
        if (target is not (PSCustomObject or Exception) && target.GetType().Namespace == "PowerForge.Generated.Dynamic") throw RuntimeException.Unsupported($"The member '{name}' of [{Ps.TypeName(target.GetType())}] is not supported in a compiled script.");
        return null;
    }

    /// <summary>Reads a property under the caller's strict mode, where a missing one is an error from version 2.</summary>
    internal static object? Strict(Scope scope, object? target, string name, bool conditional = false)
    {
        if (scope.Strict < 2 || conditional && target is (null or PsNothing)) return Get(target, name);
        if (target is IEnumerator and not IEnumerable) target = Ps.Items(target).ToArray();
        return Found(target, name) ? Get(target, name) : throw new RuntimeException($"The property '{name}' cannot be found on this object. Verify that the property exists.");
    }

    /// <summary>Where-Object and ForEach-Object report a name that an object does not have, and go on with the next object.</summary>
    internal static bool Known(Scope scope, object? target, string name, string kind)
    {
        if (scope.Strict < 2 || Found(target, name) || kind == "member" && (target as PSCustomObject)?.Method(name) is not null || target is not null && kind == "member" && Array.Exists(target.GetType().GetMethods(), method => method.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return true;
        scope.Script.Fail(scope, null, target is null ? "Cannot operate on a 'null' input object." : $"The input name \"{name}\" cannot be resolved to a {kind}.");
        return false;
    }

    private static bool Found(object? target, string name)
    {
        if (target is null or PsNothing) return false;
        if (name.Equals("PSObject", StringComparison.OrdinalIgnoreCase) || target is bool && name.Equals("IsPresent", StringComparison.OrdinalIgnoreCase) || target is ICollection && name.Equals("Count", StringComparison.OrdinalIgnoreCase) || Has(target, name)) return true;
        if (target is not (PSCustomObject or CimInstance or Exception) && target.GetType().Namespace == "PowerForge.Generated.Dynamic") return true;
        return target is IEnumerable items and not (string or IDictionary) && items.Cast<object?>().ToArray() is { Length: > 0 } all && all.All(item => Found(item, name));
    }

    internal static object? StrictStatic(Scope scope, Type type, string name)
        => scope.Strict < 2 || Find(type, name, true) is not null ? GetStatic(type, name) : throw new RuntimeException($"The property '{name}' cannot be found on this object. Verify that the property exists.");

    /// <summary>Reads an item under the caller's strict mode, where a position outside the list is an error from version 3.</summary>
    internal static object? StrictIndex(Scope scope, object? target, object? index)
    {
        if (scope.Strict >= 3 && target is Array { Rank: > 1 } grid)
        {
            // Each number belongs to a dimension of its own, and a list of lists names several places.
            var places = index is IList { Count: > 0 } lists && Ps.Array(lists).All(static item => item is IList) ? Ps.Array(lists) : new[] { index };
            foreach (var place in places) if (!Inside(grid, Spot(grid, place))) throw new RuntimeException("Index was outside the bounds of the array.");
        }
        else if (scope.Strict >= 3 && target is (string or IList))
            foreach (var item in index is IList many ? Ps.Array(many) : new[] { index })
                if (!InRange(target, item)) throw new RuntimeException(target is string or Array ? "Index was outside the bounds of the array." : "Index was out of range. Must be non-negative and less than the size of the collection. (Parameter 'index')");
        var found = Index(target, index);
        return found is PsNothing && scope.Strict >= 2 ? throw new RuntimeException($"Unable to index into an object of type \"{Ps.TypeName(target!.GetType())}\".") : found;
    }

    /// <summary>Properties that PowerShell adds to .NET types.</summary>
    private static bool Added(object target, string name, out object? value)
    {
        value = null;
        bool Is(params string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);
        switch (target)
        {
            case DictionaryEntry entry when Is("Name"): value = entry.Key; return true;
            case DateTime date when Is("DateTime"): value = date.ToLongDateString() + " " + date.ToLongTimeString(); return true;
            case Type own when Is("Name", "FullName") && UserTypes.Name(own) is var known && Ps.TypeName(own) is var full && full != own.ToString(): value = Is("Name") ? known : full; return true;
            case Guid guid when Is("Guid"): value = guid.ToString(); return true;
            case System.Net.IPAddress address when Is("IPAddressToString"): value = address.ToString(); return true;
            case System.Diagnostics.Process process when Processes.Member(process, name, out value): return true;
            case Microsoft.Win32.RegistryKey key when Keys.Member(key, name, out value): return true;
            case PsCommandInfo when Is("Module", "ModuleName", "Parameters", "ParameterSets", "ScriptBlock", "Options", "OutputType", "ResolvedCommand", "ResolvedCommandName", "ReferencedCommand", "Visibility", "HelpUri", "Verb", "Noun", "CmdletBinding", "DefaultParameterSet", "DisplayName", "FileVersionInfo", "Extension", "ImplementingType", "DLL"):
            case PsVariable when Is("Options", "Description", "Visibility", "Module", "ModuleName", "Attributes"):
            case PsMatchInfo when Is("Context"):
            case System.Security.Cryptography.X509Certificates.X509Certificate2 when Is("EnhancedKeyUsageList", "DnsNameList", "SendAsTrustedIssuer"):
            case System.Diagnostics.FileVersionInfo when Is("FileVersionRaw", "ProductVersionRaw"):
                throw RuntimeException.Unsupported($"The property '{name}' that PowerShell adds to [{Ps.TypeName(target.GetType())}] is not supported in a compiled script.");
            default: return false;
        }
    }

    private static bool IsCount(string name) => name.Equals("Count", StringComparison.OrdinalIgnoreCase) || name.Equals("Length", StringComparison.OrdinalIgnoreCase);

    internal static bool Has(object? target, string name) => target switch
    {
        null or PsNothing => false,
        PSCustomObject custom => custom.Has(name),
        IDictionary table when table.Contains(name) => true,
        FileSystemInfo item when Files.Member(item, name, out _) => true,
        System.Xml.XmlNode node when XmlNodes.Get(node, name, out _) => true,
        System.Data.DataRow row when row.Table.Columns.Contains(name) => true,
        CimInstance managed => managed.Has(name),
        { } when Com.Is(target) => Com.Has(target, name),
        not (IDictionary or string) when Added(target, name, out _) => true,
        _ => Find(target.GetType(), name, false) is not null
    };

    /// <summary>The properties to show. Hidden ones of a class are left out, except in JSON.</summary>
    internal static IEnumerable<string> Names(object target, bool hidden = false) => target is PSCustomObject custom ? custom.Names
        : target is System.Xml.XmlNode node ? XmlNodes.Names(node).Concat(node.GetType().GetProperties().Where(static property => property.GetIndexParameters().Length == 0).Select(static property => property.Name)).Distinct(StringComparer.OrdinalIgnoreCase)
        : target is CimInstance managed ? managed.Names
        : target is System.Data.DataRow row ? row.Table.Columns.Cast<System.Data.DataColumn>().Select(static column => column.ColumnName)
        : Com.Is(target) || target is Microsoft.Win32.RegistryKey ? throw RuntimeException.Unsupported($"Listing every property of [{Ps.TypeName(target.GetType())}] is not supported in a compiled script. Name the properties instead.")
        : target is FileSystemInfo or PsPathInfo or System.Diagnostics.Process ? throw RuntimeException.Unsupported("Listing every property of a file, path or process is not supported in a compiled script. Name the properties instead.")
        : Declared(target.GetType(), hidden);

    /// <summary>PowerShell shows public fields after the properties, and before them in JSON.</summary>
    private static IEnumerable<string> Declared(Type type, bool hidden)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(static property => property.GetIndexParameters().Length == 0).Where(property => hidden || !property.IsDefined(typeof(HiddenAttribute), false)).Select(static property => property.Name);
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(static field => field.Name);
        return hidden ? fields.Concat(properties) : properties.Concat(fields);
    }

    internal static void Set(object? target, string name, object? value)
    {
        value = Ps.N(value);
        switch (target)
        {
            case null or PsNothing: throw new RuntimeException($"The property '{name}' cannot be found on this object. Verify that the property exists and can be set.");
            case PSCustomObject custom when custom.Has(name): custom[name] = value; return;
            case IDictionary table: Store(table, name, value); return;
            case System.Xml.XmlNode node: if (XmlNodes.Set(node, name, value)) return; break;
            case System.Data.DataRow row when row.Table.Columns.Contains(name): row[name] = value ?? DBNull.Value; return;
            case CimInstance: throw RuntimeException.Unsupported("Changing an object of WMI is not supported in a compiled script.");
            case { } when Com.Is(target): Com.Set(target, name, value); return;
        }
        var member = target is PSCustomObject ? null : Find(target.GetType(), name, false);
        try
        {
            if (member is PropertyInfo { CanWrite: true } property) { property.SetValue(target, Ps.Convert(value, property.PropertyType)); return; }
            if (member is FieldInfo { IsInitOnly: false } field) { field.SetValue(target, Ps.Convert(value, field.FieldType)); return; }
        }
        catch (RuntimeException error) { throw new RuntimeException($"Exception setting \"{member!.Name}\": \"{error.Message}\"", error); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            throw new RuntimeException($"Exception setting \"{name}\": \"{error.InnerException.Message}\"", error.InnerException);
        }
        throw new RuntimeException(member is null ? $"The property '{name}' cannot be found on this object. Verify that the property exists and can be set." : $"'{name}' is a ReadOnly property.");
    }

    internal static object? GetStatic(Type type, string name)
        => Find(type, name, true) is { } member ? Read(member, null) : null;

    internal static void SetStatic(Type type, string name, object? value)
    {
        if (Find(type, name, true) is FieldInfo { IsInitOnly: false, IsLiteral: false } field)
        {
            try { field.SetValue(null, Ps.Convert(value, field.FieldType)); }
            catch (RuntimeException error) { throw new RuntimeException($"Exception setting \"{field.Name}\": \"{error.Message}\"", error); }
            return;
        }
        if (Find(type, name, true) is not PropertyInfo { CanWrite: true } property) throw new RuntimeException($"The property '{name}' cannot be found on this object. Verify that the property exists and can be set.");
        try { property.SetValue(null, Ps.Convert(value, property.PropertyType)); }
        catch (RuntimeException error) { throw new RuntimeException($"Exception setting \"{property.Name}\": \"{error.Message}\"", error); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { throw new RuntimeException($"Exception setting \"{property.Name}\": \"{error.InnerException.Message}\"", error.InnerException); }
    }

    private static object? Read(MemberInfo member, object? target)
    {
        try { return member is PropertyInfo property ? property.GetValue(target) : ((FieldInfo)member).GetValue(target); }
        // PowerShell reads a property that throws as null.
        catch (TargetInvocationException) { return null; }
    }

    private static MemberInfo? Find(Type type, string name, bool shared) => Properties.GetOrAdd((type, name, shared), static key =>
    {
        var flags = key.Item3 ? Static : Instance;
        MemberInfo? property = key.Item1.GetProperties(flags).Where(item => item.Name.Equals(key.Item2, StringComparison.OrdinalIgnoreCase) && item.GetIndexParameters().Length == 0)
            .OrderBy(item => item.DeclaringType == key.Item1 ? 0 : 1).FirstOrDefault();
        property ??= key.Item1.GetFields(flags).FirstOrDefault(item => item.Name.Equals(key.Item2, StringComparison.OrdinalIgnoreCase));
        if (property is null && Trimmed(key.Item1) && !IsCount(key.Item2) && !key.Item2.Equals("PSObject", StringComparison.OrdinalIgnoreCase))
            throw RuntimeException.Unsupported($"The member '{key.Item2}' of [{Ps.TypeName(key.Item1)}] may be missing from this native build. Name the type in the script, for example [{key.Item1.FullName}], or build without --native.");
        return property;
    });

    /// <summary>A native build drops members it does not expect to need, which must not look like a property without a value.</summary>
    private static bool Trimmed(Type type)
        => !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported && !type.IsArray && !typeof(IEnumerable).IsAssignableFrom(type) && !typeof(IEnumerator).IsAssignableFrom(type)
            && type.Namespace?.StartsWith("PowerForge.", StringComparison.Ordinal) != true && !KeptTypes.Names.Contains((type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? "");

    internal static object? Call(object? target, string name, params object?[] arguments)
    {
        if (target is null or PsNothing) throw new RuntimeException("You cannot call a method on a null-valued expression.");
        if (target is PsCmdlet cmdlet) return cmdlet.Call(name, arguments);
        if (Com.Is(target) && !name.Equals("GetType", StringComparison.OrdinalIgnoreCase)) return Com.Call(target, name, arguments);
        if (target is PsScriptBlock script)
        {
            // One list is taken as the list of arguments.
            if (arguments is [object?[] all]) arguments = all;
            if (name.Equals("Invoke", StringComparison.OrdinalIgnoreCase)) return script.Invoke(arguments);
            if (name.Equals("InvokeReturnAsIs", StringComparison.OrdinalIgnoreCase)) return script.Capture(arguments);
        }
        var type = target.GetType();
        if (name.Equals("GetType", StringComparison.OrdinalIgnoreCase) && type.Namespace == "PowerForge.Generated.Dynamic")
            return target is PSCustomObject or CimInstance or ServiceController or Enum or PSCredential or WebRequestSession or Exception or PsErrorRecord or PsMessage or PsHostInformationMessage or PsScriptBlock ? type : throw RuntimeException.Unsupported($"GetType() on [{Ps.TypeName(type)}] is not supported in a compiled script.");
        if ((target as PSCustomObject)?.Method(name) is { } added) return added.On(target, arguments);
        // Unlike the object in a string, the method of a custom object gives no text.
        if (target is PSCustomObject && name.Equals("ToString", StringComparison.OrdinalIgnoreCase)) return "";
        var methods = target is PSCustomObject ? System.Array.Empty<MethodInfo>() : Group(type, name, false);
        if (methods.Length == 0 && target is IEnumerable and not (string or IDictionary or System.Xml.XmlNode) && Ps.Items(target).ToArray() is { Length: > 0 } members)
        {
            // The items of each result become one list.
            var results = new List<object?>();
            foreach (var item in members)
            {
                if (item is null || Call(item, name, arguments) is var result && result is PsNothing) continue;
                if (result is null) results.Add(null); else results.AddRange(Ps.Loop(result));
            }
            return results.Count switch { 0 => PsNothing.Value, 1 => results[0], _ => results.ToArray() };
        }
        if (methods.Length == 0) throw new RuntimeException($"Method invocation failed because [{Ps.TypeName(type)}] does not contain a method named '{name}'.");
        return Invoke(methods, target, name, arguments);
    }

    internal static object? CallStatic(Type type, string name, params object?[] arguments)
    {
        if (name.Equals("new", StringComparison.OrdinalIgnoreCase))
            return type.IsValueType || type == typeof(PSCustomObject) || Array.Exists(type.GetConstructors(), item => Cost(item, arguments) < int.MaxValue) ? New(type, arguments)
                : throw new RuntimeException($"Cannot find an overload for \"new\" and the argument count: \"{arguments.Length}\".");
        var methods = Group(type, name, true);
        if (methods.Length == 0) throw new RuntimeException($"Method invocation failed because [{Ps.TypeName(type)}] does not contain a method named '{name}'.");
        return Invoke(methods, null, name, arguments);
    }

    /// <summary>The type that a variable or an expression before :: holds.</summary>
    internal static Type TypeIn(object? value) => value is null or PsNothing ? throw new RuntimeException("You cannot call a method on a null-valued expression.") : value as Type ?? value.GetType();

    internal static int CountStatic(Type type, string name) => Group(type, name, true).Length;

    private static MethodInfo[] Group(Type type, string name, bool shared) => Methods.GetOrAdd((type, name, shared), static key =>
    {
        var found = key.Item1.GetMethods(key.Item3 ? Static : Instance).Where(method => method.Name.Equals(key.Item2, StringComparison.OrdinalIgnoreCase) && !method.IsGenericMethodDefinition).ToList();
        if (found.Count == 0 && !key.Item3)
            found = key.Item1.GetInterfaces().SelectMany(static contract => contract.GetMethods()).Where(method => method.Name.Equals(key.Item2, StringComparison.OrdinalIgnoreCase) && !method.IsGenericMethodDefinition).ToList();
        return found.ToArray();
    });

    internal static object New(Type type, params object?[] arguments)
    {
        if (type == typeof(PSCustomObject)) return new PSCustomObject();
        if (arguments.Length == 0 && type.IsValueType) return Activator.CreateInstance(type)!;
        var constructors = type.GetConstructors();
        var chosen = Choose(constructors, arguments, out var converted)
            ?? throw new RuntimeException(constructors.Any(item => item.GetParameters().Length == arguments.Length)
                ? $"Cannot convert the \"{string.Join(" ", arguments.Select(Ps.Str))}\" value to type \"{Ps.TypeName(type)}\"."
                : $"A constructor was not found. Cannot find an appropriate constructor for type {Ps.TypeName(type)}.");
        try { return ((ConstructorInfo)chosen).Invoke(converted); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            if (UserTypes.Is(type)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw new MethodInvocationException(".ctor", arguments.Length, error.InnerException);
        }
    }

    private static object? Invoke(MethodInfo[] methods, object? target, string name, object?[] arguments)
    {
        MethodBase? chosen;
        object?[] converted;
        try { chosen = Choose(methods, arguments, out converted); }
        catch (ReferenceException error) { throw new MethodInvocationException(name, arguments.Length, error); }
        if (chosen is not MethodInfo method)
            throw new RuntimeException($"Cannot find an overload for \"{name}\" and the argument count: \"{arguments.Length}\".");
        try
        {
            var result = method.Invoke(target, converted);
            for (var index = 0; index < arguments.Length; index++)
                if (arguments[index] is PsReference reference) reference.Value = converted[index];
            return method.ReturnType == typeof(void) ? PsNothing.Value : result;
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            if (error.InnerException is PsExit or PsStopPipeline or PsLeaving || UserTypes.Is(method.DeclaringType!)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw new MethodInvocationException(name, arguments.Length, error.InnerException);
        }
    }

    /// <summary>Picks the overload whose parameters are closest to the arguments, as PowerShell does.</summary>
    private static MethodBase? Choose(MethodBase[] candidates, object?[] arguments, out object?[] converted)
    {
        foreach (var candidate in candidates.Select(method => (method, cost: Cost(method, arguments))).Where(static item => item.cost < int.MaxValue).OrderBy(static item => item.cost))
        {
            try { converted = Bind(candidate.method.GetParameters(), arguments); return candidate.method; }
            catch (RuntimeException error) when (candidates.Length > 1 && error is not ReferenceException) { }
        }
        converted = System.Array.Empty<object?>();
        return null;
    }

    private static bool Expands(ParameterInfo[] parameters, object?[] arguments)
        => parameters.Length > 0 && parameters[^1].IsDefined(typeof(ParamArrayAttribute), false) &&
           !(arguments.Length == parameters.Length && (arguments[^1] is null || Price(arguments[^1], parameters[^1].ParameterType) < 100));

    private static int Cost(MethodBase method, object?[] arguments)
    {
        var parameters = method.GetParameters();
        if (parameters.Any(static item => item.ParameterType.IsByRefLike || item.ParameterType.IsPointer)) return int.MaxValue;
        var expands = Expands(parameters, arguments);
        if (arguments.Length > parameters.Length && !expands) return int.MaxValue;
        var total = expands ? 5 : 0;
        for (var index = 0; index < Math.Max(parameters.Length, arguments.Length); index++)
        {
            if (index >= arguments.Length)
            {
                if (!parameters[index].IsOptional && !(expands && index == parameters.Length - 1)) return int.MaxValue;
                total += 3; continue;
            }
            var type = expands && index >= parameters.Length - 1 ? parameters[^1].ParameterType.GetElementType()! : parameters[index].ParameterType;
            var price = Price(arguments[index], type);
            if (price == int.MaxValue) return price;
            total += price;
        }
        return total;
    }

    private static int Price(object? value, Type type)
    {
        if (type.IsByRef) return value is PsReference ? 0 : int.MaxValue;
        if (value is PsReference) return int.MaxValue;
        if (value is NullString) return type == typeof(string) ? 0 : type.IsValueType ? int.MaxValue : 1;
        if (value is null) return type.IsValueType ? 200 : type == typeof(string) ? 2 : 1;
        var actual = value.GetType();
        if (actual == type) return 0;
        if (type == typeof(object)) return 60;
        if (type.IsAssignableFrom(actual)) return type.IsInterface ? 4 : 2;
        if (Ps.IsNumber(value) && Ps.IsNumeric(type)) return type == typeof(long) && value is int ? 1 : type == typeof(double) ? 3 : type == typeof(decimal) ? 4 : 20;
        if (value is string { Length: 1 } && type == typeof(char)) return 10;
        if (value is string && type.IsEnum) return 15;
        if (value is char && type == typeof(string)) return 8;
        if (value is PsScriptBlock && type == typeof(System.Text.RegularExpressions.MatchEvaluator)) return 5;
        if (typeof(Delegate).IsAssignableFrom(type) || value is PsScriptBlock) return int.MaxValue;
        if (type == typeof(string)) return 70;
        if (type.IsArray) return 80;
        return 90;
    }

    /// <summary>A constructor takes the value as it is. A conversion does not convert twice.</summary>
    internal static bool Accepts(Type type, object value) => Array.Exists(type.GetConstructors(), item => item.GetParameters() is { Length: 1 } only && Price(value, only[0].ParameterType) is < 5 or 60);

    private static object Referenced(object value, Type type)
    {
        try { return Ps.Convert(value, type); }
        catch (RuntimeException error) { throw new ReferenceException(error); }
    }

    private static object?[] Bind(ParameterInfo[] parameters, object?[] arguments)
    {
        var expands = Expands(parameters, arguments);
        var result = new object?[parameters.Length];
        for (var index = 0; index < parameters.Length; index++)
        {
            var type = parameters[index].ParameterType;
            if (expands && index == parameters.Length - 1)
            {
                var element = type.GetElementType()!;
                var rest = System.Array.CreateInstance(element, Math.Max(0, arguments.Length - index));
                for (var item = 0; item < rest.Length; item++) rest.SetValue(Ps.Convert(arguments[index + item], element), item);
                result[index] = rest;
            }
            else if (index >= arguments.Length) result[index] = Type.Missing;
            else if (arguments[index] is PsReference reference)
            {
                var element = type.GetElementType()!;
                result[index] = Ps.N(reference.Value) is { } current ? element.IsInstanceOfType(current) ? current : Referenced(current, element) : element.IsValueType ? Activator.CreateInstance(element) : null;
            }
            // PowerShell passes null to a string parameter as an empty string.
            else result[index] = arguments[index] is NullString && type != typeof(object) ? null : arguments[index] is null ? type == typeof(string) ? "" : type.IsValueType ? Ps.Convert(null, type) : null : Ps.Convert(arguments[index], type);
        }
        for (var index = 0; index < result.Length; index++)
            if (ReferenceEquals(result[index], Type.Missing)) result[index] = parameters[index].HasDefaultValue ? parameters[index].DefaultValue : null;
        return result;
    }

    internal static object? Index(object? target, object? index)
    {
        if (target is null or PsNothing) throw new RuntimeException("Cannot index into a null array.");
        if (Com.Is(target)) return Com.Call(target, "Item", index is IList several ? Ps.Array(several) : new[] { index });
        if (target is System.Data.DataRow row) return index is string column ? row[column] : row[(int)Ps.Convert(index, typeof(int))];
        if (target is IDictionary table)
        {
            if (index is IList keys) return Ps.Array(keys).Select(key => Index(table, key)).ToArray();
            if (index is null) return null;
            return target is System.Collections.Specialized.OrderedDictionary ordered && index is int position ? position < ordered.Count && position >= 0 ? ordered[position] : null : table[Entry(table)?.Key is { } known ? Ps.Convert(index, known) : index];
        }
        if (target is Array { Rank: > 1 } grid)
        {
            // A list of lists names several places.
            if (index is IList places && places.Count > 0 && Ps.Array(places).All(static item => item is IList)) return Ps.Array(places).Select(item => Index(target, item)).ToArray();
            var spot = Spot(grid, index);
            return Inside(grid, spot) ? grid.GetValue(spot) : null;
        }
        var item = target is string or IList ? System.Array.Empty<MethodInfo>() : Group(target.GetType(), "get_Item", false);
        // A single value is its own first and last item. PowerShell has nothing in the other places.
        if (target is not (string or IList) && item.Length == 0)
            return index is null ? throw NoIndex() : index is not IList && (Ps.Same(0, index) || Ps.Same(-1, index)) ? target : PsNothing.Value;
        if (index is IList many) return Ps.Array(many).Where(item => InRange(target, item)).Select(item => Index(target, item)).ToArray();
        if (target is string or IList)
        {
            var place = (int)Ps.Convert(index ?? throw NoIndex(), typeof(int));
            var count = target is string text ? text.Length : ((IList)target).Count;
            if (place < 0) place += count;
            return place < 0 || place >= count ? null : target is string letters ? letters[place] : ((IList)target)[place];
        }
        return Invoke(item, target, "get_Item", new[] { index });
    }

    private static RuntimeException NoIndex() => new("Index operation failed; the array index evaluated to null.");

    /// <summary>The types of the keys and values of a generic dictionary. Other tables take anything.</summary>
    private static (Type Key, Type Value)? Entry(IDictionary table)
        => table is Hashtable or System.Collections.Specialized.OrderedDictionary ? null : Entries.GetOrAdd(table.GetType(), static type =>
            type.GetInterfaces().FirstOrDefault(static item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IDictionary<,>))?.GetGenericArguments() is { } types ? (types[0], types[1]) : null);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, (Type Key, Type Value)?> Entries = new();

    private static void Store(IDictionary table, object key, object? value)
    {
        if (Entry(table) is { } types) table[Ps.Convert(key, types.Key)] = Ps.Convert(value, types.Value);
        else table[key] = value;
    }

    /// <summary>One place in an array with several dimensions. Negative numbers count from the end, as in other arrays.</summary>
    private static int[] Spot(Array grid, object? index)
    {
        var places = index is IList several ? Ps.Array(several) : new[] { index };
        if (places.Length != grid.Rank) throw new RuntimeException($"You cannot index into a {grid.Rank} dimensional array with index [{string.Join(",", places.Select(Ps.Str))}].");
        return places.Select((item, dimension) => (int)Ps.Convert(item, typeof(int)) is var place && place < 0 && grid.GetLowerBound(dimension) >= 0 ? place + grid.GetUpperBound(dimension) + 1 : place).ToArray();
    }

    private static bool Inside(Array grid, int[] spot) => spot.Select((place, dimension) => place >= grid.GetLowerBound(dimension) && place <= grid.GetUpperBound(dimension)).All(static item => item);

    private static bool InRange(object target, object? index)
    {
        var count = target is string text ? text.Length : target is IList list ? list.Count : int.MaxValue;
        var place = (int)Ps.Convert(index, typeof(int));
        return place < count && place >= -count;
    }

    internal static void SetIndex(object? target, object? index, object? value)
    {
        if (target is not null && Com.Is(target)) { Com.SetItem(target, index, value); return; }
        if (target is System.Data.DataRow row) { if (index is string column) row[column] = value ?? DBNull.Value; else row[(int)Ps.Convert(index, typeof(int))] = value ?? DBNull.Value; return; }
        value = Ps.N(value);
        if (target is null or PsNothing) throw new RuntimeException("Cannot index into a null array.");
        if (target is System.Collections.Specialized.OrderedDictionary ordered && index is int position) { ordered[position] = value; return; }
        if (target is IDictionary table) { Store(table, index ?? throw new RuntimeException("Index operation failed; the array index evaluated to null."), value); return; }
        if (target is Array { Rank: > 1 } grid)
        {
            var spot = Spot(grid, index);
            if (!Inside(grid, spot)) throw new RuntimeException("Index was outside the bounds of the array.", new IndexOutOfRangeException());
            grid.SetValue(Ps.Convert(value, grid.GetType().GetElementType()!), spot);
            return;
        }
        if (target is IList list)
        {
            var place = (int)Ps.Convert(index, typeof(int));
            if (place < 0) place += list.Count;
            if (place < 0 || place >= list.Count) throw new RuntimeException("Index was outside the bounds of the array.", new IndexOutOfRangeException());
            var type = target.GetType();
            list[place] = type.IsArray ? Ps.Convert(value, type.GetElementType()!) : type.IsGenericType ? Ps.Convert(value, type.GetGenericArguments()[0]) : value;
            return;
        }
        var setter = Group(target.GetType(), "set_Item", false);
        if (setter.Length == 0) throw new RuntimeException($"Unable to index into an object of type \"{Ps.TypeName(target.GetType())}\".");
        Invoke(setter, target, "set_Item", new[] { index, value });
    }
}

/// <summary>The part of $value.PSObject that scripts use to list properties.</summary>
internal sealed class PsObjectView(object target)
{
    public PsPropertyList Properties { get; } = new(target);
    public object BaseObject => target;
    public object Copy() => target is PSCustomObject custom ? custom.Copy() : target;
}

internal sealed class PsPropertyList(object target) : IEnumerable
{
    public PsProperty? this[string name] => Members.Has(target, name) ? new PsProperty(target, Members.Names(target, hidden: true).First(item => item.Equals(name, StringComparison.OrdinalIgnoreCase))) : null;
    public IEnumerator GetEnumerator() => Members.Names(target).Select(name => new PsProperty(target, name)).ToArray().GetEnumerator();
    public void Remove(string name) => ((PSCustomObject)target).Remove(name);
}

internal sealed class PsProperty(object target, string name)
{
    public string Name { get; } = name;
    public object? Value { get => Members.Get(target, Name); set => Members.Set(target, Name, value); }
    public bool IsGettable => true;
    public bool IsSettable => target is PSCustomObject custom ? custom.Settable(Name) : target.GetType().GetProperty(Name) is { SetMethod.IsPublic: true } || target.GetType().GetField(Name) is { IsInitOnly: false };
    public bool IsInstance => true;
    public string MemberType => target is PSCustomObject custom ? custom.Kind(Name) : "Property";
    public string TypeNameOfValue => target is PSCustomObject ? Value?.GetType().FullName ?? "System.Object" : target.GetType().GetProperty(Name)?.PropertyType.FullName ?? Value?.GetType().FullName ?? "System.Object";
}

/// <summary>Assignments that read the current value first, and the forms PowerShell also uses as expressions.</summary>
internal static class Assign
{
    internal static object? Member(object? target, string name, Func<object?, object?> change, Scope? strict = null)
    {
        var value = change(strict is null ? Members.Get(target, name) : Members.Strict(strict, target, name));
        Members.Set(target, name, value);
        return value;
    }

    internal static object? Static(Type type, string name, object? value) { Members.SetStatic(type, name, value); return value; }
    internal static object? Static(Type type, string name, Func<object?, object?> change) => Static(type, name, change(Members.GetStatic(type, name)));

    internal static object? Index(object? target, object? index, Func<object?, object?> change)
    {
        var value = change(Members.Index(target, index));
        Members.SetIndex(target, index, value);
        return value;
    }

    internal static object? SetMember(object? target, string name, object? value) { Members.Set(target, name, value); return value; }

    /// <summary>PowerShell works out the value before the place it goes to.</summary>
    internal static object? SetIndex(object? value, object? target, object? index) { Members.SetIndex(target, index, value); return value; }
    internal static object? Environment(string name, object? value) { System.Environment.SetEnvironmentVariable(name, value is null ? null : Ps.Str(value)); return value; }

    internal static object? After(Cell cell, int step)
    {
        var before = cell.Get();
        cell.Set(Ps.Step(before, step));
        return before ?? Ps.Box(0);
    }

    /// <summary>The last variable takes everything that is left.</summary>
    internal static object? Many(object? value, params Func<object?, object?>[] targets)
    {
        var items = value is null ? System.Array.Empty<object?>() : Ps.Array(value);
        for (var index = 0; index < targets.Length; index++)
            targets[index](index >= items.Length ? null : index == targets.Length - 1 && items.Length > targets.Length ? items.Skip(index).ToArray() : items[index]);
        return value;
    }

    internal static object? GetOrCall(object? target, string name) => (target as PSCustomObject)?.Method(name) is { } added ? added.On(target, System.Array.Empty<object?>()) : target is null || Members.Has(target, name) || target is PSCustomObject && name.ToLowerInvariant() is not ("tostring" or "gettype") ? Members.Get(target, name) : Members.Call(target, name);
}

/// <summary>A command whose result is one computed value.</summary>
internal sealed class ValueStage(Func<object?> value) : Stage
{
    public override void Write(object? item) { }
    protected override void End() { if (value() is var result && result is not PsNothing) Next.Write(result); }
}
