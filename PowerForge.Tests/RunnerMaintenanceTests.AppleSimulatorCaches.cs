using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class RunnerMaintenanceTests
{
    [Fact]
    public void Maintain_ClearsWallpaperPreviewsOfShutdownSimulatorsOncePerIntervalWhileTheHostIsBusy()
    {
        using var fixture = new Installation();
        fixture.Spec.AppleSimulatorSessionRootPath = Path.Combine(fixture.Root, "sessions");
        var idle = AddSimulator(fixture, out var idleData);
        var booted = AddSimulator(fixture, out var bootedData);
        var idlePreview = AddPreview(idleData, "configurations");
        var gallery = AddPreview(idleData, "descriptors");
        var bootedPreview = AddPreview(bootedData, "configurations");
        var wallpaper = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(idlePreview)))!, "wallpaper.atx");
        File.WriteAllText(wallpaper, "selected wallpaper");
        var appData = Path.Combine(idleData, "Containers", "Data", "Application", "example", "SnapshotCache.cachedb", "session.db");
        Directory.CreateDirectory(Path.GetDirectoryName(appData)!);
        File.WriteAllText(appData, "sign-in");
        var service = SimulatorService((idle, idleData, "Shutdown"), (booted, bootedData, "Booted"));

        var plan = service.Maintain(fixture.Spec);
        Assert.Equal(2 * "preview".Length, plan.PlannedBytes);
        Assert.True(File.Exists(idlePreview));

        var result = service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.True(result.Deferred);
        Assert.Equal(2 * "preview".Length, result.RemovedBytes);
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(Path.GetDirectoryName(idlePreview))!));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(Path.GetDirectoryName(gallery))!));
        Assert.True(File.Exists(bootedPreview));
        Assert.Equal("selected wallpaper", File.ReadAllText(wallpaper));
        Assert.Equal("sign-in", File.ReadAllText(appData));

        var recent = AddPreview(idleData, "configurations");
        Assert.Empty(service.Maintain(fixture.Spec, dryRun: false).RemovedPaths);
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void Maintain_LeavesSimulatorsToAnActiveSessionAndRetriesOnTheNextPass()
    {
        using var fixture = new Installation();
        var sessions = Directory.CreateDirectory(Path.Combine(fixture.Root, "sessions")).FullName;
        fixture.Spec.AppleSimulatorSessionRootPath = sessions;
        var id = AddSimulator(fixture, out var data);
        var preview = AddPreview(data, "configurations");
        var service = SimulatorService((id, data, "Shutdown"));

        using (new FileStream(Path.Combine(sessions, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var active = service.Maintain(fixture.Spec, dryRun: false);
            Assert.True(active.Success);
            Assert.True(File.Exists(preview));
            Assert.Contains(active.Retained, reason => reason.Contains("simulator session is active"));
        }

        Assert.Equal("preview".Length, service.Maintain(fixture.Spec, dryRun: false).RemovedBytes);
        Assert.False(File.Exists(preview));
    }

    [Fact]
    public void Maintain_RetriesSimulatorStoresThatFailedOnTheNextPass()
    {
        // An open file blocks the folder move only on Windows.
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Installation();
        fixture.Spec.AppleSimulatorSessionRootPath = Path.Combine(fixture.Root, "sessions");
        var locked = AddSimulator(fixture, out var lockedData);
        var free = AddSimulator(fixture, out var freeData);
        var lockedPreview = AddPreview(lockedData, "configurations");
        var freePreview = AddPreview(freeData, "configurations");
        var service = SimulatorService((locked, lockedData, "Shutdown"), (free, freeData, "Shutdown"));

        using (new FileStream(lockedPreview, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal("preview".Length, service.Maintain(fixture.Spec, dryRun: false).RemovedBytes);
        Assert.True(File.Exists(lockedPreview));
        Assert.False(File.Exists(freePreview));

        Assert.Equal("preview".Length, service.Maintain(fixture.Spec, dryRun: false).RemovedBytes);
        Assert.False(File.Exists(lockedPreview));
    }

    private static RunnerHousekeepingService SimulatorService(params (string Id, string Data, string State)[] devices)
    {
        var inventory = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["devices"] = new Dictionary<string, object>
            {
                ["runtime"] = devices.Select(device => new { udid = device.Id, dataPath = device.Data, state = device.State }).ToArray()
            }
        });
        // A long-running service named like a build keeps the host busy, which must not hold back simulator caches.
        return new RunnerHousekeepingService(new NullLogger(), (out bool incomplete) =>
        {
            incomplete = false;
            return new Dictionary<int, RunnerMaintenanceProcess> { [47200] = new() { Id = 47200, StartTicks = 1, Name = "dotnet" } };
        }, _ => inventory);
    }

    private static string AddSimulator(Installation fixture, out string data)
    {
        var id = Guid.NewGuid().ToString("D").ToUpperInvariant();
        data = Directory.CreateDirectory(Path.Combine(fixture.Root, "Devices", id, "data")).FullName;
        return id;
    }

    private static string AddPreview(string data, string kind)
    {
        var folder = Path.Combine(data, "Library", "Application Support", "PRBPosterExtensionDataStore", "61", "Extensions",
            "com.example.Poster", kind, Guid.NewGuid().ToString("D"), "versions", "1", "scratch", "SnapshotCache.cachedb");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "preview.atx");
        File.WriteAllText(file, "preview");
        return file;
    }
}
