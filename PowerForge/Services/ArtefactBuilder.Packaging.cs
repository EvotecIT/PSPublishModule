using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private sealed class PackagingInformation
    {
        public string[] ExcludeFromPackage { get; set; } = Array.Empty<string>();
        public string[] IncludeRoot { get; set; } = Array.Empty<string>();
        public string[] IncludePS1 { get; set; } = Array.Empty<string>();
        public string[] IncludeAll { get; set; } = Array.Empty<string>();
        public bool IncludeManifestLoadedFiles { get; set; } = true;
    }

    private static PackagingInformation ResolvePackagingInformation(
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders = true)
    {
        var info = information ?? new InformationConfiguration();

        var includeRoot = (info.IncludeRoot is { Length: > 0 } ? info.IncludeRoot : DefaultIncludeRoot).ToArray();
        var includePS1 = includeScriptFolders
            ? (info.IncludePS1 is { Length: > 0 } ? info.IncludePS1 : DefaultIncludePS1).ToArray()
            : Array.Empty<string>();
        var includeAll = (info.IncludeAll is { Length: > 0 } ? info.IncludeAll : DefaultIncludeAll).ToArray();
        var exclude = (info.ExcludeFromPackage is { Length: > 0 } ? info.ExcludeFromPackage : DefaultExcludeFromPackage).ToArray();

        if (info.IncludeToArray is { Length: > 0 })
        {
            foreach (var entry in info.IncludeToArray.Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Key)))
            {
                if (entry.Values is not { Length: > 0 }) continue;
                if (entry.Key.Equals("IncludeRoot", StringComparison.OrdinalIgnoreCase)) includeRoot = entry.Values;
                if (includeScriptFolders && entry.Key.Equals("IncludePS1", StringComparison.OrdinalIgnoreCase)) includePS1 = entry.Values;
                if (entry.Key.Equals("IncludeAll", StringComparison.OrdinalIgnoreCase)) includeAll = entry.Values;
                if (entry.Key.Equals("ExcludeFromPackage", StringComparison.OrdinalIgnoreCase)) exclude = entry.Values;
            }
        }

        static string[] Normalize(string[] values)
            => (values ?? Array.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Select(v => v.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToArray();

        return new PackagingInformation
        {
            ExcludeFromPackage = Normalize(exclude),
            IncludeRoot = Normalize(includeRoot),
            IncludePS1 = Normalize(includePS1),
            IncludeAll = MergeModuleLoaderIncludeAll(MergeDeliveryIncludeAll(Normalize(includeAll), delivery)),
        };
    }

    // Generated binary bootstrappers load the precompiled loader from this folder, so it ships with the
    // module whatever IncludeAll lists, like Lib does for the payload it loads. Use the exact name in place of any
    // other casing: package paths take their spelling from this entry, and the bootstrapper asks for 'Loader'.
    private static string[] MergeModuleLoaderIncludeAll(string[] includeAll)
        => includeAll
            .Where(x => !string.Equals(x, ModuleLoaderAssets.PackagedFolderName, StringComparison.OrdinalIgnoreCase))
            .Concat(new[] { ModuleLoaderAssets.PackagedFolderName })
            .ToArray();

    internal static string[] ResolveModulePackageSourceFiles(
        string stagingRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders = true,
        IReadOnlyList<string>? finalizedPayloadFiles = null,
        bool includeManifestLoadedFiles = true)
    {
        EmbeddedModuleDependencyService.ValidateStagedRefreshComplete(stagingRoot, delivery);
        if (finalizedPayloadFiles is { Count: > 0 })
            return ValidateFinalizedPayloadFiles(stagingRoot, finalizedPayloadFiles);

        var include = ResolvePackagingInformation(information, delivery, includeScriptFolders);
        include.IncludeManifestLoadedFiles = includeManifestLoadedFiles;
        return EnumerateModulePackageFiles(stagingRoot, include);
    }

    private static string[] MergeDeliveryIncludeAll(string[] includeAll, DeliveryOptionsConfiguration? delivery)
    {
        if (delivery?.Enable != true)
            return includeAll ?? Array.Empty<string>();

        var internalsPath = ArtefactLayoutPathResolver.NormalizeDeliveryInternalsPath(delivery.InternalsPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.IsNullOrWhiteSpace(internalsPath))
            return includeAll ?? Array.Empty<string>();

        var merged = new List<string>((includeAll ?? Array.Empty<string>()).Length + 1);
        merged.AddRange(includeAll ?? Array.Empty<string>());

        if (!merged.Any(x => string.Equals(x, internalsPath, StringComparison.OrdinalIgnoreCase)))
            merged.Add(internalsPath);

        return merged.ToArray();
    }

    private static string ResolveOutputRoot(string? configuredPath, string projectRoot, string moduleName, string moduleVersion, string? preRelease, ArtefactType type)
        => ArtefactLayoutPathResolver.ResolveOutputRoot(configuredPath, projectRoot, moduleName, moduleVersion, preRelease, type);

    internal static string ResolveArtefactFileName(ArtefactConfiguration cfg, string moduleName, string moduleVersion, string? preRelease)
        => ArtefactLayoutPathResolver.ResolveArtefactFileName(cfg, moduleName, moduleVersion, preRelease);

    private static void CopyModulePackage(
        string stagingRoot,
        string destinationModuleRoot,
        PackagingInformation include,
        IReadOnlyList<string>? finalizedPayloadFiles = null,
        bool clearDestination = true)
    {
        var src = Path.GetFullPath(stagingRoot);
        var destinationRoot = Path.GetFullPath(destinationModuleRoot);
        var sourceFiles = finalizedPayloadFiles is { Count: > 0 }
            ? ValidateFinalizedPayloadFiles(src, finalizedPayloadFiles)
            : EnumerateModulePackageFiles(src, include);
        var copyPlan = CreateModulePackageCopyPlan(src, destinationRoot, sourceFiles);
        if (finalizedPayloadFiles is not { Count: > 0 })
            ValidatePackageDirectoryStructure(src, destinationRoot, include);

        if (clearDestination && Directory.Exists(destinationRoot))
        {
            ReplaceDirectory(destinationRoot, staged => CopyModulePackage(src, staged, include, finalizedPayloadFiles, false));
            return;
        }
        Directory.CreateDirectory(destinationRoot);
        if (finalizedPayloadFiles is not { Count: > 0 })
            CreatePackageDirectoryStructure(src, destinationRoot, include);

        foreach (var entry in copyPlan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(entry.DestinationPath)!);
            RetryIo(() => File.Copy(entry.SourcePath, entry.DestinationPath, overwrite: true));
        }
    }

    private static IReadOnlyList<ModulePackageCopyEntry> CreateModulePackageCopyPlan(
        string stagingRoot,
        string destinationRoot,
        IEnumerable<string> sourceFiles,
        StringComparison? outputComparison = null)
    {
        var plan = new List<ModulePackageCopyEntry>();
        StringComparer destinationComparer =
            (outputComparison ?? GetArtefactPathComparison(destinationRoot)) == StringComparison.OrdinalIgnoreCase
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
        var destinations = new Dictionary<string, string>(destinationComparer);
        foreach (string file in sourceFiles)
        {
            string sourcePath = Path.GetFullPath(file);
            if (!IsSameOrBelowPath(sourcePath, stagingRoot))
            {
                throw new InvalidOperationException(
                    $"Module package source '{sourcePath}' resolves outside staging root '{stagingRoot}'.");
            }

            string relativePath = ComputeRelativePath(stagingRoot, sourcePath);
            string destinationPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
            if (!IsSameOrBelowPath(destinationPath, destinationRoot))
            {
                throw new InvalidOperationException(
                    $"Module package destination '{destinationPath}' resolves outside destination root '{destinationRoot}'.");
            }

            if (destinations.TryGetValue(destinationPath, out string? existingSource) &&
                !string.Equals(existingSource, sourcePath, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Module package sources '{existingSource}' and '{sourcePath}' resolve to the same destination " +
                    $"'{destinationPath}' on the output filesystem.");
            }

            destinations[destinationPath] = sourcePath;
            plan.Add(new ModulePackageCopyEntry(sourcePath, destinationPath));
        }

        return plan;
    }

    private static string[] ValidateFinalizedPayloadFiles(
        string stagingRoot,
        IReadOnlyList<string> finalizedPayloadFiles)
    {
        var root = Path.GetFullPath(stagingRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Staging directory not found: {root}");

        var comparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var seen = new HashSet<string>(CreateCurrentFileSystemPathComparer());
        var validated = new List<string>();
        foreach (var candidate in finalizedPayloadFiles)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                throw new InvalidOperationException("The finalized module payload contains an empty path.");
            var fullPath = Path.GetFullPath(candidate);
            if (!fullPath.StartsWith(rootPrefix, comparison) || !File.Exists(fullPath))
                throw new InvalidOperationException($"Finalized module payload file is missing or outside staging: '{fullPath}'.");
            EnsurePackageSourcePathDoesNotTraverseReparsePoints(
                root,
                fullPath,
                "Finalized module payload");
            if (seen.Add(fullPath))
                validated.Add(fullPath);
        }

        return validated
            .OrderBy(path => ComputeRelativePath(root, path), StringComparer.Ordinal)
            .ToArray();
    }

    private static void EnsurePackageSourcePathDoesNotTraverseReparsePoints(
        string stagingRoot,
        string sourcePath,
        string description)
    {
        string root = Path.GetFullPath(stagingRoot);
        string current = Path.GetFullPath(sourcePath);
        while (true)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    $"{description} '{Path.GetFullPath(sourcePath)}' traverses a symbolic link or reparse point at '{current}'.");
            }

            if (string.Equals(current, root, GetPathComparison(current, root)))
                return;

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || !IsSameOrBelowPath(parent, root))
            {
                throw new InvalidOperationException(
                    $"{description} '{Path.GetFullPath(sourcePath)}' resolves outside staging root '{root}'.");
            }

            current = parent;
        }
    }

    private static void CreatePackageDirectoryStructure(
        string stagingRoot,
        string destinationModuleRoot,
        PackagingInformation include)
    {
        foreach (string sourceDirectory in EnumerateModulePackageDirectories(stagingRoot, include))
        {
            string relativePath = ComputeRelativePath(stagingRoot, sourceDirectory);
            Directory.CreateDirectory(
                ResolveContainedPackageDestination(destinationModuleRoot, relativePath));
        }
    }

    private static void ValidatePackageDirectoryStructure(
        string stagingRoot,
        string destinationRoot,
        PackagingInformation include)
    {
        foreach (string sourceDirectory in EnumerateModulePackageDirectories(stagingRoot, include))
        {
            string relativePath = ComputeRelativePath(stagingRoot, sourceDirectory);
            _ = ResolveContainedPackageDestination(destinationRoot, relativePath);
        }
    }

    private static string ResolveContainedPackageDirectory(string stagingRoot, string configuredPath)
    {
        string sourceDirectory = Path.GetFullPath(Path.Combine(stagingRoot, configuredPath));
        if (!IsSameOrBelowPath(sourceDirectory, stagingRoot))
        {
            throw new InvalidOperationException(
                $"Module package include directory '{configuredPath}' resolves outside staging root '{stagingRoot}'.");
        }

        return sourceDirectory;
    }

    private static string ResolveContainedPackageDestination(string destinationRoot, string relativePath)
    {
        string destination = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
        if (!IsSameOrBelowPath(destination, destinationRoot))
        {
            throw new InvalidOperationException(
                $"Module package directory destination '{destination}' resolves outside destination root '{destinationRoot}'.");
        }

        return destination;
    }

    private static string[] EnumerateModulePackageDirectories(
        string stagingRoot,
        PackagingInformation include)
    {
        string root = Path.GetFullPath(stagingRoot);
        var directories = new List<string>();
        var seen = new HashSet<string>(CreateCurrentFileSystemPathComparer());

        void AddDirectoryTree(string configuredPath, string[] excludedDirectoryPatterns)
        {
            if (string.IsNullOrWhiteSpace(configuredPath))
                return;

            string sourceRoot = ResolveContainedPackageDirectory(root, configuredPath);
            if (!Directory.Exists(sourceRoot))
                return;

            EnsurePackageSourcePathDoesNotTraverseReparsePoints(
                root,
                sourceRoot,
                "Module package source directory");
            var pending = new Stack<string>();
            pending.Push(sourceRoot);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                if (seen.Add(current))
                    directories.Add(current);

                foreach (string directory in Directory.EnumerateDirectories(
                             current,
                             "*",
                             SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(directory);
                    if (string.IsNullOrWhiteSpace(name) ||
                        WildcardAnyMatch(name, excludedDirectoryPatterns))
                    {
                        continue;
                    }

                    EnsurePackageSourcePathDoesNotTraverseReparsePoints(
                        root,
                        directory,
                        "Module package source directory");
                    pending.Push(directory);
                }
            }
        }

        foreach (string directory in include.IncludeAll)
            AddDirectoryTree(directory, Array.Empty<string>());
        foreach (string directory in include.IncludePS1)
            AddDirectoryTree(directory, include.ExcludeFromPackage ?? Array.Empty<string>());

        return directories
            .OrderBy(path => ComputeRelativePath(root, path), StringComparer.Ordinal)
            .ToArray();
    }

    private static string[] EnumerateModulePackageFiles(string stagingRoot, PackagingInformation include)
    {
        var src = Path.GetFullPath(stagingRoot);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException($"Staging directory not found: {src}");
        EnsurePackageSourcePathDoesNotTraverseReparsePoints(src, src, "Module package staging root");

        var excludes = include.ExcludeFromPackage ?? Array.Empty<string>();
        var files = new List<string>();
        var seen = new HashSet<string>(CreateCurrentFileSystemPathComparer());

        void AddFile(string file)
        {
            var fullPath = Path.GetFullPath(file);
            if (seen.Add(fullPath))
                files.Add(fullPath);
        }

        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(name) || WildcardAnyMatch(name, excludes)) continue;
            if (!WildcardAnyMatch(name, include.IncludeRoot)) continue;
            EnsurePackageSourcePathDoesNotTraverseReparsePoints(src, file, "Module package source file");
            AddFile(file);
        }

        foreach (var dirName in include.IncludeAll)
        {
            if (string.IsNullOrWhiteSpace(dirName)) continue;
            var dir = ResolveContainedPackageDirectory(src, dirName);
            if (!Directory.Exists(dir)) continue;

            AddDirectoryFiles(
                dir,
                include.ExcludeFromPackage ?? Array.Empty<string>(),
                includeOnlyPs1: false,
                excludeDirectories: false,
                src,
                AddFile);
        }

        foreach (var dirName in include.IncludePS1)
        {
            if (string.IsNullOrWhiteSpace(dirName)) continue;
            var dir = ResolveContainedPackageDirectory(src, dirName);
            if (!Directory.Exists(dir)) continue;

            AddDirectoryFiles(
                dir,
                include.ExcludeFromPackage ?? Array.Empty<string>(),
                includeOnlyPs1: true,
                excludeDirectories: true,
                src,
                AddFile);
        }

        // Script artefacts drop the manifest and validate manifest-loaded content themselves.
        if (include.IncludeManifestLoadedFiles)
            AddManifestLoadedFiles(src, AddFile);
        return files.ToArray();
    }

    // File types a manifest entry can load. Other dotted entries (System.Xml, Microsoft.PowerShell.Utility)
    // name assemblies or modules resolved elsewhere, not files in this package.
    private static readonly HashSet<string> ManifestLoadedFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".ps1", ".psm1", ".psd1", ".ps1xml", ".cdxml"
    };

    /// <summary>
    /// Packages every file the module manifest loads, whatever the include patterns say, so a format or type
    /// file outside IncludeRoot/IncludeAll cannot be dropped and leave a module that fails to import.
    /// </summary>
    private static void AddManifestLoadedFiles(string root, Action<string> addFile)
    {
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var manifest in Directory.EnumerateFiles(root, "*.psd1", SearchOption.TopDirectoryOnly))
        {
            var missing = new List<string>();
            foreach (var (key, reference) in ModuleManifestLoadedContent.ReadReferences(manifest))
            {
                var relative = reference?.Trim();
                if (string.IsNullOrWhiteSpace(relative) || !ManifestLoadedFileExtensions.Contains(Path.GetExtension(relative!)))
                    continue;

                var path = Path.GetFullPath(Path.Combine(root, relative!.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
                if (!path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue; // Outside the module folder: not part of this package.

                if (!File.Exists(path))
                {
                    missing.Add($"{key} '{relative}'");
                    continue;
                }

                EnsurePackageSourcePathDoesNotTraverseReparsePoints(root, path, "Module manifest-loaded file");
                addFile(path);
            }

            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Module manifest '{Path.GetFileName(manifest)}' loads files that are not in the staged module: {string.Join(", ", missing)}. " +
                    "Add them to the module or remove them from the manifest.");
            }
        }
    }

    private static StringComparer CreateCurrentFileSystemPathComparer()
        => PathComparison.FileSystemAware;

    private readonly struct ModulePackageCopyEntry
    {
        internal ModulePackageCopyEntry(string sourcePath, string destinationPath)
        {
            SourcePath = sourcePath;
            DestinationPath = destinationPath;
        }

        internal string SourcePath { get; }
        internal string DestinationPath { get; }
    }

    private static void AddDirectoryFiles(
        string sourceDir,
        string[] excludeNamePatterns,
        bool includeOnlyPs1,
        bool excludeDirectories,
        string stagingRoot,
        Action<string> addFile)
    {
        var sourceFull = Path.GetFullPath(sourceDir);
        EnsurePackageSourcePathDoesNotTraverseReparsePoints(
            stagingRoot,
            sourceFull,
            "Module package source directory");

        var stack = new Stack<string>();
        stack.Push(sourceFull);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (string.IsNullOrWhiteSpace(name) || WildcardAnyMatch(name, excludeNamePatterns)) continue;
                if (includeOnlyPs1 && !name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)) continue;
                EnsurePackageSourcePathDoesNotTraverseReparsePoints(
                    stagingRoot,
                    file,
                    "Module package source file");
                addFile(file);
            }

            foreach (var dir in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (excludeDirectories && WildcardAnyMatch(name, excludeNamePatterns)) continue;
                EnsurePackageSourcePathDoesNotTraverseReparsePoints(
                    stagingRoot,
                    dir,
                    "Module package source directory");
                stack.Push(dir);
            }
        }
    }

    private static void CopyExtraMappings(
        ArtefactConfiguration cfg,
        string projectRoot,
        string destinationRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        List<ArtefactCopyEntry> copied,
        bool enforceRelativeDestination = false)
    {
        foreach (var mapping in cfg.DirectoryOutput ?? Array.Empty<ArtefactCopyMapping>())
        {
            if (mapping is null) continue;
            var src = ResolveInputPath(mapping.Source, projectRoot, moduleName, moduleVersion, preRelease);
            var dest = ResolveOutputPath(mapping.Destination, destinationRoot, cfg.DestinationDirectoriesRelative == true, enforceRelativeDestination, moduleName, moduleVersion, preRelease);
            CopyDirectory(src, dest);
            copied.Add(new ArtefactCopyEntry(src, dest, isDirectory: true));
        }

        foreach (var mapping in cfg.FilesOutput ?? Array.Empty<ArtefactCopyMapping>())
        {
            if (mapping is null) continue;
            var src = ResolveInputPath(mapping.Source, projectRoot, moduleName, moduleVersion, preRelease);
            var dest = ResolveOutputPath(mapping.Destination, destinationRoot, cfg.DestinationFilesRelative == true, enforceRelativeDestination, moduleName, moduleVersion, preRelease);
            if (Directory.Exists(src))
            {
                // Legacy CopyFiles enumerations include directories, but select their files separately.
                Directory.CreateDirectory(dest);
                copied.Add(new ArtefactCopyEntry(src, dest, isDirectory: true, includesDirectoryContents: false));
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string pending = Path.Combine(Path.GetDirectoryName(dest)!, ".pf-" + Guid.NewGuid().ToString("N"));
                try
                {
                    RetryIo(() => File.Copy(src, pending, overwrite: true));
                    PromoteFile(pending, dest);
                }
                finally { CleanupOwned(pending, message => System.Diagnostics.Trace.TraceWarning(message)); }
                copied.Add(new ArtefactCopyEntry(src, dest, isDirectory: false));
            }
        }
    }

    private static string ResolveInputPath(string value, string projectRoot, string moduleName, string moduleVersion, string? preRelease)
    {
        var raw = ModulePathTokenFormatter.ReplacePathTokens(value ?? string.Empty, moduleName, moduleVersion, preRelease).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException("Copy mapping source path is empty.", nameof(value));
        return Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(projectRoot, raw));
    }

    private static string ResolveOutputPath(
        string value,
        string destinationRoot,
        bool relativeToRoot,
        bool enforceRelativeDestination,
        string moduleName,
        string moduleVersion,
        string? preRelease)
    {
        var raw = ModulePathTokenFormatter.ReplacePathTokens(value ?? string.Empty, moduleName, moduleVersion, preRelease).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException("Copy mapping destination path is empty.", nameof(value));

        if (enforceRelativeDestination && Path.IsPathRooted(raw))
            throw new InvalidOperationException($"Packed artefact copy destinations must be relative, but got rooted path '{raw}'.");

        var resolved = relativeToRoot || !Path.IsPathRooted(raw)
            ? Path.GetFullPath(Path.Combine(destinationRoot, raw))
            : Path.GetFullPath(raw);
        if (enforceRelativeDestination && !IsSameOrBelowPath(resolved, destinationRoot))
        {
            throw new InvalidOperationException(
                $"Packed artefact copy destination '{raw}' resolves outside the temporary packed artefact root '{Path.GetFullPath(destinationRoot)}'.");
        }

        return resolved;
    }

    private static string ResolveRequiredModulesRootForUnpacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string projectRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease)
        => ArtefactLayoutPathResolver.ResolveRequiredModulesRootForUnpacked(cfg, outputRoot, moduleName, moduleVersion, preRelease);

    private static string ResolveModulesRootForUnpacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string requiredModulesRoot,
        string projectRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease)
        => ArtefactLayoutPathResolver.ResolveModulesRootForUnpacked(cfg, outputRoot, requiredModulesRoot, moduleName, moduleVersion, preRelease);

    private static string ResolveRequiredModulesRootForPacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string packedRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease)
        => ArtefactLayoutPathResolver.ResolveRequiredModulesRootForPacked(
            cfg,
            outputRoot,
            packedRoot,
            moduleName,
            moduleVersion,
            preRelease);

    private static string ResolveModulesRootForPacked(
        ArtefactConfiguration cfg,
        string outputRoot,
        string packedRoot,
        string requiredModulesRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease)
        => ArtefactLayoutPathResolver.ResolveModulesRootForPacked(
            cfg,
            outputRoot,
            packedRoot,
            requiredModulesRoot,
            moduleName,
            moduleVersion,
            preRelease);

}
