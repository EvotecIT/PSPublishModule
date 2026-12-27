#nullable enable
using System.Collections;
using System.Text;

namespace PowerForge.Generated.Dynamic;

/// <summary>What Resolve-Path and Get-Location return.</summary>
internal sealed class PsPathInfo(string path)
{
    public string Path { get; } = path;
    public string ProviderPath => Path;
    public override string ToString() => Path;
}

/// <summary>A drive with files, as Get-PSDrive returns it.</summary>
internal sealed class PsDrive(DriveInfo drive) : IRow
{
    public string Name { get; } = OperatingSystem.IsWindows() ? drive.Name[..1] : drive.Name;
    public string Root { get; } = drive.Name;
    public string Provider => Files.Provider.TrimEnd(':');
    public string Description { get; } = drive.IsReady ? drive.VolumeLabel : "";
    public long? Used { get; } = drive.IsReady ? drive.TotalSize - drive.TotalFreeSpace : null;
    public long? Free { get; } = drive.IsReady ? drive.TotalFreeSpace : null;
    public override string ToString() => Name;
    private static string Size(long? bytes) => bytes is { } known ? (known / 1073741824d).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) : "";
    string? IRow.Header => $"{"Name",-10} {"Used (GB)",13} {"Free (GB)",13} {"Provider",-13} Root";
    string IRow.Row() => $"{Name,-10} {Size(Used),13} {Size(Free),13} {"FileSystem",-13} {Root}";
}

internal static class Files
{
    internal const string Provider = "Microsoft.PowerShell.Core\\FileSystem::";

    /// <summary>On Linux, names that differ only in case are different files.</summary>
    internal static readonly StringComparison Comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    internal static string Mode(FileSystemInfo item)
    {
        var flags = item.Attributes;
        char Flag(FileAttributes flag, char letter) => (flags & flag) != 0 ? letter : '-';
        return new string(new[] { item.LinkTarget is not null ? 'l' : Flag(FileAttributes.Directory, 'd'), Flag(FileAttributes.Archive, 'a'), Flag(FileAttributes.ReadOnly, 'r'), Flag(FileAttributes.Hidden, 'h'), Flag(FileAttributes.System, 's') });
    }

    internal static bool Hidden(FileSystemInfo item) => (item.Attributes & FileAttributes.Hidden) != 0;
    internal static FileSystemInfo Info(string path) => Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

    /// <summary>Folders come before files, in the order the file system returns them.</summary>
    internal static IEnumerable<FileSystemInfo> Children(string folder, string? filter = null)
    {
        var options = filter is null ? Everything : new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, MatchType = MatchType.Win32 };
        var info = new DirectoryInfo(folder);
        return info.EnumerateDirectories(filter ?? "*", options).Cast<FileSystemInfo>().Concat(info.EnumerateFiles(filter ?? "*", options));
    }

    /// <summary>What PowerShell lists: folders before files, each sorted by name.</summary>
    internal static IEnumerable<FileSystemInfo> Listed(string folder, string? filter = null)
        => Children(folder, filter).OrderBy(static item => item is not DirectoryInfo).ThenBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>The encoding that the first bytes of a file name, or null when they name none.</summary>
    internal static Encoding? Marked(string path)
    {
        if (!File.Exists(path)) return null;
        var start = new byte[4];
        int count;
        using (var file = File.OpenRead(path)) count = file.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        return new[] { System.Text.Encoding.UTF32, new UTF32Encoding(bigEndian: true, byteOrderMark: true), System.Text.Encoding.UTF8, System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode }
            .FirstOrDefault(known => count >= known.Preamble.Length && start.AsSpan().StartsWith(known.Preamble));
    }

    internal static Encoding Encoding(object? name) => (name is null ? "" : Ps.Str(name)).ToLowerInvariant() switch
    {
        "" or "utf8" or "utf8nobom" or "default" => new UTF8Encoding(false),
        "utf8bom" => new UTF8Encoding(true),
        "ascii" => System.Text.Encoding.ASCII,
        "unicode" => System.Text.Encoding.Unicode,
        "bigendianunicode" => System.Text.Encoding.BigEndianUnicode,
        "utf32" => System.Text.Encoding.UTF32,
        var other => name as Encoding ?? throw RuntimeException.Unsupported($"The encoding '{other}' is not supported in a compiled script.")
    };

    /// <summary>Members PowerShell adds to files and folders.</summary>
    internal static bool Member(FileSystemInfo item, string name, out object? value)
    {
        var path = item.FullName;
        value = name.ToLowerInvariant() switch
        {
            "basename" => item is FileInfo ? Path.GetFileNameWithoutExtension(item.Name) : item.Name,
            "mode" => Mode(item),
            "pschildname" => item.Name,
            "psiscontainer" => Ps.Box(item is DirectoryInfo),
            "pspath" => Provider + path,
            "psparentpath" => Provider + Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
            "versioninfo" when item is FileInfo => System.Diagnostics.FileVersionInfo.GetVersionInfo(path),
            "target" or "linktype" or "resolvedtarget" or "psdrive" or "psprovider" or "modewithouthardlink"
                => throw RuntimeException.Unsupported($"The property '{name}' of a file is not supported in a compiled script."),
            _ => null
        };
        return value is not null;
    }
}

