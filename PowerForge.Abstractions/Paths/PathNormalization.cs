namespace PowerForge;

/// <summary>Normalizes path text without touching the file system.</summary>
public static class PathNormalization
{
    /// <summary>
    /// Removes trailing directory separators but keeps a root such as <c>C:\</c>, <c>\\server\share\</c>
    /// or <c>/</c> intact.
    /// </summary>
    public static string TrimTrailingSeparators(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        var root = Path.GetPathRoot(path) ?? string.Empty;
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length < root.Length ? root : trimmed;
    }

    /// <summary>Appends the platform separator unless the path already ends with a separator. Empty input is returned unchanged.</summary>
    public static string EnsureTrailingSeparator(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        var last = path[path.Length - 1];
        return last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    /// <summary>Returns the full path without trailing separators, keeping roots intact.</summary>
    public static string GetFullDirectoryPath(string path)
        => TrimTrailingSeparators(Path.GetFullPath(path));

    /// <summary>Returns the full path ending with exactly one separator, for prefix checks.</summary>
    public static string GetFullDirectoryPrefix(string path)
        => EnsureTrailingSeparator(GetFullDirectoryPath(path));

    /// <summary>Replaces backslashes with forward slashes. Null becomes an empty string.</summary>
    public static string ToForwardSlashes(string? path)
        => (path ?? string.Empty).Replace('\\', '/');

    /// <summary>Replaces both separator characters with the platform separator.</summary>
    public static string ToPlatformSeparators(string path)
        => path
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

    /// <summary>Returns the relative path from <paramref name="relativeTo"/> to <paramref name="path"/>, including on .NET Framework.</summary>
    public static string GetRelativePath(string relativeTo, string path)
    {
#if NET472
        var basePath = Path.GetFullPath(relativeTo)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var baseUri = new Uri(basePath);
        var targetUri = new Uri(Path.GetFullPath(path));
        // Note: this URI-based fallback does not round-trip literal '%' path segments on .NET Framework.
        return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString())
            .Replace('/', Path.DirectorySeparatorChar);
#else
        return Path.GetRelativePath(relativeTo, path);
#endif
    }
}
