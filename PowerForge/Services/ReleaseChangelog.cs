using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

internal sealed class ReleaseChangelog
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Heading = new(@"^ {0,3}(#{1,6})[ \t]+(.+?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Fence = new(@"^ {0,3}([~\x60]{3,})(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex Comments = new(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant);

    private readonly string _path;
    private readonly byte[] _original;
    private readonly byte[] _updated;
    internal string? Notes { get; }
    internal string OriginalHash => Hash(_original);
    internal string UpdatedHash => Hash(_updated);
    internal string Path => _path;
    internal string BackupPath => _path + ".powerforge-backup";
    internal string TemporaryPath => _path + "." + OriginalHash.Substring(0, 16) + ".powerforge-tmp";

    private ReleaseChangelog(string path, byte[] original, byte[] updated, string? notes)
    {
        _path = path;
        _original = original;
        _updated = updated;
        Notes = notes;
    }

    internal static ReleaseChangelog Prepare(
        ReleaseChangelogConfiguration configuration, string root, string version, DateTimeOffset date)
    {
        string heading = configuration.UnreleasedHeading?.Trim() ?? string.Empty;
        string format = configuration.SectionFormat?.Trim() ?? string.Empty;
        var match = Heading.Match(heading);
        if (!match.Success || format.IndexOf("{Version}", StringComparison.Ordinal) < 0 ||
            format.IndexOfAny(new[] { '\r', '\n' }) >= 0 ||
            !format.StartsWith(match.Groups[1].Value + " ", StringComparison.Ordinal))
            throw new ReleasePreflightException("The changelog headings are invalid.",
                "Use headings at the same Markdown level and include {Version} in SectionFormat.");

        string path = ResolvePath(root, configuration.Path);
        string label = FrameworkCompatibility.GetRelativePath(root, path);
        if (!File.Exists(path))
            throw new ReleasePreflightException($"Changelog {label} is missing.", "Create the file or correct the changelog Path.");
        byte[] original = File.ReadAllBytes(path);
        bool hasBom = original.Length >= 3 && original[0] == 0xef && original[1] == 0xbb && original[2] == 0xbf;
        string text = Utf8.GetString(original, hasBom ? 3 : 0, original.Length - (hasBom ? 3 : 0));
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        var headings = ReadHeadings(RemoveComments(text.Replace("\r\n", "\n")).Split('\n'));
        var unreleased = headings.Where(h => string.Equals(h.Text, heading, StringComparison.Ordinal)).ToArray();
        if (unreleased.Length != 1)
            throw new ReleasePreflightException($"Changelog {label} needs one {heading} section.",
                "Add the heading or remove the duplicate heading.");

        string versionHeading = format.Replace("{Version}", version);
        string formattedHeading = versionHeading.Replace("{Date}", date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string versionPattern = "^" + Regex.Escape(versionHeading).Replace(@"\{Date}", @"\d{4}-\d{2}-\d{2}") + "$";
        string backfillPrefix = match.Groups[1].Value + " " + version;
        var existing = headings.Where(h => Regex.IsMatch(h.Text, versionPattern, RegexOptions.CultureInvariant) ||
            (format == "### {Version} - {Date}" && h.Level == 3 &&
             (h.Text == backfillPrefix || h.Text.StartsWith(backfillPrefix + " ", StringComparison.Ordinal)))).ToArray();

        int end = FindEnd(headings, unreleased[0], lines.Length);
        string body = ReadBody(lines, unreleased[0].Index, end);
        bool hasEntries = HasEntries(body);
        if (existing.Length > 1 || (existing.Length == 1 && hasEntries))
            throw new ReleasePreflightException($"Changelog {label} has conflicting entries for {version}.",
                "Merge the entries into one section and leave Unreleased empty.");

        if (existing.Length == 1)
        {
            string existingBody = ReadBody(lines, existing[0].Index, FindEnd(headings, existing[0], lines.Length));
            body = HasEntries(existingBody) ? existingBody : string.Empty;
        }
        if (!HasEntries(body))
        {
            if (configuration.RequireEntries)
                throw new ReleasePreflightException($"Changelog {label} has no entries for this release.",
                    $"Add release notes under {heading}, then run Publish again.");
            return new ReleaseChangelog(path, original, original, null);
        }
        if (existing.Length == 1)
            return new ReleaseChangelog(path, original, original, body);

        string[] updatedLines = lines.Take(unreleased[0].Index + 1)
            .Concat(new[] { "", formattedHeading, "", body, "" })
            .Concat(lines.Skip(end)).ToArray();
        string updatedText = string.Join("\n", updatedLines).Replace("\n", newline);
        if (hasBom)
            updatedText = "\uFEFF" + updatedText;
        return new ReleaseChangelog(path, original, Utf8.GetBytes(updatedText), body);
    }

    private static string ResolvePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || System.IO.Path.IsPathRooted(relativePath))
            throw new ReleasePreflightException("The changelog Path must be relative to the repository.",
                "Set Path to a file such as CHANGELOG.MD.");
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relativePath));
        for (string? current = path; current is not null; current = System.IO.Path.GetDirectoryName(current))
        {
            if (string.Equals(current, root, FrameworkCompatibility.PathStringComparison()))
                return path;
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                break;
            if (string.Equals(System.IO.Path.GetFileName(current), ".git", StringComparison.OrdinalIgnoreCase))
                break;
        }
        throw new ReleasePreflightException("The changelog Path leaves the repository or uses a linked path.",
            "Set Path to a regular file inside the repository.");
    }

    internal bool HasPreparedTemporaryFile()
        => File.Exists(TemporaryPath) &&
           (File.GetAttributes(TemporaryPath) & FileAttributes.ReparsePoint) == 0 &&
           File.ReadAllBytes(TemporaryPath).SequenceEqual(_updated);

    internal void VerifyUnchangedForPublication(string? recordedOriginalHash)
    {
        if (!File.ReadAllBytes(_path).SequenceEqual(_original))
            throw new ReleasePreflightException("The changelog changed after release preparation.",
                "Restore the prepared changelog and run Publish again.");
        _ = HasExpectedBackup(recordedOriginalHash, _original);
    }

    internal void Apply(string? recordedOriginalHash = null)
    {
        byte[] current = File.ReadAllBytes(_path);
        if (HasExpectedBackup(recordedOriginalHash, current))
            File.Delete(BackupPath);
        if (current.SequenceEqual(_updated))
            return;
        if (!current.SequenceEqual(_original))
            throw new ReleasePreflightException("The changelog changed during publication.",
                "Restore the prepared changelog and run Publish again to finish the release.");

        string temporary = TemporaryPath;
        if (File.Exists(temporary))
        {
            if (!HasPreparedTemporaryFile())
                throw new ReleasePreflightException("An interrupted changelog write needs attention.",
                    $"Inspect and remove {System.IO.Path.GetFileName(temporary)}, then run Publish again.");
        }
        else
        {
            using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(_updated, 0, _updated.Length);
            stream.Flush(flushToDisk: true);
        }

        // Retain the replaced bytes so an editor saving between our read and the atomic swap
        // does not lose its changes. A different backup also stops subsequent retries.
        File.Replace(temporary, _path, BackupPath);
        if (!HasExpectedBackup(recordedOriginalHash ?? OriginalHash, File.ReadAllBytes(_path)))
            throw new IOException("Changelog replacement did not produce its recovery backup.");
        File.Delete(BackupPath);
    }

    private bool HasExpectedBackup(string? recordedOriginalHash, byte[] current)
    {
        if (!File.Exists(BackupPath))
            return false;
        if (recordedOriginalHash is not null &&
            (File.GetAttributes(BackupPath) & FileAttributes.ReparsePoint) == 0 &&
            current.SequenceEqual(_updated) && Hash(File.ReadAllBytes(BackupPath)) == recordedOriginalHash)
            return true;
        throw new ReleasePreflightException("The changelog changed while it was being replaced.",
            $"Review the saved edits in {System.IO.Path.GetFileName(BackupPath)}. Restore the prepared changelog and set those edits aside before retrying.");
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty);
    }

    private static string RemoveComments(string text)
        => Comments.Replace(text, match => new string('\n', match.Value.Count(c => c == '\n')));

    private static bool HasEntries(string body)
        => OutsideFences(RemoveComments(body).Split('\n')).Any(line =>
            Regex.IsMatch(line.Text, @"^[ \t]*(?:[-*+]|\||\d+[.)])[ \t]+\S", RegexOptions.CultureInvariant));

    private static string ReadBody(string[] lines, int start, int end)
    {
        start++;
        while (start < end && string.IsNullOrWhiteSpace(lines[start]))
            start++;
        while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
            end--;
        return string.Join("\n", lines, start, end - start);
    }

    private static int FindEnd(
        List<(string Text, int Level, int Index)> headings, (string Text, int Level, int Index) start, int count)
    {
        int next = headings.FindIndex(h => h.Index > start.Index && h.Level <= start.Level);
        return next < 0 ? count : headings[next].Index;
    }

    private static List<(string Text, int Level, int Index)> ReadHeadings(string[] lines)
        => OutsideFences(lines).Select(line => (Match: Heading.Match(line.Text), Line: line))
            .Where(item => item.Match.Success)
            .Select(item => (item.Line.Text.Trim(), item.Match.Groups[1].Length, item.Line.Index))
            .ToList();

    private static IEnumerable<(string Text, int Index)> OutsideFences(string[] lines)
    {
        char fenceCharacter = '\0';
        int fenceLength = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var fence = Fence.Match(lines[i]);
            if (fence.Success)
            {
                string run = fence.Groups[1].Value;
                if (fenceLength == 0 && run.All(c => c == run[0]))
                {
                    fenceCharacter = run[0];
                    fenceLength = run.Length;
                    continue;
                }
                if (run.Length >= fenceLength && run.All(c => c == fenceCharacter) &&
                    string.IsNullOrWhiteSpace(fence.Groups[2].Value))
                    fenceLength = 0;
                continue;
            }
            if (fenceLength != 0)
                continue;
            yield return (lines[i], i);
        }
    }
}
