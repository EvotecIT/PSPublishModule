using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void Build_GroupedScriptBlockStagesNestedInitializationAndKeepsItsScope()
    {
        using var fixture = ArtifactFixture.Create("""
            . ([scriptblock] { . "$PSScriptRoot/Initialize.ps1" })
            . ({ $script:startup += 1 })
            function Get-Startup { $script:startup }
            Export-ModuleMember -Function Get-Startup
            """, ".psm1");
        File.WriteAllText(Path.Combine(fixture.RootPath, "Initialize.ps1"), "$script:startup = 21");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Hybrid,
            OutputDirectory = fixture.OutputPath
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(d => d.Message)));
        var build = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
        Assert.True(build.Succeeded, build.Error + build.BuildOutput);
        var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-NonInteractive", "-Command",
            $"Import-Module '{build.ArtifactPath!.Replace("'", "''")}' -ErrorAction Stop; Get-Startup");
        Assert.Equal((0, "22", string.Empty), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
    }

    [Theory]
    [InlineData(". ($options.ScriptBlock)")]
    [InlineData(". ([string] { 'Initialize.ps1' })")]
    [InlineData(". ({ . $unknown })")]
    public void Resolve_GroupedScriptBlockDoesNotHideUnresolvedFiles(string load)
    {
        using var fixture = ArtifactFixture.Create(load, ".psm1");
        var error = Assert.Throws<InvalidOperationException>(() =>
            new PowerShellCompilationInputResolver().Resolve(fixture.ScriptPath));
        Assert.Contains("literal $PSScriptRoot path", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
