using System.Text.RegularExpressions;
using System.Globalization;

namespace PowerForge.Generated.Runtime;

/// <summary>Enumerates the filesystem records used by a typed recursive pipeline.</summary>
internal static class PowerShellStrictFileSystemReader
{
    internal static bool TestExists(string path, bool directoryOnly)
        => TestResolvedPath(path, directoryOnly, Console.Error);

    internal static bool TestResolvedPath(string path, bool directoryOnly, System.IO.TextWriter errors)
    {
        try
        {
            // Exists suppresses length errors added by the working directory.
            var attributes = File.GetAttributes(GetFullPath(path));
            return !directoryOnly || (attributes & FileAttributes.Directory) != 0;
        }
        catch (PathTooLongException error)
        {
            errors.WriteLine("Test-Path: " + error.Message + " (ItemExistsPathTooLongError)");
            return false;
        }
        catch (UnauthorizedAccessException error)
        {
            errors.WriteLine("Test-Path: " + error.Message + " (ItemExistsUnauthorizedAccessError)");
            return false;
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool TestLeaf(string path, bool literal)
        => !string.IsNullOrWhiteSpace(path) && ResolveHashInputs(path, literal, leavesOnly: true, Console.Error).Any();

    private static IEnumerable<string> ResolveHashInputs(string path, bool literal, bool leavesOnly, System.IO.TextWriter errors)
    {
        const string environment = "Env:";
        if (path.StartsWith(environment, StringComparison.OrdinalIgnoreCase))
        {
            var name = path.Substring(environment.Length).TrimStart('\\', '/');
            var pattern = !literal && HasWildcard(name) ? CreateLeafMatcher(name) : null;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            // The Environment provider exposes names as leaf paths. Get-FileHash
            // receives the resolved name, never the environment variable's value.
            return Environment.GetEnvironmentVariables().Keys.Cast<string>()
                .Where(key => pattern?.IsMatch(key) ?? key.Equals(name, comparison));
        }
        var colon = path.IndexOf(':');
        if (colon >= 0 && !(colon == 1 && Path.DirectorySeparatorChar == '\\' && char.IsLetter(path[0])) &&
            !path.StartsWith("FileSystem::", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("Microsoft.PowerShell.Core\\FileSystem::", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("This standalone executable requires a filesystem path.");
        var fullPath = GetFullPath(path);
        // Open exact inputs even if they disappeared after Test-Path. Only a
        // wildcard with no matches should produce an empty sequence silently.
        if (!leavesOnly && (literal || !HasWildcard(fullPath))) return new[] { fullPath };
        var matches = ResolveEntries(fullPath, literal,
            error => errors.WriteLine((leavesOnly ? "Test-Path: " : "Get-FileHash: ") + error.Message));
        return leavesOnly ? matches.Where(File.Exists) : matches;
    }

    internal static System.Collections.Hashtable ReadHash(string path, bool literal, string algorithm)
        => ReadHashCore(path, literal, algorithm, Console.Error);

    internal static System.Collections.Hashtable ReadHashCore(string path, bool literal, string algorithm, System.IO.TextWriter errors)
    {
        var digests = new List<string>();
        // Test-Path only needs one leaf. Get-FileHash still attempts every
        // match, including directories, and reports errors independently.
        foreach (var file in ResolveHashInputs(path, literal, leavesOnly: false, errors))
        {
            try
            {
                using var stream = File.OpenRead(file);
                using System.Security.Cryptography.HashAlgorithm hash = algorithm switch
                {
                    "SHA256" => System.Security.Cryptography.SHA256.Create(),
                    "SHA384" => System.Security.Cryptography.SHA384.Create(),
                    "SHA512" => System.Security.Cryptography.SHA512.Create(),
                    _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
                };
                digests.Add(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.WriteLine("Get-FileHash: " + error.Message);
            }
        }
        return new System.Collections.Hashtable(StringComparer.OrdinalIgnoreCase) { ["Hash"] = string.Join(" ", digests) };
    }

    internal static string ReadRaw(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("Expected a filesystem path.");
        using var stream = new FileStream(GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static IEnumerable<FileInfo> ReadFilteredFiles(string? path, bool force, string include, string exclude)
    {
        var allowed = include.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var skipped = exclude.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in Read(path, filesOnly: true, includeHidden: force, explicitKindSwitch: true,
                     filtered: true, hasInclude: allowed.Length != 0).Cast<FileInfo>())
            if ((allowed.Length == 0 || allowed.Any(suffix => file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) &&
                !skipped.Any(suffix => file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                yield return file;
    }

    internal static IEnumerable<FileInfo> ReadFiles(string? path, bool force = false)
        => Read(path, filesOnly: true, includeHidden: force, explicitKindSwitch: true).Cast<FileInfo>();

    internal static IEnumerable<FileInfo> ReadFileAttribute(string? path, bool force = false)
        => Read(path, filesOnly: true, includeHidden: force).Cast<FileInfo>();

    internal static IEnumerable<FileSystemInfo> ReadItems(string? path, bool force = false)
        => Read(path, filesOnly: false, includeHidden: force);

    internal static IEnumerable<DirectoryInfo> ReadDirectories(string? path, bool force = false)
        => Read(path, filesOnly: false, includeHidden: force, explicitKindSwitch: true).OfType<DirectoryInfo>();

    internal static IEnumerable<DirectoryInfo> ReadDirectoryAttribute(string? path, bool force = false)
        => ReadItems(path, force).OfType<DirectoryInfo>();

    internal static bool IsEmptyDirectory(DirectoryInfo directory, bool force)
        => IsEmptyDirectoryCore(directory, force, Console.Error);

    internal static bool IsEmptyDirectoryCore(DirectoryInfo directory, bool force, System.IO.TextWriter errors)
    {
        // FullName is passed to -Path, so brackets retain their wildcard meaning.
        if (HasWildcard(directory.FullName))
            return ResolveEntries(directory.FullName, literal: false, error => errors.WriteLine("Get-ChildItem: " + error.Message), force).Length == 0;
        return ReadDirectory(directory, force, errors).Length == 0;
    }

    // Hidden filters the output, not the descent. A hidden file may be beneath
    // a visible parent and a hidden folder may contain other hidden entries.
    internal static IEnumerable<FileSystemInfo> ReadHidden(string? path, bool force = false)
        => Read(path, filesOnly: false, includeHidden: true, hiddenOnly: true)
            .Where(item => (item.Attributes & FileAttributes.Hidden) != 0);

    internal static string ResolvePath(string path, bool literal, string source, int line, int column, int length,
        string authoredLine, string invokedName, bool windowsPowerShell)
    {
        if (path.Length == 0)
        {
            const string message = "Cannot bind argument to parameter 'Path' because it is an empty string.";
            throw new PowerShellScriptCommandError(message, message + Environment.NewLine, line, new ArgumentException(message));
        }
        var fullPath = GetFullPath(path);
        var matches = ResolveEntries(fullPath, literal);
        if (matches.Length != 0) return string.Join(" ", matches);
        ReportUnresolvedPath(fullPath, source, line, column, length, authoredLine, invokedName, windowsPowerShell);
        return string.Empty;
    }

    internal static bool HasWildcard(string path) => path.IndexOfAny(new[] { '*', '?', '[', '`' }) >= 0;

    internal static string StripFileSystemProvider(string path)
    {
        const string qualifiedProvider = "Microsoft.PowerShell.Core\\FileSystem::";
        const string provider = "FileSystem::";
        if (path.StartsWith(qualifiedProvider, StringComparison.OrdinalIgnoreCase))
            path = path.Substring(qualifiedProvider.Length);
        else if (path.StartsWith(provider, StringComparison.OrdinalIgnoreCase))
            path = path.Substring(provider.Length);
        return path;
    }

    internal static string GetFullPath(string path)
    {
        path = StripFileSystemProvider(path);
        if (path == "~" || path.Length > 1 && path[0] == '~' && (path[1] == '/' || path[1] == '\\'))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
                path = path.Length == 1 ? home : Path.Combine(home, path.Substring(2).TrimStart('/', '\\'));
        }
        // The PowerShell filesystem provider treats backslashes as separators even for -LiteralPath.
        if (Path.DirectorySeparatorChar == '/') path = path.Replace('\\', '/');
        return Path.GetFullPath(path);
    }

    internal static string[] ResolveEntries(string fullPath, bool literal, Action<Exception>? report = null, bool includeHidden = false)
    {
        if (literal || !HasWildcard(fullPath))
            return File.Exists(fullPath) || Directory.Exists(fullPath) ? new[] { fullPath } : Array.Empty<string>();
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent)) return Array.Empty<string>();
        var matcher = CreateLeafMatcher(Path.GetFileName(fullPath));
        var directories = ResolveEntries(parent!, literal: false, report, includeHidden).Where(Directory.Exists);
        return EnumerateMatches(directories, report, includeHidden)
            .Where(entry => matcher.IsMatch(entry.Name)).Select(static entry => entry.FullName).ToArray();
    }

    internal static IEnumerable<FileSystemInfo> EnumerateMatches(IEnumerable<string> directories, Action<Exception>? report, bool includeHidden = false)
    {
        foreach (var directory in directories)
        {
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(directory).GetFileSystemInfos();
                if (!includeHidden) entries = Visible(entries);
            }
            catch (Exception error) when (report != null && (error is IOException or UnauthorizedAccessException))
            {
                report(error);
                continue;
            }
            foreach (var entry in entries) yield return entry;
        }
    }

    private static void ReportUnresolvedPath(string path, string source, int line, int column, int length,
        string authoredLine, string invokedName, bool windowsPowerShell)
    {
        var lineNumber = line.ToString(CultureInfo.InvariantCulture);
        var indent = new string(' ', Math.Max(0, column - 1));
        var marker = new string('~', Math.Max(1, length));
        var message = $"Cannot find path '{path}' because it does not exist.";
        if (windowsPowerShell)
        {
            var chars = column.ToString(CultureInfo.InvariantCulture);
            var target = path.Length <= 32 ? path : path.Substring(0, 15) + "..." + path.Substring(path.Length - 14);
            Console.Error.WriteLine($"{invokedName} : {message}");
            Console.Error.WriteLine($"At {source}:{lineNumber} char:{chars}");
            Console.Error.WriteLine("+ " + authoredLine);
            Console.Error.WriteLine("+ " + indent + marker);
            Console.Error.WriteLine($"    + CategoryInfo          : ObjectNotFound: ({target}:String) [Resolve-Path], ItemNotFoundException");
            Console.Error.WriteLine("    + FullyQualifiedErrorId : PathNotFound,Microsoft.PowerShell.Commands.ResolvePathCommand");
            Console.Error.WriteLine(" ");
            return;
        }
        var linePadding = new string(' ', Math.Max(4, lineNumber.Length) + 1);
        Console.Error.WriteLine($"Resolve-Path: {source}:{lineNumber}");
        Console.Error.WriteLine("Line |");
        Console.Error.WriteLine(lineNumber.PadLeft(4) + " |  " + authoredLine);
        Console.Error.WriteLine(linePadding + "|  " + indent + marker);
        Console.Error.WriteLine(linePadding + "| " + message);
    }

    private static IEnumerable<FileSystemInfo> Read(string? path, bool filesOnly, bool includeHidden = false,
        bool explicitKindSwitch = false, bool hiddenOnly = false, bool filtered = false, bool hasInclude = false)
    {
        var fullPath = string.IsNullOrEmpty(path) ? Environment.CurrentDirectory : GetFullPath(path!);
        if (Directory.Exists(fullPath))
        {
            foreach (var record in Descendants(new DirectoryInfo(fullPath), filesOnly, includeHidden, filtered))
                yield return record;
            yield break;
        }
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent)) yield break;
        var leaf = Path.GetFileName(fullPath);
        // With an explicit Include the provider expands a non-star leaf as
        // supplied. It does not turn the leaf into another recursive filter.
        if (hasInclude && leaf != "*")
        {
            if (File.Exists(fullPath) && !HasWildcard(fullPath))
            {
                var file = new FileInfo(fullPath);
                if (includeHidden || (file.Attributes & FileAttributes.Hidden) == 0) yield return file;
            }
            else
                foreach (var entry in ResolveChildRoots(fullPath, filesOnly, includeHidden, hiddenOnly))
                    if (entry is FileInfo) yield return entry;
            yield break;
        }
        var matcher = CreateLeafMatcher(leaf);
        // For a trailing star the provider walks the parent when an explicit
        // -File/-Directory switch is present or the unfiltered glob finds a file.
        // Otherwise each expanded container becomes a starting point.
        // The actual expansion below owns error reporting, including missing parents.
        var expandStar = leaf == "*" && !explicitKindSwitch &&
            !ResolveEntries(fullPath, literal: false, report: _ => { }).Any(File.Exists);
        foreach (var entry in ResolveChildRoots(expandStar ? fullPath : parent!, filesOnly, includeHidden, hiddenOnly))
        {
            if (entry is FileInfo)
            {
                if (matcher.IsMatch(entry.Name)) yield return entry;
                continue;
            }
            var directory = (DirectoryInfo)entry;
            if (expandStar && !CanDescend(directory)) continue;
            var records = leaf == "*"
                ? Descendants(directory, filesOnly, includeHidden, filtered)
                : Search(directory, matcher, filesOnly, includeHidden);
            foreach (var record in records)
                yield return record;
        }
    }

    // Attribute filters constrain the final expanded root. Intermediate
    // containers remain traversable even when they do not match that filter.
    private static IEnumerable<FileSystemInfo> ResolveChildRoots(string path, bool filesOnly, bool includeHidden, bool hiddenOnly, bool intermediate = false)
    {
        if (!HasWildcard(path))
        {
            if (Directory.Exists(path)) yield return new DirectoryInfo(path);
            else if (!File.Exists(path))
            {
                var separator = Path.DirectorySeparatorChar;
                Console.Error.WriteLine($"Get-ChildItem: Cannot find path '{path.TrimEnd(separator)}{separator}' because it does not exist.");
            }
            yield break;
        }
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent)) yield break;
        var matcher = CreateLeafMatcher(Path.GetFileName(path));
        foreach (var root in ResolveChildRoots(parent!, filesOnly, includeHidden, hiddenOnly, intermediate: true).OfType<DirectoryInfo>())
        {
            var entries = ReadDirectory(root, includeHidden);
            foreach (var item in entries.OrderBy(item => item is FileInfo))
            {
                if (!matcher.IsMatch(item.Name)) continue;
                if (intermediate ? item is DirectoryInfo :
                    (!filesOnly || item is FileInfo) && (!hiddenOnly || (item.Attributes & FileAttributes.Hidden) != 0))
                    yield return item;
            }
        }
    }

    private static Regex CreateLeafMatcher(string leaf)
    {
        var pattern = new System.Text.StringBuilder("\\A");
        for (var index = 0; index < leaf.Length; index++)
        {
            var value = leaf[index];
            if (value == '`' && index + 1 < leaf.Length && leaf[index + 1] is '*' or '?' or '[' or ']' or '`')
                pattern.Append(Regex.Escape(leaf[++index].ToString()));
            else if (value == '*') pattern.Append(".*");
            else if (value == '?') pattern.Append('.');
            else if (value == '[' && leaf.IndexOf(']', index + 1) is var last && last > index + 1)
            {
                var first = index + 1;
                var range = leaf.Substring(first, last - first).Replace("\\", "\\\\").Replace("[", "\\[").Replace("^", "\\^");
                pattern.Append('[').Append(range).Append(']');
                index = last;
            }
            else pattern.Append(Regex.Escape(value.ToString()));
        }
        return new Regex(pattern.Append("\\z").ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    }

    private static IEnumerable<FileSystemInfo> Descendants(DirectoryInfo directory, bool filesOnly, bool includeHidden,
        bool childrenFirst = false)
    {
        var entries = ReadDirectory(directory, includeHidden);
        var folders = entries.OfType<DirectoryInfo>().ToArray();
        if (!filesOnly)
            foreach (var folder in folders)
                yield return folder;
        // Include and Exclude use provider-side traversal, with child
        // directories visited before the current directory's files.
        if (!childrenFirst)
            foreach (var file in entries.OfType<FileInfo>()) yield return file;
        foreach (var folder in folders)
            if (CanDescend(folder))
                foreach (var child in Descendants(folder, filesOnly, includeHidden, childrenFirst))
                    yield return child;
        if (childrenFirst)
            foreach (var file in entries.OfType<FileInfo>()) yield return file;
    }

    private static IEnumerable<FileSystemInfo> Search(DirectoryInfo directory, Regex matcher, bool filesOnly, bool includeHidden)
    {
        var entries = ReadDirectory(directory, includeHidden);
        foreach (var folder in entries.OfType<DirectoryInfo>())
        {
            if (!filesOnly && matcher.IsMatch(folder.Name))
                yield return folder;
            if (CanDescend(folder))
                foreach (var child in Search(folder, matcher, filesOnly, includeHidden))
                    yield return child;
        }
        foreach (var file in entries.OfType<FileInfo>())
            if (matcher.IsMatch(file.Name))
                yield return file;
    }

    private static TEntry[] Visible<TEntry>(TEntry[] entries) where TEntry : FileSystemInfo
        => entries.Where(entry => (entry.Attributes & FileAttributes.Hidden) == 0)
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private static FileSystemInfo[] ReadDirectory(DirectoryInfo directory, bool includeHidden, System.IO.TextWriter? queryErrors = null)
    {
        try
        {
            var entries = directory.GetFileSystemInfos();
            return includeHidden ? entries.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray() : Visible(entries);
        }
        catch (IOException) when (queryErrors is not null && File.Exists(directory.FullName))
        {
            // A file can replace the directory after the outer enumeration.
            // Get-ChildItem on an explicit file path returns the file itself.
            var file = new FileInfo(directory.FullName);
            if (includeHidden || (file.Attributes & FileAttributes.Hidden) == 0)
                return new FileSystemInfo[] { file };
            queryErrors!.WriteLine($"Get-ChildItem: Could not find item {file.FullName}.");
            return Array.Empty<FileSystemInfo>();
        }
        catch (DirectoryNotFoundException)
        {
            // Only a new explicit query reports a missing path. Recursive descent
            // may silently skip a child that vanished after its parent was read.
            queryErrors?.WriteLine($"Get-ChildItem: Cannot find path '{directory.FullName}' because it does not exist.");
            return Array.Empty<FileSystemInfo>();
        }
        catch (UnauthorizedAccessException error)
        {
            (queryErrors ?? Console.Error).WriteLine("Get-ChildItem: " + error.Message);
            return Array.Empty<FileSystemInfo>();
        }
    }

    private static bool CanDescend(DirectoryInfo directory)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) == 0) return true;
#if NET6_0_OR_GREATER
        return directory.LinkTarget is null;
#else
        return false;
#endif
    }
}
