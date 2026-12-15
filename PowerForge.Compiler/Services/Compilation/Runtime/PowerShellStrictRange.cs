namespace PowerForge.Generated.Runtime;

internal static class PowerShellStrictRange
{
    internal static int[] Create(int first, int last)
    {
        var length = checked((int)(System.Math.Abs((long)last - first) + 1));
        var values = new int[length];
        var step = last < first ? -1 : 1;
        for (var index = 0; index < length; index++)
            values[index] = first + index * step;
        return values;
    }
}
