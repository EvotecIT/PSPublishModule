namespace PowerForge;

internal sealed partial class EmbeddedModuleDependencyService
{
    private const string RefreshWorkspaceName = ".powerforge-embedded-refresh";
    private const string RefreshLockName = RefreshWorkspaceName + ".lock";

    internal sealed class RecoveryRequiredException : InvalidOperationException
    {
        internal RecoveryRequiredException(string path, Exception error)
            : base($"Embedded dependency refresh and rollback failed. Recovery files are in '{path}'.", error)
        {
        }
    }

    internal static void ValidateStagedRefreshComplete(string moduleRoot, DeliveryOptionsConfiguration? delivery)
    {
        string root = Path.GetFullPath(moduleRoot);
        EnsureEmbeddedRefreshWorkspaceAvailable(Path.Combine(root, "Internals", "Modules"));
        string configured = ArtefactLayoutPathResolver.NormalizeDeliveryInternalsPath(delivery?.InternalsPath);
        if (configured == "Internals" || Path.IsPathRooted(configured))
            return;

        string internals = Path.GetFullPath(Path.Combine(root, configured));
        if (PathContainment.IsWithin(root, internals, PathRootMatch.ExcludeRoot))
            EnsureEmbeddedRefreshWorkspaceAvailable(Path.Combine(internals, "Modules"));
    }

    private static void EnsureEmbeddedRefreshWorkspaceAvailable(string modulesRoot, bool ownsLock = false)
    {
        string path = Path.Combine(modulesRoot, RefreshWorkspaceName);
        string lockPath = Path.Combine(modulesRoot, RefreshLockName);
        if (Directory.Exists(path) || File.Exists(path) ||
            (!ownsLock && (File.Exists(lockPath) || Directory.Exists(lockPath))))
            throw new InvalidOperationException(
                $"Embedded dependency refresh workspace '{path}' still exists. Finish or recover that refresh before reusing this staging directory.");
    }

    private static void ValidateEmbeddedPayloadCopyDestination(string destination, string source, string moduleName)
    {
        // The metadata provider can return an alias of the source directory.
        string identity = ExistingFilePathIdentityResolver.ResolveDirectoryStatus(source).Identity;
        for (string? ancestor = destination; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            if (Directory.Exists(ancestor) &&
                ExistingFilePathIdentityResolver.ResolveDirectoryStatus(ancestor).Identity == identity)
                throw new InvalidOperationException(
                    $"Embedded dependency '{moduleName}' destination '{destination}' must not be inside the source module path '{source}'.");
        }
    }

