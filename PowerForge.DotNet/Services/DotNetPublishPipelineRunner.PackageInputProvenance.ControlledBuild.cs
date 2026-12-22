using System.IO.Compression;
using System.Xml.Linq;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private sealed partial class VerifiedPackageInputCatalog
    {
        /// <summary>Returns locked identities and hashes admitted through explicit package trust or SDK evidence.</summary>
        internal IEnumerable<KeyValuePair<string, string>> ReadControlledTrustedPackageIdentities(IReadOnlyCollection<string> trustedBuildPackages)
            => _archivePathsByPackageKey.Where(package =>
                    trustedBuildPackages.Contains(package.Key.Split('|')[0], StringComparer.OrdinalIgnoreCase) ||
                    _sdkManagedArchivePaths.Contains(Path.GetFullPath(package.Value)))
                .Select(package => new KeyValuePair<string, string>(package.Key, _lockedPackageHashes[package.Key]));

        private static bool TryPrimeLockedPackageArchives(
            IEnumerable<string> packageRoots,
            IReadOnlyDictionary<string, string> lockedPackageHashes,
            VerifiedPackageArchiveCache archives,
            out Dictionary<string, string> archivePathsByPackageKey)
            => TryPrimeLockedPackageArchivesDetailed(
                packageRoots,
                lockedPackageHashes,
                archives,
                out archivePathsByPackageKey,
                out _);

        private static bool TryPrimeLockedPackageArchivesDetailed(
            IEnumerable<string> packageRoots,
            IReadOnlyDictionary<string, string> lockedPackageHashes,
            VerifiedPackageArchiveCache archives,
            out Dictionary<string, string> archivePathsByPackageKey,
            out string? failureReason)
        {
            archivePathsByPackageKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            failureReason = null;
            try
            {
                foreach (KeyValuePair<string, string> package in lockedPackageHashes)
                {
                    if (string.IsNullOrWhiteSpace(package.Value))
                    {
                        failureReason = $"package '{package.Key}' has no committed content hash";
                        return false;
                    }
                    int separator = package.Key.LastIndexOf('|');
                    if (separator <= 0 || separator == package.Key.Length - 1)
                    {
                        failureReason = "a committed package key is malformed";
                        return false;
                    }
                    string packageId = package.Key.Substring(0, separator);
                    string packageVersion = package.Key.Substring(separator + 1);
                    string expectedName = packageId + "." + packageVersion + ".nupkg";
                    string[] candidates = packageRoots
                        .Select(root => Path.Combine(
                            root,
                            packageId.ToLowerInvariant(),
                            packageVersion.ToLowerInvariant()))
                        .Where(Directory.Exists)
                        .SelectMany(directory => Directory.EnumerateFiles(
                            directory,
                            "*.nupkg",
                            SearchOption.TopDirectoryOnly))
                        .Where(candidate => Path.GetFileName(candidate).Equals(
                            expectedName,
                            StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (candidates.Length == 0)
                    {
                        failureReason = $"package archive '{packageId} {packageVersion}' was not found in the evaluated package roots";
                        return false;
                    }
                    string? archivePath = candidates
                        .FirstOrDefault(candidate =>
                            archives.TryGetOrOpen(candidate, package.Value) is not null);
                    if (string.IsNullOrWhiteSpace(archivePath))
                    {
                        failureReason = $"package archive '{packageId} {packageVersion}' did not match its committed content hash";
                        return false;
                    }
                    archivePathsByPackageKey.Add(package.Key, Path.GetFullPath(archivePath!));
                }
                return true;
            }
            catch (Exception exception)
            {
                archivePathsByPackageKey.Clear();
                failureReason = $"{exception.GetType().Name} while verifying committed package archives";
                return false;
            }
        }

        internal bool TrySetControlledBuildInputs(IEnumerable<string> evaluatedInputs, out string? failureReason)
        {
            _controlledBuildInputsByArchive.Clear();
            failureReason = null;
            try
            {
                foreach (string input in evaluatedInputs)
                {
                    string fullInput = Path.GetFullPath(input);
                    foreach (string root in _packageRoots)
                    {
                        if (!IsSameOrBelowBuildInputPath(fullInput, root))
                            continue;
                        if (!TryVerifyBelowRoot(fullInput, root))
                        {
                            failureReason = DescribePackageInputVerificationFailure(fullInput, root);
                            return false;
                        }

                        string relative = PathNormalization.GetRelativePath(root, fullInput)
                            .Replace('\\', '/')
                            .Trim('/');
                        string[] segments = relative.Split(
                            new[] { '/' },
                            StringSplitOptions.RemoveEmptyEntries);
                        if (segments.Length < 3 || segments.Any(segment => segment == ".."))
                        {
                            failureReason = "an evaluated package input path did not contain a package id, version, and archive entry";
                            return false;
                        }

                        string packageKey = segments[0] + "|" + segments[1];
                        if (!_archivePathsByPackageKey.TryGetValue(packageKey, out string? archivePath) ||
                            string.IsNullOrWhiteSpace(archivePath))
                        {
                            failureReason = $"package '{segments[0]} {segments[1]}' was imported by the build but was not present in the verified package catalog";
                            return false;
                        }

                        string fullArchivePath = Path.GetFullPath(archivePath!);
                        if (!_controlledBuildInputsByArchive.TryGetValue(
                                fullArchivePath,
                                out HashSet<string>? packageInputs))
                        {
                            packageInputs = new HashSet<string>(
                                DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                            _controlledBuildInputsByArchive.Add(fullArchivePath, packageInputs);
                        }
                        packageInputs.Add(string.Join("/", segments.Skip(2)));
                        break;
                    }
                }
                return true;
            }
            catch (Exception exception)
            {
                _controlledBuildInputsByArchive.Clear();
                failureReason = $"{exception.GetType().Name} while matching evaluated package imports to verified archives";
                return false;
            }
        }

        private string DescribePackageInputVerificationFailure(string fullInput, string root)
        {
            if (PathLinks.HasReparsePointBelowRoot(fullInput, root))
                return $"package input '{Path.GetFileName(fullInput)}' traversed an unverified reparse point";

            string relative = PathNormalization.GetRelativePath(root, fullInput)
                .Replace('\\', '/')
                .Trim('/');
            string[] segments = relative.Split(
                new[] { '/' },
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3 || segments.Any(segment => segment == ".."))
                return $"package input '{Path.GetFileName(fullInput)}' escaped its evaluated package root";

            string packageKey = segments[0] + "|" + segments[1];
            if (!_lockedPackageHashes.ContainsKey(packageKey))
                return $"package '{segments[0]} {segments[1]}' was imported by the build but was absent from the evaluated lock evidence";
            if (!_archivePathsByPackageKey.ContainsKey(packageKey))
                return $"package '{segments[0]} {segments[1]}' was imported by the build but had no verified archive";
            return $"package input '{Path.GetFileName(fullInput)}' did not match its verified package archive";
        }

        internal bool TrySeedControlledPackageSource(
            string destination,
            string controlledSourceRoot,
            string controlledProjectPath,
            IReadOnlyCollection<string> trustedBuildPackages,
            out string[] packageSources,
            out string failureReason,
            IReadOnlyDictionary<string, string> evaluatedProperties,
            bool allowSdkManagedToolchainPackages = false)
            => _archives.TrySeedControlledPackageSource(
                destination,
                _archivePathsByPackageKey,
                _sdkManagedArchivePaths,
                _controlledBuildInputsByArchive,
                controlledSourceRoot,
                controlledProjectPath,
                trustedBuildPackages,
                out packageSources,
                out failureReason,
                _sdkEvidenceFailureReason,
                evaluatedProperties,
                allowSdkManagedToolchainPackages);
    }

    private static string PackageCollisionDirectory(string directory, string id)
        => Path.Combine(directory, "pf-" + id.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private sealed partial class VerifiedPackageArchiveCache
    {
        // A.1|2.3.4 and A|1.2.3.4 have the same flat filename. NuGet's local
        // feed also scans one directory deep. Separate ambiguous names by the
        // position of the ID/version separator, never by untrusted path text.
        private static HashSet<string> CollidingArchiveNames(IEnumerable<string> keys)
            => new(keys.GroupBy(key => key.Replace('|', '.') + ".nupkg", StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Skip(1).Any()).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);

        private static string ArchiveDestination(string directory, string id, string name, HashSet<string> collisions)
        {
            if (collisions.Contains(name))
                directory = Directory.CreateDirectory(PackageCollisionDirectory(directory, id)).FullName;
            return Path.Combine(directory, name);
        }

        internal bool TrySeedVerifiedRestoreSource(
            string destination,
            IReadOnlyDictionary<string, string> archivePathsByPackageKey)
        {
            try
            {
                Directory.CreateDirectory(destination);
                var collisions = CollidingArchiveNames(archivePathsByPackageKey.Keys);
                foreach (KeyValuePair<string, string> package in archivePathsByPackageKey.OrderBy(
                             entry => entry.Key,
                             StringComparer.OrdinalIgnoreCase))
                {
                    string fullArchivePath = Path.GetFullPath(package.Value);
                    if (!_archives.TryGetValue(fullArchivePath, out CacheEntry? cached))
                        return false;

                    int separator = package.Key.LastIndexOf('|');
                    if (separator <= 0 || separator == package.Key.Length - 1)
                        return false;
                    string packageId = package.Key.Substring(0, separator);
                    string packageVersion = package.Key.Substring(separator + 1);
                    string destinationPath = ArchiveDestination(destination, packageId,
                        packageId + "." + packageVersion + ".nupkg", collisions);
                    if (File.Exists(destinationPath))
                        return false;
                    cached.Archive.CopyTo(destinationPath);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal bool TrySeedControlledPackageSource(
            string destination,
            IReadOnlyDictionary<string, string> archivePathsByPackageKey,
            HashSet<string> sdkManagedArchivePaths,
            IReadOnlyDictionary<string, HashSet<string>> controlledBuildInputsByArchive,
            string controlledSourceRoot,
            string controlledProjectPath,
            IReadOnlyCollection<string> trustedBuildPackages,
            out string[] packageSources,
            out string failureReason,
            string? sdkEvidenceFailureReason,
            IReadOnlyDictionary<string, string> evaluatedProperties,
            bool allowSdkManagedToolchainPackages)
        {
            packageSources = Array.Empty<string>();
            failureReason = string.Empty;
            try
            {
                Directory.CreateDirectory(destination);
                var collisions = CollidingArchiveNames(archivePathsByPackageKey.Keys);
                foreach (KeyValuePair<string, string> package in archivePathsByPackageKey.OrderBy(
                             entry => entry.Key,
                             StringComparer.OrdinalIgnoreCase))
                {
                    string archivePath = package.Value;
                    if (!_archives.TryGetValue(Path.GetFullPath(archivePath), out CacheEntry? cached))
                    {
                        failureReason = $"verified package archive is unavailable: '{package.Key}'";
                        return false;
                    }
                    IReadOnlyCollection<string> controlledBuildInputs =
                        controlledBuildInputsByArchive.TryGetValue(
                            Path.GetFullPath(archivePath),
                            out HashSet<string>? inputs)
                            ? inputs
                            : Array.Empty<string>();
                    string packageId = package.Key.Split(new[] { '|' }, 2)[0];
                    bool explicitlyTrustedBuildPackage = trustedBuildPackages.Contains(
                        packageId,
                        StringComparer.OrdinalIgnoreCase);
                    if (!explicitlyTrustedBuildPackage &&
                        !(allowSdkManagedToolchainPackages &&
                          sdkManagedArchivePaths.Contains(Path.GetFullPath(archivePath))) &&
                        !cached.Archive.HasOnlyControlledBuildInputs(
                            controlledBuildInputs,
                            controlledSourceRoot,
                            controlledProjectPath,
                            evaluatedProperties))
                    {
                        string sdkDetail = IsTrustedSdkAutoReferencedPackageId(packageId) &&
                                           !string.IsNullOrWhiteSpace(sdkEvidenceFailureReason)
                            ? "; SDK evidence: " + sdkEvidenceFailureReason
                            : string.Empty;
                        failureReason = $"package contains an unverified build input: '{package.Key}'{sdkDetail}";
                        return false;
                    }
                    string destinationPath = ArchiveDestination(destination, packageId, Path.GetFileName(cached.SourcePath), collisions);
                    if (File.Exists(destinationPath))
                    {
                        // SDK-evidence archives can originate in an isolated root that is
                        // removed after admission. Revalidate the already-seeded package
                        // against the cached NuGet content hash instead of reopening that
                        // intentionally short-lived source path.
                        using VerifiedPackageArchive? existingArchive =
                            VerifiedPackageArchive.TryOpen(
                                destinationPath,
                                cached.ExpectedContentHash);
                        if (existingArchive is null)
                        {
                            failureReason = $"offline package destination conflicts: '{package.Key}'";
                            return false;
                        }
                        continue;
                    }
                    cached.Archive.CopyTo(destinationPath);
                }
                packageSources = new[] { destination };
                return true;
            }
            catch (Exception exception)
            {
                packageSources = Array.Empty<string>();
                failureReason = $"{exception.GetType().Name} while creating the verified offline package source";
                return false;
            }
        }

    }

    private sealed partial class VerifiedPackageArchive
    {
        internal bool HasOnlyControlledBuildInputs(
            IReadOnlyCollection<string> executableBuildInputs,
            string controlledSourceRoot,
            string controlledProjectPath,
            IReadOnlyDictionary<string, string> evaluatedProperties)
        {
            try
            {
                string controlledProjectDirectory = Path.GetDirectoryName(
                    Path.GetFullPath(controlledProjectPath))!;
                if (!IsSameOrBelowBuildInputPath(controlledProjectDirectory, controlledSourceRoot))
                    return false;
                var executableSeedNames = new HashSet<string>(
                    executableBuildInputs.Select(input => input.Replace('\\', '/').TrimStart('/')),
                    DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                var documents = new List<(
                    string Name,
                    string DeclaringPath,
                    string PackageDirectory,
                    bool ExecutableSeed,
                    XDocument Document)>();
                foreach (KeyValuePair<string, ZipArchiveEntry> pair in _entries)
                {
                    string name = pair.Key.Replace('\\', '/').TrimStart('/');
                    string extension = Path.GetExtension(name);
                    string packageDirectory = Path.Combine(
                        "package-root",
                        Path.GetDirectoryName(name) ?? string.Empty);
                    if (extension.Equals(".rsp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool executableSeed = executableSeedNames.Contains(name);
                    XDocument document;
                    try
                    {
                        using Stream stream = pair.Value.Open();
                        document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
                    }
                    catch when (!executableSeed)
                    {
                        continue;
                    }
                    if (!executableSeed &&
                        extension.Equals(".resx", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!HasOnlyControlledResourceFileInputs(
                                document,
                                Path.Combine("package-root", name.Replace('/', Path.DirectorySeparatorChar)),
                                "package-root",
                                IsControlledPackageInput))
                        {
                            return false;
                        }
                        continue;
                    }
                    if (document.Root is null ||
                        !document.Root.Name.LocalName.Equals("Project", StringComparison.OrdinalIgnoreCase))
                    {
                        if (executableSeed)
                            return false;
                        continue;
                    }
                    documents.Add((
                        name,
                        Path.Combine("package-root", name.Replace('/', Path.DirectorySeparatorChar)),
                        packageDirectory,
                        executableSeed,
                        document));
                }

                if (executableSeedNames.Any(seed => !documents.Any(document =>
                        document.Name.Equals(
                            seed,
                            DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
                {
                    return false;
                }

                var executableNames = new HashSet<string>(
                    documents.Where(candidate => candidate.ExecutableSeed).Select(candidate => candidate.Name),
                    DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

                var controlledDocuments = new List<XDocument>();
                var controlledDocumentSources = new List<(XDocument Document, string DeclaringPath)>();
                var executableDocuments = new List<(XDocument Document, string DeclaringPath)>();
                foreach ((string name, string declaringPath, string packageDirectory, _, XDocument document) in documents)
                {
                    bool executable = executableNames.Contains(name);
                    if (!executable)
                        continue;
                    controlledDocuments.Add(document);
                    controlledDocumentSources.Add((document, declaringPath));
                    executableDocuments.Add((document, declaringPath));
                    if (document.DescendantNodes()
                            .OfType<XText>()
                            .Select(text => text.Value)
                            .Concat(document.Descendants().Attributes().Select(attribute => attribute.Value))
                            .Any(value => ContainsRootedBuildValue(value, gitRoot: null) ||
                                          ContainsEscapingRelativeBuildValue(
                                              value,
                                              packageDirectory,
                                              "package-root") ||
                                          ContainsUncontrolledEnvironmentReference(value) ||
                                          ContainsUncontrolledAmbientPropertyFunction(value) ||
                                          ContainsUncontrolledFileSystemPropertyFunction(value)))
                    {
                        return false;
                    }
                }
                foreach ((XDocument document, string declaringPath) in executableDocuments)
                {
                    if (ContainsControlledBuildPropertyEscape(document) ||
                        !HasOnlyControlledDocumentTaskFileInputs(
                            document,
                            declaringPath,
                            controlledProjectDirectory,
                            "package-root",
                            controlledSourceRoot,
                            controlledDocumentSources,
                            evaluatedGlobalProperties: evaluatedProperties,
                            controlledProjectPath: controlledProjectPath,
                            isControlledInput: path => IsControlledPackageOrProjectInput(
                                path,
                                controlledSourceRoot),
                            readLines: path => ReadControlledPackageOrProjectTextInput(
                                path,
                                controlledSourceRoot)))
                    {
                        return false;
                    }
                }
                return !controlledDocuments.Any(document =>
                        ContainsUncontrolledControlledBuildTask(
                            document,
                            controlledDocuments,
                            evaluatedProperties));
            }
            catch
            {
                return false;
            }
        }

        private bool IsControlledPackageInput(string path)
        {
            if (!TryGetControlledPackageEntryName(path, out string name))
                return false;
            if (!name.EndsWith("/", StringComparison.Ordinal))
                return _entries.ContainsKey(name);

            return _entries.Keys.Any(entry => entry.StartsWith(
                name,
                DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        }

        private bool IsControlledPackageOrProjectInput(string path, string controlledSourceRoot)
        {
            if (IsControlledPackageInput(path))
                return true;
            try
            {
                string fullPath = Path.GetFullPath(path);
                return IsSameOrBelowBuildInputPath(fullPath, controlledSourceRoot) &&
                       (File.Exists(fullPath) || Directory.Exists(fullPath)) &&
                       !PathLinks.HasReparsePointBelowRoot(fullPath, controlledSourceRoot);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetControlledPackageEntryName(string path, out string name)
        {
            name = string.Empty;
            try
            {
                string packageRoot = Path.GetFullPath("package-root");
                string fullPath = Path.GetFullPath(path);
                if (!IsSameOrBelowBuildInputPath(fullPath, packageRoot))
                    return false;
                name = PathNormalization.GetRelativePath(packageRoot, fullPath)
                    .Replace('\\', '/')
                    .TrimStart('/');
                return name.Length > 0;
            }
            catch
            {
                name = string.Empty;
                return false;
            }
        }

        private string[]? ReadControlledPackageTextInput(string path)
        {
            try
            {
                if (!TryGetControlledPackageEntryName(path, out string relativePath) ||
                    !_entries.TryGetValue(relativePath, out ZipArchiveEntry? entry) ||
                    entry.Length > MaximumControlledBuildTextInputBytes)
                {
                    return null;
                }

                using Stream stream = entry.Open();
                using var reader = new StreamReader(stream);
                var lines = new List<string>();
                while (reader.ReadLine() is string line)
                    lines.Add(line);
                return lines.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private string[]? ReadControlledPackageOrProjectTextInput(
            string path,
            string controlledSourceRoot)
        {
            string[]? packageLines = ReadControlledPackageTextInput(path);
            if (packageLines is not null)
                return packageLines;
            try
            {
                string fullPath = Path.GetFullPath(path);
                var file = new FileInfo(fullPath);
                return IsSameOrBelowBuildInputPath(fullPath, controlledSourceRoot) &&
                       file.Exists &&
                       file.Length <= MaximumControlledBuildTextInputBytes &&
                       !PathLinks.HasReparsePointBelowRoot(fullPath, controlledSourceRoot)
                    ? File.ReadAllLines(fullPath)
                    : null;
            }
            catch
            {
                return null;
            }
        }

        internal void CopyTo(string destination)
        {
            _stream.Position = 0;
            using FileStream output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            _stream.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
    }
}
