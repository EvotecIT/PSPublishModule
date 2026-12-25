using System.Diagnostics;
using System.Security.Cryptography;
using static PowerForge.DotNetPublishPipelineRunner;
using static PowerForge.ControlledBuildProvenance;

namespace PowerForge;

internal static partial class PublishSourceProvenance
{
    internal static string ComputeSha256Hex(byte[] content)
    {
        using var sha256 = SHA256.Create();
        return ToUpperHex(sha256.ComputeHash(content));
    }

    internal static string ComputeSha256Hex(Stream stream)
    {
        using var sha256 = SHA256.Create();
        return ToUpperHex(sha256.ComputeHash(stream));
    }

    internal static string ToUpperHex(byte[] value)
        => BitConverter.ToString(value).Replace("-", string.Empty);

    internal static bool TryParseTrackedStatusPaths(string trackedOutput, out string[] paths)
    {
        var parsed = new List<string>();
        var records = trackedOutput.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            if (record.Length < 4 || record[2] != ' ')
            {
                paths = Array.Empty<string>();
                return false;
            }

            var status = record.Substring(0, 2);
            parsed.Add(SourceTreeLocalChanges.NormalizeGitPath(record.Substring(3)));
            bool renameOrCopy = status.IndexOf('R') >= 0 || status.IndexOf('C') >= 0;
            if (!renameOrCopy)
                continue;

            if (++index >= records.Length)
            {
                paths = Array.Empty<string>();
                return false;
            }

            parsed.Add(SourceTreeLocalChanges.NormalizeGitPath(records[index]));
        }

        paths = parsed.ToArray();
        return true;
    }

    private static string[] BuildGeneratedPathExclusions(
        string projectRoot,
        string gitRoot,
        IEnumerable<string>? generatedPaths)
        => (generatedPaths ?? Array.Empty<string>())
            .Select(path => ToGitRelativeExclusion(projectRoot, gitRoot, path))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray()!;

    internal static bool IsGeneratedPath(
        string path,
        IEnumerable<string> exclusions,
        StringComparison comparison)
        => exclusions.Any(exclusion =>
            string.Equals(path, exclusion, comparison)
            || path.StartsWith(exclusion + "/", comparison));

    internal static string? ToGitRelativeExclusion(string projectRoot, string gitRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var fullPath = Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(projectRoot, path));
        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var root = Path.GetFullPath(gitRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? relativePath = GetPathBelowRoot(root, fullPath, comparison);
        if (relativePath is not null)
            return relativePath;

#if NET472
        return null;
#else
        string fullProjectRoot = Path.GetFullPath(projectRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? projectRelativePath = GetPathBelowRoot(fullProjectRoot, fullPath, comparison);
        if (projectRelativePath is null)
            return null;

        try
        {
            FileSystemInfo? resolvedProjectRoot = new DirectoryInfo(fullProjectRoot)
                .ResolveLinkTarget(returnFinalTarget: true);
            if (resolvedProjectRoot is null)
                return null;

            string resolvedPath = Path.GetFullPath(Path.Combine(
                resolvedProjectRoot.FullName,
                projectRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            return GetPathBelowRoot(root, resolvedPath, comparison);
        }
        catch
        {
            return null;
        }
#endif
    }

    private static string? GetPathBelowRoot(
        string root,
        string path,
        StringComparison comparison)
    {
        if (string.Equals(root, path, comparison))
            return string.Empty;

        string rootPrefix = root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, comparison))
            return null;

        return path.Substring(rootPrefix.Length)
            .Replace('\\', '/')
            .Trim('/');
    }

    internal static string? ReadGitText(string projectRoot, string arguments)
    {
        var output = ReadGitRawText(projectRoot, arguments);
        return output?.Trim();
    }

    internal static string? ReadGitRawText(string projectRoot, string arguments)
    {
        try
        {
            string gitPath = ResolveGitChildExecutable("git");
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = gitPath,
                    Arguments = "--no-replace-objects " + arguments,
                    WorkingDirectory = projectRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (KeyValuePair<string, string?> variable in CreateTrustedGitEnvironment())
            {
                if (variable.Value is null)
                    process.StartInfo.EnvironmentVariables.Remove(variable.Key);
                else
                    process.StartInfo.EnvironmentVariables[variable.Key] = variable.Value;
            }
            if (!process.Start()) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000) || process.ExitCode != 0) return null;
            return output;
        }
        catch
        {
            return null;
        }
    }

    private static string QuoteGitPath(string path)
        => "\"" + path.Replace("\\", "/").Replace("\"", "\\\"") + "\"";

    internal static string QuoteLiteralGitPath(string path)
        => QuoteGitPath(":(literal)" + path.Replace('\\', '/'));
}
