namespace PowerForge.Generated.Runtime;

internal static class PowerShellStrictPipelineOperations
{
    internal static int Count(Array? source)
    {
        if (source is null) return 0;
        if (source is not string[] values) return source.Length;
        var count = 0;
        foreach (var value in values)
            if (value is not null) count++;
        return count;
    }

    internal static double SumInt32(int[] source)
    {
        double sum = 0;
        foreach (var value in source) sum += value;
        return sum;
    }

    internal static double AddInt32(double sum, int value) => sum + value;

    internal static double AverageInt32(int[] source) => SumInt32(source) / source.Length;

    internal static double MinimumInt32(int[] source) => Extreme(source, false);

    internal static double MaximumInt32(int[] source) => Extreme(source, true);

    private static double Extreme(int[] source, bool maximum)
    {
        var result = source[0];
        foreach (var value in source)
            if (maximum ? value > result : value < result) result = value;
        return result;
    }

    internal static int[] SortInt32(int[] source, bool descending, bool unique)
    {
        var sorted = (int[])source.Clone();
        Array.Sort(sorted);
        if (descending) Array.Reverse(sorted);
        if (!unique || sorted.Length < 2) return sorted;
        var count = 1;
        for (var index = 1; index < sorted.Length; index++)
            if (sorted[index] != sorted[count - 1])
                sorted[count++] = sorted[index];
        Array.Resize(ref sorted, count);
        return sorted;
    }

    internal static int IncrementInt32(int value, int sourceLine)
    {
        if (value != int.MaxValue) return value + 1;
        throw Int32Error("2147483648", sourceLine, new OverflowException());
    }

    internal static int ConvertDoubleToInt32(double value, int sourceLine, bool windowsPowerShell)
    {
        try { return Convert.ToInt32(value); }
        catch (OverflowException error)
        {
            throw Int32Error(value.ToString(windowsPowerShell ? "G15" : "G", System.Globalization.CultureInfo.CurrentCulture), sourceLine, error);
        }
    }

    private static PowerShellScriptCommandError Int32Error(string value, int sourceLine, OverflowException error)
    {
        var message = $"Cannot convert value \"{value}\" to type \"System.Int32\". Error: \"Value was either too large or too small for an Int32.\"";
        return new PowerShellScriptCommandError(message, message + Environment.NewLine, sourceLine, error);
    }
}
