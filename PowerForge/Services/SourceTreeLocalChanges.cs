using System.Security.Cryptography;

namespace PowerForge;

/// <summary>
/// Local (uncommitted or untracked) changes in a Git checkout, captured when a build or release starts.
/// </summary>
/// <remarks>
/// Local changes never block a build or release. They are reported as a warning and recorded in the
/// run's evidence. The captured content lets later checks tell changes that were already present
/// apart from changes made while the run was in progress.
/// </remarks>
internal sealed class SourceTreeLocalChanges
{
    internal const int ReportedPathLimit = 20;

    private const string MissingFingerprint = "missing";
    private const string DirectoryFingerprint = "directory";
    private const string VolatileFingerprint = "volatile";

    private readonly Dictionary<string, string> _fingerprints;

    private SourceTreeLocalChanges(string gitRoot, Dictionary<string, string> fingerprints)
    {
        GitRoot = gitRoot;
        _fingerprints = fingerprints;
        Paths = fingerprints.Keys.OrderBy(static path => path, PathComparer).ToArray();
    }

    internal static StringComparer PathComparer { get; } = DotNetPublishPipelineRunner.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    /// <summary>Git top-level directory the paths are relative to.</summary>
    internal string GitRoot { get; }

    /// <summary>Changed paths relative to <see cref="GitRoot"/>, using forward slashes.</summary>
    internal string[] Paths { get; }

    internal bool IsEmpty => Paths.Length == 0;

    /// <summary>
    /// Records the content of each changed path so later checks can detect edits made during the run.
    /// </summary>
    /// <param name="gitRoot">Git top-level directory.</param>
    /// <param name="relativePaths">Changed paths relative to <paramref name="gitRoot"/>.</param>
    /// <param name="volatileFullPaths">Paths the run itself is expected to rewrite; only their presence is compared.</param>
    internal static SourceTreeLocalChanges Capture(
        string gitRoot,
        IEnumerable<string>? relativePaths,
        IEnumerable<string>? volatileFullPaths = null)
    {
        string root = Path.GetFullPath(gitRoot);
        var volatilePaths = new HashSet<string>(
            (volatileFullPaths ?? Array.Empty<string>())
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath),
            PathComparer);
        var fingerprints = new Dictionary<string, string>(PathComparer);
        foreach (string path in (relativePaths ?? Array.Empty<string>()).Select(Normalize))
        {
            if (path.Length == 0 || fingerprints.ContainsKey(path))
                continue;
            string fullPath = Path.GetFullPath(Path.Combine(root, path));
            fingerprints[path] = volatilePaths.Contains(fullPath) ? VolatileFingerprint : Fingerprint(fullPath);
        }
        return new SourceTreeLocalChanges(root, fingerprints);
    }

    /// <summary>
    /// Reads every tracked change and untracked file in the checkout that contains <paramref name="path"/>.
    /// Returns <see langword="null"/> when the location is not a Git checkout or Git cannot report its state.
    /// </summary>
    internal static SourceTreeLocalChanges? TryCaptureCheckout(
        string path,
        IEnumerable<string>? excludedFullPaths = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return null;
        GitClient git = GitClient.CreateTrustedSystemClient();
        GitCommandResult topLevel = git.ShowTopLevelAsync(Path.GetFullPath(path), cancellationToken)
            .GetAwaiter()
            .GetResult();
        if (!topLevel.Succeeded || string.IsNullOrWhiteSpace(topLevel.StdOut))
            return null;
        string root = Path.GetFullPath(topLevel.StdOut.Trim());
        ProcessRunResult status = git.RunRawAsync(
                root,
                new[] { "status", "--porcelain=v1", "-z", "--untracked-files=all" },
                TimeSpan.FromMinutes(2),
                cancellationToken)
            .GetAwaiter()
            .GetResult();
        if (!status.Succeeded)
            return null;
        var excluded = new HashSet<string>(
            (excludedFullPaths ?? Array.Empty<string>())
                .Where(static excludedPath => !string.IsNullOrWhiteSpace(excludedPath))
                .Select(Path.GetFullPath),
            PathComparer);
        string[] changed = ParseStatusPaths(status.StdOut)
            .Where(relative => !excluded.Contains(Path.GetFullPath(Path.Combine(root, relative))))
            .ToArray();
        return Capture(root, changed);
    }

    /// <summary>
    /// Returns the current changed paths that were not changed when this snapshot was captured,
    /// or whose content differs from the captured content.
    /// </summary>
    internal string[] FindChangedSince(IEnumerable<string>? currentRelativePaths)
    {
        var changed = new List<string>();
        foreach (string path in (currentRelativePaths ?? Array.Empty<string>()).Select(Normalize).Distinct(PathComparer))
        {
            if (path.Length == 0)
                continue;
            if (!_fingerprints.TryGetValue(path, out string? captured))
            {
                changed.Add(path);
                continue;
            }
            if (captured == VolatileFingerprint)
                continue;
            if (!string.Equals(captured, Fingerprint(Path.GetFullPath(Path.Combine(GitRoot, path))), StringComparison.Ordinal))
                changed.Add(path);
        }
        return changed.OrderBy(static path => path, PathComparer).ToArray();
    }

    /// <summary>Formats a bounded, human-readable list of paths.</summary>
    internal static string Describe(IReadOnlyCollection<string> paths)
    {
        if (paths is null || paths.Count == 0)
            return "none reported";
        string listed = string.Join(", ", paths.Take(ReportedPathLimit));
        return paths.Count > ReportedPathLimit
            ? $"{listed} (+{paths.Count - ReportedPathLimit} more)"
            : listed;
    }

    /// <summary>Formats the warning shown when a run starts from a checkout with local changes.</summary>
    internal static string FormatWarning(string subject, IReadOnlyCollection<string> paths)
        => $"{subject} has {paths.Count} uncommitted or untracked change(s); the run continues and records " +
           $"that its source was not clean. Changed paths: {Describe(paths)}.";

    internal static string[] ParseStatusPaths(string? status)
    {
        if (string.IsNullOrEmpty(status))
            return Array.Empty<string>();
        var paths = new List<string>();
        string[] records = status!.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < records.Length; index++)
        {
            string record = records[index];
            if (record.Length < 4)
                continue;
            string code = record.Substring(0, 2);
            paths.Add(Normalize(record.Substring(3)));
            if (code.IndexOf('R') >= 0 || code.IndexOf('C') >= 0)
            {
                if (++index < records.Length)
                    paths.Add(Normalize(records[index]));
            }
        }
        return paths.Where(static path => path.Length > 0).Distinct(PathComparer).ToArray();
    }

    private static string Normalize(string path)
        => (path ?? string.Empty).Replace('\\', '/').Trim().TrimStart('/');

    private static string Fingerprint(string fullPath)
    {
        try
        {
            if (Directory.Exists(fullPath))
                return DirectoryFingerprint;
            if (!File.Exists(fullPath))
                return MissingFingerprint;
            using Stream stream = File.OpenRead(fullPath);
            using SHA256 sha256 = SHA256.Create();
            return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty);
        }
        catch (IOException)
        {
            return "unreadable";
        }
        catch (UnauthorizedAccessException)
        {
            return "unreadable";
        }
    }
}
