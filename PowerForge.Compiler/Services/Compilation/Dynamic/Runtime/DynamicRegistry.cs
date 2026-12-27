#nullable enable
using System.Collections;
using Microsoft.Win32;

namespace PowerForge.Generated.Dynamic;

/// <summary>Registry keys as PowerShell addresses them.</summary>
internal static class Keys
{
    internal const string Provider = "Microsoft.PowerShell.Core\\Registry::";
    private static readonly (string Drive, string Name, RegistryKey Key)[] Hives =
    {
        ("HKLM", "HKEY_LOCAL_MACHINE", Registry.LocalMachine), ("HKCU", "HKEY_CURRENT_USER", Registry.CurrentUser), ("HKCR", "HKEY_CLASSES_ROOT", Registry.ClassesRoot), ("HKU", "HKEY_USERS", Registry.Users), ("HKCC", "HKEY_CURRENT_CONFIG", Registry.CurrentConfig)
    };

    internal static bool Is(string path) => path.StartsWith("HKLM:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("HKCU:", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase) || path.StartsWith(Provider, StringComparison.OrdinalIgnoreCase);

    /// <summary>The hive and the key in it. A key without a name is the hive itself.</summary>
    internal static (RegistryKey Hive, string Key, string? Drive) Locate(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new RuntimeException("The registry is only available on Windows.");
        var provided = path.IndexOf("::", StringComparison.Ordinal) is >= 0 and var at;
        var rest = (provided ? path[(path.IndexOf("::", StringComparison.Ordinal) + 2)..] : path).Replace('/', '\\').Trim('\\');
        var end = rest.IndexOf('\\');
        var root = (end < 0 ? rest : rest[..end]).TrimEnd(':');
        // HKCU:Software means the same as HKCU:\Software.
        if (!provided && rest.IndexOf(':') is > 0 and var colon) (root, end) = (rest[..colon], colon);
        foreach (var hive in Hives)
            if (root.Equals(hive.Drive, StringComparison.OrdinalIgnoreCase) || root.Equals(hive.Name, StringComparison.OrdinalIgnoreCase)) return (hive.Key, end < 0 ? "" : rest[(end + 1)..].Trim('\\'), provided ? null : hive.Drive);
        throw new ItemNotFoundException($"Cannot find path '{path}' because it does not exist.");
    }

    /// <summary>Opens the keys that a path names. Wildcards can stand for any part of it.</summary>
    internal static IEnumerable<RegistryKey> Open(string path, bool literal, bool write = false)
    {
        var (hive, key, _) = Locate(path);
        if (literal || key.IndexOfAny(new[] { '*', '?' }) < 0) return hive.OpenSubKey(key, write) is { } found ? new[] { found } : Enumerable.Empty<RegistryKey>();
        var names = new List<string> { "" };
        foreach (var part in key.Split('\\'))
        {
            if (part.IndexOfAny(new[] { '*', '?' }) < 0) { names = names.Select(name => name.Length == 0 ? part : name + "\\" + part).ToList(); continue; }
            var pattern = Ps.Wildcard(part);
            names = names.SelectMany(name =>
            {
                using var folder = Try(() => hive.OpenSubKey(name));
                return (folder?.GetSubKeyNames() ?? System.Array.Empty<string>()).Where(child => pattern.IsMatch(child)).Select(child => name.Length == 0 ? child : name + "\\" + child).ToArray();
            }).ToList();
        }
        return names.Select(name => Try(() => hive.OpenSubKey(name, write))).Where(static found => found is not null).Select(static found => found!);
    }

    /// <summary>A wildcard passes over the keys that this user cannot read.</summary>
    private static RegistryKey? Try(Func<RegistryKey?> open)
    {
        try { return open(); }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    internal static string Leaf(RegistryKey key) => key.Name[(key.Name.LastIndexOf('\\') + 1)..];
    private static string Parent(RegistryKey key) => key.Name.LastIndexOf('\\') is > 0 and var at ? key.Name[..at] : "";

    internal static bool Member(RegistryKey key, string name, out object? value)
    {
        value = name.ToLowerInvariant() switch
        {
            "pschildname" => Leaf(key), "pspath" => Provider + key.Name, "psparentpath" => Provider + Parent(key), "psiscontainer" => Ps.True,
            "property" => key.GetValueNames().Select(static item => item.Length == 0 ? "(default)" : item).ToArray(),
            "psdrive" or "psprovider" => throw RuntimeException.Unsupported($"The property '{name}' of a registry key is not supported in a compiled script."),
            _ => null
        };
        return value is not null;
    }

    /// <summary>Values as properties, followed by the ones that say where they are from.</summary>
    internal static PSCustomObject Values(RegistryKey key, string? drive, IEnumerable<string> names)
    {
        var result = new PSCustomObject();
        foreach (var name in names) result[name.Length == 0 ? "(default)" : name] = key.GetValue(name.Equals("(default)", StringComparison.OrdinalIgnoreCase) ? "" : name);
        result["PSPath"] = Provider + key.Name;
        result["PSParentPath"] = Provider + Parent(key);
        result["PSChildName"] = Leaf(key);
        if (drive is not null) result["PSDrive"] = drive.ToUpperInvariant();
        result["PSProvider"] = Provider.TrimEnd(':');
        return result;
    }

    internal static void Store(RegistryKey key, string name, object? value, string? type)
    {
        if (name.Equals("(default)", StringComparison.OrdinalIgnoreCase)) name = "";
        var kind = type is null ? RegistryValueKind.Unknown : (RegistryValueKind)Ps.Convert(type, typeof(RegistryValueKind));
        if (type is null && value is long) kind = RegistryValueKind.QWord;
        value = kind switch
        {
            RegistryValueKind.DWord => value is uint large ? unchecked((int)large) : value is long and > int.MaxValue and <= uint.MaxValue ? unchecked((int)(long)value) : Ps.Convert(value, typeof(int)),
            RegistryValueKind.QWord => value is ulong large ? unchecked((long)large) : Ps.Convert(value, typeof(long)),
            RegistryValueKind.MultiString => Ps.Convert(value, typeof(string[])),
            RegistryValueKind.Binary => Ps.Convert(value, typeof(byte[])),
            RegistryValueKind.String or RegistryValueKind.ExpandString => Ps.Str(value),
            _ => value switch { null => "", object[] and not string[] => throw new IOException("RegistryKey.SetValue does not support arrays of type 'Object[]'. Only Byte[] and String[] are supported."), int or byte[] or string[] => value, IFormattable plain and not Enum => plain.ToString(null, System.Globalization.CultureInfo.CurrentCulture), _ => Ps.Str(value) }
        };
        key.SetValue(name, value!, kind);
    }
}

internal sealed partial class CommandStage
{
    /// <summary>Runs an action for each key of a registry path. False when the path belongs to the file system.</summary>
    private bool OnKeys(string path, bool literal, bool write, Action<RegistryKey, string?> action)
    {
        if (!Keys.Is(path)) return false;
        Guarded(() =>
        {
            var found = false;
            foreach (var key in Keys.Open(path, literal, write)) using (key) { found = true; action(key, Keys.Locate(path).Drive); }
            if (!found && (literal || !IsPattern(path))) Fail(new ItemNotFoundException(string.Format(Missing, path)));
        });
        return true;
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (System.Security.SecurityException error) { Fail(error.Message, error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { Fail(error.Message, error); }
    }

    private void GetProperty(object? value)
    {
        var wanted = Has("Name") ? Ps.Items(this["Name"]).Select(Ps.Str).ToArray() : null;
        foreach (var (path, literal) in Paths(value))
        {
            if (OnKeys(path, literal, false, (key, drive) =>
            {
                var all = key.GetValueNames();
                if (wanted is null) { if (all.Length > 0) Next.Write(Keys.Values(key, drive, all)); return; }
                var names = new List<string>();
                foreach (var name in wanted)
                {
                    var matches = IsPattern(name) ? all.Where(item => Ps.Wildcard(name).IsMatch(item)).ToArray() : all.Where(item => item.Equals(name, StringComparison.OrdinalIgnoreCase) || item.Length == 0 && name.Equals("(default)", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matches.Length == 0 && !IsPattern(name)) Fail($"Property {name} does not exist at path {key.Name}.");
                    names.AddRange(matches);
                }
                if (names.Count > 0) Next.Write(Keys.Values(key, drive, names));
            })) continue;
            foreach (var item in Find(path, literal, true))
            {
                if (wanted is null) { Next.Write(item); continue; }
                var result = new PSCustomObject();
                foreach (var name in wanted) if (Members.Has(item, name)) result[Label(item, name)] = Members.Get(item, name); else Fail($"Property {name} does not exist at path {item.FullName}.");
                foreach (var name in new[] { "PSPath", "PSParentPath", "PSChildName" }) result[name] = Members.Get(item, name);
                Next.Write(result);
            }
        }
    }

    private void GetPropertyValue(object? value)
    {
        foreach (var (path, literal) in Paths(value))
            foreach (var name in Ps.Items(this["Name"]).Select(Ps.Str))
            {
                if (OnKeys(path, literal, false, (key, _) =>
                {
                    if (key.GetValue(name.Equals("(default)", StringComparison.OrdinalIgnoreCase) ? "" : name) is { } found) Next.WriteAll(found); else Fail($"Property {name} does not exist at path {key.Name}.");
                })) continue;
                foreach (var item in Find(path, literal, true)) if (Members.Has(item, name)) Next.Write(Members.Get(item, name)); else Fail($"Property {name} does not exist at path {item.FullName}.");
            }
    }

    /// <summary>Set-ItemProperty and New-ItemProperty.</summary>
    private void SetProperty(object? value, bool create)
    {
        NoQuestion();
        var type = this[create ? "PropertyType" : "Type"] is { } kind ? Ps.Str(kind) : null;
        foreach (var (path, literal) in Paths(value))
            foreach (var name in Ps.Items(this["Name"]).Select(Ps.Str))
            {
                if (OnKeys(path, literal, true, (key, drive) =>
                {
                    if (!Goes(create ? "New Property" : "Set Property", $"Item: {key.Name} Property: {name}")) return;
                    if (create && !On("Force") && key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) { Fail("The property already exists."); return; }
                    // A value that exists keeps its type when the new content fits it.
                    if (!create && type is null && key.GetValueNames().FirstOrDefault(item => item.Equals(name.Equals("(default)", StringComparison.OrdinalIgnoreCase) ? "" : name, StringComparison.OrdinalIgnoreCase)) is { } known)
                    {
                        try { Keys.Store(key, name, this["Value"], key.GetValueKind(known).ToString()); }
                        catch (RuntimeException) { Keys.Store(key, name, this["Value"], null); }
                    }
                    else Keys.Store(key, name, this["Value"], type);
                    if (create || On("PassThru")) Next.Write(Keys.Values(key, drive, new[] { name }));
                })) continue;
                if (create) throw RuntimeException.Unsupported("New-ItemProperty is only supported for the registry in a compiled script.");
                foreach (var item in Find(path, literal, true)) if (Goes($"Set Property {Kind(item)}", $"Item: {item.FullName} Property: {name} Value: {Ps.Str(this["Value"])}")) Attempt(() => Members.Set(item, name, this["Value"]));
            }
    }

    private void RemoveProperty(object? value)
    {
        NoQuestion();
        foreach (var (path, literal) in Paths(value))
            foreach (var name in Ps.Items(this["Name"]).Select(Ps.Str))
                if (!OnKeys(path, literal, true, (key, _) =>
                {
                    var matches = key.GetValueNames().Where(item => IsPattern(name) ? Ps.Wildcard(name).IsMatch(item) : item.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matches.Length == 0 && !IsPattern(name)) Fail($"Property {name} does not exist at path {key.Name}.");
                    foreach (var item in matches) if (Goes("Remove Property", $"Item: {key.Name} Property: {(item.Length == 0 ? "(default)" : item)}")) key.DeleteValue(item);
                })) throw RuntimeException.Unsupported("Remove-ItemProperty is only supported for the registry in a compiled script.");
    }

    private void RenameProperty(object? value)
    {
        NoQuestion();
        static string Real(string name) => name.Equals("(default)", StringComparison.OrdinalIgnoreCase) ? "" : name;
        var (from, to) = (Real(Ps.Str(this["Name"])), Real(Ps.Str(this["NewName"])));
        foreach (var (path, literal) in Paths(value))
            if (!OnKeys(path, literal, true, (key, _) =>
            {
                var names = key.GetValueNames();
                if (!names.Contains(from, StringComparer.OrdinalIgnoreCase)) { Fail($"Property {Ps.Str(this["Name"])} does not exist at path {key.Name}."); return; }
                if (!Goes("Rename property.", $"Item: {key.Name} SourceProperty: {Ps.Str(this["Name"])} DestinationProperty: {Ps.Str(this["NewName"])}") || from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;
                key.SetValue(to, key.GetValue(from, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!, key.GetValueKind(from));
                key.DeleteValue(from);
            })) throw RuntimeException.Unsupported("Rename-ItemProperty is only supported for the registry in a compiled script.");
    }

    // The registry in the commands that also handle files

    private bool GetKeys(string path, bool literal)
    {
        if (!Keys.Is(path)) return false;
        Guarded(() =>
        {
            var found = false;
            foreach (var key in Keys.Open(path, literal)) { found = true; Next.Write(key); }
            if (!found && (literal || !IsPattern(path))) Fail(new ItemNotFoundException(string.Format(Missing, path)));
        });
        return true;
    }

    private bool GetKeyChildren(string path, bool literal, int depth)
    {
        if (!Keys.Is(path)) return false;
        if (Has("Filter") || Has("Include") || Has("Exclude") || On("Name") || On("File") || On("Directory")) throw RuntimeException.Unsupported("Get-ChildItem on the registry only supports -Recurse and -Depth in a compiled script.");
        var open = !literal && IsPattern(path);
        Guarded(() =>
        {
            var found = false;
            foreach (var key in Keys.Open(path, literal)) { found = true; if (open) { Next.Write(key); if (depth > 0) Walk(key, depth - 1); } else Walk(key, depth); }
            if (!found && !open) Fail(new ItemNotFoundException(string.Format(Missing, path)));
        });
        return true;

        void Walk(RegistryKey key, int left)
        {
            foreach (var name in key.GetSubKeyNames())
                Guarded(() =>
                {
                    if (key.OpenSubKey(name) is not { } child) return;
                    Next.Write(child);
                    if (left > 0) Walk(child, left - 1);
                });
        }
    }

    private bool NewKey(string path, object? content)
    {
        if (!Keys.Is(path)) return false;
        Guarded(() =>
        {
            var (hive, key, _) = Keys.Locate(path);
            if (key.Length == 0) { Fail("A key in this path already exists."); return; }
            if (!Goes("New Item", $"Item: {hive.Name}\\{key}")) return;
            using (var existing = hive.OpenSubKey(key))
                if (existing is not null && !On("Force")) { Fail("A key in this path already exists."); return; }
                // PowerShell replaces the key with an empty one.
                else if (existing is not null) { Goes("Remove Key", $"Item: {existing.Name}"); hive.DeleteSubKeyTree(key); }
            var parent = key.LastIndexOf('\\');
            using (var above = parent < 0 ? null : hive.OpenSubKey(key[..parent])) if (parent >= 0 && above is null && !On("Force")) { Fail("The registry key at the specified path does not exist."); return; }
            var made = hive.CreateSubKey(key);
            if (content is not null) made.SetValue("", content);
            Next.Write(made);
        });
        return true;
    }

    private bool RemoveKeys(string path, bool literal)
    {
        if (!Keys.Is(path)) return false;
        Guarded(() =>
        {
            var names = Keys.Open(path, literal).Select(static key => { using (key) return (key.Name, key.SubKeyCount); }).ToArray();
            if (names.Length == 0 && (literal || !IsPattern(path))) Fail(new ItemNotFoundException(string.Format(Missing, path)));
            foreach (var (name, children) in names)
            {
                var (hive, key, _) = Keys.Locate("Registry::" + name);
                if (key.Length == 0) throw RuntimeException.Unsupported($"Removing the whole of {name} is not supported in a compiled script.");
                if (children > 0 && !On("Recurse")) throw RuntimeException.Unsupported($"The item at {name} has children and the Recurse parameter was not specified. A compiled script does not ask, so nothing was removed.");
                if (Goes("Remove Key", $"Item: {name}")) hive.DeleteSubKeyTree(key);
            }
        });
        return true;
    }
}
