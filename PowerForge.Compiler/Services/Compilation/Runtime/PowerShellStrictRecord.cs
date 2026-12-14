using System.Collections;

namespace PowerForge.Generated.Runtime;

/// <summary>Reads fields whose presence and scalar type were proven at compilation.</summary>
internal static class PowerShellStrictRecord
{
    internal static string ReadString(Hashtable row, string name) => (string)row[name]!;
    internal static int ReadInt32(Hashtable row, string name) => (int)row[name]!;
    internal static bool ReadBoolean(Hashtable row, string name) => (bool)row[name]!;
    internal static long ReadInt64(Hashtable row, string name) => (long)row[name]!;
    internal static string[] ProjectString(Hashtable[] rows, string name) => rows.Select(row => ReadString(row, name)).ToArray();
    internal static int[] ProjectInt32(Hashtable[] rows, string name) => rows.Select(row => ReadInt32(row, name)).ToArray();
}
