using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class RunnerMaintenanceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(24)]
    public void Maintain_AppliesJobTempRetentionToEveryPayload(int? hours)
    {
        using var fixture = new Installation();
        fixture.Spec.JobTempRetentionHours = hours;
        var leftover = Path.Combine(fixture.Runner.TempPath, "test-run");
        var download = Path.Combine(fixture.Runner.TempPath, "nuget-http", "source", "list_example.dat");
        var database = Path.Combine(leftover, "history.sqlite");
        var ordinary = Path.Combine(fixture.Runner.TempPath, "output", "log.txt");
        foreach (var path in new[] { download, database, ordinary })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "content");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        }
        Directory.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddHours(-1));
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(ordinary)!, DateTime.UtcNow.AddHours(-1));

        var plan = fixture.Service.Maintain(fixture.Spec);
        Assert.Equal(plan.PlannedPaths.Distinct().Count(), plan.PlannedPaths.Length);
        Assert.Equal(hours == 0, plan.PlannedPaths.Contains(leftover));

        var result = fixture.Service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(hours != 0, File.Exists(database));
        Assert.Equal(hours == 24, File.Exists(ordinary));
        Assert.True(File.Exists(download));
        if (hours is null) Assert.Contains(result.Retained, entry => entry.StartsWith(leftover, StringComparison.Ordinal) && entry.Contains("database payload", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(72, true)]
    [InlineData(24, false)]
    public void Maintain_JobTempRetentionReplacesFixtureAge(int hours, bool kept)
    {
        using var fixture = new Installation();
        fixture.Spec.JobTempRetentionHours = hours;
        fixture.Spec.LegacyTemporaryRoots = new[] { new RunnerMaintenanceTemporaryRoot
        {
            RootPath = fixture.Runner.TempPath, Prefix = "fixture-", MinimumAgeHours = 24, FileExtensions = new[] { ".txt" }
        } };
        var output = Path.Combine(fixture.Runner.TempPath, "fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "result.txt"), "content");
        File.SetLastWriteTimeUtc(Path.Combine(output, "result.txt"), DateTime.UtcNow.AddHours(-48));
        Directory.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddHours(-48));

        var result = fixture.Service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(kept, Directory.Exists(output));
    }

    [Fact]
    public void Maintain_KeepsDatabasesInJobTempWhileAnotherBuildIsActive()
    {
        using var fixture = new Installation();
        fixture.Spec.JobTempRetentionHours = 0;
        var database = Path.Combine(fixture.Runner.TempPath, "test-run", "history.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        File.WriteAllText(database, "content");
        var build = new RunnerMaintenanceProcess { Id = int.MaxValue, Name = "msbuild", StartTicks = 1 };
        var service = new RunnerHousekeepingService(new NullLogger(), (out bool incomplete) =>
        {
            incomplete = false;
            return new Dictionary<int, RunnerMaintenanceProcess> { [build.Id] = build };
        });

        var result = service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.True(File.Exists(database));
    }

    [Theory]
    [InlineData("VBCSCompiler", "Roslyn/bincore/VBCSCompiler.exe", "\"-pipename:example\"", "job", true)]
    [InlineData("dotnet", "Roslyn/bincore/VBCSCompiler.dll", "\"-pipename:example\"", "job", true)]
    [InlineData("dotnet", "Roslyn/bincore/VBCSCompiler.dll", "-pipename:example", "job with Linux arguments", true)]
    [InlineData("dotnet", "MSBuild.dll", "/nologo /nodemode:1 /nodeReuse:true", "job", true)]
    [InlineData("VBCSCompiler", "Roslyn/bincore/VBCSCompiler.exe", "\"-pipename:example\"", "outside", false)]
    [InlineData("dotnet", "Roslyn/bincore/VBCSCompiler.dll", "\"-pipename:example\"", "outside", false)]
    [InlineData("dotnet", "MSBuild.dll", "/nologo /nodemode:1 /nodeReuse:true", "outside", false)]
    [InlineData("VBCSCompiler", "Roslyn/bincore/VBCSCompiler.exe", "\"-pipename:example\"", "job beside an outside build", false)]
    [InlineData("VBCSCompiler", "../../elsewhere/VBCSCompiler.exe", "\"-pipename:example\"", "job", false)]
    [InlineData("dotnet", "MSBuild.dll", "/nologo /nodemode:1 /nodeReuse:false", "job", false)]
    public void Maintain_OnlyIgnoresIdleSdkServersLeftByAJob(string name, string file, string arguments, string origin, bool cleared)
    {
        using var fixture = new Installation();
        fixture.Spec.JobTempRetentionHours = 0;
        var dotnet = Path.Combine(fixture.Root, "dotnet sdk", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var server = Path.GetFullPath(Path.Combine(fixture.Root, "dotnet sdk", "sdk", "10.0.303", file));
        foreach (var path in new[] { dotnet, server })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Empty);
        }
        var native = name == "VBCSCompiler";
        var process = new RunnerMaintenanceProcess
        {
            Id = int.MaxValue, Name = name, StartTicks = 1, Executable = native ? server : dotnet,
            CommandLine = native ? $"\"{server}\" {arguments}" : $"\"{dotnet}\" \"{server}\" {arguments}"
        };
        if (origin == "job with Linux arguments")
            process.CommandLine = RunnerMaintenanceProcesses.JoinArguments($"{dotnet}\0{server}\0{arguments}\0");
        var processes = new Dictionary<int, RunnerMaintenanceProcess> { [process.Id] = process };
        if (origin == "job beside an outside build")
            processes[int.MaxValue - 1] = new RunnerMaintenanceProcess { Id = int.MaxValue - 1, Name = "dotnet", StartTicks = 1, Executable = dotnet, CommandLine = "dotnet build App.sln" };
        if (origin != "outside")
        {
            var state = new RunnerMaintenanceState();
            var job = new RunnerMaintenanceJob { RunnerRoot = fixture.Runner.RootPath,
                Workspace = Path.Combine(fixture.Runner.WorkRootPath, "Example"), WorkerId = int.MaxValue - 2, WorkerStartTicks = 1 };
            job.Processes.Add(new RunnerMaintenanceProcessIdentity { Id = process.Id, StartTicks = process.StartTicks });
            state.Jobs.Add(job);
            Directory.CreateDirectory(fixture.Spec.StateRootPath);
            File.WriteAllText(Path.Combine(fixture.Spec.StateRootPath, "state.json"),
                JsonSerializer.Serialize(state, RunnerMaintenanceJsonContext.Default.RunnerMaintenanceState));
        }
        var database = Path.Combine(fixture.Runner.TempPath, "test-run", "history.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        File.WriteAllText(database, "content");
        var service = new RunnerHousekeepingService(new NullLogger(), (out bool incomplete) =>
        {
            incomplete = false;
            return processes;
        });

        var result = service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(cleared, !File.Exists(database));
        Assert.Equal(cleared, !result.Deferred);
    }

    [Fact]
    public void Maintain_RetiresOldJobDownloadsAndKeepsRecentOnes()
    {
        using var fixture = new Installation();
        fixture.Spec.JobDownloadRetentionMinutes = 30;
        var source = Path.Combine(fixture.Runner.TempPath, "nuget-http", "source");
        Directory.CreateDirectory(source);
        var old = Path.Combine(source, "nupkg_example.1.0.0.dat");
        var recent = Path.Combine(source, "list_example.dat");
        var privatePackage = Path.Combine(fixture.Runner.TempPath, "nupkg_private.1.0.0.dat");
        foreach (var path in new[] { old, recent, privatePackage }) File.WriteAllText(path, "download");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(privatePackage, DateTime.UtcNow.AddHours(-1));

        var result = fixture.Service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(privatePackage));
    }

    [Fact]
    public void Maintain_RetiresSupersededCodeQlBundleThatShipsRuntimeData()
    {
        using var fixture = new Installation();
        var bundles = Path.Combine(fixture.Runner.WorkRootPath, "_tool", "CodeQL");
        foreach (var version in new[] { "2.1.0", "2.2.0", "2.3.0" })
        {
            var bundle = Path.Combine(bundles, version);
            var runtime = Path.Combine(bundle, "x64", "codeql", "tools", "java", "lib");
            Directory.CreateDirectory(runtime);
            File.WriteAllText(Path.Combine(runtime, "tzdb.dat"), "time zones");
            File.WriteAllText(Path.Combine(bundle, "x64.complete"), string.Empty);
            File.SetLastWriteTimeUtc(Path.Combine(bundle, "x64.complete"), DateTime.UtcNow.AddDays(-40));
            Directory.SetLastWriteTimeUtc(Path.Combine(bundle, "x64"), DateTime.UtcNow.AddDays(-40));
            Directory.SetLastWriteTimeUtc(bundle, DateTime.UtcNow.AddDays(-40));
        }

        var result = fixture.Service.Maintain(fixture.Spec, dryRun: false);

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(new[] { "2.2.0", "2.3.0" }, Directory.GetDirectories(bundles).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
    }
}
