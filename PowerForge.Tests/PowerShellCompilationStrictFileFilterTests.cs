namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictDateFilterPreservesCutoffAndCaughtErrorLine()
    {
        using var fixture = ArtifactFixture.Create("""
            param([string] $Path, [int] $Days = 30)
            try {
                $cutoff = (Get-Date).AddDays(-$Days)
                Get-ChildItem -Path $Path -Recurse | Where-Object { $_.LastWriteTime -le $cutoff } |
                    Select-Object -ExpandProperty Name
            } catch {
                "$($Error[0]) (line $($_.InvocationInfo.ScriptLineNumber))"
                exit 1
            }
            """);
        var tree = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "tree")).FullName;
        var old = Path.Combine(tree, "old.txt");
        File.WriteAllText(old, "old");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-365));
        File.WriteAllText(Path.Combine(tree, "new.txt"), "new");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "DateFilter", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        var run = RunProcess(result.ArtifactPath!, tree);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("old.txt", run.StandardOutput.TrimEnd());
        var failed = RunProcess(result.ArtifactPath!, tree, "2147483647");
        Assert.Equal(1, failed.ExitCode);
        Assert.Contains("AddDays", failed.StandardOutput);
        Assert.EndsWith("(line 3)", failed.StandardOutput.TrimEnd());
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictFileFiltersApplySuffixesWithoutPruningDirectories()
    {
        using var fixture = ArtifactFixture.Create("""
            param([string] $Path)
            Get-ChildItem -Path $Path -File -Recurse -Include *.ps1,*.txt -Exclude *.Tests.ps1 |
                Select-Object -ExpandProperty Name
            """);
        var tree = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "tree")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(tree, "src")).FullName;
        File.WriteAllText(Path.Combine(tree, "main.PS1"), "");
        File.WriteAllText(Path.Combine(tree, "main.Tests.ps1"), "");
        File.WriteAllText(Path.Combine(nested, "readme.txt"), "");
        File.WriteAllText(Path.Combine(nested, "other.md"), "");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "FileFilter", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        var run = RunProcess(result.ArtifactPath!, tree);
        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StandardError);
        Assert.Equal("main.PS1\nreadme.txt", run.StandardOutput.Replace("\r\n", "\n").TrimEnd());
    }
}
