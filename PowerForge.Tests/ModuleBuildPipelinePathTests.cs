namespace PowerForge.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class ModuleBuildPipelinePathTests
{
    [CaseSensitiveTempFact]
    public void StageToStagingAllowsCaseDistinctOutput()
    {
        using var fixture = PowerShellCompilationWorkspace.Create(keep: false);
        var source = Directory.CreateDirectory(Path.Combine(fixture.Path, "powerforge")).FullName;
        var staging = Path.Combine(fixture.Path, "PowerForge", "build");
        File.WriteAllText(Path.Combine(source, "payload.txt"), "module payload");

        var result = ModuleBuildPipelineFactory.Create(new NullLogger()).StageToStaging(new ModuleBuildSpec
        {
            Name = "SampleModule",
            SourcePath = source,
            StagingPath = staging,
            SkipDotNetBuild = true
        });

        Assert.Equal(staging, result.StagingPath);
        Assert.Equal("module payload", File.ReadAllText(Path.Combine(staging, "payload.txt")));
    }

    [UnixSourcePathFact]
    public void StageToStagingRejectsAnOutputAliasIntoTheSource()
    {
        using var fixture = PowerShellCompilationWorkspace.Create(keep: false);
        var source = Directory.CreateDirectory(Path.Combine(fixture.Path, "source")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        var alias = Path.Combine(fixture.Path, "destination-link");
        Directory.CreateSymbolicLink(alias, nested);

        var error = Assert.Throws<InvalidOperationException>(() =>
            ModuleBuildPipelineFactory.Create(new NullLogger()).StageToStaging(new ModuleBuildSpec
            {
                Name = "SampleModule",
                SourcePath = source,
                StagingPath = Path.Combine(alias, "staging"),
                SkipDotNetBuild = true
            }));

        Assert.Contains("Staging path must not be under SourcePath", error.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(nested));
    }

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
