using PowerForge;
using Xunit;

namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactBuilderTests
{
    [Fact]
    public void Build_CombinedFileListPreservesExportsAndPrivateInitialization()
    {
        using var fixture = ArtifactFixture.Create("""
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1 -Recurse -ErrorAction SilentlyContinue)
            $private = @(Get-ChildItem -Path $PSScriptRoot/Private/*.ps1 -ErrorAction SilentlyContinue)
            $all = @(Get-ChildItem -Path $PSScriptRoot/Unused/*.ps1 -ErrorAction SilentlyContinue)
            $all = $public + $private
            foreach ($item in $all) {
                try { . $item.FullName } catch { throw }
            }
            'topping=chocolate' | ForEach-Object {
                $name = ($_ -split '=')[0]
                $value = ($_ -split '=')[1]
                Set-Variable -Name $name -Value $value
            }
            Export-ModuleMember -Function $public.BaseName
            """, ".psm1");
        var nested = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Public", "Nested"));
        var helpers = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Private"));
        File.WriteAllText(Path.Combine(nested.FullName, "Get-Flavour.ps1"),
            "function Get-Flavour { Get-PrivateFlavour }");
        File.WriteAllText(Path.Combine(helpers.FullName, "Initialize.ps1"),
            "$script:flavour = 'vanilla'; function Get-PrivateFlavour { $script:flavour + '+' + $script:topping }");
        var unused = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Unused"));
        var stale = Path.Combine(unused.FullName, "Stale.ps1");
        File.WriteAllText(stale, "throw 'unused file'");
        var compiler = new PowerShellCompiler();
        var request = new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Hybrid,
            OutputDirectory = fixture.OutputPath
        };
        var check = compiler.Check(request);
        Assert.True(check.CanProceed, string.Join(Environment.NewLine, check.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain(stale, check.SourceFiles);
        var build = compiler.BuildReviewed(compiler.Prepare(request), check.ProposedReview!);
        Assert.True(build.Succeeded, build.Error + build.BuildOutput);

        foreach (var path in new[] { fixture.ScriptPath, build.ArtifactPath! })
        {
            var run = RunProcess(Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh",
                "-NoProfile", "-NonInteractive", "-Command",
                $"$m = Import-Module '{path.Replace("'", "''")}' -PassThru -ErrorAction Stop; " +
                "($m.ExportedCommands.Keys -join ',') + '=' + (Get-Flavour)");
            Assert.Equal((0, "Get-Flavour=vanilla+chocolate", string.Empty),
                (run.ExitCode, run.StandardOutput.Trim(), run.StandardError.Trim()));
        }
    }

    [Theory]
    [InlineData("Set-Item -Path Alias:hello -Value Write-Output", "Get-Item . | Out-Null")]
    [InlineData("New-Item Alias:hello -Value Write-Output", "Get-Item . | Out-Null")]
    [InlineData("", "'x' | Tee-Object -Variable $key | Out-Null")]
    [InlineData("", "Get-Item . -OutVariable $key | Out-Null")]
    [InlineData("", "Set-Item Variable:config -Value 1")]
    [InlineData("Set-Item Variable:config 'Microsoft.PowerShell.Core\\Alias::hello'", "Set-Item Variable:config 'Alias:hello'")]
    [InlineData("Set-Alias put Set-Item", "put Variable:config 'Variable:public'")]
    [InlineData("", "Set-Content -Path Variable:config -Value 'Variable:public'")]
    [InlineData("", "Rename-Item -Path Variable:other -NewName config")]
    [InlineData("", "Rename-Item -Path ./other -NewName public")]
    [InlineData("", "Set-Item -LiteralPath Variable:config -Value Alias:hello")]
    [InlineData("", "Copy-Item -Path Variable:public -Destination Variable:config")]
    public void Check_CombinedFileListPreservesUnrelatedConfiguration(string setup, string configuration)
    {
        using var fixture = ArtifactFixture.Create($$"""
            {{setup}}
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1)
            $private = @()
            $all = $public + $private
            foreach ($item in $all) { . $item.FullName }
            $key = 'config'
            {{configuration}}
            Export-ModuleMember -Function $public.BaseName
            """, ".psm1");
        var directory = Directory.CreateDirectory(Path.Combine(fixture.RootPath, "Public"));
        var file = Path.Combine(directory.FullName, "Get-Flavour.ps1");
        File.WriteAllText(file, "function Get-Flavour { 'vanilla' }");
        var result = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Hybrid,
            OutputDirectory = fixture.OutputPath
        });
        Assert.True(result.CanProceed, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message)));
        Assert.Contains(file, result.SourceFiles);
    }

    [Theory]
    [InlineData("Set-Variable -Name public -Value $other")]
    [InlineData("Set-Item -Path Variable:public -Value $other")]
    [InlineData("'x' | Tee-Object -Variable public | Out-Null")]
    [InlineData("Get-Item . -OutVariable public | Out-Null")]
    public void Check_CombinedFileListRejectsAnExportListOverwrittenAfterTheLoop(string mutation)
    {
        using var fixture = ArtifactFixture.Create($$"""
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1)
            $private = @()
            $all = $public + $private
            foreach ($item in $all) { . $item.FullName }
            {{mutation}}
            Export-ModuleMember -Function $public.BaseName
            """, ".psm1");
        var result = new PowerShellCompiler().Check(new PowerShellCompilationRequest(fixture.ScriptPath)
        {
            Mode = PowerShellCompilationMode.Hybrid,
            OutputDirectory = fixture.OutputPath
        });
        Assert.False(result.CanProceed);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("non-literal export", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Set-Alias tx Write-Output -Option AllScope; function Retarget { put Alias:tx Tee-Object }; function Install { Set-Alias -Scope Script put Set-Item }; Install; Retarget", "all", true)]
    [InlineData("Set-Alias tx Write-Output -Option AllScope; function Retarget { put Alias:tx Tee-Object }; Set-Item Alias:put Set-Item; Retarget", "all", true)]
    [InlineData("function tx { param($Variable) }; function Reset { Remove-Item Alias:localAlias -ErrorAction SilentlyContinue }", "all", false)]
    [InlineData("function tx { param($Variable) }; function Reset { Clear-Item Alias:localAlias; Copy-Item Alias:one Alias:two; Move-Item Alias:two Alias:three; Rename-Item Alias:three four }", "all", false)]
    [InlineData("Set-Alias tx Write-Output -Option AllScope; function Reset { Copy-Item Alias:localAlias Alias:tx }", "all", true)]
    [InlineData("Set-Alias tx Write-Output -Option AllScope; function Reset { Rename-Item Alias:localAlias tx }", "all", true)]
    [InlineData("Set-Alias tx Write-Output -Option AllScope; Set-Alias put Write-Output -Option AllScope; function Retarget { put Alias:tx Tee-Object }; function Install { Set-Item Alias:put Set-Item }; Install; Retarget", "all", true)]
    [InlineData("function tx { param($Variable) }; Set-Alias first second; Set-Alias second first; function Reset { first Alias:tx Tee-Object }", "all", false)]
    [InlineData("Set-Alias tx Tee-Object", "a*", true)]
    [InlineData("function Init { Set-Alias -Scope Script tx Tee-Object }; Init", "all", true)]
    [InlineData("function Init { New-Alias -Scope 1 tx Tee-Object }; Init", "all", true)]
    [InlineData("function Init { Set-Item Alias:tx Tee-Object }; Set-Alias tx Write-Output -Option AllScope; Init", "all", true)]
    [InlineData("Set-Item Alias:tx Write-Output -Options AllScope; function Init { si Alias:tx Tee-Object }; Init", "all", true)]
    [InlineData("function tx { param($Variable) }; function Init { Set-Item Alias:tx Tee-Object }; Init", "all", false)]
    [InlineData("function tx { param($Variable) }; function Init { Set-Alias -Scope Local tx Tee-Object }; Init", "all", false)]
    [InlineData("Set-Alias tx Tee-Object", "unrelated*", false)]
    public void Resolve_CombinedFileListChecksAliasesDeclaredBeforeDiscovery(string setup, string pattern, bool writesList)
    {
        using var fixture = ArtifactFixture.Create($$"""
            {{setup}}
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1)
            $private = @(Get-ChildItem -Path $PSScriptRoot/Private/*.ps1)
            $all = $public + $private
            Get-Item . | tx -Variable '{{pattern}}' | Out-Null
            foreach ($item in $all) { . $item.FullName }
            """, ".psm1");
        foreach (var directory in new[] { "Public", "Private" })
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture.RootPath, directory));
            File.WriteAllText(Path.Combine(root.FullName, directory + ".ps1"), "function Get-" + directory + " { 1 }");
        }
        var resolver = new PowerShellCompilationInputResolver();
        if (writesList)
            Assert.Throws<InvalidOperationException>(() => resolver.Resolve(fixture.ScriptPath));
        else
        {
            var files = resolver.Resolve(fixture.ScriptPath).SourceFiles;
            Assert.Contains(Path.Combine(fixture.RootPath, "Public", "Public.ps1"), files);
            Assert.Contains(Path.Combine(fixture.RootPath, "Private", "Private.ps1"), files);
        }
    }

    [Theory]
    [InlineData("Get-ChildItem -Path $PSScriptRoot/Other/*.ps1 -OutVariable all | Out-Null")]
    [InlineData("Get-ChildItem -Path $PSScriptRoot/Other/*.ps1 | Tee-Object -Variable all | Out-Null")]
    [InlineData("Get-Item . | tee -Va:script:public | Out-Null")]
    [InlineData("Get-Item . | Microsoft.PowerShell.Utility\\Tee-Object -Variable private | Out-Null")]
    [InlineData("Get-Item . | Tee-Object -Variable $target | Out-Null")]
    [InlineData("Get-Item . | Tee-Object -Variable 'a[l]l' | Out-Null")]
    [InlineData("Get-Item . | tee -Va 'pub*' | Out-Null")]
    [InlineData("Set-Alias tx Tee-Object; Get-Item . | tx -Variable all | Out-Null")]
    [InlineData("New-Alias -Name tx -Value Microsoft.PowerShell.Utility\\Tee-Object; Get-Item . | TX -Va 'priv?te' | Out-Null")]
    [InlineData("sal tx Set-Variable; tx -Name all -Value $other")]
    [InlineData("Set-Alias tx nested; Set-Alias nested sv; tx all $other")]
    [InlineData("Get-Item . -ov:+script:all")]
    [InlineData("Get-Item . -PipelineVariable all")]
    [InlineData("Set-Variable -Name $name -Value $other")]
    [InlineData("Set-Item -LiteralPath Variable:all -Value $other")]
    [InlineData("si Variable:pub* $other")]
    [InlineData("$dest = 'Variable:all'; Copy-Item Variable:other $dest")]
    [InlineData("Move-Item -Destination $dest -LiteralPath Variable:other")]
    [InlineData("Rename-Item Variable:other all -Force")]
    [InlineData("Set-Alias change rni; change -NewName:all -Path Variable:other -Force")]
    [InlineData("Set-Item -vb Variable:all 'changed'")]
    [InlineData("si -db Variable:private 'changed'")]
    [InlineData("Copy-Item -Recurse Variable:other Variable:all")]
    [InlineData("Set-Alias put Set-Item; put Alias:tx Tee-Object; Get-Item . | tx -Variable all | Out-Null")]
    [InlineData("Set-Item Microsoft.PowerShell.Core\\Alias::tx Tee-Object; Get-Item . | tx -Variable all | Out-Null")]
    [InlineData("New-Item -Path Variable: -Name all -Value $other -Force")]
    [InlineData("Clear-Item -Path Variable:private")]
    [InlineData("Remove-Item -LiteralPath Microsoft.PowerShell.Core\\Variable::all")]
    [InlineData("Set-Alias tx Set-Item; tx Variable:all $other")]
    [InlineData("Set-Item Alias:tx Tee-Object; Get-Item . | tx -Variable all | Out-Null")]
    [InlineData("Get-Item . -OutVariable $key")]
    [InlineData("$all[0] = $other")]
    [InlineData("$alias = $all; $alias.SetValue($other, 0)")]
    [InlineData("$private = @(Get-ChildItem -Path $PSScriptRoot/Other/*.ps1)")]
    [InlineData("Set-Variable -Name all -Value $other")]
    public void Resolve_RejectsChangesToCombinedFileListOrItsSources(string mutation)
    {
        using var fixture = ArtifactFixture.Create($$"""
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1)
            $private = @(Get-ChildItem -Path $PSScriptRoot/Private/*.ps1)
            $all = $public + $private
            {{mutation}}
            foreach ($item in $all) { . $item.FullName }
            """, ".psm1");

        var error = Assert.Throws<InvalidOperationException>(() =>
            new PowerShellCompilationInputResolver().Resolve(fixture.ScriptPath));
        Assert.Contains("literal $PSScriptRoot path", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
