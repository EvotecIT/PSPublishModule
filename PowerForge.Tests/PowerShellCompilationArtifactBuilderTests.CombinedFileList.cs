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

    [Fact]
    public void Check_CombinedFileListRejectsAnExportListOverwrittenAfterTheLoop()
    {
        using var fixture = ArtifactFixture.Create("""
            $public = @(Get-ChildItem -Path $PSScriptRoot/Public/*.ps1)
            $private = @()
            $all = $public + $private
            foreach ($item in $all) { . $item.FullName }
            Set-Variable -Name public -Value $other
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
    [InlineData("a*", true)]
    [InlineData("unrelated*", false)]
    public void Resolve_CombinedFileListChecksAliasesDeclaredBeforeDiscovery(string pattern, bool writesList)
    {
        using var fixture = ArtifactFixture.Create($$"""
            Set-Alias tx Tee-Object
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
