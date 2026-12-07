namespace PowerForge;

/// <summary>States whether a path equal to the root counts as inside it.</summary>
public enum PathRootMatch
{
    /// <summary>The root itself is inside.</summary>
    IncludeRoot,

    /// <summary>Only paths below the root are inside. Use this where acting on the root itself would be unsafe, such as deletes.</summary>
    ExcludeRoot,
}

/// <summary>
/// Lexical checks that a path stays inside a root. Both sides are made absolute, trailing
/// separators are ignored and a separator boundary is required, so <c>C:\site-old</c> is not
/// inside <c>C:\site</c>. Links are not resolved; see <see cref="PathLinks"/>.
/// </summary>
public static class PathContainment
{
    /// <summary>Returns true when <paramref name="path"/> is inside <paramref name="root"/>.</summary>
    /// <param name="root">The containing directory.</param>
    /// <param name="path">The candidate path.</param>
    /// <param name="rootMatch">Whether the root itself counts as inside.</param>
    /// <param name="comparison">The comparison to use. Defaults to <see cref="PathComparison.Platform"/>.</param>
    public static bool IsWithin(
        string root,
        string path,
        PathRootMatch rootMatch = PathRootMatch.IncludeRoot,
        StringComparison? comparison = null)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path))
            return false;

        var fullRoot = PathNormalization.GetFullDirectoryPath(root);
        var fullPath = PathNormalization.GetFullDirectoryPath(path);
        var compare = comparison ?? PathComparison.Platform;

        if (string.Equals(fullRoot, fullPath, compare))
            return rootMatch == PathRootMatch.IncludeRoot;

        return fullPath.StartsWith(PathNormalization.EnsureTrailingSeparator(fullRoot), compare);
    }

    /// <summary>Returns true when <paramref name="path"/> is inside any of <paramref name="roots"/>.</summary>
    public static bool IsWithinAny(
        IEnumerable<string> roots,
        string path,
        PathRootMatch rootMatch = PathRootMatch.IncludeRoot,
        StringComparison? comparison = null)
    {
        if (roots is null)
            throw new ArgumentNullException(nameof(roots));

        foreach (var root in roots)
        {
            if (IsWithin(root, path, rootMatch, comparison))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the full path of <paramref name="path"/>, or throws <see cref="InvalidOperationException"/>
    /// with <paramref name="message"/> when it is outside <paramref name="root"/>.
    /// </summary>
    public static string EnsureWithin(
        string root,
        string path,
        string message,
        PathRootMatch rootMatch = PathRootMatch.IncludeRoot,
        StringComparison? comparison = null)
    {
        if (!IsWithin(root, path, rootMatch, comparison))
            throw new InvalidOperationException(message);

        return Path.GetFullPath(path);
    }

    /// <summary>
    /// Combines <paramref name="root"/> with a relative path and returns the full path, or throws
    /// <see cref="InvalidOperationException"/> with <paramref name="message"/> when the relative path is rooted
    /// (including Windows-style roots on any platform) or escapes the root.
    /// </summary>
    public static string ResolveRelativeWithin(
        string root,
        string relativePath,
        string message,
        PathRootMatch rootMatch = PathRootMatch.ExcludeRoot,
        StringComparison? comparison = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || IsRootedOnAnyPlatform(relativePath))
            throw new InvalidOperationException(message);

        return EnsureWithin(root, Path.Combine(root, relativePath), message, rootMatch, comparison);
    }

    /// <summary>
    /// Returns true when a relative path is rooted or has a <c>..</c> segment. Names that only start
    /// with dots, such as <c>..cache</c>, are not escapes.
    /// </summary>
    public static bool IsRelativeEscape(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
            return false;

        if (IsRootedOnAnyPlatform(relativePath))
            return true;

        foreach (var segment in relativePath.Split('/', '\\'))
        {
            if (segment == "..")
                return true;
        }

        return false;
    }

    private static bool IsRootedOnAnyPlatform(string path)
    {
        if (Path.IsPathRooted(path))
            return true;

        if (path[0] == '/' || path[0] == '\\')
            return true;

        return path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0]);
    }
}
