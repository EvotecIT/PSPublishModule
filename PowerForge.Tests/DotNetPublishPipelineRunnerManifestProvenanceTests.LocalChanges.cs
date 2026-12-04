namespace PowerForge.Tests;

public sealed partial class DotNetPublishPipelineRunnerManifestProvenanceTests
{
    [Theory]
    [InlineData("Source.cs", "LocalEdit", false)]
    [InlineData("Source.cs", "EditedDuringTheRun", true)]
    [InlineData("Source.cs", "Source", true)]
    [InlineData(" local.cs", "LocalEdit", false)]
    [InlineData(" local.cs", "EditedDuringTheRun", true)]
    public void ValidateCurrentSource_AllowsUnchangedLocalEditsOnly(string localFile, string finalClassName, bool shouldBlock)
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
            source = Path.Combine(root, localFile);
            File.WriteAllText(source, "internal sealed class LocalEdit { }");

            DotNetPublishPipelineRunner.SourceProvenance provenance =
                DotNetPublishPipelineRunner.ReadSourceProvenance(root);

            Assert.True(provenance.Dirty);
            Assert.False(provenance.HasIntegrityFailure);
            Assert.Contains(localFile, provenance.DirtyPaths);
            File.WriteAllText(source, $"internal sealed class {finalClassName} {{ }}");
            if (!shouldBlock)
            {
                provenance.ValidateCurrentSource();
                return;
            }

            var exception = Assert.Throws<InvalidOperationException>(() => provenance.ValidateCurrentSource());
            Assert.Contains(localFile, exception.Message, StringComparison.Ordinal);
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
