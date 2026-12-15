namespace PowerForge.Generated.Runtime;

/// <summary>Truth conversion for closed scalar and one-dimensional array types.</summary>
internal static class PowerShellStrictTruth
{
    internal static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        string text => text.Length != 0,
        System.Array array => array.Length > 1 || array.Length == 1 && IsTrue(array.GetValue(0)),
        float number => number != 0,
        double number => number != 0,
        decimal number => number != 0,
        sbyte or byte or short or ushort or int or uint or long or ulong =>
            System.Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture) != 0,
        _ => throw new System.InvalidOperationException("Unsupported truth conversion.")
    };
}
