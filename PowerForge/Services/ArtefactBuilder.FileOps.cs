using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private static readonly DateTimeOffset DeterministicZipEntryTimestamp =
        new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static void CopyDirectory(string sourceDir, string destDir, bool excludeBuildHostMetadata = false)
    {
        if (!Directory.Exists(sourceDir))
            throw new DirectoryNotFoundException($"Directory not found: {sourceDir}");

        ValidateDirectoryTreeContainsNoReparsePoints(sourceDir, "Artefact copy sources", allowCloudPlaceholders: true);

        if (Directory.Exists(destDir))
        {
            ReplaceDirectory(destDir, staged => CopyDirectory(sourceDir, staged, excludeBuildHostMetadata));
            return;
        }

        Directory.CreateDirectory(destDir);

        foreach (var dir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = ComputeRelativePath(sourceDir, dir);
            if (excludeBuildHostMetadata && ModuleDependencyPackageFilter.IsBuildHostMetadataPath(rel))
                continue;

            Directory.CreateDirectory(Path.Combine(destDir, rel));
        }
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = ComputeRelativePath(sourceDir, file);
            if (excludeBuildHostMetadata && ModuleDependencyPackageFilter.IsBuildHostMetadataPath(rel))
                continue;

            var outPath = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            RetryIo(() => File.Copy(file, outPath, overwrite: true));
        }
    }

    internal static void CreateZipFromDirectoryContents(
        string sourceDir,
        string zipPath,
        IReadOnlyCollection<string>? executableEntryNames = null)
        => CreateZipFromDirectoryContents(sourceDir, zipPath, executableEntryNames, entryTimestamp: null);

    internal static void CreateDeterministicZipFromDirectoryContents(
        string sourceDir,
        string zipPath,
        IReadOnlyCollection<string>? executableEntryNames = null)
        => CreateZipFromDirectoryContents(
            sourceDir,
            zipPath,
            executableEntryNames,
            DeterministicZipEntryTimestamp);

    private static void CreateZipFromDirectoryContents(
        string sourceDir,
        string zipPath,
        IReadOnlyCollection<string>? executableEntryNames,
        DateTimeOffset? entryTimestamp)
    {
        ValidateDirectoryTreeContainsNoReparsePoints(sourceDir);
        string parent = Path.GetDirectoryName(Path.GetFullPath(zipPath))!;
        Directory.CreateDirectory(parent);
        string temporary = Path.Combine(parent, ".pf-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            WriteArchive(sourceDir, temporary, executableEntryNames, entryTimestamp);
            using (var check = ZipFile.OpenRead(temporary)) _ = check.Entries.Count;
            PromoteFile(temporary, zipPath);
        }
        finally { CleanupOwned(temporary, message => System.Diagnostics.Trace.TraceWarning(message)); }
    }

    private static void WriteArchive(string sourceDir, string zipPath,
        IReadOnlyCollection<string>? executableEntryNames, DateTimeOffset? entryTimestamp)
    {
        var unixFileModes = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var directory in Directory
                         .EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories)
                         .Where(static directory => !Directory.EnumerateFileSystemEntries(directory).Any())
                         .OrderBy(directory => ComputeRelativePath(sourceDir, directory), StringComparer.Ordinal))
            {
                var rel = ComputeRelativePath(sourceDir, directory).Replace('\\', '/').TrimEnd('/') + "/";
                var entry = zip.CreateEntry(rel, CompressionLevel.NoCompression);
                if (entryTimestamp.HasValue)
                    entry.LastWriteTime = entryTimestamp.Value;
            }

            foreach (var file in Directory
                         .EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
                         .OrderBy(file => ComputeRelativePath(sourceDir, file), StringComparer.Ordinal))
            {
                var rel = ComputeRelativePath(sourceDir, file).Replace('\\', '/');
#if NET8_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                {
                    UnixFileMode mode = File.GetUnixFileMode(file);
                    const UnixFileMode executeBits =
                        UnixFileMode.UserExecute |
                        UnixFileMode.GroupExecute |
                        UnixFileMode.OtherExecute;
                    if ((mode & executeBits) != 0)
                        unixFileModes[rel] = (int)mode;
                }
