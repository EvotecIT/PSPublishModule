namespace PowerForge.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class ModuleBuildPipelinePathTests
{
    [UnixSourcePathFact]
    public void DefaultStagingRejectsTheAliasedSourceTree()
    {
        using var fixture = PowerShellCompilationWorkspace.Create(keep: false);
        var source = Directory.CreateDirectory(Path.Combine(fixture.Path, "source")).FullName;
        var physicalTemp = Directory.CreateDirectory(Path.Combine(source, "temp")).FullName;
        var alias = Path.Combine(fixture.Path, "source-link");
        Directory.CreateSymbolicLink(alias, source);
        var previousTemp = Environment.GetEnvironmentVariable("TMPDIR");
        try
        {
            Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(alias, "temp"));
            var pipeline = ModuleBuildPipelineFactory.Create(new NullLogger());
            var error = Assert.Throws<InvalidOperationException>(() => pipeline.StageToStaging(new ModuleBuildSpec
            {
                Name = "SampleModule",
                SourcePath = alias,
                SkipDotNetBuild = true
            }));

            Assert.Contains("Staging path must not be under SourcePath", error.Message);
            Assert.False(Directory.Exists(Path.Combine(physicalTemp, "PowerForge")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMPDIR", previousTemp);
        }
    }
}
