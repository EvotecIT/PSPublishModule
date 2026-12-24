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

internal static class Files
{
    internal const string Provider = "Microsoft.PowerShell.Core\\FileSystem::";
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

    internal static Encoding Encoding(object? name) => (name is null ? "" : Ps.Str(name)).ToLowerInvariant() switch
    {
        "" or "utf8" or "utf8nobom" or "default" => new UTF8Encoding(false),
        "utf8bom" => new UTF8Encoding(true),
        "ascii" => System.Text.Encoding.ASCII,
        "unicode" => System.Text.Encoding.Unicode,
        "bigendianunicode" => System.Text.Encoding.BigEndianUnicode,
        "utf32" => System.Text.Encoding.UTF32,
        var other => name as Encoding ?? throw new RuntimeException($"The encoding '{other}' is not supported in a compiled script.")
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
                => throw new RuntimeException($"The property '{name}' of a file is not supported in a compiled script."),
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
            var label = new[] { "LiteralPath", "PSPath", "Path" }.FirstOrDefault(custom.Has);
            literal = label is not (null or "Path");
            value = label is null ? Ps.Str(custom) : custom[label];
        }
        if (value is null) throw new RuntimeException($"Cannot bind argument to parameter '{parameter}' because it is null.");
        foreach (var item in Ps.Items(value))
        {
            var path = Ps.Str(item);
            if (path.Length == 0) throw new RuntimeException($"Cannot bind argument to parameter '{parameter}' because it is an empty string.");
            yield return (path, literal || _fromPipeline && item is FileSystemInfo or PsPathInfo && _fromPipeline);
        }
    }

    private static bool IsPattern(string path) => path.IndexOfAny(new[] { '*', '?', '[' }) >= 0;

    private static string Full(string path)
    {
        if (path.StartsWith(Files.Provider, StringComparison.OrdinalIgnoreCase)) path = path[Files.Provider.Length..];
        else if (path.StartsWith("FileSystem::", StringComparison.OrdinalIgnoreCase)) path = path["FileSystem::".Length..];
        else if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        else if (path.IndexOf(':') is > 1 and var drive) throw new RuntimeException($"Cannot find drive. A drive with the name '{path[..drive]}' is not supported in a compiled script.");
        return Path.GetFullPath(Native(path));
    }

    /// <summary>Finds existing items. A path without wildcards that does not exist is an error.</summary>
    private List<FileSystemInfo> Find(string path, bool literal, bool hidden, string missing = Missing)
    {
        if (!literal && IsPattern(path))
        {
            var native = Native(path);
            var folder = Path.GetDirectoryName(native) ?? "";
            if (IsPattern(folder)) throw new RuntimeException("A wildcard in a folder name is not supported in a compiled script.");
            var pattern = Ps.Wildcard(Path.GetFileName(native));
            folder = Full(folder.Length == 0 ? "." : folder);
            return Directory.Exists(folder) ? Files.Children(folder).Where(item => pattern.IsMatch(item.Name) && (hidden || !Files.Hidden(item))).ToList() : new();
        }
        var full = Full(path);
        // A link whose target is gone is still an item.
        if (Path.Exists(full) || new FileInfo(full).LinkTarget is not null) return new() { Files.Info(full) };
        Fail(string.Format(missing, full));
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
        // -WhatIf and -Confirm also arrive from the calling function, through the preference variables.
        var option = Has("WhatIf") ? On("WhatIf") ? "WhatIf" : null : Ps.Truth(scope.Cell("WhatIfPreference").Peek()) ? "WhatIf" : null;
        option ??= Has("Confirm") ? On("Confirm") ? "Confirm" : null : PsCmdlet.Confirms(scope, 2) ? "Confirm" : null;
        if (option is not null) throw new RuntimeException($"{name} -{option} is not supported in a compiled script. Nothing was changed.");
    }

    private void NewItem(object? content)
    {
        NoPreview();
        var value = this["Path"];
        var kind = Has("ItemType") ? Ps.Str(this["ItemType"]) : "File";
        var folder = kind.Equals("Directory", StringComparison.OrdinalIgnoreCase);
        if (!folder && !kind.Equals("File", StringComparison.OrdinalIgnoreCase)) throw new RuntimeException($"New-Item -ItemType {kind} is not supported in a compiled script.");
        if (value is null && Has("Name")) value = Environment.CurrentDirectory;
        foreach (var (path, _) in Paths(value))
        {
            var full = Full(Has("Name") ? Path.Combine(path, Ps.Str(this["Name"])) : path);
            Attempt(() =>
            {
                if (folder)
                {
                    if (File.Exists(full) || Directory.Exists(full) && !On("Force")) throw new IOException($"An item with the specified name {full} already exists.");
                    Next.Write(Directory.CreateDirectory(full));
                    return;
                }
                if (Directory.Exists(full)) throw new UnauthorizedAccessException($"Access to the path '{full}' is denied.");
                if (!On("Force") && File.Exists(full)) throw new IOException($"The file '{full}' already exists.");
                if (On("Force") && Path.GetDirectoryName(full) is { Length: > 0 } parent) Directory.CreateDirectory(parent);
                File.WriteAllText(full, Ps.Str(content));
                Next.Write(new FileInfo(full));
            });
        }
    }

    private void GetItem(object? value)
    {
        foreach (var (path, literal) in Paths(value))
        {
            var single = literal || !IsPattern(path);
            foreach (var item in Find(path, literal, On("Force")))
                if (single && Files.Hidden(item) && !On("Force")) Fail($"Could not find item {item.FullName}.");
                else Next.Write(item);
        }
    }

    private void GetChildren(object? value)
    {
        if (!_fromPipeline && !Has("LiteralPath") && (value is null || value is "")) value = ".";
        Func<string, bool>? Patterns(string name) => Has(name) ? Ps.Items(this[name]).Select(static text => Ps.Wildcard(Ps.Str(text))).ToArray() is var all ? text => all.Any(pattern => pattern.IsMatch(text)) : null : null;
        var (include, exclude) = (Patterns("Include"), Patterns("Exclude"));
        var depth = Has("Depth") ? Number("Depth") : On("Recurse") ? int.MaxValue : 0;
        var filter = Has("Filter") && Ps.Str(this["Filter"]) is { Length: > 0 } text ? text : null;
        bool Shown(FileSystemInfo item) => (On("Force") || !Files.Hidden(item)) && (!On("File") || item is FileInfo) && (!On("Directory") || item is DirectoryInfo);
        foreach (var (path, literal) in Paths(value))
        {
            var pattern = !literal && IsPattern(path);
            if (pattern && (exclude is not null || include is not null && depth > 0)) throw new RuntimeException("Get-ChildItem with a wildcard path and -Include or -Exclude is not supported in a compiled script. Give the folder instead.");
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
            var folders = left > 0 ? Files.Children(folder).OfType<DirectoryInfo>().Where(item => (On("Force") || !Files.Hidden(item)) && item.LinkTarget is null).ToList() : new();
            void Descend(DirectoryInfo item) => Attempt(() => Walk(item.FullName, prefix + item.Name + Path.DirectorySeparatorChar, left - 1, names));
            if ((names ?? exclude) is null || left == 0 && depth == 0)
            {
                foreach (var item in Files.Children(folder, filter)) if (Chosen(item)) Send(item, prefix + item.Name);
                foreach (var item in folders) Descend(item);
                return;
            }
            // Searching by name goes to the bottom of each folder first.
            foreach (var item in Files.Children(folder, filter))
            {
                if (Chosen(item)) Send(item, prefix + item.Name);
                if (item is DirectoryInfo && folders.FirstOrDefault(child => child.Name == item.Name) is { } next) { folders.Remove(next); Descend(next); }
            }
            foreach (var item in folders) Descend(item);
        }
    }

    private void RemoveItems(object? value)
    {
        NoPreview();
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, literal, On("Force")))
            {
                if (item is DirectoryInfo { LinkTarget: null } folder && !On("Recurse") && folder.EnumerateFileSystemInfos().Any())
                    throw new RuntimeException($"The item at {item.FullName} has children and the Recurse parameter was not specified. A compiled script does not ask, so nothing was removed.");
                Remove(item);
            }
    }

    /// <summary>Removes one item. A link is removed without touching what it points to.</summary>
    private bool Remove(FileSystemInfo item)
    {
        var done = true;
        const FileAttributes Guarded = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        if (item is DirectoryInfo { LinkTarget: null } folder) foreach (var child in folder.GetFileSystemInfos()) done &= Remove(child);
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
        NoPreview();
        var target = Full(Has("Destination") ? Ps.Str(this["Destination"]) : ".");
        foreach (var (path, literal) in Paths(value))
        {
            var items = Find(path, literal, On("Force"));
            if (items.Count > 1 && !Directory.Exists(target)) throw new RuntimeException($"The folder '{target}' does not exist. Create it before {(move ? "moving" : "copying")} several items there.");
            foreach (var item in items)
            {
                var into = Directory.Exists(target) ? Path.Combine(target, item.Name) : target;
                Attempt(() => { if (move) Move(item, into); else if (!Copy(item, into)) return; if (On("PassThru")) Next.Write(Files.Info(into)); });
            }
        }
    }

    private bool Copy(FileSystemInfo item, string target)
    {
        if (item is FileInfo file)
        {
            if (Path.GetFullPath(target).Equals(file.FullName, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) { Fail($"Cannot overwrite the item {file.FullName} with itself."); return false; }
            if (Directory.Exists(target)) { Fail($"Cannot overwrite the folder {target} with a file."); return false; }
            if (On("Force") && File.Exists(target)) File.SetAttributes(target, File.GetAttributes(target) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden));
            file.CopyTo(target, overwrite: true);
            return true;
        }
        if (File.Exists(target)) { Fail("Container cannot be copied onto existing leaf item."); return false; }
        var source = Path.TrimEndingDirectorySeparator(item.FullName) + Path.DirectorySeparatorChar;
        if ((target + Path.DirectorySeparatorChar).StartsWith(source, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) { Fail($"Cannot copy the folder {item.FullName} into itself."); return false; }
        if (On("Recurse") && item.LinkTarget is not null) throw new RuntimeException($"Copying the linked folder {item.FullName} is not supported in a compiled script.");
        Directory.CreateDirectory(target);
        if (On("Recurse")) foreach (var child in Files.Children(item.FullName).ToList()) Attempt(() => Copy(child, Path.Combine(target, child.Name)));
        return true;
    }

    private void Move(FileSystemInfo item, string target)
    {
        var same = target.Equals(item.FullName, StringComparison.OrdinalIgnoreCase);
        if (Path.Exists(target) && !same && !(On("Force") && item is FileInfo && File.Exists(target))) throw new IOException("Cannot create a file when that file already exists.");
        if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException("Could not find a part of the path.");
        if (item is FileInfo) File.Move(item.FullName, target, On("Force")); else Directory.Move(item.FullName, target);
    }

    private void RenameItem(object? value)
    {
        NoPreview();
        var label = Ps.Str(this["NewName"]);
        foreach (var (path, literal) in Paths(value))
            foreach (var item in Find(path, true, true))
            {
                if (Path.GetDirectoryName(Native(label)) is { Length: > 0 } folder && !Full(folder).Equals(Path.GetDirectoryName(item.FullName), StringComparison.OrdinalIgnoreCase) || label.Length == 0)
                    throw new RuntimeException("Cannot rename the specified target, because it represents a path or device name.");
                var target = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.FullName))!, Path.GetFileName(Native(label)));
                Attempt(() => { Move(item, target); if (On("PassThru")) Next.Write(Files.Info(target)); });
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

    /// <summary>Set-Content and Add-Content.</summary>
    private void WriteContent(bool append)
    {
        NoPreview();
        if (_fromPipeline && HasInput && _items.Count == 0) return;
        var encoding = Files.Encoding(this["Encoding"]);
        var ending = On("NoNewline") ? "" : Environment.NewLine;
        // Each input is written on its own, and -PassThru repeats those that reached the file.
        var records = _fromPipeline && HasInput ? _items.Select(static item => Ps.Array(item)).ToList() : new List<object?[]> { Ps.Array(this["Value"]) };
        var written = 0;
        var text = string.Concat(records.SelectMany(static item => item).SelectMany(static item => item is null ? Enumerable.Empty<object?>() : Ps.Items(item)).Select(item => (item is IFormattable number and not Enum ? Ps.Text(number, System.Globalization.CultureInfo.CurrentCulture) : Ps.Str(item)) + ending));
        foreach (var (path, literal) in Paths(this["Path"]))
        {
            var targets = !literal && IsPattern(path) ? Find(path, false, On("Force")).Select(static item => item.FullName).ToList() : new List<string> { Full(path) };
            if (targets.Count == 0) Fail(string.Format(Filtered, path));
            foreach (var target in targets)
            {
                if (Directory.Exists(target)) throw new RuntimeException($"Unable to clear content of '{target}' because it is a directory. Clear-Content is only supported on files.");
                Attempt(() => { Save(target, text, encoding, append); written++; });
            }
        }
        if (On("PassThru")) foreach (var record in records) for (var index = 0; index < written; index++) Next.Write(record);
    }

    private void Save(string path, string text, Encoding encoding, bool append)
    {
        if (On("Force") && File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        if (append) File.AppendAllText(path, text, encoding); else File.WriteAllText(path, text, encoding);
    }

    private void OutFile()
    {
        NoPreview();
        var path = Full(Ps.Str(Has("LiteralPath") ? this["LiteralPath"] : this["FilePath"]));
        if (On("NoClobber") && !On("Append") && File.Exists(path)) throw new RuntimeException($"The file '{path}' already exists.");
        var width = Has("Width") ? Number("Width") : 0;
        var items = Inputs();
        var text = ConsoleSink.Render(items, width);
        if (On("NoNewline")) text = text.Replace(Environment.NewLine, "");
        try { Save(path, text, Files.Encoding(this["Encoding"]), On("Append")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RuntimeException(error.Message, error); }
    }
}
