using System.Collections.Generic;
using System.IO;
using System.Linq;
using NuGet.Packaging;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    internal static bool ShouldReusePreparedPackageLane(ModulePipelinePlan plan, PackageBuildExecutionMode mode)
        => plan.Release?.Configuration?.ReusePreparedPackages == true &&
           mode is PackageBuildExecutionMode.DependencyBuild or PackageBuildExecutionMode.BuildOnly;

    /// <summary>Checks the complete persisted payload before restoration. The final bind checks live source before upload.</summary>
    internal static void ValidatePreparedPackageRecovery(ModulePipelinePlan plan, ModulePipelineRunState state)
    {
        if (plan.Release?.Configuration?.ReusePreparedPackages != true)
            return;

        var checkpoint = state.SynchronizedReleaseCheckpoint;
        if (!state.IsResumingSynchronizedRelease || checkpoint is null ||
            string.IsNullOrWhiteSpace(checkpoint.PayloadFingerprint))
        {
            throw new InvalidOperationException(
                "ReusePreparedPackages requires ResumeIncompleteRelease and its complete coordinated release payload cache.");
        }
        if (plan.GenerateReleaseProvenance || plan.RequireReleaseSourceUnchanged)
            throw new InvalidOperationException("ReusePreparedPackages does not support rebuilding controlled release provenance.");

        // Schema 5 already records every stable cache identity and content hash. Check the
        // complete snapshot before restoring any package, including older descriptor-free caches.
        string cachePath = ResolveSynchronizedReleasePayloadCachePath(state);
        var components = new List<string>();
        foreach (string record in checkpoint.PayloadComponents)
        {
            string[] fields = record.Split('|');
            if (fields.Length < 2)
                throw new InvalidOperationException("The coordinated release payload cache has an invalid component record.");
            string entry = ResolvePreparedCacheEntry(cachePath, fields[0]);
            switch (fields[1])
            {
                case "identity" when fields.Length == 2:
                    // Non-packable projects have a stable identity but no payload directory.
                    // Any recorded child payload is still verified independently below.
                    components.Add(record);
                    break;
                case "directory" when fields.Length == 3:
                    string directory = fields[0] == "module" ? entry : Path.Combine(entry, "directory");
                    FileSystemPathSafety.RejectReparsePoints(directory, cachePath, "Prepared release payload");
                    AddSynchronizedReleaseExactPayloadPath(components, fields[0], directory);
                    break;
                case "file" when fields.Length == 4:
                    string file = ResolveCachedSynchronizedReleasePayloadPath(entry, directory: false);
                    FileSystemPathSafety.RejectReparsePoints(file, cachePath, "Prepared release payload");
                    AddSynchronizedReleaseExactPayloadPath(components, fields[0], file);
                    break;
                default:
                    throw new InvalidOperationException("The coordinated release payload cache has an invalid or missing component.");
            }
        }
        components.Sort(StringComparer.Ordinal);
        if (!string.Equals(checkpoint.PayloadFingerprint, CreateSynchronizedReleaseFingerprint(components.ToArray()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The exact signed payload cache for the incomplete coordinated release is missing or corrupt.");
    }

    internal static string ResolvePreparedCacheEntry(string cachePath, string label)
    {
        string entry = Path.GetFullPath(Path.Combine(cachePath, label.Replace('/', Path.DirectorySeparatorChar)));
        if (!ModulePipelinePaths.IsSameOrChildPath(cachePath, entry) || string.Equals(Path.GetFullPath(cachePath), entry, PathComparison.Platform))
            throw new InvalidOperationException("A prepared release payload component escapes its cache root.");
        return entry;
    }

    internal static string[] ReadPreparedPackageFiles(string projectPath, string kind)
    {
        string kindPath = Path.Combine(projectPath, kind);
        return Directory.Exists(kindPath)
            ? Directory.EnumerateDirectories(kindPath).OrderBy(static path => path, StringComparer.Ordinal)
                .Select(path => ResolveCachedSynchronizedReleasePayloadPath(path, directory: false)).ToArray()
            : Array.Empty<string>();
    }

    internal static string RestorePreparedPackageFile(string source, string outputPath)
    {
        string destination = Path.Combine(outputPath, Path.GetFileName(source));
        RestoreSynchronizedReleaseFile(source, destination);
        return destination;
    }
}
