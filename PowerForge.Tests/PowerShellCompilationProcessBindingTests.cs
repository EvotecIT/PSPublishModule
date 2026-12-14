using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void Build_StrictExecutableBindsNamedBeforePositionalRegardlessOfOrder()
    {
        using var fixture = ArtifactFixture.Create(
            "param([Alias('F')][string]$First, [string]$Second) \"$First/$Second\"");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "MixedBinding", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);

        foreach (var args in new[]
        {
            new[] { "B", "-First", "A" }, new[] { "-First", "A", "B" },
            new[] { "B", "--F=A" }, new[] { "A", "-Second", "B" }
        })
        {
            var run = RunProcess(result.ArtifactPath!, args);
            Assert.Equal((0, "A/B", ""), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
        }
        var literal = RunProcess(result.ArtifactPath!, "A", "--", "-First");
        Assert.Equal("A/-First", literal.StandardOutput.Trim());
        var duplicate = RunProcess(result.ArtifactPath!, "-First", "A", "-F", "B");
        Assert.Equal(1, duplicate.ExitCode);
        Assert.Contains("more than once", duplicate.StandardError);
    }

    [Fact]
    public void Build_StrictExecutableConvertsPowerShellNumbers()
    {
        using var fixture = ArtifactFixture.Create(
            "param([int]$N, [uint32]$U) \"$N/$U\"");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "NumberBinding", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);

        // PowerShell 7.6 binds strings to the declared parameter types before invocation.
        foreach (var (value, expected) in new[]
        {
            ("0x10", "16"), ("1KB", "1024"), ("1.5", "2"), ("2.5", "2"), ("-1.5", "-2"),
            ("1.49999999999999999", "2"), ("0.50000000000000001", "0"), ("1e2", "100"), ("0b101", "5"), ("0b11111111", "-1"), ("0xFFFFFFFF", "-1"),
            ("0.00146484374999999999999KB", "2"), ("1.5kb", "1536"), ("-0x10", "-16"), ("-2147483648", "-2147483648")
        })
        {
            var run = RunProcess(result.ArtifactPath!, "-N", value, "-U", "0xFFFFFFFF");
            Assert.Equal((0, expected + "/4294967295", ""), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
        }
        foreach (var (parameter, value) in new[]
        {
            ("-N", "2147483648"), ("-N", "2147483647.4999999999"), ("-N", "0b102"), ("-N", "1 KB"), ("-N", "1TB"),
            ("-U", "-1"), ("-U", "4294967296")
        })
        {
            var run = RunProcess(result.ArtifactPath!, parameter, value);
            Assert.Equal(1, run.ExitCode);
            Assert.Contains(value, run.StandardError);
        }
    }

    [Fact]
    public void Build_StrictExecutableBindsPaddedHexAtDestinationWidth()
    {
        using var fixture = ArtifactFixture.Create("param([long]$Wide, [uint64]$Unsigned) \"$Wide/$Unsigned\"");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "WideBinding", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        const string padded = "0x0FFFFFFFFFFFFFFFF";
        var run = RunProcess(result.ArtifactPath!, "-Wide", padded, "-Unsigned", padded);
        Assert.Equal((0, "-1/18446744073709551615", ""), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError));
        foreach (var invalid in new[] { padded + "F", padded + "KB" })
        {
            var rejected = RunProcess(result.ArtifactPath!, "-Wide", invalid);
            Assert.Equal(1, rejected.ExitCode);
            Assert.Contains(invalid, rejected.StandardError);
        }
    }

    [Fact]
    public void Build_StrictExecutableBindsRealNumberLiteralsAndDecimalTrailingSigns()
    {
        using var fixture = ArtifactFixture.Create(
            "param([decimal]$Amount, [double]$Ratio, [long]$Wide) \"$Amount/$Ratio/$Wide\"");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "RealBinding", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var run = RunProcess(result.ArtifactPath!, "-Amount", "1.2-", "-Ratio", "1.5KB");
        Assert.Equal((0, "-1.2/1536/0", ""), (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
        var tiny = RunProcess(result.ArtifactPath!, "-Ratio", "1e-30KB", "-Wide", "0xFFFFFFFF");
        Assert.Equal((0, "0/1.024E-27/-1", ""), (tiny.ExitCode, tiny.StandardOutput.Trim(), tiny.StandardError.Trim()));
    }
}
