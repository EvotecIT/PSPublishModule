namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictAliasModule_ImportsAndRemovesLiteralAliasesThroughManifest(bool distinctManifestName)
    {
        using var fixture = ArtifactFixture.Create("""
            Write-Warning -Message 'literal $notice "hello"'
            Set-Alias -Name Show-Example -Value Microsoft.PowerShell.Utility\Write-Output
            Set-Alias -Name Get-Example -Value Microsoft.PowerShell.Utility\Get-Date
            Export-ModuleMember -Alias Show-Example,Get-Example
            """, ".psm1");
        var source = WriteAliasManifest(fixture.ScriptPath, "'Show-Example','Get-Example'");
        if (distinctManifestName)
        {
            var facade = Path.Combine(Path.GetDirectoryName(source)!, "Facade.psd1");
            File.Move(source, facade);
            source = facade;
        }
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(source)
        {
            Mode = PowerShellCompilationMode.Strict, OutputDirectory = fixture.OutputPath, TargetFramework = "net10.0"
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(item => item.Message)));
        Assert.Equal(1, check.Explanation!.TypedUnits);
        var result = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.Equal(1, result.Manifest!.CompiledMethods);
        Assert.False(result.Manifest.UsesPowerShellRuntimeFallback);
        Assert.True(result.Manifest.RequiresPowerShellRuntime);
        Assert.Empty(Directory.GetFiles(fixture.OutputPath, "*.psm1", SearchOption.AllDirectories));
        File.Delete(fixture.ScriptPath);
        var manifest = result.ArtifactPath!.Replace("'", "''");
        var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-NonInteractive", "-Command", $$"""
            $ErrorActionPreference='Stop'
            foreach ($i in 1,2) {
                $m=Import-Module '{{manifest}}' -PassThru -Force
                if ($m.ExportedAliases.Count -ne 2 -or (Get-Alias Show-Example).Source -ne $m.Name) { throw 'owner' }
                Show-Example "value-$i"
                if ((Get-Alias Get-Example).Definition -ne 'Microsoft.PowerShell.Utility\Get-Date') { throw 'target' }
                Remove-Module $m
                if (Get-Alias Show-Example,Get-Example -ErrorAction Ignore) { throw 'leaked alias' }
            }
            Set-Alias -Name Show-Example -Value Get-Date -Option Constant,AllScope
            $ErrorActionPreference='Continue'
            try { $errors = @(Import-Module '{{manifest}}' -Force 2>&1) }
            catch { $errors = @($_) }
            if (-not ($errors | Where-Object { $_ -is [Management.Automation.ErrorRecord] -and
                    $_.Exception.ToString() -match 'Show-Example' })) { throw "missing alias conflict $errors" }
            if ((Get-Alias Show-Example).Definition -ne 'Get-Date') { throw 'replaced constant alias' }
            """);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.Empty(run.StandardError);
        Assert.Contains("literal $notice \"hello\"", run.StandardOutput);
        Assert.Contains("value-1", run.StandardOutput);
        Assert.Contains("value-2", run.StandardOutput);
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void StrictAliasModule_ManifestExportsCompatibilityAliasWithoutScriptFallback()
    {
        using var fixture = ArtifactFixture.Create("Set-Alias -Name Show-Example -Value Write-Output -ErrorAction Ignore", ".psm1");
        var source = WriteAliasManifest(fixture.ScriptPath, "'Show-Example'");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(source)
        {
            Mode = PowerShellCompilationMode.Strict, OutputDirectory = fixture.OutputPath, TargetFramework = "net10.0"
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed);
        var result = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
        Assert.True(result.Succeeded, result.Error + result.BuildOutput);
        Assert.False(result.Manifest!.UsesPowerShellRuntimeFallback);
        Assert.Empty(Directory.GetFiles(fixture.OutputPath, "*.psm1", SearchOption.AllDirectories));
        var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
            "-NoProfile", "-NonInteractive", "-Command", $$"""
            $ErrorActionPreference='Stop'
            foreach ($path in '{{source.Replace("'", "''")}}','{{result.ArtifactPath!.Replace("'", "''")}}') {
                $module = Import-Module $path -PassThru
                if ((Get-Alias Show-Example).Definition -ne 'Write-Output') { throw 'definition' }
                Show-Example 'loaded'
                Remove-Module $module
                if (Get-Alias Show-Example -ErrorAction Ignore) { throw 'leaked' }
            }
            """);
        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal(new[] { "loaded", "loaded" }, run.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("Set-Alias -Name Show-Example -Value $command")]
    [InlineData("Set-Alias -Name Show-Example -Value Write-Output")]
    [InlineData("Set-Alias -Name Show-Example -Value Microsoft.PowerShell.Utility\\Write-Output -Scope Global")]
    [InlineData("Set-Alias -Name Other -Value Microsoft.PowerShell.Utility\\Write-Output")]
    [InlineData("Write-Warning -Message 'notice'")]
    [InlineData("if ($true) { Set-Alias -Name Show-Example -Value Microsoft.PowerShell.Utility\\Write-Output }")]
    public void StrictAliasModule_RejectsDynamicOrIncompleteStartup(string body)
    {
        using var fixture = ArtifactFixture.Create(body + "\nExport-ModuleMember -Alias Show-Example", ".psm1");
        var source = WriteAliasManifest(fixture.ScriptPath, "'Show-Example'");
        var result = new PowerShellCompiler().Check(new PowerShellCompilationRequest(source)
        {
            Mode = PowerShellCompilationMode.Strict, TargetFramework = "net10.0"
        });
        Assert.False(result.CanProceed);
    }

    private static string WriteAliasManifest(string script, string aliases)
    {
        var path = Path.ChangeExtension(script, ".psd1");
        File.WriteAllText(path, $$"""
            @{
                ModuleVersion = '1.0.0'
                RootModule = '{{Path.GetFileName(script)}}'
                FunctionsToExport = @()
                CmdletsToExport = @()
                AliasesToExport = @({{aliases}})
            }
            """);
        return path;
    }
}
