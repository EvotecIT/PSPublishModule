namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void BasicSuccessSurface_UsesLocalContinuationWithValidCmdletArguments()
    {
        using var fixture = ArtifactFixture.Create("""
            function Get-BasicTotal {
                param([int[]] $Numbers = @(2, 3))
                [int] $total = 0
                foreach ($number in $Numbers) { $total += $number }
                return $total
            }
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "BasicTotal", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.UsesPowerShellRuntimeFallback);
        Assert.Equal(new[] { "5", "0", "7" }, RunModuleProof(result.ArtifactPath!,
            "Get-BasicTotal; Get-BasicTotal -Numbers @(); Get-BasicTotal -Numbers @(3,4) -Verbose -ErrorAction Stop").Split(Environment.NewLine));
    }

    [Fact]
    public void BasicSuccessSurface_UsesInheritedErrorPreferenceWhileAdvancedUsesBoundPreference()
    {
        using var fixture = ArtifactFixture.Create("""
            function Get-BasicValue { [int]::Parse('bad'); return 7 }
            function Get-AdvancedValue { [CmdletBinding()]param() [int]::Parse('bad'); return 7 }
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "BasicPreference", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        const string probe = """
            $ErrorActionPreference = 'Continue'
            Get-BasicValue -ErrorAction Stop 2>$null
            try { Get-AdvancedValue -ErrorAction Stop 2>$null } catch { 'advanced stopped' }
            """;
        var expected = RunModuleProof(fixture.ScriptPath, probe);
        Assert.Equal(new[] { "7", "advanced stopped" }, expected.Split(Environment.NewLine));
        Assert.Equal(expected, RunModuleProof(result.ArtifactPath!, probe));
    }

    [Fact]
    public void BasicSuccessSurface_RejectsTransitiveNonSuccessStreams()
    {
        using var fixture = ArtifactFixture.Create("""
            function Write-Detail { [CmdletBinding()]param() Write-Verbose 'detail' }
            function Get-BasicTotal { Write-Detail; return 5 }
            """, ".psm1");
        var typed = new PowerShellTypedCompilationTranspiler().TranspileForBinaryModule(
            new[] { fixture.ScriptPath }, "BasicStreams", "Methods", "net10.0");
        Assert.DoesNotContain(typed.Methods, method => method.SourceName == "Get-BasicTotal");
        Assert.Contains(typed.Diagnostics, diagnostic => diagnostic.Message.Contains("Basic function 'Get-BasicTotal'", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void ClosedTruth_LibraryShipsAndExecutesTruthConversion()
    {
        using var fixture = ArtifactFixture.Create(
            "function Test-Value { param([string] $Value) if ($Value) { return $true }; return $false }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "ClosedTruthLibrary", PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var assembly = System.Reflection.Assembly.Load(File.ReadAllBytes(result.ArtifactPath!));
        var test = Assert.Single(assembly.GetExportedTypes().SelectMany(type => type.GetMethods()),
            method => method.IsStatic && method.ReturnType == typeof(bool) && method.GetParameters().Length == 1);
        Assert.Equal(false, test.Invoke(null, new object?[] { null }));
        Assert.Equal(true, test.Invoke(null, new object?[] { "0" }));
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void ClosedTruth_ExecutableMatchesPowerShellForStringConditions()
    {
        using var fixture = ArtifactFixture.Create("""
            param([string] $Value = '')
            if ($Value) { 'true' } else { 'false' }
            if (-not $Value) { 'empty' }
            """);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "ClosedTruth", PowerShellCompilationArtifactKind.Executable,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true));
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        foreach (var args in new[] { Array.Empty<string>(), new[] { "0" }, new[] { "false" }, new[] { " " } })
        {
            var actual = RunProcess(result.ArtifactPath!, args);
            Assert.Equal(0, actual.ExitCode);
            Assert.Empty(actual.StandardError);
            Assert.Equal(args.Length == 0 ? "false\nempty" : "true", actual.StandardOutput.Trim().Replace("\r", ""));
        }
    }

    [Fact]
    public void ClosedTruth_PreservesPowerShellScalarAndArrayRules()
    {
        foreach (var value in new object?[] { null, false, true, "", "0", " ", 0, 1, -1, 0.0, double.NaN,
                     0m, -1m, ulong.MaxValue, Array.Empty<int>(), new[] { 0 }, new[] { 0, 0 },
                     new[] { "" }, new string?[] { null }, new[] { false }, new[] { "false" } })
            Assert.Equal(System.Management.Automation.LanguagePrimitives.IsTrue(value),
                Generated.Runtime.PowerShellStrictTruth.IsTrue(value));
    }
}
