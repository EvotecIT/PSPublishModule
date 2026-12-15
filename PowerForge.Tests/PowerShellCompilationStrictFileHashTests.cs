using System.Management.Automation.Language;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictPathExistenceDistinguishesMissingAndOverlongResolvedPaths()
    {
        using var errors = new StringWriter();
        Assert.False(Generated.Runtime.PowerShellStrictFileSystemReader.TestResolvedPath(Guid.NewGuid().ToString("N"), false, errors));
        Assert.Empty(errors.ToString());
        var overlong = string.Join("/", Enumerable.Repeat(new string('x', 100), 340));
        Assert.False(Generated.Runtime.PowerShellStrictFileSystemReader.TestResolvedPath(overlong, true, errors));
        Assert.Contains("ItemExistsPathTooLongError", errors.ToString());
    }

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
        if (parameter == "Path")
        {
            var directory = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "folder.bin"));
            var mixed = RunProcess(result.ArtifactPath!, Path.Combine(fixture.RootPath, "*.bin"));
            Assert.Equal((0, "digest=" + expected), (mixed.ExitCode, mixed.StandardOutput.Trim()));
            Assert.Contains("Get-FileHash:", mixed.StandardError);
            Assert.Contains(directory.Name, mixed.StandardError);
        }
        if (OperatingSystem.IsWindows())
        {
            using var locked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var unreadable = RunProcess(result.ArtifactPath!, file);
            Assert.Equal((0, "digest="), (unreadable.ExitCode, unreadable.StandardOutput.Trim()));
            Assert.Contains("Get-FileHash:", unreadable.StandardError);
            Assert.Contains(file, unreadable.StandardError);
        }
        foreach (var invalid in new[] { file + ".missing", fixture.RootPath })
        {
            var failure = RunProcess(result.ArtifactPath!, invalid);
            Assert.Equal((1, "missing " + invalid + " at 3", string.Empty),
                (failure.ExitCode, failure.StandardOutput.Trim(), failure.StandardError));
        }
    }

    [Fact]
    public void StrictFileHash_StandaloneVariableLeafTestRequiresProviderKnowledge()
    {
        using var fixture = ArtifactFixture.Create("param([string]$Path) Test-Path -LiteralPath $Path -PathType Leaf");
        var check = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        });
        Assert.False(check.CanProceed);
        Assert.Contains(check.Diagnostics, item => item.Message.Contains("Test-Path", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StrictFileHash_InterpretEnvironmentLeavesAsNames()
    {
        var name = "PFTest" + Guid.NewGuid().ToString("N");
        try
        {
            Environment.SetEnvironmentVariable(name, "unrelated");
            Assert.True(Generated.Runtime.PowerShellStrictFileSystemReader.TestLeaf("Env:" + name, literal: true));
            Assert.False(Generated.Runtime.PowerShellStrictFileSystemReader.TestLeaf("Env:" + name + "Missing", literal: true));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Fact]
    public void StrictFileHash_ReportsVanishedInputsAndKeepsReadableSiblings()
    {
        using var fixture = ArtifactFixture.Create("param()");
        var folder = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "gone"));
        var file = Path.Combine(folder.FullName, "sample.bin");
        File.WriteAllText(file, "sample");
        Assert.True(Generated.Runtime.PowerShellStrictFileSystemReader.TestLeaf(file, literal: false));
        File.Delete(file);
        folder.Delete();
        using var errors = new StringWriter();
        var hash = Generated.Runtime.PowerShellStrictFileSystemReader.ReadHashCore(file, false, "SHA256", errors);
        Assert.Equal(string.Empty, hash["Hash"]);
        Assert.Contains("Get-FileHash:", errors.ToString());
        Assert.Contains("sample.bin", errors.ToString());

        var failures = new List<Exception>();
        var entries = Generated.Runtime.PowerShellStrictFileSystemReader.EnumerateMatches(
            new[] { folder.FullName, fixture.RootPath }, failures.Add).ToArray();
        Assert.IsType<DirectoryNotFoundException>(Assert.Single(failures));
        Assert.Contains(entries, entry => entry.Name == Path.GetFileName(fixture.ScriptPath));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("$OFS = ','", false)]
    [InlineData("$script:ofs = ','", false)]
    [InlineData("$global:OFS = ','", false)]
    public void StrictFileHash_ChecksInheritedFieldSeparators(string preference, bool eligible)
    {
        var root = Parser.ParseInput($$"""
            {{preference}}
            function Read-Digests {
                try {
                    if (!(Test-Path '*.bin' -PathType Leaf)) { throw 'missing' }
                    $r = Get-FileHash '*.bin'
                    "$($r.Hash)"
                } catch { exit 1 }
            }
            Read-Digests
            """, out _, out var errors);
        Assert.Empty(errors);
        var hash = Assert.IsType<CommandAst>(root.Find(
            node => node is CommandAst command && command.GetCommandName() == "Get-FileHash", true));
        Assert.Equal(eligible, PowerShellStrictFileCommandPolicy.TryGetFileHash(hash, null, out _, out _, out _));
    }

    [Theory]
    [InlineData("$ErrorActionPreference='Stop'\nif (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'sample.bin'", "\"$($r.Hash)\"")]
    [InlineData("", "Get-FileHash 'sample.bin'", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'other'", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash -LiteralPath 'sample.bin'", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'sample.bin' -Algorithm $Name", "\"$($r.Hash)\"")]
    [InlineData("if (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'sample.bin'", "$r")]
    [InlineData("if (!(Test-Path 'sample.bin' -PathType Leaf)) { throw 'missing' }", "Get-FileHash 'sample.bin'", "\"$($r.Path)\"")]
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