internal sealed partial class CommandStage
{
    private const string Filtered = "An object at the specified path {0} does not exist, or has been filtered by the -Include or -Exclude parameter.";
    private const string Missing = "Cannot find path '{0}' because it does not exist.";

    /// <summary>Paths given by -LiteralPath, -Path or the pipeline. Files from the pipeline are never treated as wildcards.</summary>
    private IEnumerable<(string Path, bool Literal)> Paths(object? value, string parameter = "Path")
    {
        var literal = Has("LiteralPath");
        if (literal) value = this["LiteralPath"];
        else if (_fromPipeline && parameter == "Path" && name != "New-Item" && value is PSCustomObject custom)
        {
            var label = new[] { "Path", "LiteralPath", "PSPath" }.FirstOrDefault(custom.Has);
            literal = label is not (null or "Path");
            value = label is null ? Ps.Str(custom) : custom[label];
        }
        else if (_fromPipeline && parameter == "Path" && name != "New-Item" && value is PsMatchInfo match) value = match.Path;
        if (value is null) throw new RuntimeException($"Cannot bind argument to parameter '{parameter}' because it is null.");
        foreach (var item in Ps.Items(value))
        {
            if (item is Microsoft.Win32.RegistryKey key) { yield return (Keys.Provider + key.Name, true); continue; }
            var path = Ps.Str(item);
            if (path.Length == 0) throw new RuntimeException($"Cannot bind argument to parameter '{parameter}' because it is an empty string.");
            yield return (path, literal || _fromPipeline && item is FileSystemInfo or PsPathInfo && _fromPipeline);
        }
    }

    private static bool IsPattern(string path) => path.IndexOfAny(new[] { '*', '?', '[' }) >= 0;

    internal static string Full(string path)
    {
        if (path.StartsWith(Files.Provider, StringComparison.OrdinalIgnoreCase)) path = path[Files.Provider.Length..];
        else if (path.StartsWith("FileSystem::", StringComparison.OrdinalIgnoreCase)) path = path["FileSystem::".Length..];
        else if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        else if (path.IndexOf(':') is > 1 and var drive) throw RuntimeException.Unsupported($"Cannot find drive. A drive with the name '{path[..drive]}' is not supported in a compiled script.");
        return Path.GetFullPath(Native(path));
    }

    /// <summary>Finds existing items. A path without wildcards that does not exist is an error.</summary>
    private List<FileSystemInfo> Find(string path, bool literal, bool hidden, string missing = Missing)
    {
        if (!literal && IsPattern(path))
        {
            var native = Native(path);
            var folder = Path.GetDirectoryName(native) ?? "";
            if (IsPattern(folder)) throw RuntimeException.Unsupported("A wildcard in a folder name is not supported in a compiled script.");
            var pattern = Ps.Wildcard(Path.GetFileName(native));
            folder = Full(folder.Length == 0 ? "." : folder);
            return Directory.Exists(folder) ? Files.Listed(folder).Where(item => pattern.IsMatch(item.Name) && (hidden || !Files.Hidden(item))).ToList() : new();
        }
        var full = Full(path);
        // A link whose target is gone is still an item.
        if (Path.Exists(full) || new FileInfo(full).LinkTarget is not null) return new() { Files.Info(full) };
        Fail(new ItemNotFoundException(string.Format(missing, full)));
        return new();
    }

    /// <summary>Runs one file operation and reports its failure as this command's error.</summary>
    private void Attempt(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { Fail(error.Message, error); }
    }

    /// <summary>A preview or a question must never turn into the change itself.</summary>
    private void NoPreview()
    {
        if (Previews) throw RuntimeException.Unsupported($"{name} -WhatIf is not supported in a compiled script. Nothing was changed.");
        NoQuestion();
    }

