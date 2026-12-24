using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class RunnerHousekeepingService
{
    private const string MaintenanceQuarantine = ".powerforge-quarantine";

    private sealed class MaintenanceRun
    {
        internal RunnerMaintenanceSpec Spec = null!;
        internal RunnerMaintenanceResult Result = new();
        internal RunnerMaintenanceState State = new();
        internal Stopwatch Clock = Stopwatch.StartNew();
        internal TimeSpan? PhaseDeadline;
        internal readonly List<string> Removed = new();
        internal readonly List<string> Planned = new();
        internal readonly List<string> Retained = new();
        internal readonly List<string> Errors = new();
        internal readonly List<RunnerMaintenanceJournal> Isolated = new();
        internal readonly HashSet<string> ActiveRunnerRoots = new(GetPathStringComparer());
        internal string[] ExecutablePaths = Array.Empty<string>();
        internal readonly HashSet<string> UnknownJobActivity = new(GetPathStringComparer());
        internal bool DryRun;
        internal bool SharedIdle;
        internal bool IndependentBuild;
        internal bool ProcessSnapshotIncomplete;
        internal bool Deep;
        internal long SimulatedFree;
        internal RunnerMaintenanceJob? Job;
        internal bool Expired => Clock.Elapsed >= (PhaseDeadline ?? TimeSpan.FromSeconds(Spec.MaximumRunSeconds));
    }

    private sealed class MaintenanceBudgetExpiredException : IOException
    {
        internal MaintenanceBudgetExpiredException() : base("Maintenance execution budget reached.") { }
    }

    private static bool MaintenanceContains(string root, string path) =>
        PathContainment.IsWithin(root, path, PathRootMatch.ExcludeRoot, GetPathComparison());

    private static void MaintenancePhysicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        for (var entry = new DirectoryInfo(full); entry is not null; entry = entry.Parent)
        {
            if (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Maintenance path contains a redirected directory.");
        }
        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Maintenance file is redirected.");
    }

    private static FileStream? MaintenanceLock(string path, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            MaintenancePhysicalPath(path);
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (clock.Elapsed < timeout) { Thread.Sleep(100); }
            catch (IOException) { return null; }
        } while (clock.Elapsed < timeout);
        return null;
    }

    // Scanners and indexers briefly open freshly written files without sharing. Retry only native sharing and
    // lock violations (ERROR_SHARING_VIOLATION 32, ERROR_LOCK_VIOLATION 33); a persistent holder is still retained.
    // When the run's budget is gone, `expired` supplies the exception callers already treat as a deferral, and no
    // further attempt is made after a wait; with budget left, a holder that outlasts the retries keeps its original error.
    internal static T MaintenanceRetrySharing<T>(Func<T> operation, Func<bool> stop, Func<Exception>? expired = null, Action<TimeSpan>? wait = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return operation(); }
            catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33)
            {
                if (stop())
                {
                    if (expired is null) throw;
                    throw expired();
                }
                if (attempt >= 5) throw;
                (wait ?? Thread.Sleep)(TimeSpan.FromMilliseconds(100 * attempt));
                if (stop())
                {
                    if (expired is null) throw;
                    throw expired();
                }
            }
        }
    }

    private static void MaintenanceWrite<T>(string path, T value, JsonTypeInfo<T> type)
        => MaintenanceWriteText(path, JsonSerializer.Serialize(value, type));

    private static void MaintenanceWriteText(string path, string value)
        => MaintenanceWriteBytes(path, new UTF8Encoding(false).GetBytes(value));

    private static void MaintenanceWriteBytes(string path, byte[] value)
    {
        MaintenancePhysicalPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, value);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static T? MaintenanceRead<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        MaintenancePhysicalPath(path);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("Maintenance record exceeds its size limit.");
        return JsonSerializer.Deserialize(File.ReadAllText(path), type) ?? throw new IOException("Empty maintenance record.");
    }

    private static long MaintenanceSnapshot(MaintenanceRun run, string path, bool directory, bool sensitive = true, bool repository = false, DateTime? olderThan = null)
    {
        MaintenancePhysicalPath(path);
        var pending = new Stack<string>();
        long bytes = 0;
        if (directory) pending.Push(path);
        else InspectFile(path);
        while (pending.Count > 0)
        {
            if (run.Expired) throw new MaintenanceBudgetExpiredException();
            var current = pending.Pop();
            MaintenancePhysicalPath(current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if (olderThan.HasValue && File.GetLastWriteTimeUtc(entry) >= olderThan.Value) throw new IOException("Recent temporary entry retained.");
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (Path.GetFileName(entry).Equals(".git", StringComparison.OrdinalIgnoreCase) && !(repository && PathsEqual(current, path))))
                    throw new IOException("Redirected or nested Git payload retained.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else InspectFile(entry);
            }
        }
        return bytes;

        void InspectFile(string file)
        {
            if (run.Expired) throw new MaintenanceBudgetExpiredException();
            MaintenancePhysicalPath(file);
            if (olderThan.HasValue && File.GetLastWriteTimeUtc(file) >= olderThan.Value) throw new IOException("Recent temporary entry retained.");
            if (sensitive && MaintenanceSensitive(file)) throw new IOException("Package, key or database payload retained.");
            using var handle = MaintenanceRetrySharing(() => RunnerMaintenanceProcesses.OpenRegularFile(file), () => run.Expired, static () => new MaintenanceBudgetExpiredException());
            bytes += handle.Length;
        }
    }

    private static bool MaintenanceSensitive(string path)
    {
        var extension = Path.GetExtension(path);
        return new[] { ".nupkg", ".dat", ".pfx", ".key", ".db", ".sqlite" }.Contains(extension, StringComparer.OrdinalIgnoreCase)
            || path.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || path.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);
    }

    private static string MaintenanceStage(RunnerMaintenanceJournal journal) => Path.Combine(journal.Root, MaintenanceQuarantine, journal.Id);

    private static string MaintenanceJournalDirectory(MaintenanceRun run, bool windowsTool)
        => Path.Combine(run.Spec.StateRootPath, windowsTool ? "tool-journal" : "journal");

    private static string MaintenanceJournalPath(MaintenanceRun run, RunnerMaintenanceJournal journal)
        => Path.Combine(MaintenanceJournalDirectory(run, journal.WindowsTool), journal.Id + ".json");

    private static bool MaintenanceHasPendingJournals(MaintenanceRun run)
        => run.Isolated.Any(journal => File.Exists(MaintenanceJournalPath(run, journal)));

    private static bool MaintenanceExcludedInstallation(MaintenanceRun run, string path)
        => run.Spec.Runners.Where(r => !r.CleanupEnabled)
            .SelectMany(r => new[] { r.RootPath, r.WorkRootPath, r.TempPath })
            .Any(root => PathsEqual(root, path) || MaintenanceContains(root, path) || MaintenanceContains(path, root));

    private static void MaintenanceIsolate(MaintenanceRun run, string path, string root, bool directory,
        bool sensitive = true, bool repository = false, bool runtimeIpc = false, DateTime? olderThan = null, bool windowsTool = false)
    {
        if (run.Expired || !MaintenanceContains(root, path) || Path.GetFileName(path) == MaintenanceQuarantine) return;
        if (MaintenanceExcludedInstallation(run, path))
        {
            run.Retained.Add(path + " — installation cleanup is disabled");
            return;
        }
        try
        {
            MaintenancePhysicalPath(root);
            MaintenancePhysicalPath(path);
            var bytes = runtimeIpc ? 0 : MaintenanceSnapshot(run, path, directory, sensitive, repository, olderThan);
            if (run.DryRun)
            {
                run.Planned.Add(path);
                run.Result.PlannedBytes += bytes;
                run.SimulatedFree += bytes;
                return;
            }
            var journal = new RunnerMaintenanceJournal { Id = Guid.NewGuid().ToString("N"), Root = root, Source = path,
                Directory = directory, Bytes = bytes, Repository = repository, RuntimeIpc = runtimeIpc, WindowsTool = windowsTool };
            var stage = MaintenanceStage(journal);
            MaintenancePhysicalPath(stage);
            Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
            var record = MaintenanceJournalPath(run, journal);
            MaintenanceWrite(record, journal, RunnerMaintenanceJsonContext.Default.RunnerMaintenanceJournal);
            MaintenanceRetrySharing(() =>
            {
                if (directory) Directory.Move(path, stage);
                else File.Move(path, stage);
                return true;
            }, () => run.Expired, static () => new MaintenanceBudgetExpiredException());
            journal.Moved = true;
            MaintenanceWrite(record, journal, RunnerMaintenanceJsonContext.Default.RunnerMaintenanceJournal);
            run.Isolated.Add(journal);
            run.SimulatedFree += bytes;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            // The native error code tells a sharing violation from a permission problem, and the message names the rule that kept the entry.
            run.Retained.Add($"{path} — {error.GetType().Name} (0x{error.HResult:X8}): {error.Message}");
        }
    }

    private void MaintenanceDeleteIsolated(MaintenanceRun run)
    {
        foreach (var journal in run.Isolated)
            if (!MaintenanceDeleteIsolated(run, journal, MaintenanceJournalPath(run, journal))) break;
    }

    private bool MaintenanceDeleteIsolated(MaintenanceRun run, RunnerMaintenanceJournal journal, string record)
    {
        var stage = MaintenanceStage(journal);
        try
        {
            if (run.Expired) throw new MaintenanceBudgetExpiredException();
            MaintenancePhysicalPath(stage);
            if (Directory.Exists(stage) || File.Exists(stage))
            {
                if (!journal.RuntimeIpc) MaintenanceSnapshot(run, stage, journal.Directory, sensitive: false, repository: journal.Repository);
                DeleteTarget(stage, allowSudo: false, isDirectory: journal.Directory, allowedRootPath: journal.Root);
                run.Result.RemovedBytes += journal.Bytes;
                run.Removed.Add(journal.Source);
            }
            File.Delete(record);
            var parent = Path.GetDirectoryName(stage)!;
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (MaintenanceBudgetExpiredException)
        {
            run.Retained.Add("Quarantine cleanup deferred by the execution budget.");
            return false;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            run.Errors.Add("Quarantine cleanup retained " + journal.Id + " — " + error.GetType().Name);
        }
        return true;
    }

    private static int? MaintenanceRuntimeIpcOwner(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length > 200) return null;
        var match = Regex.Match(name, @"^(?:clr-debug-pipe-(?<pid>[0-9]+)-[0-9]+-(?:in|out)|dotnet-diagnostic-(?<pid>[0-9]+)-[0-9]+-socket|CoreFxPipe_PSHost\.[0-9A-F]+\.(?<pid>[0-9]+)\.[A-Za-z0-9_-]+\.pwsh)$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return match.Success && int.TryParse(match.Groups["pid"].Value, out var id) ? id : null;
    }
}
