using PowerForge;
using Xunit;

namespace PowerForge.Tests;

[Trait("Category", "PowerShellCompilation")]
public sealed partial class PowerShellCompilationBoundPipelineTests
{
    [Fact]
    public void StatementDiscardsPreserveTypedOperandEvaluationThroughLowering()
    {
        var document = PowerShellSourceParser.Parse(
            "function Get-DiscardedValue { param([int] $Value) [void] $Value; $null = $Value; return $Value }",
            TestPath("statement-discard.ps1"));

        var result = new PowerShellSemanticCompilationPipeline().Compile(new[] { document }, "net10.0");

        Assert.Empty(result.Emitted.Diagnostics.Select(static diagnostic => diagnostic.Code + ": " + diagnostic.Message));
        var function = Assert.Single(result.Analyzed.Functions);
        var boundDiscards = function.Body.Statements.Take(2)
            .Select(static statement => Assert.IsType<PowerShellBoundExpressionStatement>(statement))
            .ToArray();
        Assert.All(boundDiscards, static statement =>
        {
            Assert.False(statement.EmitsOutput);
            Assert.IsType<PowerShellBoundVariableExpression>(statement.Expression);
        });
        var loweredDiscards = Assert.Single(result.Lowered.Functions).Statements.Take(2)
            .Select(static statement => Assert.IsType<PowerShellLoweredExpressionStatement>(statement))
            .ToArray();
        Assert.All(loweredDiscards, static statement => Assert.True(statement.DiscardValue));
        var source = Assert.Single(result.Emitted.Methods).Source;
        Assert.Contains("static void __discardValue_0<T>(T value) { }", source, StringComparison.Ordinal);
        Assert.Equal(2, source.Split("__discardValue_0<int>(Value);", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void StatementDiscardsInsideNestedBlocksUseTheSameBackendOwner()
    {
        var document = PowerShellSourceParser.Parse(
            "function Get-DiscardedValue { param([int] $Value) " +
            "if ($Value -gt 0) { [void] $Value }; " +
            "foreach ($Item in [int[]] @(1)) { [void] $Item }; " +
            "switch ($Value) { 1 { [void] $Value } default { [void] $Value } }; " +
            "try { $null = $Value } finally { [void] $Value }; return $Value }",
            TestPath("nested-statement-discard.ps1"));

        var result = new PowerShellSemanticCompilationPipeline().Compile(new[] { document }, "net10.0");

        Assert.Empty(result.Emitted.Diagnostics.Select(static diagnostic => diagnostic.Code + ": " + diagnostic.Message));
        var source = Assert.Single(result.Emitted.Methods).Source;
        Assert.Contains("static void __discardValue_0<T>(T value) { }", source, StringComparison.Ordinal);
        Assert.Equal(5, source.Split("__discardValue_0<int>(Value);", StringSplitOptions.None).Length - 1);
        Assert.Contains("__discardValue_0<int>(Item);", source, StringComparison.Ordinal);
    }
}

public sealed partial class PowerShellCompilationArtifactHardeningTests
{
    [Fact]
    public void Analyze_AcceptsVoidConversionAsStandaloneStatement()
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-Value { param([int] $Value) [void] $Value; return $Value }");

        var unit = Assert.Single(Assert.Single(
            new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(fixture.ScriptPath)).Files).Units);

        Assert.True(unit.IsCompilable, string.Join(Environment.NewLine, unit.Diagnostics.Select(static item => item.Message)));
        Assert.DoesNotContain(unit.Diagnostics, static diagnostic =>
            diagnostic.FeatureId == PowerShellCompilationFeatureIds.Conversion);
    }

    [Theory]
    [InlineData("return [void] $Value")]
    [InlineData("[int] $Other = [void] $Value; return $Other")]
    [InlineData("[void] $Value | ForEach-Object { $_ }; return $Value")]
    public void Analyze_RejectsVoidConversionOutsideStandaloneStatement(string body)
    {
        using var fixture = ArtifactFixture.Create($"function Get-Value {{ param([int] $Value) {body} }}");

        var unit = Assert.Single(Assert.Single(
            new PowerShellCompilationAnalyzer().Analyze(new PowerShellCompilationSpec(fixture.ScriptPath)).Files).Units);

        Assert.Contains(unit.Diagnostics, static diagnostic =>
            diagnostic.FeatureId == PowerShellCompilationFeatureIds.Conversion);
    }

    [Fact]
    public void Build_HybridModuleMatchesPowerShellForVoidConversionInsideExpressionContainers()
    {
        using var fixture = ArtifactFixture.Create("""
            function Get-Subexpression { param([int] $Value) $([void] $Value); return $Value }
            function Get-Array { param([int] $Value) @([void] $Value); return $Value }
            function Get-AssignedArray { param([int] $Value) $Items = @([void] $Value); return $Items.Count }
            function Get-ConditionalSubexpression { param([int] $Value) $(if ($true) { [void] $Value }; $Value); return $Value }
            function Get-ConditionalArray { param([int] $Value) @(if ($true) { [void] $Value }; $Value); return $Value }
            """, ".psm1");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.ContainedDiscard",
            PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Hybrid,
            allowUnreviewedDependencyResolution: true));

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        const string proof = "foreach ($name in 'Subexpression', 'Array', 'AssignedArray', 'ConditionalSubexpression', 'ConditionalArray') " +
            "{ \"$name=$(@(& \"Get-$name\" 5) -join ',')\" }";
        var original = RunProof(fixture.ScriptPath);
        Assert.Equal(new[] { "Subexpression=5", "Array=5", "AssignedArray=0", "ConditionalSubexpression=5,5", "ConditionalArray=5,5" },
            original.Split(Environment.NewLine));
        Assert.Equal(original, RunProof(result.ArtifactPath!));