    /// <summary>A compiled script doesn't ask, so a change that needs a confirmation is not made.</summary>
    private void NoQuestion()
    {
        if (!Previews && (Has("Confirm") ? On("Confirm") : PsCmdlet.Confirms(scope, 2))) throw RuntimeException.Unsupported($"{name} -Confirm is not supported in a compiled script. Nothing was changed.");
    }

    // -WhatIf and -Confirm also arrive from the calling function, through the preference variables.
    private bool Previews => Has("WhatIf") ? On("WhatIf") : Ps.Truth(scope.Cell("WhatIfPreference").Peek());

    /// <summary>Whether to make one change. -WhatIf shows it instead, and -Verbose tells about it.</summary>
    private bool Goes(string operation, string target)
    {
        var text = PsCmdlet.Operation(operation, target);
        if (Previews) { PsCmdlet.Preview(text); return false; }
        if (On("Verbose")) scope.Script.Say(RedirectStage.Verbose, text);
        return true;
    }

    private static string Kind(FileSystemInfo item) => item is DirectoryInfo ? "Directory" : "File";

    private void NewItem(object? content)
    {
        NoQuestion();
        var value = this["Path"];
        var kind = Has("ItemType") ? Ps.Str(this["ItemType"]) : "File";
        var folder = kind.Equals("Directory", StringComparison.OrdinalIgnoreCase);
        if (!folder && !kind.Equals("File", StringComparison.OrdinalIgnoreCase) && !Ps.Items(value).All(static item => Keys.Is(Ps.Str(item)))) throw RuntimeException.Unsupported($"New-Item -ItemType {kind} is not supported in a compiled script.");
        if (value is null && Has("Name")) value = Environment.CurrentDirectory;
        foreach (var (path, _) in Paths(value))
        {
            if (NewKey(Has("Name") ? path.TrimEnd('\\', '/') + "\\" + Ps.Str(this["Name"]) : path, content)) continue;
            var full = Full(Has("Name") ? Path.Combine(path, Ps.Str(this["Name"])) : path);
            Attempt(() =>
            {
                if (folder)
                {
                    if (File.Exists(full) || Directory.Exists(full) && !On("Force")) throw new IOException($"An item with the specified name {full} already exists.");
                    if (Goes("Create Directory", $"Destination: {full}")) Next.Write(Directory.CreateDirectory(full));
                    return;
                }
                if (On("Force") && Path.GetDirectoryName(full) is { Length: > 0 } parent && !Directory.Exists(parent) && Goes("Create Directory", $"Destination: {parent}")) Directory.CreateDirectory(parent);
                if (!Goes("Create File", $"Destination: {full}")) return;
                if (Directory.Exists(full)) throw new UnauthorizedAccessException($"Access to the path '{full}' is denied.");
                if (!On("Force") && File.Exists(full)) throw new IOException($"The file '{full}' already exists.");
                File.WriteAllText(full, Ps.Str(content));
                Next.Write(new FileInfo(full));
            });
        }
    }

    private void GetItem(object? value)
    {
        foreach (var (path, literal) in Paths(value))
        {
            if (GetKeys(path, literal)) continue;
            var single = literal || !IsPattern(path);
            foreach (var item in Find(path, literal, On("Force")))
                if (single && Files.Hidden(item) && !On("Force")) Fail($"Could not find item {item.FullName}.");
                else Next.Write(item);
        }
    }

