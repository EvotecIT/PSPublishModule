using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PowerForge;

public sealed partial class RunnerHousekeepingService
{
    private const string SimulatorPosterStore = "Library/Application Support/PRBPosterExtensionDataStore";
    private const string SimulatorPreviewCache = "SnapshotCache.cachedb";
    private const string SimulatorRetiredPrefix = SimulatorPreviewCache + ".powerforge-retired-";

    // Returns the `simctl list devices --json` document for the current user's default device set.
    private readonly Func<TimeSpan, string> _maintenanceSimulators = ReadMaintenanceSimulators;

    private static string ReadMaintenanceSimulators(TimeSpan timeout)
        => RunnerMaintenanceProcesses.Run("xcrun", "/", timeout, "simctl", "list", "devices", "--json");

    // iOS keeps every rendered wallpaper preview, so a simulator that is started often collects gigabytes of them.
    // The session lock and the shutdown state protect simulators in use, so this doesn't wait for the host to be idle.
    private void MaintenanceSimulatorCaches(MaintenanceRun run)
    {
        var sessions = run.Spec.AppleSimulatorSessionRootPath;
        if (string.IsNullOrEmpty(sessions) || run.Expired ||
            run.State.LastSimulatorCacheSweepUtc > DateTime.UtcNow.AddHours(-run.Spec.DeepIntervalHours)) return;

        var retired = new List<(string Store, string Path)>();
        var complete = true;
        FileStream? session = null;
        try
        {
            if (!run.DryRun)
            {
                Directory.CreateDirectory(sessions!);
                session = MaintenanceLock(Path.Combine(sessions!, "session.lock"), TimeSpan.Zero);
                if (session is null)
                {
                    run.Retained.Add("Simulator wallpaper previews retained because a simulator session is active.");
                    return;
                }
            }
            var budget = TimeSpan.FromSeconds(Math.Min(30, run.Spec.MaximumRunSeconds - run.Clock.Elapsed.TotalSeconds));
            foreach (var data in MaintenanceShutdownSimulators(run, _maintenanceSimulators(budget)))
            {
                if (run.Expired) break;
                var store = Path.Combine(data, SimulatorPosterStore);
                complete &= MaintenanceRetainOnIo(run, store, () =>
                {
                    foreach (var cache in MaintenanceSimulatorPreviews(store).ToArray())
                    {
                        if (run.Expired) break;
                        var target = cache;
                        if (!run.DryRun && Path.GetFileName(cache) == SimulatorPreviewCache)
                        {
                            // Moving the folder first keeps the lock short and never leaves a half-deleted cache in place.
                            target = Path.Combine(Path.GetDirectoryName(cache)!, SimulatorRetiredPrefix + Guid.NewGuid().ToString("N"));
                            Directory.Move(cache, target);
                        }
                        retired.Add((store, target));
                    }
                });
            }
        }
        finally { session?.Dispose(); }

        foreach (var group in retired.GroupBy(item => item.Store))
            complete &= MaintenanceRetainOnIo(run, group.Key, () =>
            {
                var summary = Path.Combine(group.Key, "**", SimulatorPreviewCache);
                if (run.DryRun) run.Planned.Add(summary);
                foreach (var (_, path) in group)
                {
                    if (run.Expired) break;
                    var bytes = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
                    if (run.DryRun)
                    {
                        run.Result.PlannedBytes += bytes;
                        continue;
                    }
                    DeleteTarget(path, allowSudo: false, isDirectory: true, allowedRootPath: group.Key);
                    run.Result.RemovedBytes += bytes;
                    if (!run.Removed.Contains(summary)) run.Removed.Add(summary);
                }
            });
        if (run.Expired) run.Retained.Add("Simulator wallpaper preview cleanup deferred by the execution budget.");
        // A store that failed keeps the sweep due, so the next scheduled pass retries it.
        else if (complete && !run.DryRun) run.State.LastSimulatorCacheSweepUtc = DateTime.UtcNow;
    }

    private static IEnumerable<string> MaintenanceShutdownSimulators(MaintenanceRun run, string json)
    {
        var result = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var device in document.RootElement.GetProperty("devices").EnumerateObject().SelectMany(runtime => runtime.Value.EnumerateArray()))
            {
                var id = device.GetProperty("udid").GetString();
                var data = device.GetProperty("dataPath").GetString();
                if (device.GetProperty("state").GetString() != "Shutdown")
                {
                    run.Retained.Add("Simulator " + id + " is in use and keeps its wallpaper previews.");
                    continue;
                }
                if (string.IsNullOrEmpty(data) || !Path.IsPathRooted(data) || Path.GetFileName(data) != "data" ||
                    !string.Equals(Path.GetFileName(Path.GetDirectoryName(data)), id, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Simulator inventory has an unexpected data path.");
                result.Add(data!);
            }
        }
        catch (Exception error) when (error is JsonException || error is KeyNotFoundException || error is InvalidOperationException)
        {
            throw new IOException("Simulator inventory could not be read.", error);
        }
        return result;
    }

    // <store>/<version>/Extensions/<extension>/{configurations,descriptors}/<id>/versions/<number>/scratch/SnapshotCache.cachedb
    private static IEnumerable<string> MaintenanceSimulatorPreviews(string store)
    {
        if (!Directory.Exists(store)) return Array.Empty<string>();
        MaintenancePhysicalPath(store);
        return Children(store).SelectMany(version => Children(version, "Extensions")).SelectMany(root => Children(root))
            .SelectMany(extension => Children(extension, "configurations").Concat(Children(extension, "descriptors")))
            .SelectMany(kind => Children(kind)).SelectMany(poster => Children(poster, "versions")).SelectMany(root => Children(root))
            .SelectMany(version => Children(version, "scratch"))
            .SelectMany(scratch => Children(scratch, SimulatorPreviewCache).Concat(Children(scratch, SimulatorRetiredPrefix + "*")));

        static IEnumerable<string> Children(string parent, string pattern = "*")
            => Directory.EnumerateDirectories(parent, pattern).Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);
    }
}
