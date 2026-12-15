namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    private const string DeclarationLoader = """
        Get-ChildItem -Path "$PSScriptRoot/Private/*.ps1" | ForEach-Object { . $_.FullName }
        Get-ChildItem "$PSScriptRoot/Public/*.ps1" | ForEach-Object -Process { . $PSItem.FullName }
        Export-ModuleMember -Function Get-Double
        """;

    private static void WriteDeclarations(string root, string extra = "")
    {
        var helpers = Directory.CreateDirectory(Path.Combine(root, "Private"));
        var commands = Directory.CreateDirectory(Path.Combine(root, "Public"));
        File.WriteAllText(Path.Combine(helpers.FullName, "Get-Scale.ps1"),
            "function Get-Scale { [CmdletBinding()]param([int]$Number) return $Number * 2 }\n" + extra);
        File.WriteAllText(Path.Combine(commands.FullName, "Get-Double.ps1"),
            "function Get-Double { [CmdletBinding()]param([int]$Number) return (Get-Scale $Number) }");
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("pipeline")]
    [InlineData("loop")]
    [InlineData("filenames")]
    [InlineData("rethrow")]
    [InlineData("splat")]
    [InlineData("splatNames")]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictModuleLoader_ImportsPublicFunctionsWithPrivateHelpers(string kind)
    {
        var source = kind == "literal" ? """
            . "${PSScriptRoot}/Private/Get-Scale.ps1"
            . "$PSScriptRoot/Public/Get-Double.ps1"
            Export-ModuleMember -Function Get-Double
            """ : DeclarationLoader.Replace("$PSScriptRoot/Public", "${PSScriptRoot}/Public");
        if (kind is "loop" or "filenames" or "rethrow")
            source = """
                $Public = @(Get-ChildItem -Path "$PSScriptRoot/Public/*.ps1" -ErrorAction SilentlyContinue)
                $Private = @(Get-ChildItem "$PSScriptRoot/Private/*.ps1")
                foreach ($import in @($Public + $Private)) { . $import.FullName }
                Export-ModuleMember -Function
                """ + (kind == "loop" ? " Get-Double" : " $Public.BaseName");
        if (kind == "rethrow")
            source = source.Replace(". $import.FullName", "try { . $import.FullName } catch { throw }");
        if (kind is "splat" or "splatNames")
            source = """
                $dotSourceParams = @{ Filter = '*.ps1'; ErrorAction = 'Stop' }
                $Public = @(Get-ChildItem -Path "$PSScriptRoot/Public" @dotSourceParams)
                $Private = @(Get-ChildItem "$PSScriptRoot/Private" @dotSourceParams)
                foreach ($import in @($Public + $Private)) { try { . $import.FullName } catch { throw } }
                Export-ModuleMember -Function Get-Double
                """;
        if (kind == "splatNames")
            source = source.Replace("\" @dotSourceParams", "/*.ps1\" @dotSourceParams")
                .Replace("-Function Get-Double", "-Function $Public.BaseName");
        using var fixture = ArtifactFixture.Create(source, ".psm1");
        WriteDeclarations(fixture.RootPath);
        const string probe = "Get-Double 9; if (Get-Command Get-Scale -ErrorAction Ignore) { throw 'Private helper leaked' }";
        var expected = RunModuleProof(fixture.ScriptPath, probe);
        Assert.Equal("18", expected);
        var resolved = new PowerShellCompilationInputResolver().Resolve(fixture.ScriptPath, mode: PowerShellCompilationMode.Strict);
        Assert.Equal(3, resolved.CompilationSourceFiles.Length);
        var result = new PowerShellCompilationArtifactBuilder().Build(new PowerShellCompilationBuildSpec(
            fixture.ScriptPath, fixture.OutputPath, "DeclarationLoader", PowerShellCompilationArtifactKind.BinaryModule,
            PowerShellCompilationMode.Strict, allowUnreviewedDependencyResolution: true)
        {
            CompilationSourcePaths = resolved.CompilationSourceFiles,
            RuntimeSourcePaths = resolved.SourceFiles
        });
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.Equal(expected, RunModuleProof(result.ArtifactPath!, probe));
    }

    [Theory]
    [InlineData(". \"$PSScriptRoot}/Public/Get-Double.ps1\"")]
    [InlineData("Get-ChildItem -Path \"$PSScriptRoot}/Public/*.ps1\" | ForEach-Object { . $_.FullName }")]
    public void StrictModuleLoader_RejectsLiteralBraceAfterRoot(string loader)
    {
        using var fixture = ArtifactFixture.Create(
            ". \"$PSScriptRoot/Private/Get-Scale.ps1\"\n" + loader + "\nExport-ModuleMember -Function Get-Double", ".psm1");
        WriteDeclarations(fixture.RootPath);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }

    [Theory]
    [InlineData("Write-Output 'startup'")]
    [InlineData("function Get-ChildItem {}")]
    [InlineData("function ForEach-Object {}")]
    [InlineData("function Export-ModuleMember {}")]
    [InlineData("function Invoke-Alternate { [Alias('Get-ChildItem')]param() }")]
    [InlineData("function Get-Double {}")]
    [InlineData("trap { continue }")]
    public void StrictModuleLoader_RejectsUnsafeSourceFiles(string extra)
    {
        using var fixture = ArtifactFixture.Create(DeclarationLoader, ".psm1");
        WriteDeclarations(fixture.RootPath, extra);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }

    [Trait("Category", "PowerShellCompilerGate")]
    [Theory]
    [InlineData("Filter = '*.ps1'; OutVariable = 'Public'")]
    [InlineData("Filter = $env:Extension")]
    [InlineData("Filter = '*.ps1'; Recurse = $true")]
    public void StrictModuleLoader_RejectsOpenEnumerationOptions(string options)
    {
        using var fixture = ArtifactFixture.Create($$"""
            $loaderOptions = @{ {{options}} }
            $Public = @(Get-ChildItem -Path "$PSScriptRoot/Public" @loaderOptions)
            foreach ($file in $Public) { . $file.FullName }
            Export-ModuleMember -Function Get-Double
            """, ".psm1");
        WriteDeclarations(fixture.RootPath);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }

    [Trait("Category", "PowerShellCompilerGate")]
    [Theory]
    [InlineData("$Public", "$null")]
    [InlineData("$file", "$PID")]
    [InlineData(". $file.FullName", "try { . $file.FullName } catch { }")]
    [InlineData(". $file.FullName", "try { . $file.FullName } catch { throw } finally { Write-Output 1 }")]
    [InlineData(". $file.FullName", "try { . $file.FullName | Out-Null } catch { throw }")]
    [InlineData(". $file.FullName", ". $file.FullName()")]
    [InlineData(". $file.FullName", ". $file.FullName; Write-Output 1")]
    [InlineData("$Public.BaseName", "$Public.Name")]
    [InlineData("-Path", "-LiteralPath")]
    [InlineData("-Path", "-Recurse -Path")]
    public void StrictModuleLoader_RejectsDynamicListChanges(string token, string replacement)
    {
        const string loader = """
            $Public = @(Get-ChildItem -Path "$PSScriptRoot/Public/*.ps1")
            foreach ($file in $Public) { . $file.FullName }
            Export-ModuleMember -Function $Public.BaseName
            """;
        using var fixture = ArtifactFixture.Create(loader.Replace(token, replacement), ".psm1");
        WriteDeclarations(fixture.RootPath);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }

    [Theory]
    [InlineData(". $_.FullName", "Write-Output $_; . $_.FullName")]
    [InlineData(". $_.FullName", ". $_.FullName()")]
    [InlineData("Get-ChildItem -Path", "Get-ChildItem -LiteralPath")]
    [InlineData("Get-ChildItem -Path", "Get-ChildItem -Recurse -Path")]
    [InlineData("Public", "Private")]
    [InlineData("-Function Get-Double", "-Function Get-Double -Function Get-Scale")]
    [InlineData("Export-ModuleMember -Function Get-Double", "Export-ModuleMember -Function *")]
    public void StrictModuleLoader_RejectsUnprovenLoaders(string original, string replacement)
    {
        using var fixture = ArtifactFixture.Create(DeclarationLoader.Replace(original, replacement), ".psm1");
        WriteDeclarations(fixture.RootPath);
        Assert.False(new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Strict
        }).CanProceed);
    }
}
