using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("$a=1,'two'; $a | Where-Object { $_ -gt 0 }", "stable-scalar array")]
    [InlineData("$a=1,2; $a[0]='two'; $a | Where-Object { $_ -gt 0 }", "stable-scalar array")]
    [InlineData("[string[]]$a='2','10'; $a | Sort-Object", "Sort-Object")]
    [InlineData("[string[]]$a='1','2'; $a | Measure-Object -Sum | Select-Object -ExpandProperty Sum", "Measure-Object -Sum")]
    [InlineData("[int[]]$a=@(); $a | Measure-Object -Average | Select-Object -ExpandProperty Average", "non-empty")]
    [InlineData("[int[]]$a=2,10; $a | sort", "Sort-Object")]
    public void Check_StrictLanguageExamplesRejectUnprovenStages(string source, string reason)
    {
        using var fixture = ArtifactFixture.Create(source);
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, item => item.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void Build_StrictLanguageExamplesDiagnosticSwitches()
    {
        using var fixture = ArtifactFixture.Create(
            "[CmdletBinding()]param([string]$Name='Alex'); Write-Verbose \"Hi $Name\"; Write-Debug 'details'; $Name");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.DiagnosticExample",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            // The observer verifies ABI metadata in the managed assembly.
            SingleFile = false
        });
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var observer = new PowerShellCompilationSemanticRuntimeFreeArtifactObserver();
        var observed = observer.Observe(PowerShellCompilationSemanticOracleCatalog.PowerShell76ProfileId, result,
            new[] { "-Verbose:$false" });
        Assert.Empty(observed.Verbose);
        Assert.Equal("details", Assert.Single(observed.Debug));
        var quiet = RunProcess(result.ArtifactPath!);
        Assert.Equal((0, "Alex", ""), (quiet.ExitCode, quiet.StandardOutput.Trim(), quiet.StandardError));
        var verbose = RunProcess(result.ArtifactPath!, "-Verbose", "-Name", "Taylor");
        Assert.Equal((0, "VERBOSE: Hi Taylor\nTaylor", ""), (verbose.ExitCode, verbose.StandardOutput.Replace("\r\n", "\n").Trim(), verbose.StandardError));
        var debug = RunProcess(result.ArtifactPath!, "-db");
        Assert.Equal((0, "DEBUG: details\nAlex", ""), (debug.ExitCode, debug.StandardOutput.Replace("\r\n", "\n").Trim(), debug.StandardError));
    }

    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("$a=1,2,3; $a | Where-Object { $_ -gt 1 }", "2\n3")]
    [InlineData("param([string]$Name='Alex') 'Hello {0}' -f $Name", "Hello Alex")]
    [InlineData("param([string]$Name='') $Name ?? 'missing'", "")]
    [InlineData("$a='Red','Blue','Orange'; $a | Where-Object Length -gt 3", "Blue\nOrange")]
    [InlineData("$first,$second=12,34; $second", "34")]
    [InlineData("for ([int]$i=1; $i -gt 0; $i--) { $unused,$I=0,2147483647; return (($i+1) -gt $i) }; return $false", "True")]
    [InlineData("$a=2,3,2,1; $a | Sort-Object -Descending -Unique", "3\n2\n1")]
    [InlineData("$null ?? 'fallback'", "fallback")]
    [InlineData("$a=2147483647,1; $a | Measure-Object -Sum | Select-Object -ExpandProperty Sum", "2147483648")]
    [InlineData("[string[]]$a=$null; $a | Measure-Object | Select-Object -ExpandProperty Count", "0")]
    [InlineData("$a=3,7,2; $a | Measure-Object -Average | Select-Object -ExpandProperty Average", "4")]
    [InlineData("$a=3,7,2; $a | Measure-Object -Maximum | Select-Object -ExpandProperty Maximum", "7")]
    [InlineData("$a=3,7,2; $a | Measure-Object -Minimum | Select-Object -ExpandProperty Minimum", "2")]
    [InlineData("1,2,3 | Where-Object { $_ -gt 1 } | Measure-Object | Select-Object -ExpandProperty Count", "2")]
    [InlineData("1,2,3 | Where-Object { $_ -gt 4 } | Measure-Object | Select-Object -ExpandProperty Count", "0")]
    [InlineData("1,2,3 | Where-Object { $_ -gt 1 } | Measure-Object -Sum | Select-Object -ExpandProperty Sum", "5")]
    [InlineData("1,2,3 | ForEach-Object { $_ } | Out-Null; 'after'", "after")]
    [InlineData("$a=3,3,7; $a | Measure-Object | Select-Object -ExpandProperty Count", "3")]
    [InlineData("$a='Red','','Blue'; $a | Measure-Object | Select-Object -ExpandProperty Count", "3")]
    [InlineData("[int[]]$a=3,1,1; $a | Sort-Object -Unique; $a", "1\n3\n3\n1\n1")]
    [InlineData("[string[]]$a=$null; $a | Where-Object Length -lt 0 | ForEach-Object { 'null record' }", "null record")]
    [InlineData("$a='Red','','Blue'; $a | Where-Object Length", "Red\nBlue")]
    public void Build_StrictLanguageExamples(string source, string expected)
    {
        using var fixture = ArtifactFixture.Create(source);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "PowerForge.LanguageExample",
            PowerShellCompilationArtifactKind.Executable, PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var run = RunProcess(result.ArtifactPath!);
        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.StandardError);
        Assert.Equal(expected, run.StandardOutput.Replace("\r\n", "\n").TrimEnd());
    }
}
