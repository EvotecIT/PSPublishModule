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
            . (Join-Path $corpus 'Corpus.Assessment.Acquisition.ps1')
            $path = Join-Path $corpus 'compatibility.net10.json'
            $selection = Read-AssessmentPacket $path
            $packet = $selection.Packet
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
            $report = [ordered]@{ schemaVersion = 1; packetSha256 = $selection.Sha256
                semanticProfile = $packet.semanticProfile; platform = 'win-x64'; compilerSha256 = 'a' * 64; checks = $rows }
            $rows[0].status = 'Accepted'
            $rows[0].typedUnits = 1
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence -Encoding UTF8
            & $compare -EvidencePath $evidence -BaselinePath $baseline -RefreshBaseline
            $match = & $compare -EvidencePath $evidence -BaselinePath $baseline
            if ($match.lost.Count -or $match.lostTyped.Count -or $match.gained.Count) { throw 'Same inputs did not match.' }
            $before = (Read-AssessmentPacket $baseline).Sha256
            $rows[0].typedUnits = 0
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence -Encoding UTF8
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline; throw 'Missed loss of typed units.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Strict/Declared/$($rows[0].id)")) { throw } }
            $rows[0].status = 'Blocked'
            $rows[1].status = 'Accepted'
            $rows[1].typedUnits = 1
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence -Encoding UTF8
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline; throw 'Missed Strict regression.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Strict/Declared/$($rows[0].id)")) { throw } }
            $rows[0] = $rows[1]
            $report | ConvertTo-Json -Depth 8 | Set-Content $evidence -Encoding UTF8
            try { & $compare -EvidencePath $evidence -BaselinePath $baseline -RefreshBaseline; throw 'Accepted duplicate.' }
            catch { if (-not $_.Exception.Message.Contains("Script/Hybrid/Declared/$($rows[1].id)")) { throw } }
            if ($before -ne (Read-AssessmentPacket $baseline).Sha256) { throw 'Duplicate check replaced the baseline.' }
            """;

        var host = Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh";
        foreach (var executable in OperatingSystem.IsWindows() ? new[] { host, "powershell.exe" } : new[] { host })
        {
            var result = Run(executable, "-NoProfile", "-NonInteractive", "-Command", command);
            Assert.True(result.ExitCode == 0, executable + ": " + result.StandardOutput + result.StandardError);
        }
    }
}
