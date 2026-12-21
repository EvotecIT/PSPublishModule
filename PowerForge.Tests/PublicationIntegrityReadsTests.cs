using System.IO.MemoryMappedFiles;
using static PowerForge.PowerForgeReleaseService;

namespace PowerForge.Tests;

/// <summary>Verifies guarded digest reuse, mutation detection and handle cleanup across publication attempts.</summary>
public sealed class PublicationIntegrityReadsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("PowerForge.Integrity.");

    private string Write(string name)
    {
        var path = Path.Combine(_root.FullName, name);
        File.WriteAllText(path, "original");
        return path;
    }

    private static void ReplaceBytes(string file)
    {
        var time = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "modified");
        File.SetLastWriteTimeUtc(file, time);
    }

    [Fact]
    public void First_guard_hashes_again_after_checkpoint_and_does_not_trust_metadata()
    {
        var file = Write("release.zip");
        var expected = CaptureValidationIntegrity([file], default);
        ReplaceBytes(file);
        using var reads = new PublicationIntegrityReads();
        Assert.Throws<InvalidOperationException>(() => ValidateIntegrityUnchanged([file], expected, default, reads));
    }

    [Fact]
    public void Retries_preserve_bytes_or_detect_writes_and_release_handles_on_cancellation()
    {
        var file = Write("package.nupkg");
        var expected = CaptureValidationIntegrity([file], default);
        using var cancellation = new CancellationTokenSource();
        using (var reads = new PublicationIntegrityReads())
        {
            void Guard() => ValidateIntegrityUnchanged([file], expected, cancellation.Token, reads);
            Guard();
            Guard();
            Assert.Equal("original", File.ReadAllText(file));
            if (reads.HeldCount != 0)
            {
                Assert.Throws<IOException>(() => ReplaceBytes(file));
                Assert.Throws<IOException>(() => File.Delete(file));
                Guard();
            }
            else
            {
                ReplaceBytes(file);
                Assert.Throws<InvalidOperationException>(Guard);
            }
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(Guard);
        }
        ReplaceBytes(file);
        using var recovery = new PublicationIntegrityReads();
        Assert.Throws<InvalidOperationException>(() => ValidateIntegrityUnchanged([file], expected, default, recovery));
    }

    [Fact]
    public void Overflow_is_rehashed_even_when_size_and_time_match()
    {
        var first = Write("first.nupkg");
        var second = Write("second.snupkg");
        string[] paths = [first, second];
        var expected = CaptureValidationIntegrity(paths, default);
        using var reads = new PublicationIntegrityReads(capacity: 1);
        ValidateIntegrityUnchanged(paths, expected, default, reads);
        Assert.InRange(reads.HeldCount, 0, 1);
        ReplaceBytes(second);
        Assert.Throws<InvalidOperationException>(() => ValidateIntegrityUnchanged(paths, expected, default, reads));
    }

    [Theory]
    [InlineData("added")]
    [InlineData("missing-alternative")]
    [InlineData("removed-empty-root")]
    [InlineData("removed-file")]
    public void Every_guard_rebuilds_inventory(string mutation)
    {
        var payload = _root.CreateSubdirectory("payload");
        var empty = _root.CreateSubdirectory("empty");
        var optional = Path.Combine(_root.FullName, "alternate.zip");
        Write("payload/a.dll");
        var other = Write("payload/b.dll");
        string[] paths = [payload.FullName, empty.FullName, optional];
        var expected = CaptureValidationIntegrity(paths, default);
        using var reads = new PublicationIntegrityReads(mutation == "removed-file" ? 0 : 10);
        ValidateIntegrityUnchanged(paths, expected, default, reads);
        switch (mutation)
        {
            case "added": Write("payload/new.dll"); break;
            case "missing-alternative": Write("alternate.zip"); break;
            case "removed-empty-root": empty.Delete(); break;
            case "removed-file": File.Delete(other); break;
        }
        Assert.Throws<InvalidOperationException>(() => ValidateIntegrityUnchanged(paths, expected, default, reads));
    }

    [Fact]
    public void Private_copy_and_companion_are_guarded_until_failure_then_cleaned_up()
    {
        var package = Write("A.1.0.0.nupkg");
        var symbols = Write("A.1.0.0.snupkg");
        var project = new DotNetRepositoryProjectResult { Packages = [package], SymbolPackages = [symbols] };
        string copy;
        using (var snapshot = ModulePackagePublicationSnapshot.Create(new() { Projects = [project] }))
        {
            using var reads = new PublicationIntegrityReads();
            copy = Assert.Single(project.Packages);
            Assert.NotEqual(package, copy);
            snapshot.ValidateUnchanged(reads, default);
            snapshot.ValidateUnchanged(reads, default);
            ReplaceBytes(package);
            snapshot.ValidateUnchanged(reads, default);
            var companion = Assert.Single(project.SymbolPackages);
            File.SetAttributes(companion, FileAttributes.Normal);
            if (reads.HeldCount == 2)
                Assert.Throws<IOException>(() => ReplaceBytes(companion));
            else
            {
                ReplaceBytes(companion);
                Assert.Throws<InvalidOperationException>(() => snapshot.ValidateUnchanged(reads, default));
            }
            Assert.Throws<OperationCanceledException>(() => snapshot.ValidateUnchanged(reads, new CancellationToken(true)));
        }
        Assert.False(File.Exists(copy));
        Assert.False(File.Exists(Assert.Single(project.SymbolPackages)));
    }

    [Fact]
    public void Windows_writable_mapping_prevents_acquiring_a_pin()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Write("mapped.bin");
        using var mapping = MemoryMappedFile.CreateFromFile(file);
        using var view = mapping.CreateViewAccessor();
        mapping.Dispose();
        using var reads = new PublicationIntegrityReads();
        Assert.Throws<IOException>(() => reads.BeginPass(default)(file));
        Assert.Equal(0, reads.HeldCount);
        view.Write(0, (byte)42);
    }

    [Fact]
    public void Redirected_parent_forces_fresh_hashes_without_changing_root_policy()
    {
        var folder = _root.CreateSubdirectory("original");
        var alias = Path.Combine(_root.FullName, "alias");
        try { Directory.CreateSymbolicLink(alias, folder.FullName); }
        catch (UnauthorizedAccessException) { return; }
        catch (IOException e) when (OperatingSystem.IsWindows() && (e.HResult & 0xffff) == 1314) { return; }
        var file = Write("alias/file.bin");
        var expected = CaptureValidationIntegrity([file], default);
        using var reads = new PublicationIntegrityReads();
        ValidateIntegrityUnchanged([file], expected, default, reads);
        Assert.Equal(0, reads.HeldCount);
        ReplaceBytes(file);
        Assert.Throws<InvalidOperationException>(() => ValidateIntegrityUnchanged([file], expected, default, reads));
    }

    [Fact]
    public async Task Parallel_guards_reuse_one_handle_per_local_ntfs_file_and_dispose_after_failure()
    {
        var path = Write("upload.nupkg");
        var expected = CaptureValidationIntegrity([path], default);
        var reads = new PublicationIntegrityReads();
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
                ValidateIntegrityUnchanged([path], expected, default, reads))));
            if (OperatingSystem.IsWindows())
            {
                var volume = new DriveInfo(Path.GetPathRoot(path)!);
                if (volume.DriveType == DriveType.Fixed && volume.DriveFormat == "NTFS" &&
                    !Ancestors(_root).Any(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    Assert.Equal(1, reads.HeldCount);
                    Assert.Throws<IOException>(() => ReplaceBytes(path));
                }
            }
            else
                Assert.Equal(0, reads.HeldCount);

            var extra = Write("unexpected.zip");
            Assert.Throws<InvalidOperationException>(() =>
                ValidateIntegrityUnchanged([path, extra], expected, default, reads));
        }
        finally { reads.Dispose(); }

        ReplaceBytes(path);
        Assert.Throws<ObjectDisposedException>(() => reads.BeginPass(default)(path));

        static IEnumerable<DirectoryInfo> Ancestors(DirectoryInfo? directory)
        {
            for (; directory != null; directory = directory.Parent) yield return directory;
        }
    }

    [Fact]
    public void Existing_writer_prevents_first_validation_on_windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Write("busy.zip");
        using var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        using var reads = new PublicationIntegrityReads();
        Assert.Throws<IOException>(() => reads.BeginPass(default)(path));
        Assert.Equal(0, reads.HeldCount);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
