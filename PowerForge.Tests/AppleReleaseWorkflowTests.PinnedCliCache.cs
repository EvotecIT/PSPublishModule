namespace PowerForge.Tests;

public sealed partial class AppleReleaseWorkflowTests
{
    [Fact]
    public void ApplePinnedCliCache_rejects_changed_toolchain_or_archive_before_execution()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var root = FindRepoRoot();
        var parent = Path.Combine(root, ".test-temp", $"pinned-cli-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(parent);
            var harness = Path.Combine(parent, "cache.ps1");
            File.WriteAllText(harness, CacheHarness);
            var result = Run("pwsh", parent, "-NoProfile", "-File", harness, Path.Combine(root, "scripts"), parent);
            result.EnsureSuccess();
            Assert.Contains("CACHE_CHECKED", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(parent)) Directory.Delete(parent, true);
        }
    }

    private const string CacheHarness = """
        param($Scripts, $Root)
        $ErrorActionPreference = 'Stop'
        $ast = [System.Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $Scripts 'Invoke-PinnedPowerForge.ps1'), [ref]$null, [ref]$null)
        foreach ($fn in $ast.FindAll({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $n.Name -in @('Assert-UnlinkedPath','Assert-PrivateUnixPath')}, $true)) {
            . ([scriptblock]::Create($fn.Extent.Text))
        }
        . (Join-Path $Scripts 'Invoke-PinnedPowerForge.Cache.ps1')
        $outDir = [IO.Directory]::CreateDirectory((Join-Path $Root 'built')).FullName
        $dir = [IO.Directory]::CreateDirectory((Join-Path $Root 'cache')).FullName
        [IO.File]::WriteAllText((Join-Path $outDir 'PowerForge.Cli.dll'), 'assembly')
        [IO.File]::WriteAllText((Join-Path $outDir 'dependency.dll'), 'dependency')
        $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
        $fingerprint = Get-PinnedCliFingerprint ('a' * 40) '10.0.405' $dotnet
        $digest = Save-PinnedCliArchive $outDir $dir $fingerprint
        $dest = [IO.Directory]::CreateDirectory((Join-Path $Root 'restored')).FullName
        Restore-PinnedCliArchive $dest $dir $fingerprint $digest
        if ([IO.File]::ReadAllText((Join-Path $dest 'dependency.dll')) -cne 'dependency') { throw 'Incomplete restore' }
        foreach ($change in 'source','sdk','corruption') {
            $dest = [IO.Directory]::CreateDirectory((Join-Path $Root $change)).FullName
            $key = $fingerprint
            if ($change -eq 'source') { $key = Get-PinnedCliFingerprint ('b' * 40) '10.0.405' $dotnet }
            if ($change -eq 'sdk') { $key = Get-PinnedCliFingerprint ('a' * 40) '10.0.406' $dotnet }
            if ($change -eq 'corruption') { [IO.File]::AppendAllText((Join-Path $dir "$digest.zip"), 'tampered') }
            try { Restore-PinnedCliArchive $dest $dir $key $digest; throw 'Unexpected cache hit' }
            catch { if ($_.Exception.Message -notmatch 'Pinned CLI cache .* mismatch') { throw } }
        }
        'CACHE_CHECKED'
        """;
}
