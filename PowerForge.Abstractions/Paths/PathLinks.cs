namespace PowerForge;

/// <summary>Resolves symbolic links and junctions in paths.</summary>
public static class PathLinks
{
    /// <summary>
    /// Resolves links in each existing component of <paramref name="path"/> and returns the full physical path.
    /// On .NET Framework this returns the full path unchanged.
    /// </summary>
    public static string ResolvePhysicalPath(string path)
    {
#if NET8_0_OR_GREATER
        var fullPath = Path.GetFullPath(path);
        var pathRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(pathRoot))
            return fullPath;

        var current = pathRoot;
        var components = fullPath[pathRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var component in components)
        {
            var candidate = Path.Combine(current, component);
            FileSystemInfo? info = Directory.Exists(candidate)
                ? new DirectoryInfo(candidate)
                : File.Exists(candidate)
                    ? new FileInfo(candidate)
                    : null;
            if (info?.LinkTarget is not null)
            {
                var resolvedTarget = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                current = string.IsNullOrWhiteSpace(resolvedTarget)
                    ? candidate
                    : ResolvePhysicalPath(resolvedTarget);
            }
            else
                current = candidate;
        }

        return Path.GetFullPath(current);
#else
        return Path.GetFullPath(path);
#endif
    }

    /// <summary>
    /// Returns true when <paramref name="path"/> or any directory between it and <paramref name="root"/> is a
    /// reparse point, cannot be inspected, or lies outside <paramref name="root"/>.
    /// </summary>
    internal static bool HasReparsePointBelowRoot(string path, string root)
        => HasReparsePointBelowRoot(
            path,
            root,
            new Dictionary<string, bool>(
                RuntimePlatform.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));

    /// <summary>Same as <see cref="HasReparsePointBelowRoot(string, string)"/>, sharing results through <paramref name="cache"/>.</summary>
    internal static bool HasReparsePointBelowRoot(
        string path,
        string root,
        Dictionary<string, bool> cache)
    {
        string current = Path.GetFullPath(path);
        string boundary = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = RuntimePlatform.IsWindows
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var traversed = new List<string>();

        while (!string.Equals(
                   current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                   boundary,
                   comparison))
        {
            if (cache.TryGetValue(current, out bool cached))
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = cached;
                return cached;
            }

            traversed.Add(current);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    foreach (string traversedPath in traversed)
                        cache[traversedPath] = true;
                    return true;
                }
            }
            catch
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = true;
                return true;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, comparison))
            {
                foreach (string traversedPath in traversed)
                    cache[traversedPath] = true;
                return true;
            }
            current = parent;
        }

        foreach (string traversedPath in traversed)
            cache[traversedPath] = false;
        return false;
    }
}
