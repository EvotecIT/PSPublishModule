using System.Text;

namespace PowerForge;

internal static partial class DotNetPublishPaths
{
    internal static bool IsWindows()
    {
#if NET472
        return true;
#else
        return OperatingSystem.IsWindows();
#endif
    }

    internal static string? ResolveOnPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* ignore */ }
        }
        return null;
    }

    internal static void DirectoryCopy(
        string sourceDir,
        string destDir,
        string? destinationBoundary = null,
        string? excludeFileName = null)
    {
        var source = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dest = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Source directory not found: {source}");

        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"Bundle source directory cannot be a reparse point: {source}");
        EnsureNoReparsePointsInExistingPath(
            dest,
            destinationBoundary ?? dest,
            "Bundle destination");

        Directory.CreateDirectory(dest);

        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((source, dest));
        while (pending.Count > 0)
        {
            (string currentSource, string currentDestination) = pending.Pop();
            if ((File.GetAttributes(currentSource) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Bundle source contains a reparse point: {currentSource}");
            if ((File.GetAttributes(currentDestination) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Bundle destination contains a reparse point: {currentDestination}");

            foreach (string entry in Directory.EnumerateFileSystemEntries(
                         currentSource,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"Bundle source contains a reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) == 0 &&
                    string.Equals(Path.GetFileName(entry), excludeFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string target = Path.Combine(currentDestination, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (Directory.Exists(target) &&
                        (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidOperationException(
                            $"Bundle destination contains a reparse point: {target}");
                    }
                    Directory.CreateDirectory(target);
                    pending.Push((entry, target));
                    continue;
                }

                if (PathEntryExists(target) &&
                    (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(
                        $"Bundle destination contains a reparse point: {target}");
                }
                File.Copy(entry, target, overwrite: true);
            }
        }
    }

    internal static void EnsureNoReparsePointsInExistingPath(
        string path,
        string boundary,
        string description)
    {
        string current = PathNormalization.GetFullDirectoryPath(path);
        string root = PathNormalization.GetFullDirectoryPath(boundary);
        EnsurePathWithinRoot(root, current, description);
        var comparison = IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        while (true)
        {
            if (PathEntryExists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException($"{description} traverses a reparse point: {current}");
            }
            if (string.Equals(current, root, comparison))
                return;

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, comparison))
                throw new InvalidOperationException($"{description} escapes its boundary: {path}");
            current = PathNormalization.TrimTrailingSeparators(parent);
        }
    }

    internal static string ToSafeFileName(string? input, string fallback)
    {
        var s = string.IsNullOrWhiteSpace(input) ? fallback : input!.Trim();
        if (string.IsNullOrWhiteSpace(s)) s = fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var c = ch == ':' ? '_' : ch;
            if (Array.IndexOf(invalid, c) >= 0) sb.Append('_');
            else sb.Append(c);
        }

        return sb.ToString();
    }

    internal static string ResolvePath(string baseDir, string path)
    {
        var p = (path ?? string.Empty).Trim();
        if (!IsWindows())
            p = p.Replace('\\', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(p)) return Path.GetFullPath(baseDir);
        if (Path.IsPathRooted(p)) return Path.GetFullPath(p);
        return Path.GetFullPath(Path.Combine(baseDir, p));
    }

    internal static void EnsurePathWithinRoot(string rootPath, string path, string label)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            throw new InvalidOperationException("ProjectRoot is required for path safety checks.");

        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"{label} must not be empty.");

        var root = Path.GetFullPath(rootPath);
        var candidate = Path.GetFullPath(path);

        if (!PathContainment.IsWithin(root, candidate))
        {
            throw new InvalidOperationException(
                $"{label} resolves outside ProjectRoot and is blocked by policy. " +
                $"Path='{candidate}', ProjectRoot='{root}'. " +
                "Set DotNet.AllowOutputOutsideProjectRoot or DotNet.AllowManifestOutsideProjectRoot to true if this is intentional.");
        }
    }

    internal static bool PathsEqual(string left, string right)
    {
        var comparison = IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            comparison);
    }

    internal static string GetRelativePath(string relativeTo, string path)
    {
#if NET472
        var basePath = Path.GetFullPath(relativeTo)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var baseUri = new Uri(basePath);
        var targetUri = new Uri(Path.GetFullPath(path));
        return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString())
            .Replace('/', Path.DirectorySeparatorChar);
#else
        return Path.GetRelativePath(relativeTo, path);
#endif
    }

    internal static bool PathEntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}