    private void GetChildren(object? value)
    {
        if (!Has("LiteralPath") && (value is null || value is "" && !HasInput)) value = ".";
        Func<string, bool>? Patterns(string name) => Has(name) ? Ps.Items(this[name]).Select(static text => Ps.Wildcard(Ps.Str(text))).ToArray() is var all ? text => all.Any(pattern => pattern.IsMatch(text)) : null : null;
        var (include, exclude) = (Patterns("Include"), Patterns("Exclude"));
        var depth = Has("Depth") ? Number("Depth") : On("Recurse") ? int.MaxValue : 0;
        var filter = Has("Filter") && Ps.Str(this["Filter"]) is { Length: > 0 } text ? text : null;
        bool Shown(FileSystemInfo item) => (On("Force") || !Files.Hidden(item)) && (!On("File") || item is FileInfo) && (!On("Directory") || item is DirectoryInfo);
        foreach (var (path, literal) in Paths(value))
        {
            if (GetKeyChildren(path, literal, depth)) continue;
            var pattern = !literal && IsPattern(path);
            if (pattern && (exclude is not null || include is not null && depth > 0)) throw RuntimeException.Unsupported("Get-ChildItem with a wildcard path and -Include or -Exclude is not supported in a compiled script. Give the folder instead.");
            if (pattern && depth == 0)
            {
                foreach (var item in Find(path, false, On("Force"))) if (Shown(item) && include?.Invoke(item.Name) != false && (filter is null || Ps.Wildcard(filter).IsMatch(item.Name))) Send(item, item.Name);
                continue;
            }
            var (root, names) = (path, include);
            if (pattern)
            {
                // With -Recurse, the last part of the path is searched for at every level.
                var leaf = Ps.Wildcard(Path.GetFileName(Native(path)));
                root = Path.GetDirectoryName(Native(path)) is { Length: > 0 } parent ? parent : ".";
                names = text => leaf.IsMatch(text);
            }
            foreach (var found in Find(root, literal, true))
            {
                if (found is FileInfo)
                {
                    if (Files.Hidden(found) && !On("Force")) Fail($"Could not find item {found.FullName}.");
                    else if (Shown(found)) Send(found, found.Name);
                }
                // Without -Recurse, -Include compares the folder itself, which matches nothing in practice.
                else if (include is null || depth > 0) Attempt(() => Walk(found.FullName, "", depth, names));
            }
        }

        void Send(FileSystemInfo item, string relative) => Next.Write(On("Name") ? relative : item);

        void Walk(string folder, string prefix, int left, Func<string, bool>? names)
        {
            bool Chosen(FileSystemInfo item) => Shown(item) && names?.Invoke(item.Name) != false && exclude?.Invoke(item.Name) != true;
            // A plain search enters the folders in the order the file system returns them, other searches by name.
            var folders = left > 0 ? (On("Name") || (names ?? exclude) is not null ? Files.Listed(folder) : Files.Children(folder)).OfType<DirectoryInfo>().Where(item => (On("Force") || !Files.Hidden(item)) && item.LinkTarget is null).ToList() : new();
            void Descend(DirectoryInfo item) => Attempt(() => Walk(item.FullName, prefix + item.Name + Path.DirectorySeparatorChar, left - 1, names));
            if ((names ?? exclude) is null || left == 0 && depth == 0)
            {
                foreach (var item in Files.Listed(folder, filter)) if (Chosen(item)) Send(item, prefix + item.Name);
                foreach (var item in folders) Descend(item);
                return;
            }
            // Searching by name goes to the bottom of each folder first.
            foreach (var item in Files.Listed(folder, filter))
            {
                if (Chosen(item)) Send(item, prefix + item.Name);
                if (item is DirectoryInfo && folders.FirstOrDefault(child => child.Name == item.Name) is { } next) { folders.Remove(next); Descend(next); }
            }
            foreach (var item in folders) Descend(item);
        }
    }

    private void RemoveItems(object? value)
    {
        NoQuestion();
        foreach (var (path, literal) in Paths(value))
            if (!RemoveKeys(path, literal)) foreach (var item in Find(path, literal, On("Force")))
            {
                if (item is DirectoryInfo { LinkTarget: null } folder && !On("Recurse") && folder.EnumerateFileSystemInfos().Any())
                    throw RuntimeException.Unsupported($"The item at {item.FullName} has children and the Recurse parameter was not specified. A compiled script does not ask, so nothing was removed.");
                Remove(item);
            }
    }

    /// <summary>Removes one item. A link is removed without touching what it points to.</summary>
    private bool Remove(FileSystemInfo item)
    {
        if (!Goes($"Remove {Kind(item)}", item.FullName)) return false;
        var done = true;
        const FileAttributes Guarded = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        if (item is DirectoryInfo { LinkTarget: null } folder) foreach (var child in folder.GetFileSystemInfos().OrderBy(static child => child is FileInfo)) done &= Remove(child);
        if (!done) return false;
        if ((item.Attributes & Guarded) != 0 && item.LinkTarget is null && !On("Force"))
        {
            Fail("You do not have sufficient access rights to perform this operation or the item is hidden, system, or read only.");
            return false;
        }
        done = false;
        Attempt(() => { if (item.LinkTarget is null && (item.Attributes & Guarded) != 0) item.Attributes &= ~Guarded; item.Delete(); done = true; });
        return done;
    }

