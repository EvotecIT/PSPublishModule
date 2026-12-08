namespace PowerForge.Tests;

public sealed class PathContainmentCallerTests
{
    [Fact]
    public void ArtifactRebase_KeepsUnixFileNamesThatLookLikeWindowsDrives()
    {
        if (OperatingSystem.IsWindows())
            return;

        var baseDirectory = Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(baseDirectory, ".staging");
        var output = Path.Combine(baseDirectory, "out");
        Directory.CreateDirectory(staging);
        try
        {
            var staged = Path.Combine(staging, "a:b.txt");
            File.WriteAllText(staged, "payload");

            Assert.Equal(Path.Combine(output, "a:b.txt"), PowerShellArtifactSetPublisher.RebasePath(staged, staging, output));
            Assert.Throws<InvalidOperationException>(() =>
                PowerShellArtifactSetPublisher.RebasePath(Path.Combine(baseDirectory, "sibling.txt"), staging, output));
        }
        finally
        {
            try { Directory.Delete(baseDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ReparsePointWalk_AcceptsAPathBoundedByAFileSystemRoot()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var path = Path.Combine(root, "pf-missing-" + Guid.NewGuid().ToString("N"), "app");

        DotNetPublishPipelineRunner.EnsureNoReparsePointsInExistingPath(path, root, "Bundle output");
    }
}
