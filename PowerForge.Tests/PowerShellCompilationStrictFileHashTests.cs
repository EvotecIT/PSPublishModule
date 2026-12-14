namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [Trait("Category", "PowerShellCompilerGate")]
    [InlineData("SHA256", "Path")]
    [InlineData("SHA512", "LiteralPath")]
    public void StrictFileHash_PreservesDigestAndGuardFailure(string algorithm, string parameter)
    {
        using var fixture = ArtifactFixture.Create($$"""
            param([string]$Path)
            try {
                if (-not (Test-Path -{{parameter}} $Path -PathType Leaf)) { throw "missing $Path" }
                $result = Get-FileHash -{{parameter}} $Path -Algorithm {{algorithm}}
                "digest=$($result.hAsH)"
                exit 0
            } catch {
                "$($Error[0]) at $($_.InvocationInfo.ScriptLineNumber)"
                exit 1
            }
            """);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "GuardedHash", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var file = Path.Combine(fixture.RootPath, parameter == "Path" ? "test data.bin" : "[data].bin");
        byte[] bytes = { 0, 1, 128, 255 };
        File.WriteAllBytes(file, bytes);
        var expected = Convert.ToHexString(algorithm == "SHA256"
            ? System.Security.Cryptography.SHA256.HashData(bytes)
            : System.Security.Cryptography.SHA512.HashData(bytes));
        var run = RunProcess(result.ArtifactPath!, file);
        Assert.Equal((0, "digest=" + expected, string.Empty), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError));
        foreach (var invalid in new[] { file + ".missing", fixture.RootPath })
        {
            var failure = RunProcess(result.ArtifactPath!, invalid);
            Assert.Equal((1, "missing " + invalid + " at 3", string.Empty),
                (failure.ExitCode, failure.StandardOutput.Trim(), failure.StandardError));
        }
    }

    [Theory]
    [InlineData("", "Get-FileHash $Path", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path $Path -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'other'", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path $Path -PathType Leaf)) { throw 'missing' }", "Get-FileHash -LiteralPath $Path", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path $Path -PathType Leaf)) { throw 'missing' }", "Get-FileHash $Path -Algorithm $Name", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path $Path -PathType Leaf)) { throw 'missing' }", "Get-FileHash $Path", "$r")]
    [InlineData("if (!(Test-Path $Path -PathType Leaf)) { throw 'missing' }", "Get-FileHash $Path", "\"$($r.Path)\"")]
    public void StrictFileHash_RejectsUnprovenInputsAndResultEscape(string guard, string command, string output)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path,[string]$Name) try { " +
            guard + "\n$r = " + command + "\n" + output + "\n} catch { exit 1 }");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, item => item.Message.Contains("Get-FileHash", StringComparison.OrdinalIgnoreCase));
    }
}
