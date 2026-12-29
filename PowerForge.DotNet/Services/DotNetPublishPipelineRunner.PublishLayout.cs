using System.Diagnostics;
using System.IO.Compression;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    internal static Dictionary<string, string> BuildPublishMsBuildProperties(
        IReadOnlyDictionary<string, string>? globalProperties,
        DotNetPublishPublishOptions publish,
        DotNetPublishStyle style)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in globalProperties ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
                continue;

            result[entry.Key] = entry.Value ?? string.Empty;
        }

        foreach (var entry in publish?.MsBuildProperties ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
                continue;

            result[entry.Key] = entry.Value ?? string.Empty;
        }

        if (publish?.StyleOverrides is not null
            && publish.StyleOverrides.TryGetValue(style.ToString(), out var styleOverride)
            && styleOverride?.MsBuildProperties is not null)
        {
            foreach (var entry in styleOverride.MsBuildProperties)
            {
                if (string.IsNullOrWhiteSpace(entry.Key))
                    continue;

                result[entry.Key] = entry.Value ?? string.Empty;
            }
        }

        return result;
    }

    private static void AppendPublishStyleArgs(List<string> args, DotNetPublishPublishOptions publish, DotNetPublishStyle style)
    {
        switch (style)
        {
            case DotNetPublishStyle.Portable:
            case DotNetPublishStyle.PortableCompat:
            case DotNetPublishStyle.PortableSize:
            {
                args.Add("--self-contained");
                args.Add("true");
                args.Add("/p:PublishSingleFile=true");
                args.Add("/p:IncludeNativeLibrariesForSelfExtract=true");

                // Match TestimoX pattern: use project-controlled trimming via PortableTrim.
                var trim = style == DotNetPublishStyle.PortableSize;
                var trimMode = style == DotNetPublishStyle.PortableSize ? "full" : "partial";
                args.Add($"/p:PortableTrim={trim.ToString().ToLowerInvariant()}");
                args.Add($"/p:PortableTrimMode={trimMode}");

                if (publish.ReadyToRun.HasValue)
                    args.Add($"/p:PublishReadyToRun={publish.ReadyToRun.Value.ToString().ToLowerInvariant()}");

                break;
            }
            case DotNetPublishStyle.SelfContained:
            {
                args.Add("--self-contained");
                args.Add("true");
                args.Add("/p:PublishSingleFile=false");
                break;
            }
            case DotNetPublishStyle.AotSpeed:
            case DotNetPublishStyle.AotSize:
            {
                args.Add("--self-contained");
                args.Add("true");
                args.Add("/p:PublishAot=true");
                args.Add("/p:StripSymbols=true");
                args.Add($"/p:IlcOptimizationPreference={(style == DotNetPublishStyle.AotSize ? "Size" : "Speed")}");
                args.Add("/p:InvariantGlobalization=false");
                break;
            }
        }
    }

    private DotNetPublishCleanupResult ApplyCleanup(string publishDir, DotNetPublishPublishOptions publish)
    {
        int pdbRemoved = 0;
        int docsRemoved = 0;
        bool refPruned = false;

        try
        {
            var recurse = publish.Slim ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            if (!publish.KeepSymbols)
            {
                foreach (var file in EnumerateFilesSafe(publishDir, "*.pdb", recurse))
                    TryDeleteFile(file, ref pdbRemoved);
            }

            if (!publish.KeepDocs)
            {
                foreach (var file in EnumerateFilesSafe(publishDir, "*.xml", recurse))
                    TryDeleteFile(file, ref docsRemoved);
                foreach (var file in EnumerateFilesSafe(publishDir, "*.pdf", recurse))
                    TryDeleteFile(file, ref docsRemoved);
            }

            if (publish.PruneReferences)
            {
                var refDir = Path.Combine(publishDir, "ref");
                if (Directory.Exists(refDir))
                {
                    try
                    {
                        Directory.Delete(refDir, recursive: true);
                        refPruned = true;
                    }
                    catch { /* best effort */ }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Cleanup failed. Error: {ex.Message}");
        }

        return new DotNetPublishCleanupResult { PdbRemoved = pdbRemoved, DocsRemoved = docsRemoved, RefPruned = refPruned };
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root, string pattern, SearchOption option)
    {
        try { return Directory.EnumerateFiles(root, pattern, option); }
        catch { return Array.Empty<string>(); }
    }

    private static void TryDeleteFile(string path, ref int counter)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.Delete(path);
            counter++;
        }
        catch { /* best effort */ }
    }
    internal static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // A temporary index contains no repository content or secrets and can be reclaimed later.
        }
    }


    private void RenameMainExecutable(
        string publishDir,
        string rid,
        string renameTo,
        string[] expectedIdentities,
        bool staged)
    {
        var desired = ResolveRenamedProgramFileName(renameTo, rid);
        var candidate = (staged ? null : FindProgramNamedByIdentity(publishDir, rid, expectedIdentities))
            ?? ResolvePrimaryExecutable(publishDir, rid, expectedIdentities);
        if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
        {
            throw new InvalidOperationException(
                $"Publish.RenameTo is set to '{renameTo}', but the {rid} output has no program matching " +
                $"'{string.Join("', '", expectedIdentities ?? Array.Empty<string>())}'. " +
                "Set Publish.ExecutableIdentity to the assembly name of the published program, " +
                "or remove RenameTo when the project does not produce one.");
        }

        var dest = Path.Combine(Path.GetDirectoryName(candidate)!, desired);
        if (string.Equals(Path.GetFileName(candidate), desired, StringComparison.Ordinal))
            return;

        try
        {
            // When only the case differs, File.Exists can find the program itself. The folder listing shows
            // the wanted name only when it is a separate file.
            bool occupied = string.Equals(Path.GetFileName(candidate), desired, StringComparison.OrdinalIgnoreCase)
                ? Directory.EnumerateFiles(publishDir).Any(path => string.Equals(Path.GetFileName(path), desired, StringComparison.Ordinal))
                : File.Exists(dest);
            if (occupied) File.Delete(dest);
            File.Move(candidate, dest);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Publish.RenameTo could not rename '{Path.GetFileName(candidate)}' to '{desired}' in the {rid} output. {ex.Message}",
                ex);
        }
    }

    /// <summary>
    /// Output that isn't staged can still hold the program renamed by an earlier publish, which matches the same
    /// identity. The program just built is the one that still has its original name.
    /// </summary>
    private static string? FindProgramNamedByIdentity(string root, string rid, string[] expectedIdentities)
    {
        string extension = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase) ? ".exe" : string.Empty;
        string[] matches = Directory.EnumerateFiles(root)
            .Where(path => (expectedIdentities ?? Array.Empty<string>()).Any(identity =>
                string.Equals(Path.GetFileName(path), identity + extension, StringComparison.Ordinal)))
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string ResolveRenamedProgramFileName(string renameTo, string rid)
    {
        string fileName = renameTo.Trim();
        bool hasExeExtension = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
            return hasExeExtension ? fileName : fileName + ".exe";
        return hasExeExtension ? Path.GetFileNameWithoutExtension(fileName) : fileName;
    }

    internal static string? FindMainExecutable(string root, string rid)
    {
        var isWindowsRid = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        try
        {
            if (isWindowsRid)
            {
                var exes = Directory.EnumerateFiles(root, "*.exe", SearchOption.TopDirectoryOnly)
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.Length)
                    .ToArray();
                return exes.FirstOrDefault()?.FullName;
            }

            var files = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(f => string.IsNullOrWhiteSpace(f.Extension))
                .OrderByDescending(f => f.Length)
                .ToArray();
            return files.FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    internal static (int Files, long TotalBytes, string? ExePath, long? ExeBytes) SummarizeDirectory(string dir, string rid)
    {
        try
        {
            var all = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .ToArray();

            long total = 0;
            foreach (var f in all) total += f.Length;

            var exe = FindMainExecutable(dir, rid);
            long? exeBytes = null;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                exeBytes = new FileInfo(exe).Length;

            return (all.Length, total, exe, exeBytes);
        }
        catch
        {
            return (0, 0, null, null);
        }
    }

    private string? CreateZip(string outputDir, DotNetPublishPlan plan, DotNetPublishTargetPlan target, string rid, IReadOnlyDictionary<string, string> tokens)
    {
        try
        {
            string zipPath = DotNetPublishPaths.ResolvePublishZipPath(outputDir, plan, target, tokens);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
            if (File.Exists(zipPath)) File.Delete(zipPath);

            CreateDistributionZip(outputDir, zipPath);
            ApplyArchiveExecutablePermissions(
                outputDir,
                rid,
                zipPath,
                target);
            return zipPath;
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to create zip for '{target.Name}' ({rid}). Error: {ex.Message}");
            return null;
        }
    }

    private void CreateDistributionZip(string outputDir, string zipPath)
    {
        if (!Directory.EnumerateFiles(outputDir, "*", SearchOption.AllDirectories)
                .Any(DotNetServicePackager.IsInstalledStateFile))
        {
            ZipFile.CreateFromDirectory(outputDir, zipPath);
            return;
        }

        // Keep the live folder's upgrade history in place, even if it is open by the service.
        using var staging = new PublishStagingDirectory(_logger);
        DotNetPublishPaths.DirectoryCopy(
            outputDir, staging.DirectoryPath, excludeFileName: DotNetServicePackager.InstalledStateFileName);
        ZipFile.CreateFromDirectory(staging.DirectoryPath, zipPath);
    }

    internal static void ApplyArchiveExecutablePermissions(
        string outputRoot,
        string runtime,
        string archivePath,
        DotNetPublishTargetPlan target)
    {
        if (runtime.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? executablePath = ResolvePublishedProgram(target, outputRoot, runtime);
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return;
        }

        ZipArchiveUnixPermissionPatcher.ApplyArchiveExecutablePermissions(
            runtime,
            outputRoot,
            archivePath,
            executablePath);
    }

    /// <summary>
    /// Finds the target's program in finished output, where <c>RenameTo</c> may already have changed its name.
    /// Linux and macOS programs carry no version information, so after a rename only the new name identifies them.
    /// </summary>
    internal static string? ResolvePublishedProgram(
        DotNetPublishTargetPlan target,
        string root,
        string rid,
        bool recursive = false)
    {
        string? renameTo = target.Publish?.RenameTo;
        if (!string.IsNullOrWhiteSpace(renameTo))
        {
            string fileName = ResolveRenamedProgramFileName(renameTo!, rid);
            string[] renamed = Directory
                .EnumerateFiles(root, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Where(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (renamed.Length > 1)
                renamed = renamed.Where(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.Ordinal)).ToArray();
            if (renamed.Length == 1)
                return renamed[0];
        }

        return ResolvePrimaryExecutable(root, rid, target.ExecutableIdentities, recursive);
    }

    internal static string? ResolvePrimaryExecutable(
        string root,
        string rid,
        IEnumerable<string> expectedIdentities,
        bool recursive = false)
    {
        bool isWindowsRid = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        string[] expected = (expectedIdentities ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(NormalizePortableExecutableIdentity)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] candidates = FindIdentityMatchingPrimaryCandidates(
            root,
            isWindowsRid ? "*.exe" : "*",
            requireProgramFileName: !isWindowsRid,
            expected: expected,
            recursive);
        if (candidates.Length == 0 && isWindowsRid)
            candidates = FindIdentityMatchingPrimaryCandidates(
                root,
                "*.dll",
                requireProgramFileName: false,
                expected: expected,
                recursive);
        if (candidates.Length > 1)
        {
            throw new InvalidOperationException(
                $"Publish output must contain exactly one primary executable matching the configured project identity; found {candidates.Length}.");
        }
        return candidates.SingleOrDefault();
    }

    private static string[] FindIdentityMatchingPrimaryCandidates(
        string root,
        string pattern,
        bool requireProgramFileName,
        IReadOnlyCollection<string> expected,
        bool recursive)
    {
        return Directory.EnumerateFiles(root, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            // Linux and macOS programs have no extension, but "My.Tool" looks like it has one.
            .Where(path => !requireProgramFileName ||
                string.IsNullOrWhiteSpace(Path.GetExtension(path)) ||
                expected.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            .Where(path =>
            {
                FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
                string[] identities = ResolvePortableExecutableIdentityCandidates(
                    versionInfo.ProductName,
                    versionInfo.InternalName,
                    versionInfo.OriginalFilename,
                    path);
                return identities.Any(identity => expected.Contains(
                    NormalizePortableExecutableIdentity(identity),
                    StringComparer.OrdinalIgnoreCase));
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

}
