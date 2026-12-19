namespace PowerForge.Tests;

public sealed class SignedFileCacheTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("pf-sign-");
    private readonly SignedFileCache cache = new();
    private int calls;

    private string Input(string name, string content = "source")
    {
        var path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Sign(string path)
    {
        Interlocked.Increment(ref calls);
        File.AppendAllText(path, "-signed");
        return path;
    }

    private static string Verify(string path)
    {
        Assert.EndsWith("-signed", File.ReadAllText(path));
        return path;
    }

    [Fact]
    public void TwoHundredPackagesAndModuleShareOnlyIdenticalInputs()
    {
        var paths = Enumerable.Range(0, 201).Select(i => Input($"{i}/Common.dll", $"target-{i % 3}")).ToArray();
        int hits = 0;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 6 }, path =>
        {
            Assert.Equal(path, cache.Sign(path, "cert1", Sign, Verify, out bool reused));
            if (reused) Interlocked.Increment(ref hits);
        });
        Assert.Equal(3, calls);
        Assert.Equal(198, hits);
        for (int i = 0; i < paths.Length; i++)
            Assert.Equal($"target-{i % 3}-signed", File.ReadAllText(paths[i]));
    }

    [Fact]
    public void ChangedBytesPolicyFormatAndScriptsNeverCollide()
    {
        cache.Sign(Input("1/A.dll"), "one", Sign, Verify, out _);
        cache.Sign(Input("2/A.dll", "other"), "one", Sign, Verify, out _);
        cache.Sign(Input("A.exe"), "one", Sign, Verify, out _);
        cache.Sign(Input("A.dll"), "two", Sign, Verify, out _);
        cache.Sign(Input("A.ps1"), "one", Sign, Verify, out _);
        cache.Sign(Input("B.ps1"), "one", Sign, Verify, out _);
        Assert.Equal(6, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletedOrModifiedOutputIsNeverTrusted(bool delete)
    {
        var source = Input("A.dll");
        cache.Sign(source, "one", Sign, Verify, out _);
        if (delete) File.Delete(source);
        else File.WriteAllText(source, "unrelated-signed");
        var target = Input("B.dll");
        cache.Sign(target, "one", Sign, Verify, out bool hit);
        Assert.False(hit);
        Assert.Equal("source-signed", File.ReadAllText(target));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void FailedVerificationLeavesOriginalIntactAndCleansStaging()
    {
        cache.Sign(Input("A.dll"), "one", Sign, Verify, out _);
        var target = Input("B.dll");
        Assert.Throws<InvalidDataException>(() =>
            cache.Sign(target, "one", Sign, _ => throw new InvalidDataException(), out _));
        Assert.Equal("source", File.ReadAllText(target));
        Assert.Equal(2, root.GetFiles().Length);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void DenialAndConcurrentInputChangeDoNotPoisonNextAttempt()
    {
        var file = Input("A.dll");
        Assert.Throws<UnauthorizedAccessException>(() =>
            cache.Sign(file, "one", _ => throw new UnauthorizedAccessException(), Verify, out _));
        Assert.Throws<IOException>(() => cache.Sign(file, "one", p =>
        {
            File.WriteAllText(file, "changed");
            return Sign(p);
        }, Verify, out _));
        Assert.Equal("changed", File.ReadAllText(file));
        cache.Sign(Input("B.dll"), "one", Sign, Verify, out bool hit);
        Assert.False(hit);
        Assert.Equal(2, root.GetFiles().Length);
    }

    [Fact]
    public void ReplacingStagedCopyDuringVerificationCannotChangeTheExpectedDigest()
    {
        cache.Sign(Input("A.dll"), "one", Sign, Verify, out _);
        var target = Input("B.dll");
        Assert.Throws<IOException>(() => cache.Sign(target, "one", Sign, path =>
        {
            File.WriteAllText(path, "unrelated-signed");
            return Verify(path);
        }, out _));
        Assert.Equal("source", File.ReadAllText(target));
        Assert.Equal(2, root.GetFiles().Length);
    }

    [Fact]
    public void ResumeAfterFailureRevalidatesAndRejectsChangedCheckpoint()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Path.Combine(root.FullName, "retry");
        var first = new SignedFileCache(folder);
        var original = Input("A.dll");
        first.Sign(original, "cert", Sign, Verify, out _);
        Assert.Throws<IOException>(() => first.Sign(Input("failure.dll", "other"), "cert",
            _ => throw new IOException("timestamp failure"), Verify, out _));
        File.Delete(original);
        first.Sign(Input("another.dll"), "cert", Sign, Verify, out bool recovered);
        Assert.True(recovered);
        var retry = new SignedFileCache(folder);
        retry.Sign(Input("B.dll"), "cert", Sign, Verify, out bool reused);
        Assert.True(reused);
        Assert.Equal(1, calls);
        var payload = Assert.Single(Directory.GetFiles(folder, "payload", SearchOption.AllDirectories));
        File.WriteAllText(payload, "unrelated-signed");
        var target = Input("C.dll");
        Assert.Throws<InvalidDataException>(() =>
            new SignedFileCache(folder).Sign(target, "cert", Sign, Verify, out _));
        Assert.Equal("source", File.ReadAllText(target));
        Assert.Equal(1, calls);
    }

    public void Dispose() => root.Delete(true);
}
