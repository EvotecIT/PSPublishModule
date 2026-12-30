using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private const string DefaultStateStoragePathTemplate =
        "Artifacts/DotNetPublish/State/{target}/{rid}/{framework}/{style}";

    private DotNetPublishStateTransferResult? PreserveStateBeforePublish(
        DotNetPublishPlan plan,
        string outputDir,
        DotNetPublishStatePreservationOptions? state,
        IReadOnlyDictionary<string, string> tokens,
        string contextLabel)
    {
        if (state is null || !state.Enabled)
            return null;

        var rules = state.Rules ?? Array.Empty<DotNetPublishStateRule>();
        if (rules.Length == 0)
            throw new InvalidOperationException("State preservation is enabled but no rules were configured.");

        var storageTemplate = string.IsNullOrWhiteSpace(state.StoragePath)
            ? DefaultStateStoragePathTemplate
            : state.StoragePath!;
        var storagePath = DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(storageTemplate, tokens));
        if (!plan.AllowOutputOutsideProjectRoot)
            DotNetPublishPaths.EnsurePathWithinRoot(plan.ProjectRoot, storagePath, "State storage path");

        if (state.ClearStorage && Directory.Exists(storagePath))
        {
            try { Directory.Delete(storagePath, recursive: true); }
            catch { /* best effort */ }
        }
        Directory.CreateDirectory(storagePath);

        var result = new DotNetPublishStateTransferResult
        {
            StoragePath = storagePath,
            OnRestoreFailure = state.OnRestoreFailure,
            Entries = rules
                .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.SourcePath))
                .Select(r => new DotNetPublishStateTransferEntry
                {
                    SourcePath = r.SourcePath.Trim(),
                    DestinationPath = string.IsNullOrWhiteSpace(r.DestinationPath) ? r.SourcePath.Trim() : r.DestinationPath!.Trim(),
                    Overwrite = r.Overwrite
                })
                .ToArray()
        };

        if (!Directory.Exists(outputDir))
        {
            _logger.Info($"State preserve skipped for {contextLabel}: output directory does not exist yet.");
            return result;
        }

        result.RollbackDirectory = storagePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            ".rollback-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        foreach (var entry in result.Entries)
        {
            var sourcePath = DotNetPublishPaths.ResolvePath(outputDir, entry.SourcePath);
            var storageEntryPath = DotNetPublishPaths.ResolvePath(storagePath, entry.DestinationPath);
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, sourcePath, $"State source '{entry.SourcePath}'");
            DotNetPublishPaths.EnsurePathWithinRoot(storagePath, storageEntryPath, $"State storage destination '{entry.DestinationPath}'");

            if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
            {
                HandlePolicy(
                    state.OnMissingSource,
                    $"State source was not found for {contextLabel}: {sourcePath}");
                continue;
            }

            // Rules may share storage, which then no longer tells their sources apart.
            bool sharesStorage = Directory.Exists(storageEntryPath) || result.Entries.Any(other =>
                !ReferenceEquals(other, entry) &&
                PathsOverlap(storageEntryPath, DotNetPublishPaths.ResolvePath(storagePath, other.DestinationPath)));
            entry.RollbackPath = sharesStorage
                ? Path.Combine(result.RollbackDirectory, Array.IndexOf(result.Entries, entry).ToString())
                : storageEntryPath;
            entry.PreservedFiles = CopyPathWithMode(sourcePath, storageEntryPath, overwrite: true);
            result.PreservedFiles += entry.PreservedFiles;
        }

        try
        {
            foreach (var entry in result.Entries.Where(entry =>
                         entry.PreservedFiles > 0 && PathsOverlap(result.RollbackDirectory, entry.RollbackPath)))
            {
                CopyPathWithMode(DotNetPublishPaths.ResolvePath(outputDir, entry.SourcePath), entry.RollbackPath, overwrite: true);
            }
        }
        catch
        {
            DeleteRollbackCopies(result);
            throw;
        }

        _logger.Info(
            $"State preserve for {contextLabel} -> {storagePath} ({result.PreservedFiles} file(s) preserved).");
        return result;
    }

    /// <returns>False when a preserved copy could not be restored and must be kept.</returns>
    private bool RestorePreservedState(string outputDir, DotNetPublishStateTransferResult? state)
    {
        if (state is null)
            return true;

        if (!Directory.Exists(state.StoragePath))
            return false;

        bool complete = true;
        foreach (var entry in state.Entries ?? Array.Empty<DotNetPublishStateTransferEntry>())
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.DestinationPath))
                continue;

            var sourcePath = DotNetPublishPaths.ResolvePath(state.StoragePath, entry.DestinationPath);
            var destinationPath = DotNetPublishPaths.ResolvePath(outputDir, entry.DestinationPath);
            DotNetPublishPaths.EnsurePathWithinRoot(state.StoragePath, sourcePath, $"State restore source '{entry.DestinationPath}'");
            DotNetPublishPaths.EnsurePathWithinRoot(outputDir, destinationPath, $"State restore destination '{entry.DestinationPath}'");

            if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
                continue;

            try
            {
                entry.RestoredFiles = CopyPathWithMode(sourcePath, destinationPath, entry.Overwrite);
                state.RestoredFiles += entry.RestoredFiles;
            }
            catch (Exception ex)
            {
                complete = false;
                // Under Fail the caller puts the files back instead of leaving the copy behind.
                string copy = state.OnRestoreFailure == DotNetPublishPolicyMode.Fail
                    ? string.Empty
                    : $" The preserved copy is in '{entry.RollbackPath}'.";
                HandlePolicy(
                    state.OnRestoreFailure,
                    $"State restore failed for '{entry.DestinationPath}'. {ex.Message}{copy}");
            }
        }

        _logger.Info(
            $"State restore completed from {state.StoragePath} ({state.RestoredFiles} file(s) restored).");
        return complete;
    }

    /// <summary>
    /// Returns preserved files to where they came from after a failed publish. A retry would otherwise preserve
    /// the newly published defaults over the only copy. Never throws, so the publish error is the one reported.
    /// </summary>
    /// <returns>True when every file is back in place.</returns>
    private bool PutBackPreservedState(string outputDir, DotNetPublishStateTransferResult state)
    {
        bool complete = true;
        foreach (var entry in state.Entries.Where(entry => entry.PreservedFiles > 0))
        {
            try
            {
                int copied = CopyPathWithMode(
                    entry.RollbackPath,
                    DotNetPublishPaths.ResolvePath(outputDir, entry.SourcePath),
                    overwrite: true);
                if (copied < entry.PreservedFiles)
                    throw new IOException("The backup is incomplete.");
            }
            catch (Exception ex)
            {
                complete = false;
                string message = $"Publishing failed and '{entry.SourcePath}' could not be put back. " +
                    $"Copy it from '{entry.RollbackPath}' before publishing again. {ex.Message}";
                // Error throws under -ErrorAction Stop. The remaining files still have to be put back.
                try { _logger.Error(message); }
                catch
                {
                    try { _logger.Warn(message); }
                    catch { /* the publish error is still reported */ }
                }
            }
        }

        return complete;
    }

    private static void DeleteRollbackCopies(DotNetPublishStateTransferResult state)
    {
        try
        {
            if (Directory.Exists(state.RollbackDirectory))
                Directory.Delete(state.RollbackDirectory, recursive: true);
        }
        catch { /* best effort */ }
    }

    private static bool PathsOverlap(string first, string second)
    {
        first = first.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        second = second.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) ||
            second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
    }

    private static int CopyPathWithMode(string sourcePath, string destinationPath, bool overwrite)
    {
        if (File.Exists(sourcePath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            if (!overwrite && File.Exists(destinationPath))
                return 0;
            File.Copy(sourcePath, destinationPath, overwrite: true);
            return 1;
        }

        if (!Directory.Exists(sourcePath))
            return 0;

        Directory.CreateDirectory(destinationPath);
        var files = Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories).ToArray();
        var copied = 0;
        foreach (var file in files)
        {
            var relative = DotNetPublishPaths.GetRelativePath(sourcePath, file);
            var destinationFile = Path.Combine(destinationPath, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            if (!overwrite && File.Exists(destinationFile))
                continue;

            File.Copy(file, destinationFile, overwrite: true);
            copied++;
        }

        return copied;
    }
}
