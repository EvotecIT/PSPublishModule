using System.Collections.Concurrent;
using System.IO.Compression;

namespace PowerForge.Tests;

public sealed class ReleaseScaleTests
{
    [Fact]
    public void UnsignedRecoveryIgnoresSigningFallback()
    {
        var config = new ProjectBuildConfiguration { SignAssemblies = false, SignPackages = false, CertificateThumbprint = "unused" };
        string Fingerprint() => SynchronizedReleaseCheckpointStore.CreatePackageLaneConfigurationFingerprint(
            "project", "test", "checkpoint", "build.json", config);
        var original = Fingerprint();
        config.TimestampFallbackUrl = "invalid";
        Assert.Equal(original, Fingerprint());
        config.SignPackages = true;
        Assert.Throws<ArgumentException>(() => Fingerprint());
    }

    [Fact]
    public void MultiTargetGraphSharesReferencesOnlyWithinOnePublish()
    {
        var publisher = new DotnetPublisher(new BufferedLogger());
        var root = Path.GetFullPath("Module.csproj");
        var refs = Enumerable.Range(1, 71).Select(i => Path.GetFullPath($"Library{i}.csproj")).ToArray();
        var count = 0;
        DotnetPublisher.ProjectBuildContext Read(string path, string? tfm)
        {
            count++;
            return path == root
                ? new($"root={tfm}", refs, [], "assets", "")
                : new("lib=src", [], ["net472", "net8.0", "net10.0"], "", "");
        }
        var maps = publisher.ReadFrameworkMaps(root, ["net472", "net10.0"], Read);
        Assert.Equal(286, count);
        Assert.Equal("root=net472,lib=src", maps["net472"]);
        Assert.Equal("root=net10.0,lib=src", maps["net10.0"]);
        publisher.ReadFrameworkMaps(root, ["net10.0"], Read);
        Assert.Equal(571, count);
    }

