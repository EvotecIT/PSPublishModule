using System.IO.Compression;

namespace PowerForge.Tests;

public sealed partial class ArtefactBuilderDeliveryLayoutTests
{
    [Fact]
    public void ArchiveCleanupWarnsWhenListingFails()
    {
        using var fixture = new Fixture();
        var warnings = new List<string>();
        ArtefactBuilder.CleanArchiveFiles(Path.Combine(fixture.Root, "missing", "A.zip"), Array.Empty<string>(), warnings.Add);
        Assert.Contains("missing", Assert.Single(warnings));
    }

    [Fact]
    public void RebuildPreservesRecoveryAndCaseDistinctSiblingEvidence()
    {
        using var fixture = new Fixture();
        var segment = fixture.Segment(ArtefactType.Packed);
        string archive = fixture.Build(segment).OutputPath;
        string recovery = Directory.CreateDirectory(Path.Combine(fixture.Output, ".pf-" + Guid.NewGuid().ToString("N"))).FullName;
        string backup = Path.Combine(recovery, "previous");
        File.WriteAllText(backup, "original");
        string sibling = Path.ChangeExtension(archive, archive.EndsWith(".zip", StringComparison.Ordinal) ? ".ZIP" : ".zip");
        bool distinct = !File.Exists(sibling);
        if (distinct)
        {
            File.Copy(archive, sibling);
            File.WriteAllText(sibling + ".signing.json", "other");
        }
        File.WriteAllText(archive + ".signing.json", "stale");
        fixture.Build(segment);
        Assert.False(File.Exists(archive + ".signing.json"));
        if (distinct) Assert.Equal("other", File.ReadAllText(sibling + ".signing.json"));
        Assert.Equal("original", File.ReadAllText(backup));
        Assert.Equal(recovery, Assert.Single(Directory.GetDirectories(fixture.Output, ".pf-*")));
    }

    [Fact]
    public void ReplacingArchiveRemovesItsStaleEvidenceOnly()
    {
        using var fixture = new Fixture();
        var segment = fixture.Segment(ArtefactType.Packed);
        string archive = fixture.Build(segment).OutputPath;
        string other = Path.Combine(fixture.Output, "other.ZIP");
        File.Copy(archive, other);
        File.WriteAllText(other + ".signing.json", "other");
        File.WriteAllText(archive + ".signing.json", "stale");
        fixture.Build(segment);
        Assert.False(File.Exists(archive + ".signing.json"));
        Assert.Equal("other", File.ReadAllText(other + ".signing.json"));
    }

