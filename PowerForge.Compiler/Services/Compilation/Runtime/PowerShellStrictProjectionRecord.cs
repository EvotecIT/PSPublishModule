using System.Text.Json;

namespace PowerForge.Generated.Runtime;

/// <summary>One ordered record from an authored projection over a closed CLR shape.</summary>
#if POWERFORGE_STRICT_EXECUTABLE
public
#else
internal
#endif
sealed class PowerShellStrictProjectionRecord
{
    private static readonly List<object?> Pending = new();
    internal const string ProjectedTypeName = "System.Management.Automation.PSCustomObject";

    internal PowerShellStrictProjectionRecord(string[] names, object?[] values)
    {
        Names = names;
        _fields = values;
        Values = values.Select(static field => field?.ToString() ?? string.Empty).ToArray();
    }

    private readonly object?[] _fields;
    internal string[] Names { get; }
    internal string[] Values { get; }

    internal string ToObservationPayload()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            for (var index = 0; index < Names.Length; index++)
                switch (_fields[index])
                {
                    case int number: writer.WriteNumber(Names[index], number); break;
                    case bool flag: writer.WriteBoolean(Names[index], flag); break;
                    case null: writer.WriteNull(Names[index]); break;
                    default: writer.WriteString(Names[index], Values[index]); break;
                }
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    internal void WriteConsole()
    {
        if (Pending.Count == 0) Console.WriteLine();
        Pending.Add(this);
    }

    internal static bool BufferAfterProjection(object? value)
    {
        if (Pending.Count == 0) return false;
        Pending.Add(value);
        return true;
    }

    internal static void FlushConsole(bool windowsPowerShell, Action<object?> writeScalar)
    {
        var index = 0;
        var wroteTable = false;
        while (index < Pending.Count)
        {
            if (Pending[index] is not PowerShellStrictProjectionRecord first)
            {
                writeScalar(Pending[index++]);
                continue;
            }
            var end = index + 1;
            while (end < Pending.Count && (Pending[end] is not PowerShellStrictProjectionRecord next ||
                   first.Names.SequenceEqual(next.Names, StringComparer.Ordinal)))
                end++;
            if (wroteTable)
            {
                WriteTableFooter(windowsPowerShell);
                Console.WriteLine();
            }
            WriteTable(first.Names, index, end, windowsPowerShell, writeScalar);
            wroteTable = true;
            index = end;
        }
        if (wroteTable) WriteTableFooter(windowsPowerShell);
        Pending.Clear();
    }

    private static void WriteTableFooter(bool windowsPowerShell)
    {
        Console.WriteLine();
        if (windowsPowerShell) Console.WriteLine();
    }

    private static void WriteTable(string[] names, int start, int end, bool windowsPowerShell, Action<object?> writeScalar)
    {
        var widths = names.Select(static name => name.Length).ToArray();
        for (var index = start; index < end; index++)
        {
            if (Pending[index] is PowerShellStrictProjectionRecord record)
                for (var column = 0; column < names.Length; column++)
                    widths[column] = Math.Max(widths[column], record.Values[column].Length);
        }

        WriteRow(names);
        WriteRow(names.Select(static name => new string('-', name.Length)).ToArray());
        for (var index = start; index < end; index++)
            if (Pending[index] is PowerShellStrictProjectionRecord record)
                WriteRow(record.Values);
            else
                writeScalar(Pending[index]);
        void WriteRow(string[] values)
        {
            var first = (PowerShellStrictProjectionRecord)Pending[start]!;
            var columns = values.Select((value, index) =>
            {
                var lineBreak = value.IndexOfAny(new[] { '\r', '\n' });
                if (lineBreak >= 0)
                {
                    var suffix = windowsPowerShell ? "..." : "…";
                    // Windows PowerShell clips the first line plus dots in cells no wider than its ellipsis.
                    var width = widths[index];
                    value = width <= suffix.Length
                        ? (value.Substring(0, lineBreak) + suffix).Substring(0, width)
                        : value.Substring(0, Math.Min(lineBreak, width - suffix.Length)) + suffix;
                }
                return first._fields[index] is int or bool ? value.PadLeft(widths[index]) : value.PadRight(widths[index]);
            });
            var row = string.Join(" ", columns);
            Console.WriteLine(windowsPowerShell ? row : row.TrimEnd());
        }
    }
}