    [Fact]
    public void AlignedLookupDeduplicatesAndRespectsBound()
    {
        var service = new DotNetRepositoryReleaseService(new BufferedLogger());
        var ids = Enumerable.Range(1, 188).Select(i => $"Lib{i}").Append("LIB1").ToArray();
        var calls = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int active = 0;
        var versions = service.LookupVersions(ids, 4, (id, log) =>
        {
            Assert.InRange(Interlocked.Increment(ref active), 1, 4);
            calls.AddOrUpdate(id, 1, (_, n) => n + 1);
            log.Verbose(id);
            Interlocked.Decrement(ref active);
            return new Version(4, 0, int.Parse(id.Substring(3)));
        }, CancellationToken.None);
        Assert.Equal(188, calls.Count);
        Assert.All(calls.Values, n => Assert.Equal(1, n));
        Assert.Equal(new Version(4, 0, 188), versions["lib188"]);
        Assert.Throws<OperationCanceledException>(() => service.LookupVersions(ids, 4,
            (_, _) => throw new InvalidOperationException(), new CancellationToken(true)));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public void PreparedToolWaitsForEveryRuntimeWithoutSerializingLibraries(bool failRuntime, int limit)
    {
        using var root = new TemporaryDirectory();
        string Package(string id, string? dependency = null)
        {
            string path = Path.Combine(root.Path, $"{id}.4.0.0.nupkg");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
            string dependencies = dependency == null ? "" : $"<dependencies><dependency id='{dependency}' version='4.0.0'/></dependencies>";
            writer.Write($"<package><metadata><id>{id}</id><version>4.0.0</version>{dependencies}</metadata></package>");
            return path;
        }

        const string tool = "OfficeIMO.Tool";
        string[] runtimes = ["win-x64", "linux-x64", "osx-arm64"];
        var projects = new List<DotNetRepositoryProjectResult>
        {
            new()
            {
                PackageId = tool, ProjectName = tool, NewVersion = "4.0.0",
                ToolPackageRuntimeIdentifiers = [.. runtimes],
                Packages = [Package(tool), .. runtimes.Select(r => Package($"{tool}.{r}", "Core"))]
            }
        };
        foreach (var id in new[] { "Core", "Word", "Excel", "Consumer" })
            projects.Add(new DotNetRepositoryProjectResult
            {
                PackageId = id, ProjectName = id, NewVersion = "4.0.0",
                Packages = [Package(id, id == "Consumer" ? tool : null)]
            });

        var waves = new ConcurrentDictionary<string, int>();
        int wave = 0;
        using var initial = new CountdownEvent(3);
        var service = new DotNetRepositoryReleaseService(new BufferedLogger());
        var result = service.PublishPrepared(projects, root.Path, "test", "https://feed.invalid/index.json",
            true, false, false, limit, () => wave++, null, push: request =>
            {
                string id = Path.GetFileName(request.PackagePath)[..^".4.0.0.nupkg".Length];
                Assert.True(waves.TryAdd(id, wave));
                if (limit > 1 && id is "Core" or "Excel" or "Word")
                {
                    initial.Signal();
                    Assert.True(initial.Wait(TimeSpan.FromSeconds(15)));
                }
                return new DotNetRepositoryReleaseService.PackagePushResult
                {
                    Outcome = failRuntime && id == tool + ".win-x64"
                        ? DotNetRepositoryReleaseService.PackagePushOutcome.Failed
                        : DotNetRepositoryReleaseService.PackagePushOutcome.Published
                };
            });
        Assert.Equal(!failRuntime, result.Success);
        if (limit > 1)
        {
            Assert.Equal(waves["Core"], waves["Excel"]);
            Assert.Equal(waves["Core"], waves["Word"]);
        }
        foreach (var runtime in runtimes)
        {
            Assert.True(waves[tool + "." + runtime] > waves["Core"]);
            if (!failRuntime) Assert.True(waves[tool] > waves[tool + "." + runtime]);
        }
        Assert.Equal(!failRuntime, waves.ContainsKey(tool));
        Assert.Equal(!failRuntime, waves.ContainsKey("Consumer"));
        if (!failRuntime) Assert.True(waves["Consumer"] > waves[tool]);

        var multi = new DotNetRepositoryProjectResult
        {
            ProjectName = "Mixed", Packages = [Package("First"), Package("Second")]
        };
        foreach (var local in new[] { true, false })
        {
            var fallback = new List<string>();
            var batch = local ? new[] { projects[0] } : new[] { projects[0], multi };
            var upload = service.PublishPrepared(batch, root.Path, "test",
                local ? root.Path : "https://feed.invalid/index.json", true, false, false, limit, null, null,
                push: request =>
                {
                    fallback.Add(request.PackagePath);
                    return new DotNetRepositoryReleaseService.PackagePushResult
                    {
                        Outcome = failRuntime && request.PackagePath == projects[0].Packages[1]
                            ? DotNetRepositoryReleaseService.PackagePushOutcome.Failed
                            : DotNetRepositoryReleaseService.PackagePushOutcome.Published
                    };
                });
            Assert.Equal(!failRuntime, upload.Success);
            Assert.Equal(!failRuntime, fallback.Contains(projects[0].Packages[0]));
            Assert.Equal(projects[0].Packages.Skip(1), fallback.Take(runtimes.Length));
            if (!local) Assert.Contains(multi.Packages[1], fallback);
        }

        projects[0].Packages.RemoveAt(1);
        Assert.Throws<InvalidOperationException>(() => service.PublishPrepared(projects, root.Path, "test",
            "https://feed.invalid/index.json", true, true, false, 3, () => Assert.Fail("Unexpected upload"), null,
            push: _ => throw new Exception("Unexpected upload")));

        projects[0].Packages = [projects[0].Packages[0]];
        Assert.Throws<InvalidOperationException>(() => service.PublishPrepared([projects[0]], root.Path, "test",
            "https://feed.invalid/index.json", true, true, false, 3, () => Assert.Fail("Unexpected upload"), null,
            push: _ => throw new Exception("Unexpected upload")));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void PreparedUploadsDrainAdmittedWorkersAndGateDependents(bool fail, bool failFast)
    {
        var root = Directory.CreateTempSubdirectory("pf-wave-");
        try
        {
            var projects = new List<DotNetRepositoryProjectResult>();
            for (var i = 0; i < 188; i++)
            {
                var id = $"Lib{i:D3}";
                var path = Path.Combine(root.FullName, id + ".1.0.0.nupkg");
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                // Make the failing prerequisite the highest-priority ready upload.
                if (i == 0) archive.CreateEntry("lib/first.bin");
                using var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
                var dependency = i == 187 ? "<dependency id='Lib000' version='1.0.0'/>" : "";
                writer.Write($"<package><metadata><id>{id}</id><version>1.0.0</version><dependencies>{dependency}</dependencies></metadata></package>");
                projects.Add(new DotNetRepositoryProjectResult { PackageId = id, ProjectName = id, NewVersion = "1.0.0", Packages = [path] });
            }
            projects.Reverse();
            var service = new DotNetRepositoryReleaseService(new BufferedLogger());
            var finished = new ConcurrentDictionary<string, bool>();
            var caller = Environment.CurrentManagedThreadId;
            int active = 0, guards = 0;
            using var failureRecorded = new ManualResetEventSlim();
            var result = service.PublishPrepared(projects, root.FullName, "test", "https://feed.invalid/index.json",
                true, failFast, false, DotNetRepositoryReleaseService.ResolvePublishParallelism(null), () => { Assert.Equal(caller, Environment.CurrentManagedThreadId); guards++; }, null,
                push: request =>
                {
                    Assert.True(guards > 0);
                    Assert.InRange(Interlocked.Increment(ref active), 1, 4);
                    var id = Path.GetFileName(request.PackagePath).Split('.')[0];
                    if (id == "Lib187") Assert.True(finished["Lib000"]);
                    if (fail && failFast && id != "Lib000")
                        Assert.True(failureRecorded.Wait(TimeSpan.FromSeconds(15)));
                    var success = !fail || id != "Lib000";
                    Assert.True(finished.TryAdd(id, success));
                    Interlocked.Decrement(ref active);
                    return new DotNetRepositoryReleaseService.PackagePushResult
                    {
                        Outcome = success ? DotNetRepositoryReleaseService.PackagePushOutcome.Published
                            : DotNetRepositoryReleaseService.PackagePushOutcome.Failed, Message = success ? "ok" : "test failure"
                    };
                }, recordOutcome: outcome => { if (!outcome.Success) failureRecorded.Set(); });
            Assert.Equal(0, active);
            Assert.Equal(!fail, result.Success);
            Assert.Equal(!fail, finished.ContainsKey("Lib187"));
            Assert.Equal(fail ? (failFast ? 4 : 187) : 188, finished.Count);
            Assert.Equal(finished.Count, result.PackagePushResults.Count);
            Assert.Equal(fail ? (failFast ? 1 : 2) : 0, result.FailedItems.Count);
            if (!fail)
            {
                var log = new BufferedLogger();
                var error = Assert.Throws<AggregateException>(() => new DotNetRepositoryReleaseService(log).PublishPrepared(
                    projects, root.FullName, "test", "https://feed.invalid/index.json", true, true, false, 3,
                    null, null, push: _ => throw new IOException("test transport failure")));
                Assert.All(error.Flatten().InnerExceptions, e => Assert.IsType<IOException>(e));
                var attempts = log.Entries.Where(e => e.Message.StartsWith("Pushing ", StringComparison.Ordinal)).ToArray();
                Assert.Equal(error.Flatten().InnerExceptions.Count, attempts.Length);
                Assert.Equal(attempts.Length, attempts.Select(e => e.Message).Distinct().Count());
            }
        }
        finally { root.Delete(true); }
    }
}
