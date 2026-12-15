namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("-File | Where-Object Extension -eq '.txt' | Select-Object -ExpandProperty Name")]
    [InlineData("-Directory | Where-Object -Property Name -cne 'skip' | Select-Object -ExpandProperty FullName")]
    [InlineData("-Attributes Hidden | Select-Object -ExpandProperty Name")]
    [InlineData("-Hidden | Where-Object Name -ne 'skip' | Select-Object -ExpandProperty FullName")]
    public void StrictFilePipeline_MatchesRecursivePowerShellOutput(string stages)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path)\nGet-ChildItem -Path $Path -Recurse " + stages);
        var root = Path.Combine(fixture.RootPath, "data");
        var hidden = OperatingSystem.IsWindows() ? "hidden" : ".hidden";
        foreach (var name in new[] { "visible", hidden, "skip" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name));
            if (name == hidden && OperatingSystem.IsWindows()) folder.Attributes |= FileAttributes.Hidden;
            foreach (var leaf in new[] { "entry.TXT", "other.csv", hidden + ".txt" })
            {
                var path = Path.Combine(folder.FullName, leaf);
                File.WriteAllText(path, name);
                if (leaf.StartsWith(hidden, StringComparison.Ordinal) && OperatingSystem.IsWindows())
                    File.SetAttributes(path, FileAttributes.Hidden);
            }
        }
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "RecursiveFilePipeline", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var reference = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-File", fixture.ScriptPath, root);
        var actual = RunProcess(result.ArtifactPath!, root);
        Assert.Equal(0, reference.ExitCode);
        Assert.Empty(reference.StandardError);
        Assert.NotEmpty(reference.StandardOutput);
        Assert.Equal(0, actual.ExitCode);
        Assert.Empty(actual.StandardError);
        Assert.Equal(reference.StandardOutput, actual.StandardOutput);
    }

    [Theory]
    [InlineData("-Directory -File")]
    [InlineData("-Hidden:$false")]
    [InlineData("-Attributes Hidden+Directory")]
    [InlineData("-File | Where-Object Extension -eq $Path")]
    public void StrictFilePipeline_RejectsUnprovenFilters(string stages)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path)\nGet-ChildItem -Path $Path -Recurse " +
            stages + " | Select-Object -ExpandProperty Name");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        });
        Assert.False(check.CanProceed);
    }
}