        string RunProof(string path)
        {
            var run = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command",
                $"Import-Module -Name '{path.Replace("'", "''", StringComparison.Ordinal)}' -Force; {proof}");
            Assert.True(run.ExitCode == 0 && string.IsNullOrWhiteSpace(run.StandardError), run.StandardError);
            return run.StandardOutput.Trim();
        }
    }

    [Theory]
    [InlineData("net472")]
    [InlineData("net10.0")]
    public void Build_StrictLibraryEvaluatesAndSuppressesStatementDiscardOperands(string targetFramework)
    {
        using var fixture = ArtifactFixture.Create(
            "function Get-DiscardedValue { param([int] $Value) " +
            "[Text.StringBuilder] $Trace = [Text.StringBuilder]::new(); " +
            "[void] $Value; $null = $Value; " +
            "[void] $Trace.Append('A'); $null = $Trace.Append('B'); return $Trace.ToString() }; " +
            "function Get-VoidOperandCount { " +
            "[Collections.Generic.List[string]] $Values = [Collections.Generic.List[string]]::new(); " +
            "[void] $Values.Add('item'); return $Values.Count }");
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath,
            fixture.OutputPath,
            "PowerForge.StatementDiscard" + targetFramework.Replace(".", string.Empty, StringComparison.Ordinal),
            PowerShellCompilationArtifactKind.Library,
            PowerShellCompilationMode.Strict,
            allowUnreviewedDependencyResolution: true)
        {
            TargetFramework = targetFramework,
            SingleFile = false
        });

        Assert.True(result.Succeeded, result.Error + Environment.NewLine + result.BuildOutput);
        Assert.False(result.Manifest!.RequiresPowerShellRuntime);
        var assembly = System.Reflection.Assembly.LoadFrom(result.ArtifactPath!);
        var method = assembly.GetTypes().SelectMany(static type => type.GetMethods())
            .Single(static candidate => candidate.Name == "Get_DiscardedValue");
        var voidOperandMethod = assembly.GetTypes().SelectMany(static type => type.GetMethods())
            .Single(static candidate => candidate.Name == "Get_VoidOperandCount");
        Assert.Equal("AB", method.Invoke(null, new object[] { 42 }));
        Assert.Equal(1, voidOperandMethod.Invoke(null, null));
    }
}
