using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [InlineData("$x = 'a,,b'.Split(','); $x; $x.Count; $x = 'a,,b'; $x.Count; $x.Split(',', 2)[-1]; $x.Split(',')[9]; 'done'", "a\n\nb\n3\n1\n,b\ndone")]
    [InlineData("function Test-Empty($value) { return $null -eq $value }; Test-Empty 42", "False")]
    [InlineData("function Test-Empty($value) { return $null -eq $value }; Test-Empty $null", "True")]
    public void StrictValuesRunWithoutPowerShell(string source, string expected)
    {
        using var fixture = ArtifactFixture.Create(source);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.StrictValues",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.True(result.Manifest!.DependencyClosureVerified);
        Assert.False(result.Manifest.RequiresPowerShellRuntime);
        Assert.False(result.Manifest.UsesPowerShellRuntimeFallback);
        var actual = RunProcess(result.ArtifactPath!);
        Assert.Equal((0, expected, string.Empty),
            (actual.ExitCode, actual.StandardOutput.Replace("\r\n", "\n").TrimEnd(), actual.StandardError));
    }

    [Theory]
    [InlineData("'a'.Split(',')[9].Split(','); 'done'")]
    [InlineData("param($value) $value")]
    [InlineData("$x = 'a,b'.Split(','); if ($true) { $x = 'a' }; $x.Count")]
    [InlineData("function Convert-Value($arg) { return [int]$arg }; Convert-Value '42'")]
    public void StrictValuesRejectUnprovenConversions(string source)
    {
        using var fixture = ArtifactFixture.Create(source);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.UnknownValues",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true));
        Assert.False(result.Succeeded);
        Assert.Null(result.ArtifactPath);
    }
}
