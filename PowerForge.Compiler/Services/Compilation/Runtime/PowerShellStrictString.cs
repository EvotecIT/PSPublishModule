namespace PowerForge.Generated.Runtime;

/// <summary>String operations whose PowerShell signatures differ from the CLR surface.</summary>
internal static class PowerShellStrictString
{
    internal static int Count(string? value) => value is null ? 0 : 1;

    internal static string[] Split(string? value, string separator) => Split(value, separator, int.MaxValue);

    internal static string[] Split(string? value, string separator, int count) =>
        (value ?? string.Empty).Split(new[] { separator }, count, System.StringSplitOptions.None);

    internal static string[] Slice(string[] values, int[] indices)
    {
        var result = new System.Collections.Generic.List<string>();
        foreach (var index in indices)
            if (At(values, index) is { } value) result.Add(value);
        return result.ToArray();
    }

    internal static string? At(string[] values, int index)
    {
        if (index < 0) index += values.Length;
        return index >= 0 && index < values.Length ? values[index] : null;
    }
}