    private static HashSet<string> ReadEmbeddedPayloadPaths(string manifestPath, string modulesRoot)
    {
        var paths = new HashSet<string>(FileSystemPathSafety.ExistingPathComparer);
        if (!File.Exists(manifestPath))
            return paths;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ValidateDependencyEntries(ReadManifest(manifestPath)))
        {
            string expected = ResolveEmbeddedPayloadRelativePath(entry.Name, entry.Version);
            if (!string.Equals(FromPortableRelativePath(entry.RelativePath), expected, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Embedded dependency manifest '{manifestPath}' has an unexpected path '{entry.RelativePath}' for '{entry.Name}'. Its existing payload cannot be replaced safely.");
            string path = Path.Combine(modulesRoot, expected);
            FileSystemPathSafety.RejectReparsePoints(path, modulesRoot, "Previously embedded dependency");
            if (!names.Add(entry.Name) || !paths.Add(path))
                throw new InvalidOperationException(
                    $"Embedded dependency manifest '{manifestPath}' lists overlapping payload ownership for '{entry.Name}'.");
        }
        return paths;
    }

    private static string ResolveEmbeddedPayloadRelativePath(string moduleName, string? version)
    {
        if (string.Equals(moduleName, RefreshWorkspaceName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(moduleName, RefreshLockName, StringComparison.OrdinalIgnoreCase) ||
            !ArtefactLayoutPathResolver.IsPortableFileName(moduleName) ||
            (!string.IsNullOrWhiteSpace(version) && !ArtefactLayoutPathResolver.IsPortableFileName(version!)))
            throw new InvalidOperationException(
                $"Embedded dependency '{moduleName}' version '{version}' must resolve to a module name and an optional version directory.");
        return string.IsNullOrWhiteSpace(version) ? moduleName : Path.Combine(moduleName, version!);
    }

    private static bool IsEmbeddedPayloadDestinationAvailable(string destination, HashSet<string> ownedPaths)
    {
        string parent = Path.GetDirectoryName(destination)!;
        if (Directory.Exists(parent) && ownedPaths.Contains(parent))
            return true;
        if (File.Exists(destination) || File.Exists(parent))
            return false;
        if (!Directory.Exists(destination) || ownedPaths.Contains(destination))
            return true;
        // An unversioned payload can replace its old version folders if cleanup leaves no authored content.
        var children = Directory.EnumerateFileSystemEntries(destination).ToArray();
        return children.Length > 0 && children.All(child => Directory.Exists(child) && ownedPaths.Contains(child));
    }

    private void ReplaceEmbeddedPayload(
        string modulesRoot, string manifestPath,
        EmbeddedModuleDependencyManifest manifest, IReadOnlyList<(string Name, string Source, string Destination)> copies)
    {
        // Keep the transaction on the same filesystem as its payload for directory moves.
        string transaction = Path.Combine(modulesRoot, RefreshWorkspaceName);
        foreach (var copy in copies)
            ValidateEmbeddedPayloadCopyDestination(transaction, copy.Source, copy.Name);
        FileSystemPathSafety.RejectReparsePoints(transaction, modulesRoot, "Embedded dependency refresh workspace");
        Directory.CreateDirectory(modulesRoot);
        string lockPath = Path.Combine(modulesRoot, RefreshLockName);
        var claim = File.Open(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            EnsureEmbeddedRefreshWorkspaceAvailable(modulesRoot, ownsLock: true);
            Directory.CreateDirectory(transaction);
            CommitEmbeddedPayloadRefresh(modulesRoot, transaction, manifestPath, manifest, copies);
        }
        finally
        {
            claim.Dispose();
            try
            {
                File.Delete(lockPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _logger.Warn($"Could not remove embedded dependency refresh lock '{lockPath}'. {error.Message}");
            }
        }
        PruneEmptyEmbeddedDirectory(modulesRoot);
    }

    private void CommitEmbeddedPayloadRefresh(
        string modulesRoot, string transaction, string manifestPath, EmbeddedModuleDependencyManifest manifest,
        IReadOnlyList<(string Name, string Source, string Destination)> copies)
    {
        string pendingManifest = Path.Combine(transaction, "next.json");
        string backupManifest = Path.Combine(transaction, "previous.json");
        var previous = new List<(string Original, string Backup)>();
        var activated = new List<(string Source, string Destination)>();
        var createdParents = new List<string>();
        bool retainTransaction = false;
        bool committed = false;
        var oldModuleParents = Array.Empty<string>();
        try
        {
            // Read ownership only after claiming the workspace. A previous refresh may
            // have committed a different manifest while installed modules were resolved.
            var ownedPaths = ReadEmbeddedPayloadPaths(manifestPath, modulesRoot);
            foreach (var copy in copies)
            {
                if (!IsEmbeddedPayloadDestinationAvailable(copy.Destination, ownedPaths))
                    throw new InvalidOperationException(
                        $"Embedded dependency '{copy.Name}' would overwrite untracked delivery content at '{copy.Destination}'. Move that content or change the embedded dependency configuration.");
            }
            oldModuleParents = ownedPaths.Select(path => Path.GetDirectoryName(path)!)
                .Where(parent => !string.Equals(parent, modulesRoot, StringComparison.Ordinal))
                .Distinct(FileSystemPathSafety.ExistingPathComparer).ToArray();
            var prepared = new List<(string Source, string Destination)>();
            foreach (var copy in copies)
            {
                string path = Path.Combine(transaction, $"next-{prepared.Count}");
                CopyDirectory(copy.Source, path, overwrite: false, excludeBuildHostMetadata: true);
                prepared.Add((path, copy.Destination));
            }
            if (copies.Count > 0)
                WriteManifest(pendingManifest, manifest);

            // Versionless replacements take over the entire old module directory. Move it
            // as one unit so a rollback can restore its metadata along with its payload.
            var wrappers = new HashSet<string>(
                prepared.Select(item => item.Destination).Where(path =>
                    string.Equals(Path.GetDirectoryName(path), modulesRoot, StringComparison.Ordinal) &&
                    Directory.Exists(path)), FileSystemPathSafety.ExistingPathComparer);
            var previousPaths = ownedPaths.Where(path => !wrappers.Contains(Path.GetDirectoryName(path)!))
                .Concat(wrappers).Distinct(FileSystemPathSafety.ExistingPathComparer).Where(Directory.Exists).ToArray();
            foreach (string path in previousPaths)
            {
                string backup = Path.Combine(transaction, $"previous-{previous.Count}");
                Directory.Move(path, backup);
                previous.Add((path, backup));
            }
            foreach (var item in prepared)
            {
                string parent = Path.GetDirectoryName(item.Destination)!;
                if (!Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                    createdParents.Add(parent);
                }
                Directory.Move(item.Source, item.Destination);
                activated.Add(item);
            }

            if (copies.Count == 0)
            {
                if (File.Exists(manifestPath))
                    File.Move(manifestPath, backupManifest);
            }
            else if (File.Exists(manifestPath))
                File.Replace(pendingManifest, manifestPath, backupManifest, ignoreMetadataErrors: true);
            else
                File.Move(pendingManifest, manifestPath);
            committed = true;
        }
        catch (Exception refreshError)
        {
            try
            {
                for (int index = activated.Count - 1; index >= 0; index--)
                {
                    var item = activated[index];
                    Directory.Move(item.Destination, item.Source);
                }
                foreach (string directory in createdParents)
                    RemoveEmptyEmbeddedDirectory(directory);
                foreach (var item in previous)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Original)!);
                    Directory.Move(item.Backup, item.Original);
                }
                if (File.Exists(backupManifest))
                {
                    if (File.Exists(manifestPath))
                        File.Replace(backupManifest, manifestPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    else
                        File.Move(backupManifest, manifestPath);
                }
            }
            catch (Exception rollbackError)
            {
                retainTransaction = true;
                throw new RecoveryRequiredException(transaction, new AggregateException(refreshError, rollbackError));
            }
            throw;
        }
        finally
        {
            if (!retainTransaction && Directory.Exists(transaction))
            {
                try
                {
                    if (Path.DirectorySeparatorChar == '\\')
                        ClearEmbeddedRefreshReadOnlyFiles(transaction);
                    Directory.Delete(transaction, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (committed)
                        throw new InvalidOperationException(
                            $"Embedded dependency refresh completed but recovery workspace '{transaction}' could not be removed. Remove it before packaging or reusing this staging directory.", error);
                    _logger.Warn($"Could not remove embedded dependency scratch directory '{transaction}'. {error.Message}");
                }
            }
        }
        foreach (string directory in oldModuleParents)
            PruneEmptyEmbeddedDirectory(directory);
    }

    private void PruneEmptyEmbeddedDirectory(string directory)
    {
        try
        {
            RemoveEmptyEmbeddedDirectory(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.Warn($"Could not remove empty embedded dependency directory '{directory}'. {error.Message}");
        }
    }

    private static void ClearEmbeddedRefreshReadOnlyFiles(string directory)
    {
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;
            if (entry is DirectoryInfo child)
                ClearEmbeddedRefreshReadOnlyFiles(child.FullName);
            else
                TryClearReadOnlyAttribute(entry.FullName);
        }
    }

    private static void RemoveEmptyEmbeddedDirectory(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }
}
