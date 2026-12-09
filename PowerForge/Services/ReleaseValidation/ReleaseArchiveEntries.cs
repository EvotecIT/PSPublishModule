using System.IO.Compression;

namespace PowerForge;

/// <summary>
/// Validates release and module archive entries before their content is read.
/// </summary>
internal static class ReleaseArchiveEntries
{
    internal const long MaxModuleSignedEntryBytes = 512L * 1024L * 1024L;
    internal const long MaxModuleSignedEntriesBytes = 2L * 1024L * 1024L * 1024L;
    internal const int MaxArchiveEntries = 65536;

    internal static void ValidateModuleArchiveBounds(
        IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        long maximumEntryBytes = MaxModuleSignedEntryBytes,
        long maximumTotalBytes = MaxModuleSignedEntriesBytes)
    {
        long totalBytes = 0;
        foreach (KeyValuePair<string, ZipArchiveEntry> entry in entries)
        {
            if (entry.Value.Length > maximumEntryBytes)
            {
                throw Invalid(
                    $"Module archive entry '{entry.Key}' exceeds the {maximumEntryBytes} byte limit.");
            }
            totalBytes = checked(totalBytes + entry.Value.Length);
            if (totalBytes > maximumTotalBytes)
                throw Invalid($"Module archive entries exceed the {maximumTotalBytes} byte aggregate limit.");
        }
    }

    internal static Dictionary<string, ZipArchiveEntry> ValidateArchiveEntries(
        ZipArchive archive,
        int maximumEntries = MaxArchiveEntries)
    {
        if (maximumEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var duplicateGuard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            count++;
            if (count > maximumEntries)
                throw Invalid($"Release archive exceeds the {maximumEntries} entry limit.");
            string normalized = NormalizeArchivePath(entry.FullName);
            if (!duplicateGuard.Add(normalized))
                throw Invalid($"Release archive contains duplicate entry '{normalized}'.");
            if (normalized.Length == 0 || entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                continue;
            entries.Add(normalized, entry);
        }
        return entries;
    }

    internal static string NormalizeArchivePath(string? value)
    {
        string path = RequireText(value, "archive entry path").Replace('\\', '/');
        if (path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path))
            throw Invalid($"Release archive contains unsafe entry '{path}'.");
        string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment == "." || segment == ".."))
            throw Invalid($"Release archive contains unsafe entry '{path}'.");
        return string.Join("/", segments);
    }

    private static string RequireText(string? value, string name)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 0 ? normalized : throw new InvalidDataException($"{name} is required.");
    }

    private static InvalidDataException Invalid(string message) => new(message);
}