    private void Transfer(object? value, bool move)
    {
        NoQuestion();
        var target = Full(Has("Destination") ? Ps.Str(this["Destination"]) : ".");
        foreach (var (path, literal) in Paths(value))
        {
            var items = Find(path, literal, On("Force"));
            if (items.Count > 1 && !Directory.Exists(target)) throw new RuntimeException($"The folder '{target}' does not exist. Create it before {(move ? "moving" : "copying")} several items there.");
            foreach (var item in items)
            {
                var into = Directory.Exists(target) ? Path.Combine(target, item.Name) : target;
                Attempt(() => { if (move ? !Move(item, into, "Move") : !Copy(item, into)) return; if (On("PassThru")) Next.Write(Files.Info(into)); });
            }
        }
    }

    private bool Copy(FileSystemInfo item, string target)
    {
        if (item is FileInfo file)
        {
            if (Path.GetFullPath(target).Equals(file.FullName, Files.Comparison)) { Fail($"Cannot overwrite the item {file.FullName} with itself."); return false; }
            if (Directory.Exists(target)) { Fail($"Cannot overwrite the folder {target} with a file."); return false; }
            if (!Goes("Copy File", $"Item: {file.FullName} Destination: {target}")) return false;
            if (On("Force") && File.Exists(target)) File.SetAttributes(target, File.GetAttributes(target) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden));
            file.CopyTo(target, overwrite: true);
            return true;
        }
        if (File.Exists(target)) { Fail("Container cannot be copied onto existing leaf item."); return false; }
        var source = Path.TrimEndingDirectorySeparator(item.FullName) + Path.DirectorySeparatorChar;
        if ((target + Path.DirectorySeparatorChar).StartsWith(source, Files.Comparison)) { Fail($"Cannot copy the folder {item.FullName} into itself."); return false; }
        if (On("Recurse") && item.LinkTarget is not null) throw RuntimeException.Unsupported($"Copying the linked folder {item.FullName} is not supported in a compiled script.");
        if (!Goes("Copy Directory", $"Item: {item.FullName} Destination: {target}") || !Goes("Create Directory", $"Destination: {target}")) return false;
        Directory.CreateDirectory(target);
        if (On("Recurse")) foreach (var child in Files.Children(item.FullName).OrderBy(static child => child is DirectoryInfo).ToList()) Attempt(() => Copy(child, Path.Combine(target, child.Name)));
        return true;
    }

    private bool Move(FileSystemInfo item, string target, string verb)
    {
        if (!Goes($"{verb} {Kind(item)}", $"Item: {item.FullName} Destination: {target}")) return false;
        var same = target.Equals(item.FullName, Files.Comparison);
        if (Path.Exists(target) && !same && !(On("Force") && item is FileInfo && File.Exists(target))) throw new IOException("Cannot create a file when that file already exists.");
        if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException("Could not find a part of the path.");
        if (item is FileInfo) File.Move(item.FullName, target, On("Force")); else Directory.Move(item.FullName, target);
        return true;
    }

    private void RenameItem(object? value)
    {
        NoQuestion();
        var label = Ps.Str(this["NewName"]);
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, true, true))
            {
                if (Path.GetDirectoryName(Native(label)) is { Length: > 0 } folder && !Full(folder).Equals(Path.GetDirectoryName(item.FullName), Files.Comparison) || label.Length == 0)
                    throw new RuntimeException("Cannot rename the specified target, because it represents a path or device name.");
                var target = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.FullName))!, Path.GetFileName(Native(label)));
                Attempt(() => { if (Move(item, target, "Rename") && On("PassThru")) Next.Write(Files.Info(target)); });
            }
    }

    private void ResolvePaths(object? value, bool text)
    {
        foreach (var (path, literal) in Paths(value))
        {
            var found = !literal && IsPattern(path) ? Find(path, false, On("Force")).Select(static item => item.FullName) : Find(path, literal, true).Select(_ => Full(path));
            foreach (var full in found)
                if (On("Relative")) Next.Write(Path.GetRelativePath(Environment.CurrentDirectory, full) is var relative && (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)) ? relative : "." + Path.DirectorySeparatorChar + relative);
                else if (text) Next.Write(full);
                else Next.Write(new PsPathInfo(full));
        }
    }

    private void Drives(object? value)
    {
        if (Has("PSProvider") && !Ps.Str(this["PSProvider"]).Equals("FileSystem", StringComparison.OrdinalIgnoreCase)) throw RuntimeException.Unsupported("Get-PSDrive only knows the drives with files in a compiled script.");
        if (value is null && !Has("PSProvider")) throw RuntimeException.Unsupported("Get-PSDrive needs a name or -PSProvider FileSystem in a compiled script.");
        var drives = DriveInfo.GetDrives().Select(static drive => new PsDrive(drive)).ToArray();
        if (value is null) { foreach (var drive in drives) Next.Write(drive); return; }
        foreach (var name in Ps.Items(value).Select(Ps.Str))
        {
            var found = drives.Where(drive => IsPattern(name) ? Ps.Wildcard(name).IsMatch(drive.Name) : drive.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (found.Length == 0 && !IsPattern(name)) Fail($"Cannot find drive. A drive with the name '{name}' does not exist.");
            foreach (var drive in found) Next.Write(drive);
        }
    }

    private void ClearContent(object? value)
    {
        NoQuestion();
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, literal, On("Force")).OfType<FileInfo>()) if (Goes("Clear Content", $"Item: {item.FullName}")) Attempt(() => Unlocked(item.FullName, () => { using var file = new FileStream(item.FullName, FileMode.Truncate); }));
    }

    /// <summary>Set-Content and Add-Content.</summary>
    private void WriteContent(bool append)
    {
        NoQuestion();
        if (_fromPipeline && HasInput && _items.Count == 0) return;
        var bytes = !On("AsByteStream") ? null
            : (_fromPipeline && HasInput ? _items : Ps.Items(this["Value"])).SelectMany(static item => item is byte[] ready ? ready : (byte[])Ps.Convert(Ps.Array(item), typeof(byte[]))).ToArray();
        var encoding = Files.Encoding(this["Encoding"]);
        var ending = On("NoNewline") ? "" : Environment.NewLine;
        // Each input is written on its own, and -PassThru repeats those that reached the file.
        var records = _fromPipeline && HasInput ? _items.Select(static item => Ps.Array(item)).ToList() : new List<object?[]> { Ps.Array(this["Value"]) };
        var written = 0;
        var text = bytes is not null ? "" : string.Concat(records.SelectMany(static item => item).SelectMany(static item => item is null ? Enumerable.Empty<object?>() : Ps.Items(item)).Select(item => (item is IFormattable number and not Enum ? Ps.Text(number, System.Globalization.CultureInfo.CurrentCulture) : Ps.Str(item)) + ending));
        foreach (var (path, literal) in Paths(this["Path"]))
        {
            var targets = !literal && IsPattern(path) ? Find(path, false, On("Force")).Select(static item => item.FullName).ToList() : new List<string> { Full(path) };
            if (targets.Count == 0) Fail(string.Format(Filtered, path));
            foreach (var target in targets)
            {
                if (Directory.Exists(target)) throw new RuntimeException($"Unable to clear content of '{target}' because it is a directory. Clear-Content is only supported on files.");
                if (!Goes(append ? "Add Content" : "Set Content", $"Path: {target}")) continue;
                if (!append && File.Exists(target)) Goes("Clear Content", $"Item: {target}");
                Attempt(() =>
                {
                    if (bytes is null) Save(target, text, append ? Files.Marked(target) ?? encoding : encoding, append);
                    else Unlocked(target, () => { using var file = new FileStream(target, append ? FileMode.Append : FileMode.Create); file.Write(bytes); });
                    written++;
                });
            }
        }
        if (On("PassThru")) foreach (var record in records) for (var index = 0; index < written; index++) Next.Write(record);
    }

    private void Save(string path, string text, Encoding encoding, bool append)
        => Unlocked(path, () => { if (append) File.AppendAllText(path, text, encoding); else File.WriteAllText(path, text, encoding); });

    /// <summary>With -Force a read-only file can be written. It is read-only again afterwards.</summary>
    private void Unlocked(string path, Action write)
    {
        var locked = On("Force") && File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        if (locked) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        try { write(); }
        finally { if (locked) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly); }
    }

    private void OutFile()
    {
        NoQuestion();
        var given = Ps.Str(Has("LiteralPath") ? this["LiteralPath"] : this["FilePath"]);
        if (!Goes("Output to File", given)) return;
        var path = Full(given);
        if (On("NoClobber") && !On("Append") && File.Exists(path)) throw new RuntimeException($"The file '{path}' already exists.");
        var width = Has("Width") ? Number("Width") : 0;
        var items = Inputs();
        var text = ConsoleSink.Render(items, width, !On("NoNewline"));
        try { Save(path, text, Files.Encoding(this["Encoding"]), On("Append")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RuntimeException(error.Message, error); }
    }
}
