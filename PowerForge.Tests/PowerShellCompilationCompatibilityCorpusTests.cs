namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactHardeningTests
{
    [Fact]
    public void CompatibilityComparisonRejectsOffsettingLossesAndDuplicateCheckRefreshes()
    {
        using var fixture = ArtifactFixture.Create("42");
        var corpus = Path.Combine(FindCorpusRepositoryRoot(), "Benchmarks", "PowerShellCompilation", "Corpus");
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            $corpus = '{{corpus.Replace("'", "''", StringComparison.Ordinal)}}'
            $root = '{{fixture.RootPath.Replace("'", "''", StringComparison.Ordinal)}}'
            $path = Join-Path $corpus 'compatibility.net10.json'
            $packet = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            $compare = Join-Path $corpus 'Compare-CompatibilityCorpus.ps1'
            $baseline = Join-Path $root 'baseline.json'
            $evidence = Join-Path $root 'evidence.json'
            $rows = foreach ($source in $packet.sources) {
                foreach ($script in $source.scripts) {
                    foreach ($mode in 'Strict','Hybrid') {
                        [ordered]@{ id = [IO.Path]::GetFileNameWithoutExtension($script); kind = 'Script'; mode = $mode
                            resources = 'Declared'; archiveSha256 = $source.sha256; status = 'Blocked' }
                    }
                }
            }
            $rows += foreach ($module in $packet.modules) {
                foreach ($variant in 'Strict/Declared','Hybrid/Declared','Hybrid/CompleteModule') {
                    $mode, $resources = $variant.Split('/')
                    [ordered]@{ id = $module.id; kind = 'Module'; mode = $mode; resources = $resources
                        archiveSha256 = $module.sha256; status = 'Blocked' }
                }
            }
            $report = [ordered]@{ schemaVersion = 1; packetSha256 = (Get-FileHash $path).Hash.ToLowerInvariant()
                semanticProfile = $packet.semanticProfile; platform = 'win-x64'; compilerSha256 = 'a' * 64; checks = $rows }
            $rows[0].status = 'Accepted'
            $rows[0].typedUnits = 1
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence
            & $compare -EvidencePath $evidence -BaselinePath $baseline -RefreshBaseline
            $before = (Get-FileHash $baseline).Hash
            $rows[0].typedUnits = 0
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline; throw 'Missed loss of typed units.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Strict/Declared/$($rows[0].id)")) { throw } }
            $rows[0].status = 'Blocked'
            $rows[1].status = 'Accepted'
            $rows[1].typedUnits = 1
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline; throw 'Missed Strict regression.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Strict/Declared/$($rows[0].id)")) { throw } }
            $rows[0] = $rows[1]
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline -RefreshBaseline; throw 'Accepted duplicate.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Hybrid/Declared/$($rows[1].id)")) { throw } }
            if ($before -ne (Get-FileHash $baseline).Hash) { throw 'Duplicate check replaced the baseline.' }
            """;

        var result = Run("pwsh", "-NoProfile", "-NonInteractive", "-Command", command);
        Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
    }
}
