using System.Collections.Concurrent;
using System.IO.Compression;
using Publisher = PowerForge.DotNetRepositoryReleaseService;

namespace PowerForge.Tests;

/// <summary>Exercises admission at transport launch, dependency scheduling and the results retained when work stops.</summary>
public sealed class NuGetUploadSchedulerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pf-uploads-");
    private readonly Publisher _publisher = new(new BufferedLogger());
    private readonly NuGetPublicationMetrics _metrics = new();
    private const string Source = "https://feed.invalid/index.json";

    private DotNetRepositoryProjectResult Package(string id, int bytes = 0, string? dependency = null)
    {
        var path = Path.Combine(_root.FullName, $"{id}.4.0.0.nupkg");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var stream = zip.CreateEntry("lib/payload", CompressionLevel.NoCompression).Open())
            stream.Write(new byte[bytes]);
        using var writer = new StreamWriter(zip.CreateEntry(id + ".nuspec").Open());
        string deps = dependency == null ? "" : $"<dependencies><dependency id='{dependency}' version='4.0.0'/></dependencies>";
        writer.Write($"<package><metadata><id>{id}</id><version>4.0.0</version>{deps}</metadata></package>");
        return new() { PackageId = id, ProjectName = id, NewVersion = "4.0.0", Packages = [path] };
    }

    private static Publisher.PackagePushResult Published() => new() { Outcome = Publisher.PackagePushOutcome.Published };

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    public void Release_exposes_timings_only_when_a_scheduler_measured_the_upload(bool local, int count)
    {
        var release = new DotNetRepositoryReleaseResult { UploadMetrics = _metrics };
        var packages = Enumerable.Range(0, count).Select(i => Package($"Lib{i}")).ToArray();
        var result = _publisher.PublishPrepared(packages, _root.FullName, "fixture",
            local ? _root.FullName : Source, true, true, false, 4, null, null,
            push: _ => Published(), metrics: _metrics);
        Assert.True(result.Success);
        Assert.Equal(count, result.PublishedItems.Count);
        if (local || count == 1) Assert.Null(release.NuGetPublication);
        else
        {
            Assert.Same(_metrics, release.NuGetPublication);
            Assert.True(_metrics.PeakUploads > 0);
            Assert.Equal(count, _metrics.Packages.Count);
        }
    }

    [Theory]
    [InlineData(".nupkg")]
    [InlineData(".snupkg")]
    public void Unpinned_worker_rechecks_its_bytes_after_the_group_was_approved(string extension)
    {
        var first = Package("First").Packages.Single();
        var later = Package("Later").Packages.Single();
        var target = Path.ChangeExtension(later, extension);
        if (extension == ".snupkg") File.WriteAllText(target, "symbols");
        using var reads = new PublicationIntegrityReads(capacity: 0);
        var verify = Publisher.CapturePreparedInputs([first, later], true, reads, _metrics, default);
        verify([first, later]);
        var stamp = File.GetLastWriteTimeUtc(target);
        var bytes = File.ReadAllBytes(target);
        bytes[^1] ^= 1;
        File.WriteAllBytes(target, bytes);
        File.SetLastWriteTimeUtc(target, stamp);
        verify([first]);
        Assert.Throws<InvalidOperationException>(() => verify([later]));
    }

    [Fact]
    public void Fresh_publication_keeps_timing_and_registry_names_on_the_returned_build()
    {
        var build = new DotNetRepositoryReleaseResult();
        var published = new DotNetRepositoryReleaseResult { UploadMetrics = new NuGetPublicationMetrics { Limit = 4 } };
        published.PublishedPackages.Add(Path.Combine("private", "Example.4.0.0.nupkg"));
        published.SkippedDuplicatePackages.Add("Other.4.0.0.nupkg");
        published.PublishedPackages.Add("Other.4.0.0.snupkg");
        ModulePipelineRunner.RecordNuGetMetrics(build, published);
        Assert.Same(published.NuGetPublication, build.NuGetPublication);
        Assert.Equal(new[] { "Example.4.0.0.nupkg", "Other.4.0.0.nupkg" }, build.NuGetPublication!.VerificationFileNames);
        Assert.Empty(build.PublishedPackages);
    }

    [Fact]
    public void Four_prepared_uploads_share_one_fresh_check_and_overlap_in_transport()
    {
        var log = new BufferedLogger();
        var publisher = new Publisher(log);
        using var arrived = new CountdownEvent(4);
        var owner = Environment.CurrentManagedThreadId;
        int approvals = 0;
        var result = publisher.PublishPrepared(Enumerable.Range(0, 4).Select(i => Package($"Lib{i}")).ToArray(),
            _root.FullName, "fixture", Source, true, true, false, 4, () =>
            {
                Assert.Equal(owner, Environment.CurrentManagedThreadId);
                approvals++;
            }, null, push: _ =>
            {
                Assert.Equal(1, approvals);
                arrived.Signal();
                Assert.True(arrived.Wait(TimeSpan.FromSeconds(15)));
                return Published();
            }, metrics: _metrics);
        Assert.True(result.Success);
        Assert.Contains(log.Entries, entry => entry.Message.Contains("4 active, limit 4"));
        Assert.Contains(log.Entries, entry => entry.Message.Contains("4/4 finished"));
        Assert.Equal(4, _metrics.PeakUploads);
        Assert.Equal(4, _metrics.Limit);
        Assert.Equal(4, _metrics.Packages.Count);
        Assert.All(_metrics.Packages, item =>
        {
            Assert.Equal(1, item.Attempts);
            Assert.Equal(0, item.Retries);
            Assert.True(item.Upload > TimeSpan.Zero);
            Assert.True(item.BytesPerSecond > 0);
            Assert.True(item.AdmissionWait > TimeSpan.Zero);
            Assert.Equal("Published", item.Outcome);
        });
    }

    [Fact]
    public void Larger_ready_package_starts_first_and_a_free_slot_unlocks_a_dependent_while_it_runs()
    {
        var small = Package("Small");
        var large = Package("Large", 10000);
        var medium = Package("Medium", 5000);
        var child = Package("Child", 20000, "Medium");
        var completed = new ConcurrentQueue<string>();
        using var childStarted = new ManualResetEventSlim();
        using var largeStarted = new ManualResetEventSlim();
        int guards = 0;
        var result = _publisher.PublishPrepared([small, child, medium, large], _root.FullName, "fixture", Source,
            true, true, false, 2, () => guards++, null, push: request =>
            {
                var id = Path.GetFileName(request.PackagePath).Split('.')[0];
                if (id == "Large")
                {
                    largeStarted.Set();
                    Assert.True(childStarted.Wait(TimeSpan.FromSeconds(15)));
                }
                if (id == "Medium") Assert.True(largeStarted.Wait(TimeSpan.FromSeconds(15)));
                if (id == "Child")
                {
                    Assert.Contains("Medium", completed);
                    Assert.DoesNotContain("Small", completed);
                    Assert.DoesNotContain("Large", completed);
                    childStarted.Set();
                }
                completed.Enqueue(id);
                return Published();
            }, metrics: _metrics);
        Assert.True(result.Success);
        Assert.Equal(4, completed.Count);
        Assert.Equal(2, _metrics.PeakUploads);
        Assert.True(guards >= 2);
        Assert.True(_metrics.Packages.Single(p => p.PackageId == "Child").DependencyWait > TimeSpan.Zero);
        Assert.True(_metrics.Packages.Single(p => p.PackageId == "Small").QueueWait > TimeSpan.Zero);
    }

    [Fact]
    public void Failed_shared_check_denies_every_prepared_upload()
    {
        int calls = 0;
        var error = Assert.Throws<InvalidOperationException>(() => _publisher.PublishPrepared(
            [Package("A"), Package("B"), Package("C")], _root.FullName, "fixture", Source, true, true, false, 3,
            () => throw new InvalidOperationException("changed before launch"), null,
            push: _ => { Interlocked.Increment(ref calls); return Published(); }, metrics: _metrics));
        Assert.Equal("changed before launch", error.Message);
        Assert.Equal(0, calls);
        Assert.Equal(0, _metrics.PeakUploads);
    }

    [Fact]
    public void Cancellation_drains_successful_siblings_and_never_admits_the_next_package()
    {
        using var cancellation = new CancellationTokenSource();
        using var started = new CountdownEvent(2);
        var retained = new List<string>();
        Assert.ThrowsAny<OperationCanceledException>(() => _publisher.PublishPrepared(
            [Package("A", 5000), Package("B", 4000), Package("C")], _root.FullName, "fixture", Source, true, false,
            false, 2, () => { }, null, cancellation.Token, push: request =>
            {
                started.Signal();
                Assert.True(started.Wait(TimeSpan.FromSeconds(15)));
                cancellation.Cancel();
                return Published();
            }, recordOutcome: r => retained.AddRange(r.PublishedItems), metrics: _metrics));
        Assert.Equal(2, retained.Count);
        Assert.Equal(0, _metrics.Packages.Single(p => p.PackageId == "C").Attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Changed_or_unexpected_companion_blocks_the_whole_launch(bool existed)
    {
        var items = new[] { Package("One"), Package("Two") };
        var sidecar = Path.ChangeExtension(items[0].Packages.Single(), ".snupkg");
        if (existed) File.WriteAllText(sidecar, "original");
        int sends = 0;
        var error = Record.Exception(() => _publisher.PublishPrepared(items, _root.FullName, "fixture", Source,
            true, true, true, 2, () => File.WriteAllText(sidecar, "replaced"), null,
            push: _ => { Interlocked.Increment(ref sends); return Published(); }, metrics: _metrics));
        // A retained Windows read handle may deny the write before the digest comparison.
        Assert.True(error is IOException or InvalidOperationException, error?.ToString());
        Assert.Equal(0, sends);
        Assert.True(_metrics.ArtifactValidation > TimeSpan.Zero);
        Assert.Equal(0, _metrics.PeakUploads);
    }

    public void Dispose() => _root.Delete(true);
}
