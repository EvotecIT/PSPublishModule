#nullable enable
using System.Collections;
using System.Reflection;

namespace PowerForge.Generated.Dynamic;

/// <summary>A property that a class hides from lists of its properties.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class HiddenAttribute : Attribute;

/// <summary>The code of a method, a constructor or an initial value.</summary>
internal delegate object? MethodBody(Scope scope, Out output);

/// <summary>Runs the code of classes that the script defines. The classes themselves are C# classes that call this.</summary>
internal static class Classes
{
    internal readonly record struct Argument(string Name, Type? Type, object? Value);

    /// <summary>Runs a method in a scope of its own. What it writes without returning it is dropped, and an error ends the method.</summary>
    internal static object? Run(Scope home, object? self, MethodBody body, params Argument[] arguments)
    {
        var script = home.Script;
        var scope = new Scope(home, script);
        if (self is not null) scope.Cell("this").Set(self);
        foreach (var argument in arguments) scope.Cell(argument.Name).Accept(argument.Type, argument.Value ?? (argument.Type == typeof(string) ? "" : null));
        var depth = script.TryDepth;
        script.TryDepth = depth + 1;
        object? result = null;
        try { Running.In(scope, Discard.Output, output => result = Ps.N(body(scope, output))); return result; }
        finally { script.TryDepth = depth; }
    }

    internal static T Get<T>(Scope home, object? self, MethodBody body, params Argument[] arguments) => To<T>(Run(home, self, body, arguments));

    /// <summary>An initial value has to pass the validation attributes of its property as well.</summary>
    internal static T Checked<T>(T value, Action<object?> check) { check(value); return value; }

    internal static T To<T>(object? value) => Ps.Convert(value, typeof(T)) is T converted ? converted : default!;
}

/// <summary>What sets the classes and enumerations of the script apart from those of .NET.</summary>
internal static class UserTypes
{
    internal const string Namespace = "PowerForge.Compiled.Types";
    internal static bool Is(Type type) => type.Namespace == Namespace;

    /// <summary>An object that shows its properties, as custom objects do.</summary>
    internal static bool Shows(object value) => Is(value.GetType()) && value is not (Enum or Exception or IEnumerable);

    /// <summary>The runtime's own types start with letters that PowerShell's don't have.</summary>
    internal static string Name(Type type) => type.Namespace == "PowerForge.Generated.Dynamic" && type.Name.StartsWith("Ps", StringComparison.Ordinal) ? type.Name[2..] : type.Name;

    /// <summary>Where the type is in PowerShell or .NET.</summary>
    internal static string Space(Type type) => type.Name switch
    {
        nameof(CimInstance) or nameof(CimException) or nameof(CimClass) or nameof(CimProperty) or nameof(CimSystemProperties) => "Microsoft.Management.Infrastructure.",
        nameof(ServiceController) or nameof(ServiceControllerStatus) or nameof(ServiceStartMode) or nameof(ServiceType) => "System.ServiceProcess.",
        nameof(WriteErrorException) or nameof(ProcessCommandException) or nameof(ServiceStartupType) or nameof(ServiceCommandException) => "Microsoft.PowerShell.Commands.",
        _ => "System.Management.Automation."
    };

    /// <summary>New-Object with the defaults of the script for what the call leaves out.</summary>
    internal static object Create(Scope scope, Type type, object?[]? arguments, bool fills, object? values)
    {
        Defaults.For(scope, "New-Object", CommandStage.Declared("New-Object"));
        if (arguments is null && Defaults.Has(scope, "New-Object", "ArgumentList", out var given)) arguments = Ps.Array(given);
        if (!fills && Defaults.Has(scope, "New-Object", "Property", out var set)) values = set;
        return Fill(Members.New(type, arguments ?? System.Array.Empty<object?>()), values);
    }

    /// <summary>New-Object -Property.</summary>
    internal static object Fill(object target, object? values)
    {
        if (values is IDictionary table) foreach (DictionaryEntry entry in table) Members.Set(target, Ps.Str(entry.Key), entry.Value);
        return target;
    }

    internal static Type? Find(string name) => typeof(UserTypes).Assembly.GetTypes().FirstOrDefault(type => Is(type) && type.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Converts a table or custom object to a class, property by property.</summary>
    internal static object Create(Type type, object values)
    {
        if (type.GetConstructor(Type.EmptyTypes) is null) throw new RuntimeException($"Cannot convert the \"{Ps.Str(values)}\" value of type \"{Ps.TypeName(values.GetType())}\" to type \"{Ps.TypeName(type)}\".");
        var result = Members.New(type);
        var pairs = values is IDictionary table ? Ps.Pairs(table).Select(static entry => (Name: Ps.Str(entry.Key), entry.Value))
            : ((PSCustomObject)values).Names.Select(name => (Name: name, Value: ((PSCustomObject)values)[name]));
        foreach (var (name, value) in pairs)
        {
            if (!Members.Has(result, name)) throw new RuntimeException($"Cannot create object of type \"{Ps.TypeName(type)}\". The property '{name}' was not found for the '{Ps.TypeName(type)}' object. " +
                $"The settable properties are: {string.Join(", ", Members.Names(result).Select(known => $"[{known} <{Ps.TypeName(type.GetProperty(known)?.PropertyType ?? type.GetField(known)!.FieldType)}>]"))}.");
            try { Members.Set(result, name, value); }
            catch (RuntimeException error) { throw new RuntimeException($"Cannot create object of type \"{Ps.TypeName(type)}\". {error.InnerException?.Message ?? error.Message}", error); }
        }
        return result;
    }
}
