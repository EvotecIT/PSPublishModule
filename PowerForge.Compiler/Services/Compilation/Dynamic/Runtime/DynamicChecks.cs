#nullable enable
using System.Collections;

namespace PowerForge.Generated.Dynamic;

/// <summary>Parameter validation attributes.</summary>
internal static class Checks
{
    private static RuntimeException Failed(string name, string reason) => new(name.Length == 0 ? reason : $"Cannot validate argument on parameter '{name}'. {reason}");

    private static string Show(object? value) => Ps.IsNumber(value) ? Ps.Text((IFormattable)value!, System.Globalization.CultureInfo.CurrentCulture) : Ps.Str(value);

    private const string HasNull = "The argument is null, empty, or an element of the argument collection contains a null value. Supply a collection that does not contain any null values and then try the command again.";

    /// <summary>The values to check one by one. Null is never valid, neither alone nor in a list.</summary>
    private static IEnumerable<object?> Each(string name, object? value)
    {
        foreach (var item in value is IDictionary ? new[] { value } : Ps.Items(value)) yield return Ps.N(item) ?? throw Failed(name, HasNull);
    }

    internal static void NotNull(string name, object? value)
    {
        if (value is null) throw Failed(name, "The argument is null. Provide a valid value for the argument, and then try running the command again.");
        if (value is IEnumerable and not (string or IDictionary) && Ps.Items(value).Any(static item => Ps.N(item) is null)) throw Failed(name, "The argument has a null value, or an element of the argument collection contains a null value. Provide a collection that does not contain any null values, and then try the command again.");
    }

    internal static void NotEmpty(string name, object? value)
    {
        if (value is null or string { Length: 0 }) throw Failed(name, "The argument is null or empty. Provide an argument that is not null or empty, and then try the command again.");
        if (value is ICollection { Count: 0 } || value is IEnumerable and not (string or IDictionary) && Ps.Items(value).Any(static item => Ps.N(item) is null or string { Length: 0 })) throw Failed(name, HasNull);
    }

    internal static void Script(Scope scope, string name, object? value, PsScriptBlock test, string? message)
    {
        foreach (var item in Each(name, value))
        {
            bool passed;
            try { passed = Ps.Truth(test.WithItem(item)); }
            catch (RuntimeException error) { throw Failed(name, error.Message); }
            if (!passed) throw Failed(name, message is null ? $"The \"{test}\" validation script for the argument with value \"{Ps.Str(item)}\" did not return a result of True. Determine why the validation script failed, and then try the command again."
                : string.Format(message, item, test));
        }
    }

    internal static void Set(string name, object? value, params object?[] allowed)
    {
        foreach (var item in Each(name, value))
            if (!allowed.Any(choice => Ps.Str(choice).Equals(Ps.Str(item), StringComparison.OrdinalIgnoreCase)))
                throw Failed(name, $"The argument \"{Ps.Str(item)}\" does not belong to the set \"{string.Join(",", allowed.Select(Ps.Str))}\" specified by the ValidateSet attribute. Supply an argument that is in the set and then try the command again.");
    }

    internal static void Range(string name, object? value, object? low, object? high)
    {
        // Limits of different types are compared as the wider one.
        var type = low is double || high is double ? typeof(double) : low is decimal || high is decimal ? typeof(decimal) : low is long || high is long ? typeof(long) : low!.GetType();
        foreach (var item in Each(name, value))
        {
            object number;
            try { number = Ps.Convert(item, type); }
            catch (RuntimeException) { throw Failed(name, $"The argument cannot be validated because its type \"{item!.GetType().Name}\" is not the same type ({type.Name}) as the maximum and minimum limits of the parameter. Make sure the argument is of type {type.Name} and then try the command again."); }
            if (Ps.Compare(number, low) < 0) throw Failed(name, $"The {Show(number)} argument is less than the minimum allowed range of {Show(low)}. Supply an argument that is greater than or equal to {Show(low)} and then try the command again.");
            if (Ps.Compare(number, high) > 0) throw Failed(name, $"The {Show(number)} argument is greater than the maximum allowed range of {Show(high)}. Supply an argument that is less than or equal to {Show(high)} and then try the command again.");
        }
    }

    internal static void Pattern(string name, object? value, object? pattern)
    {
        foreach (var item in Each(name, value))
            if (!Ps.Pattern(pattern, false).IsMatch(Ps.Str(item))) throw Failed(name, $"The argument \"{Ps.Str(item)}\" does not match the \"{Ps.Str(pattern)}\" pattern. Supply an argument that matches \"{Ps.Str(pattern)}\" and try the command again.");
    }

    internal static void Length(string name, object? value, object? low, object? high)
    {
        foreach (var item in Each(name, value))
        {
            if (item is not string text) throw Failed(name, "The ValidateLength attribute cannot be applied to a parameter that is not a string or string[] parameter. Make the parameter a string or string[] parameter.");
            if (Ps.Compare(text.Length, low) < 0) throw Failed(name, $"The character length ({text.Length}) of the argument is too short. Specify an argument with a length that is greater than or equal to \"{Ps.Str(low)}\", and then try the command again.");
            if (Ps.Compare(text.Length, high) > 0) throw Failed(name, $"The character length of the {text.Length} argument is too long. Shorten the character length of the argument so it is fewer than or equal to \"{Ps.Str(high)}\" characters, and then try the command again.");
        }
    }

    internal static void Count(string name, object? value, object? low, object? high)
    {
        var count = value switch { null => 0, string text => text.Length, ICollection list => list.Count, IEnumerable => Ps.Items(value).Count(), _ => throw Failed(name, "The ValidateCount attribute cannot be applied to a non-array parameter. Either remove the attribute from the parameter or make the parameter an array parameter.") };
        if (Ps.Compare(count, low) < 0 || Ps.Compare(count, high) > 0) throw Failed(name, $"The parameter requires at least {Ps.Str(low)} value(s) and no more than {Ps.Str(high)} value(s) - {count} value(s) were provided.");
    }
}
