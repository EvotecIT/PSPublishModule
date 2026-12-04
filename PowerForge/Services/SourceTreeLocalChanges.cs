using System.Security.Cryptography;
using System.Text;

namespace PowerForge;

/// <summary>
/// Local (uncommitted or untracked) changes in a Git checkout, captured when a build or release starts.
/// </summary>
/// <remarks>
/// Local changes present at startup are reported as a warning and recorded in the
/// run's evidence. The captured content lets later checks tell changes that were already present
/// apart from changes made while the run was in progress.
/// </remarks>
internal sealed class SourceTreeLocalChanges
{
    internal const int ReportedPathLimit = 20;

    private const string MissingFingerprint = "missing";
    private const string DirectoryFingerprint = "directory";

    private readonly Dictionary<string, string> _fingerprints;
    private readonly HashSet<string>? _untrackedPaths;

    private SourceTreeLocalChanges(string gitRoot, Dictionary<string, string> fingerprints, HashSet<string>? untrackedPaths)
    {
        GitRoot = gitRoot;
        _fingerprints = fingerprints;
        _untrackedPaths = untrackedPaths;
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
    /// <param name="untrackedPaths">Paths reported only as untracked in the same Git snapshot.</param>
    internal static SourceTreeLocalChanges Capture(
        string gitRoot,
        IEnumerable<string>? relativePaths,
        HashSet<string>? untrackedPaths = null)
    {
        string root = Path.GetFullPath(gitRoot);
        var fingerprints = new Dictionary<string, string>(PathComparer);
        foreach (string path in (relativePaths ?? Array.Empty<string>()).Select(NormalizeGitPath))
        {
            if (path.Length == 0 || fingerprints.ContainsKey(path))
                continue;
            string fullPath = Path.GetFullPath(Path.Combine(root, path));
            fingerprints[path] = Fingerprint(fullPath);
        }
        return new SourceTreeLocalChanges(root, fingerprints, untrackedPaths);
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
                new[] { "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none" },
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
        var untrackedPaths = new HashSet<string>(PathComparer);
        string[] changed = ParseStatusPaths(status.StdOut, untrackedPaths)
            .Where(relative => !excluded.Contains(Path.GetFullPath(Path.Combine(root, relative))))
            .ToArray();
        return Capture(root, changed, untrackedPaths);
    }

    internal SourceTreeLocalChanges WithoutReplacedUntrackedFiles(IEnumerable<string> outputFiles)
    {
        if (_untrackedPaths is not { Count: > 0 })
            return this;

        var outputs = new HashSet<string>(outputFiles, PathComparer);
        var fingerprints = new Dictionary<string, string>(_fingerprints, PathComparer);
        foreach (string path in _untrackedPaths)
        {
            if (outputs.Contains(Path.GetFullPath(Path.Combine(GitRoot, path))))
                fingerprints.Remove(path);
        }
        return new SourceTreeLocalChanges(GitRoot, fingerprints, _untrackedPaths);
    }

    /// <summary>
    /// Returns the current changed paths that were not changed when this snapshot was captured,
    /// or whose content differs from the captured content.
    /// </summary>
    internal string[] FindChangedSince(IEnumerable<string>? currentRelativePaths, IEnumerable<string>? verifiedOutputPaths = null)
    {
        var changed = new List<string>();
        var verifiedOutputs = new HashSet<string>((verifiedOutputPaths ?? Array.Empty<string>()).Select(Path.GetFullPath), PathComparer);
        foreach (string path in _fingerprints.Keys.Union((currentRelativePaths ?? Array.Empty<string>()).Select(NormalizeGitPath), PathComparer))
        {
            if (path.Length == 0)
                continue;
            string fullPath = Path.GetFullPath(Path.Combine(GitRoot, path));
            if (verifiedOutputs.Contains(fullPath))
                continue;
            if (!_fingerprints.TryGetValue(path, out string? captured))
            {
                changed.Add(path);
                continue;
            }
            if (!string.Equals(captured, Fingerprint(fullPath), StringComparison.Ordinal))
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

    internal static string[] ParseStatusPaths(string? status, HashSet<string>? untrackedPaths = null)
    {
        if (string.IsNullOrEmpty(status))
            return Array.Empty<string>();
        var paths = new List<string>();
        var trackedPaths = untrackedPaths is null ? null : new HashSet<string>(PathComparer);
        string[] records = status!.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < records.Length; index++)
        {
            string record = records[index];
            if (record.Length < 4)
                continue;
            string code = record.Substring(0, 2);
            string path = NormalizeGitPath(record.Substring(3));
            paths.Add(path);
            if (code == "??")
                untrackedPaths?.Add(path);
            else
                trackedPaths?.Add(path);
            if (code.IndexOf('R') >= 0 || code.IndexOf('C') >= 0)
            {
                if (++index < records.Length)
                {
                    string original = NormalizeGitPath(records[index]);
                    paths.Add(original);
                    trackedPaths?.Add(original);
                }
            }
        }
        if (trackedPaths is not null)
            untrackedPaths!.ExceptWith(trackedPaths);
        return paths.Where(static path => path.Length > 0).Distinct(PathComparer).ToArray();
    }

    internal static string NormalizeGitPath(string path)
        => DotNetPublishPipelineRunner.IsWindows() ? path.Replace('\\', '/') : path;

    private static string Fingerprint(string fullPath)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Unable to fingerprint linked release source path '{fullPath}'.");
            if ((attributes & FileAttributes.Directory) != 0)
                return FingerprintDirectory(fullPath);
            using Stream stream = File.OpenRead(fullPath);
            using SHA256 sha256 = SHA256.Create();
            string hash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty);
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
                return $"{File.GetUnixFileMode(fullPath)}:{hash}";
#endif
            return hash;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return MissingFingerprint;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Unable to fingerprint release source path '{fullPath}'.", exception);
        }
    }

    private static string FingerprintDirectory(string path)
    {
        path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string metadata = Path.Combine(path, ".git");
        if (!File.Exists(metadata) && !Directory.Exists(metadata))
            return DirectoryFingerprint;
        ProcessRunResult head = GitClient.CreateTrustedSystemClient().RunRawAsync(
            path, new[] { "rev-parse", "HEAD" }, TimeSpan.FromMinutes(2), CancellationToken.None)
            .GetAwaiter().GetResult();
        SourceTreeLocalChanges? snapshot = TryCaptureCheckout(path);
        if (!head.Succeeded || snapshot is null || !PathComparer.Equals(path, snapshot.GitRoot))
            throw new InvalidOperationException($"Unable to verify the nested Git checkout '{path}'.");

        var fingerprint = new StringBuilder(head.StdOut.Trim());
        foreach (string changed in snapshot.Paths)
        {
            string content = snapshot._fingerprints[changed];
            fingerprint.Append('|').Append(changed.Length).Append(':').Append(changed)
                .Append(':').Append(content.Length).Append(':').Append(content);
        }
        using SHA256 sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(fingerprint.ToString()))).Replace("-", string.Empty);
    }
}
