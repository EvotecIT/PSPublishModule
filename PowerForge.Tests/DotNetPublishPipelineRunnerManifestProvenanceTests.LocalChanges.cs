namespace PowerForge.Tests;

public sealed partial class DotNetPublishPipelineRunnerManifestProvenanceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidateCurrentSource_AllowsLocalChangesPresentWhenProvenanceWasRead(bool editAfterRead)
    {
        var root = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RunGit(root, "init");
            RunGit(root, "config user.name \"PowerForge Tests\"");
            RunGit(root, "config user.email \"powerforge-tests@example.invalid\"");
            var source = Path.Combine(root, "Source.cs");
            File.WriteAllText(source, "internal sealed class Source { }");
            RunGit(root, "add Source.cs");
            RunGit(root, "commit -m \"test source\"");
            File.WriteAllText(source, "internal sealed class LocalEdit { }");

            DotNetPublishPipelineRunner.SourceProvenance provenance =
                DotNetPublishPipelineRunner.ReadSourceProvenance(root);

            Assert.True(provenance.Dirty);
            Assert.False(provenance.HasIntegrityFailure);
            Assert.Contains("Source.cs", provenance.DirtyPaths);
            if (!editAfterRead)
            {
                provenance.ValidateCurrentSource();
                return;
            }

            File.WriteAllText(source, "internal sealed class EditedDuringTheRun { }");
            var exception = Assert.Throws<InvalidOperationException>(() => provenance.ValidateCurrentSource());
            Assert.Contains("Source.cs", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
                    file.Attributes = FileAttributes.Normal;
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
