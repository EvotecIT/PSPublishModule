namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [InlineData("$x=1..4; $x -is [int[]]")]
    [InlineData("(1..4) -is [int[]]")]
    [InlineData("$x=1..4; $x[0]='changed'")]
    [InlineData("function Get-Square($x){ return [int]($x * $x) }; Get-Square 10; Get-Square 'bad'")]
    [InlineData("function Get-Square($x){ return [int]($x * $x) }; Get-Square 10; Get-Square")]
    [InlineData("$x='a,b'.Split(','); $x=$null; $x[-1]")]
    public void StrictCollectionsRejectUnprovenShapes(string source)
    {
        using var fixture = ArtifactFixture.Create(source);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }
}
