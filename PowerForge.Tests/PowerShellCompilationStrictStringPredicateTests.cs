namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    private const string GuardedStringPredicate = """
        param([string] $Text = '')
        function Test-Code {
            param([string] $Value)
            $pattern = '^[0-9]{2}$'
            if ($Value -match $pattern) { return $true } else { return $false }
        }
        try {
            if ($Text -eq '') { $Text = Read-Host 'Code' }
            if (Test-Code $Text) {
                "✅ $Text"
                exit 0
            } else {
                Write-Warning "Invalid: $Text"
                exit 1
            }
        } catch {
            "Error: $($Error[0]) (line $($_.InvocationInfo.ScriptLineNumber))"
            exit 2
        }
        """;

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictStringPredicateRoutesBooleanBranchesAndWarning()
    {
        using var fixture = ArtifactFixture.Create(GuardedStringPredicate);
        var build = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.GuardedPredicate",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(build.Succeeded, build.Error + Environment.NewLine + build.BuildOutput);
        Assert.False(build.Manifest!.RequiresPowerShellRuntime);
        var accepted = RunProcess(build.ArtifactPath!, "07");
        Assert.Equal((0, "✅ 07", ""), (accepted.ExitCode, accepted.StandardOutput.Trim(), accepted.StandardError));
        var rejected = RunProcess(build.ArtifactPath!, "7x");
        Assert.Equal((1, "WARNING: Invalid: 7x", ""), (rejected.ExitCode, rejected.StandardOutput.Trim(), rejected.StandardError));
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("$Value")]
    [InlineData("'[invalid'")]
    public void StrictStringPredicateRejectsUnprovenErrorSourcesInObservedTryBlock(string pattern)
    {
        using var fixture = ArtifactFixture.Create(GuardedStringPredicate.Replace("'^[0-9]{2}$'", pattern));
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, item => item.Message.Contains("Typed indexing", StringComparison.Ordinal));
    }
}