using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [InlineData("return [pscustomobject]@{ Name = 'Ada' }", "Name\n----\nAda")]
    [InlineData("[pscustomobject]@{A=\"x`ny\";B=2}", "A   B\n-   -\nx…  2")]
    [InlineData("param([string]$Name='Alpha') [pscustomobject]@{Name=$Name;Count=2;Allowed=$true}", "Name  Count Allowed\n----  ----- -------\nAlpha     2    True")]
    [InlineData("$row = [pscustomobject]@{Name='Ada'; Count=2}; $row.count", "2")]
    [InlineData("$rows = [pscustomobject]@{Name='Ada'}, [pscustomobject]@{Name='Grace'}; $rows.name", "Ada\nGrace")]
    [InlineData("$rows = @{Code=5}, @{code=7}; $rows.Code", "5\n7")]
    [InlineData("$row = ConvertFrom-Json -InputObject '{\"City\":\"Kraków\",\"Id\":2}'; $row.city", "Kraków")]
    [InlineData("$row = '{\"Id\":12345678910,\"HasItems\":true}' | ConvertFrom-Json; $row.HasItems", "True")]
    public void StrictRecordFieldsExecuteInSourceOrder(string source, string expected)
    {
        using var fixture = ArtifactFixture.Create(source);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "StrictRecord", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var run = RunProcess(result.ArtifactPath!);
        Assert.Equal((0, expected, string.Empty), (run.ExitCode, run.StandardOutput.Trim().Replace("\r\n", "\n"), run.StandardError.Trim()));
    }

    [Fact]
    public void StrictRecordPathsRetainHomeAndNormalizeUnixSeparators()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
            Assert.Equal(Path.Combine(home, "child"), PowerForge.Generated.Runtime.PowerShellStrictFileSystemReader.GetFullPath("~//child"));
        if (OperatingSystem.IsWindows()) return;
        using var fixture = ArtifactFixture.Create("1");
        var nested = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "data"));
        var actual = Path.Combine(nested.FullName, "value");
        var authored = Path.Combine(fixture.RootPath, @"data\value");
        File.WriteAllText(actual, "nested");
        Assert.Equal("nested", PowerForge.Generated.Runtime.PowerShellStrictFileSystemReader.ReadRaw(authored));
        File.WriteAllText(authored, "literal");
        Assert.Equal("nested", PowerForge.Generated.Runtime.PowerShellStrictFileSystemReader.ReadRaw(authored));
    }

    [Theory]
    [InlineData("[string]$text = Get-Content -Raw -LiteralPath $Path -Encoding UTF8 -ErrorAction Stop; $text", "One;\"Two;three\"\nżółć;PL")]
    [InlineData("$rows = Import-Csv -LiteralPath $Path -Header Title,Author -Delimiter ';'; foreach ($row in $rows) { Write-Output \"[$($row.Title)] [$($row.Author)]\" }", "[One] [Two;three]\n[żółć] [PL]")]
    public void StrictRecordFileCommandsReadLiteralPathsAndCatchMissingFiles(string body, string expected)
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path) try { " + body + "; exit 0 } catch { 'missing'; exit 1 }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "StrictFile", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        var file = Path.Combine(fixture.RootPath, "[data].txt");
        File.WriteAllText(file, "One;\"Two;three\"\nżółć;PL");
        var run = RunProcess(result.ArtifactPath!, file);
        Assert.Equal((0, expected, string.Empty), (run.ExitCode, run.StandardOutput.Trim().Replace("\r\n", "\n"), run.StandardError.Trim()));
        var missing = RunProcess(result.ArtifactPath!, file + ".missing");
        Assert.Equal((1, "missing", string.Empty), (missing.ExitCode, missing.StandardOutput.Trim(), missing.StandardError.Trim()));
    }

    [Theory]
    [InlineData("$r = [pscustomobject]@{Name='A'}; $r.Name='B'; $r.Name")]
    [InlineData("$r = [pscustomobject]@{Name='A'}; $r.Other")]
    [InlineData("$r = [pscustomobject]@{Name='A'}; $r")]
    [InlineData("$r = [pscustomobject]@{Count=8}, [pscustomobject]@{Count=9}; $r.Count")]
    [InlineData("$r = ConvertFrom-Json -InputObject '{\"Name\":\"A\",\"Name\":\"B\"}'; $r.Name")]
    public void StrictRecordsRejectMutationEscapeAndAmbiguity(string source)
    {
        using var fixture = ArtifactFixture.Create(source);
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        });
        Assert.False(check.CanProceed);
    }
}

public sealed partial class PowerShellCompilationSemanticOracleTests
{
    [PinnedSemanticHostFact]
    public void StrictRecordFieldsPreserveNamesTypesAndOrderAcrossHosts()
    {
        using var fixture = OracleFixture.Create("param([string]$Name) [pscustomobject]@{Name=$Name;Count=2;Allowed=$true}");
        var observer = new PowerShellCompilationSemanticRuntimeFreeArtifactObserver();
        foreach (var pin in PowerShellCompilationSemanticHostArtifactPinCatalog.Pins)
        {
            var build = BuildStrictStreamingFixture(fixture, "StrictScalarFields", pin.ProfileId);
            Assert.True(build.Succeeded, build.Error + Environment.NewLine + build.BuildOutput);
            var original = new PowerShellCompilationSemanticOracleRunner().Observe(
                new PowerShellCompilationSemanticOracleRequest(pin.ProfileId, fixture.ScriptPath)
                {
                    Arguments = new[] { "Alpha" },
                    ObservedPropertyNames = new[] { "Name", "Count", "Allowed" },
                    HostExecutablePath = StrictStreamingHostPath(pin),
                    ExpectedHostArtifactSha256 = PowerShellCompilationSemanticTestHost.GetIdentity(pin)
                });
            Assert.Empty(original.ErrorRecords);
            Assert.Single(original.Success);
            var artifact = observer.Observe(pin.ProfileId, build, new[] { "Alpha" });
            var differences = PowerShellCompilationSemanticOracleComparer.Compare(original, artifact, new[] { "Encoding", "ExitCode" });
            Assert.True(differences.Count == 0, pin.ProfileId + Environment.NewLine + string.Join(Environment.NewLine, differences));
        }
    }
}