    [Fact]
    public void ConcurrentBuildsUseIndependentWorkspacesAndPromoteReadOnlyOutputs()
    {
        using var first = new Fixture();
        using var second = new Fixture();
        void Run(Fixture fixture)
        {
            string stale = Path.Combine(fixture.Output, "stale.txt");
            File.WriteAllText(stale, "previous");
            File.SetAttributes(stale, FileAttributes.ReadOnly);
            var result = fixture.Build(fixture.Segment(ArtefactType.Unpacked));
            Assert.Equal(fixture.Output, result.OutputPath);
            Assert.False(File.Exists(stale));
            Assert.True(File.Exists(Path.Combine(Assert.Single(result.Modules).Path, "DemoModule.psm1")));
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Root, ".pf-*"));
        }
        Parallel.Invoke(() => Run(first), () => Run(second));
    }

    [Fact]
    public void LockedCleanupReportsRetainedPathWithoutMaskingSigningFailure()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var logger = new BufferedLogger();
        FileStream? locked = null;
        try
        {
            var failure = Assert.Throws<InvalidDataException>(() => new ArtefactBuilder(logger).BuildWithFinalizer(
                fixture.Segment(ArtefactType.Unpacked), fixture.Root, fixture.Staging, "DemoModule", "1.2.3", null,
                Array.Empty<RequiredModuleReference>(), finalizePackedArtefact: context =>
                {
                    locked = File.OpenRead(context.EntryPointPath);
                    throw new InvalidDataException("signing blocked");
                }, delivery: fixture.Delivery));
            Assert.Equal("signing blocked", failure.Message);
            string retained = Assert.Single(Directory.GetDirectories(fixture.Root, ".pf-*"));
            Assert.Contains(logger.Entries, entry => entry.Message.Contains(retained, StringComparison.Ordinal));
        }
        finally { locked?.Dispose(); }
    }

    [Theory]
    [InlineData(ArtefactType.Unpacked, false)]
    [InlineData(ArtefactType.Script, false)]
    [InlineData(ArtefactType.Unpacked, true)]
    public void FailedFinalizationOrEvidenceMovePreservesPreviousBuild(ArtefactType type, bool failMove)
    {
        using var fixture = new Fixture();
        string previous = Path.Combine(fixture.Output, "previous.txt");
        File.WriteAllText(previous, "good");
        if (failMove) Directory.CreateDirectory(fixture.Output + ".signing.json");
        var segment = fixture.Segment(type);
        segment.Configuration.Layout = ArtefactLayout.Module;
        bool reached = false;
        var error = Record.Exception(() => new ArtefactBuilder(new NullLogger()).BuildWithFinalizer(
            segment, fixture.Root, fixture.Staging, "DemoModule", "1.2.3", null,
            Array.Empty<RequiredModuleReference>(), finalizePackedArtefact: context =>
            {
                Assert.Equal("good", File.ReadAllText(previous));
                Assert.True(File.Exists(context.EntryPointPath));
                reached = true;
                if (!failMove) throw new InvalidDataException("signature rejected");
                Assert.Equal(fixture.Output, context.OutputPath);
                string evidence = context.PendingOutputPath + ".signing.json";
                File.WriteAllText(evidence, "{}");
                return new[] { evidence };
            }, delivery: fixture.Delivery));
        Assert.True(reached, error?.ToString());
        if (failMove) Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        else Assert.IsType<InvalidDataException>(error);
        Assert.Equal("good", File.ReadAllText(previous));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Root, ".pf-*"));
    }

    [Fact]
    public void LockedArchiveRestoresMatchingEvidence()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var segment = fixture.Segment(ArtefactType.Packed);
        string archive = fixture.Build(segment).OutputPath;
        string sidecar = archive + ".signing.json";
        File.WriteAllText(sidecar, "previous");
        byte[] expected = File.ReadAllBytes(archive);
        using (File.Open(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = Record.Exception(() => new ArtefactBuilder(new NullLogger()).BuildWithFinalizer(
                segment, fixture.Root, fixture.Staging, "DemoModule", "1.2.3", null,
                Array.Empty<RequiredModuleReference>(), finalizePackedArtefact: context =>
                {
                    Assert.Equal(archive, context.OutputPath);
                    Assert.NotEqual(archive, context.PendingOutputPath);
                    string pending = context.PendingOutputPath + ".signing.json";
                    File.WriteAllText(pending, "new evidence");
                    return new[] { pending };
                }, delivery: fixture.Delivery));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }
        Assert.Equal(expected, File.ReadAllBytes(archive));
        Assert.Equal("previous", File.ReadAllText(sidecar));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Output, ".pf-*"));
    }

    [Fact]
    public void LockedSourceDoesNotDestroyExistingZip()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        string zip = Path.Combine(fixture.Output, "good.zip");
        ArtefactBuilder.CreateZipFromDirectoryContents(fixture.Staging, zip);
        byte[] previous = File.ReadAllBytes(zip);
        using var locked = File.Open(Path.Combine(fixture.Staging, "DemoModule.psm1"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => ArtefactBuilder.CreateZipFromDirectoryContents(fixture.Staging, zip));
        Assert.Equal(previous, File.ReadAllBytes(zip));
        Assert.Empty(Directory.GetFiles(fixture.Output, ".pf-*"));
    }

    [Theory]
    [InlineData(ArtefactType.Packed, ArtefactLayout.Module)]
    [InlineData(ArtefactType.Unpacked, ArtefactLayout.Module)]
    [InlineData(ArtefactType.Packed, ArtefactLayout.Delivery)]
    [InlineData(ArtefactType.Unpacked, ArtefactLayout.Delivery)]
    public void Build_FinalizesCompleteLayoutAfterExtraCopies(ArtefactType type, ArtefactLayout layout)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "Support"));
        File.WriteAllText(Path.Combine(fixture.Root, "Support", "Bootstrap.ps1"), "runtime");
        var segment = fixture.Segment(type);
        segment.Configuration.Layout = layout;
        segment.Configuration.DestinationFilesRelative = true;
        segment.Configuration.FilesOutput =
        [
            new ArtefactCopyMapping
            {
                Source = Path.Combine(fixture.Root, "Support", "Bootstrap.ps1"),
                Destination = "Diagnostics/Bootstrap.ps1"
            }
        ];
        int finalized = 0;

        var result = new ArtefactBuilder(new NullLogger()).BuildWithFinalizer(segment,
            fixture.Root, fixture.Staging, "DemoModule", "1.2.3", null,
            Array.Empty<RequiredModuleReference>(), finalizePackedArtefact: context =>
            {
                finalized++;
                Assert.Equal(type, context.ArtefactType);
                Assert.True(File.Exists(context.ManifestPath));
                string helper = Path.Combine(context.RootPath, "Diagnostics", "Bootstrap.ps1");
                Assert.Equal("runtime", File.ReadAllText(helper));
                File.WriteAllText(helper, "finalized runtime");
                return null;
            }, delivery: fixture.Delivery);

        Assert.Equal(1, finalized);
        if (type == ArtefactType.Packed)
        {
            using var zip = ZipFile.OpenRead(result.OutputPath);
            using var reader = new StreamReader(zip.GetEntry("Diagnostics/Bootstrap.ps1")!.Open());
            Assert.Equal("finalized runtime", reader.ReadToEnd());
        }
        else
        {
            Assert.Equal("finalized runtime", File.ReadAllText(Path.Combine(result.OutputPath, "Diagnostics", "Bootstrap.ps1")));
        }
    }

    [Fact]
    public void Build_UnpackedFinalizationScopesCopiedFilesInRetainedDirectory()
    {
        using var fixture = new Fixture();
        string source = Path.Combine(fixture.Root, "Support");
        string destination = Path.Combine(fixture.Output, "Diagnostics");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "Bootstrap.ps1"), "runtime");
        File.WriteAllText(Path.Combine(destination, "Bootstrap.ps1"), "stale");
        string retained = Path.Combine(fixture.Output, "Caller.ps1");
        File.WriteAllText(retained, "caller owned");
        var segment = fixture.Segment(ArtefactType.Unpacked);
        segment.Configuration.DoNotClear = true;
        segment.Configuration.DestinationDirectoriesRelative = true;
        segment.Configuration.DirectoryOutput =
        [
            new ArtefactCopyMapping { Source = source, Destination = "Diagnostics" }
        ];

        _ = new ArtefactBuilder(new NullLogger()).BuildWithFinalizer(segment,
            fixture.Root, fixture.Staging, "DemoModule", "1.2.3", null,
            Array.Empty<RequiredModuleReference>(), finalizePackedArtefact: context =>
            {
                string copied = Path.Combine(destination, "Bootstrap.ps1");
                Assert.Contains(copied, context.FinalizationFilePaths!);
                Assert.DoesNotContain(retained, context.FinalizationFilePaths!);
                foreach (string file in context.FinalizationFilePaths!.Where(path => path.EndsWith(".ps1", StringComparison.Ordinal)))
                    File.AppendAllText(file, " finalized");
                return null;
            }, delivery: fixture.Delivery);

        Assert.Equal("runtime finalized", File.ReadAllText(Path.Combine(destination, "Bootstrap.ps1")));
        Assert.Equal("caller owned", File.ReadAllText(retained));
    }
}