#endif
                var entry = zip.CreateEntry(rel, CompressionLevel.Optimal);
                if (entryTimestamp.HasValue)
                    entry.LastWriteTime = entryTimestamp.Value;
                using var entryStream = entry.Open();
                using var fileStream = File.OpenRead(file);
                fileStream.CopyTo(entryStream);
            }
        }

        var executableEntries = (executableEntryNames ?? Array.Empty<string>())
            .Where(static entry => !string.IsNullOrWhiteSpace(entry))
            .Select(static entry => entry.Replace('\\', '/').TrimStart('/'))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (string executableEntry in executableEntries)
            unixFileModes[executableEntry] = 0x1ED;
        if (unixFileModes.Count > 0)
            ZipArchiveUnixPermissionPatcher.ApplyUnixFilePermissions(zipPath, unixFileModes);
    }

    internal static void ValidateDirectoryTreeContainsNoReparsePoints(string rootPath)
        => ValidateDirectoryTreeContainsNoReparsePoints(rootPath, "Script artefact layouts");

    private static void ValidateDirectoryTreeContainsNoReparsePoints(
        string rootPath,
        string description,
        bool allowCloudPlaceholders = false)
    {
        string root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Directory not found: {root}");

        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 &&
            !(allowCloudPlaceholders && WindowsCloudFiles.IsPlaceholder(root)))
        {
            throw new InvalidOperationException(
                $"{description} must not contain symbolic links or reparse points: '{root}'.");
        }

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(current, "*", SearchOption.TopDirectoryOnly))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0 &&
                    !(allowCloudPlaceholders && WindowsCloudFiles.IsPlaceholder(entry)))
                {
                    throw new InvalidOperationException(
                        $"{description} must not contain symbolic links or reparse points: '{entry}'.");
                }

                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
            }
        }
    }

    private static void ClearDirectorySafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path is required.", nameof(path));

        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), (root ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to clear root directory: {full}");

        if (Directory.Exists(full))
            Directory.Delete(full, recursive: true);

        Directory.CreateDirectory(full);
    }

    private void ClearDirectoryContentsSafe(
        string path,
        IEnumerable<string>? excludePatterns = null,
        bool includeDirectories = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path is required.", nameof(path));

        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), (root ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to clear root directory contents: {full}");

        if (!Directory.Exists(full)) return;

        var excludes = (excludePatterns ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToArray();

        foreach (var entry in Directory.EnumerateFileSystemEntries(full))
        {
            try
            {
                var name = Path.GetFileName(entry);
                if (!string.IsNullOrWhiteSpace(name) && WildcardAnyMatch(name, excludes))
                    continue;

                if (Directory.Exists(entry))
                {
                    if (includeDirectories) Directory.Delete(entry, recursive: true);
                    continue;
                }
                else File.Delete(entry);
            }
            catch (Exception ex) { _logger.Warn($"Could not clear previous artefact entry '{entry}': {ex.Message}"); }
        }
    }

    private static bool WildcardAnyMatch(string text, IEnumerable<string> patterns)
        => (patterns ?? Array.Empty<string>()).Any(p => WildcardMatch(text, p));

    private static bool WildcardMatch(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        if (pattern == "*") return true;

        var regex = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return Regex.IsMatch(text ?? string.Empty, regex, RegexOptions.IgnoreCase);
    }

    private static string ComputeRelativePath(string baseDir, string fullPath)
    {
        try
        {
            var baseUri = new Uri(AppendDirectorySeparatorChar(Path.GetFullPath(baseDir)));
            var pathUri = new Uri(Path.GetFullPath(fullPath));
            var rel = Uri.UnescapeDataString(baseUri.MakeRelativeUri(pathUri).ToString());
            return rel.Replace('/', Path.DirectorySeparatorChar);
        }
        catch { return Path.GetFileName(fullPath) ?? fullPath; }
    }

    private static string AppendDirectorySeparatorChar(string path)
        => path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? path
            : path + Path.DirectorySeparatorChar;
}
