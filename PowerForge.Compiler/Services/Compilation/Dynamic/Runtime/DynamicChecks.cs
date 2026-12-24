#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>Parameter validation attributes.</summary>
internal static class Checks
{
    private static RuntimeException Failed(string name, string reason) => new($"Cannot validate argument on parameter '{name}'. {reason}");

    internal static void NotEmpty(string name, object? value)
    {
        if (value is null) throw Failed(name, "The argument is null. Provide a valid value for the argument, and then try running the command again.");
        if (value is string { Length: 0 } || value is ICollection { Count: 0 }) throw Failed(name, "The argument is null or empty. Provide an argument that is not null or empty, and then try the command again.");
    }

    internal static void Script(Scope scope, string name, object? value, PsScriptBlock test, string? message)
    {
        foreach (var item in value is null ? new object?[] { null } : Ps.Loop(value))
        {
            if (item is null) throw Failed(name, "The argument is null, empty, or an element of the argument collection contains a null value. Supply a collection that does not contain any null values and then try the command again.");
            bool passed;
            try { passed = Ps.Truth(test.WithItem(item)); }
            catch (RuntimeException error) { throw Failed(name, error.Message); }
            if (!passed) throw Failed(name, message is null ? $"The \"{test}\" validation script for the argument with value \"{Ps.Str(item)}\" did not return a result of True. Determine why the validation script failed, and then try the command again."
                : string.Format(message, item, test));
        }
    }

    internal static void Set(string name, object? value, params object?[] allowed)
    {
        foreach (var item in Ps.Loop(value))
            if (!allowed.Any(choice => Ps.Str(choice).Equals(Ps.Str(item), StringComparison.OrdinalIgnoreCase)))
                throw Failed(name, $"The argument \"{Ps.Str(item)}\" does not belong to the set \"{string.Join(",", allowed.Select(Ps.Str))}\" specified by the ValidateSet attribute. Supply an argument that is in the set and then try the command again.");
    }

    internal static void Range(string name, object? value, object? low, object? high)
    {
        foreach (var item in Ps.Loop(value))
            if (Ps.Compare(item, low) < 0 || Ps.Compare(item, high) > 0)
                throw Failed(name, $"The {Ps.Str(item)} argument is outside the allowed range of {Ps.Str(low)} to {Ps.Str(high)}.");
    }

    internal static void Pattern(string name, object? value, object? pattern)
    {
        foreach (var item in Ps.Loop(value))
            if (!Ps.Pattern(pattern, false).IsMatch(Ps.Str(item))) throw Failed(name, $"The argument \"{Ps.Str(item)}\" does not match the \"{Ps.Str(pattern)}\" pattern. Supply an argument that matches \"{Ps.Str(pattern)}\" and try the command again.");
    }

    internal static void Length(string name, object? value, object? low, object? high)
    {
        foreach (var item in Ps.Loop(value))
            if (Ps.Str(item).Length is var length && (Ps.Compare(length, low) < 0 || Ps.Compare(length, high) > 0)) throw Failed(name, $"The character length of the {length} argument is outside the allowed range.");
    }

    internal static void Count(string name, object? value, object? low, object? high)
    {
        var count = value is null ? 0 : Ps.Array(value).Length;
        if (Ps.Compare(count, low) < 0 || Ps.Compare(count, high) > 0) throw Failed(name, $"The number of provided arguments ({count}) is outside the allowed range.");
    }
}
