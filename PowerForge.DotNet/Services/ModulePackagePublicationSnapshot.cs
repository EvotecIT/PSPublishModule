namespace PowerForge;

internal sealed class ModulePackagePublicationSnapshot : IDisposable
{
    private readonly string _rootPath;
    private readonly Dictionary<string, string> _originalBySnapshot;
    private readonly Dictionary<string, string> _sha256BySnapshot;
    private bool _disposed;

    private ModulePackagePublicationSnapshot(
        string rootPath,
        DotNetRepositoryReleaseResult release,
        Dictionary<string, string> originalBySnapshot,
        Dictionary<string, string> sha256BySnapshot)
    {
        _rootPath = rootPath;
        Release = release;
        _originalBySnapshot = originalBySnapshot;
        _sha256BySnapshot = sha256BySnapshot;
    }

    internal DotNetRepositoryReleaseResult Release { get; }

    internal static ModulePackagePublicationSnapshot Create(DotNetRepositoryReleaseResult release, bool includeReleaseZips = false)
    {
        if (release is null)
            throw new ArgumentNullException(nameof(release));

        var rootPath = Path.Combine(
            Path.GetTempPath(),
            "PowerForge",
            "module-package-publication",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        var snapshotByOriginal = new Dictionary<string, string>(PathComparer);
        var snapshotDirectoryByOriginal = new Dictionary<string, string>(PathComparer);
        var originalBySnapshot = new Dictionary<string, string>(PathComparer);
        var sha256BySnapshot = new Dictionary<string, string>(PathComparer);
        try
        {
            string Snapshot(string path)
            {
                var originalPath = Path.GetFullPath(path);
                if (snapshotByOriginal.TryGetValue(originalPath, out var existing))
                    return existing;
                if (!File.Exists(originalPath))
                    throw new FileNotFoundException($"The package publication input was not found: {originalPath}", originalPath);

                var expectedSha256 = ComputeSha256(originalPath);
                var originalDirectory = Path.GetDirectoryName(originalPath)!;
                if (!snapshotDirectoryByOriginal.TryGetValue(originalDirectory, out var snapshotDirectory))
                {
                    snapshotDirectory = Path.Combine(rootPath, snapshotDirectoryByOriginal.Count.ToString("D4"));
                    snapshotDirectoryByOriginal[originalDirectory] = snapshotDirectory;
                }
                // NuGet discovers companion symbol archives next to their primary package.
                var snapshotPath = Path.Combine(snapshotDirectory, Path.GetFileName(originalPath));
                Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
                File.Copy(originalPath, snapshotPath, overwrite: false);
                var sourceSha256AfterCopy = ComputeSha256(originalPath);
                var snapshotSha256 = ComputeSha256(snapshotPath);
                if (!string.Equals(expectedSha256, sourceSha256AfterCopy, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(expectedSha256, snapshotSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"The staged package changed while its private publication snapshot was created: '{originalPath}'.");
                }

                File.SetAttributes(snapshotPath, File.GetAttributes(snapshotPath) | FileAttributes.ReadOnly);
                snapshotByOriginal[originalPath] = snapshotPath;
                originalBySnapshot[snapshotPath] = originalPath;
                sha256BySnapshot[snapshotPath] = snapshotSha256;
                return snapshotPath;
            }

            foreach (var project in release.Projects)
            {
                project.Packages = project.Packages.Select(Snapshot).ToList();
                project.SymbolPackages = project.SymbolPackages.Select(Snapshot).ToList();
                if (includeReleaseZips && !string.IsNullOrWhiteSpace(project.ReleaseZipPath))
                    project.ReleaseZipPath = Snapshot(project.ReleaseZipPath!);
            }

            return new ModulePackagePublicationSnapshot(
                rootPath,
                release,
                originalBySnapshot,
                sha256BySnapshot);
        }
        catch
        {
            DeleteSnapshot(rootPath);
            throw;
        }
    }

    internal void ValidateUnchanged() => ValidateUnchanged(null, default);

    internal void ValidateUnchanged(PublicationIntegrityReads? reads, CancellationToken token)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(ModulePackagePublicationSnapshot));

        token.ThrowIfCancellationRequested();
        var read = reads?.BeginPass(token);
        foreach (var entry in _sha256BySnapshot)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(entry.Key) ||
                !string.Equals(read?.Invoke(entry.Key) ?? ComputeSha256(entry.Key), entry.Value, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The private package publication snapshot changed before publication completed: '{entry.Key}'.");
            }
        }
    }

    internal string[] ResolveOriginalPaths(IEnumerable<string> paths)
        => paths.Select(path =>
        {
            var fullPath = Path.GetFullPath(path);
            return _originalBySnapshot.TryGetValue(fullPath, out var originalPath)
                ? originalPath
                : fullPath;
        }).ToArray();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DeleteSnapshot(_rootPath);
    }

    private static void DeleteSnapshot(string rootPath)
    {
        if (!Directory.Exists(rootPath))
            return;

        foreach (var path in Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(path, FileAttributes.Normal); }
            catch { }
        }
        try { Directory.Delete(rootPath, recursive: true); }
        catch { }
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        return string.Concat(sha256.ComputeHash(stream).Select(static value => value.ToString("x2")));
    }

    private static StringComparer PathComparer => Path.DirectorySeparatorChar == '\\'
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}
