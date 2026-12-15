namespace PowerForge.Tests;

public sealed partial class PowerShellCompilationArtifactHardeningTests
{
    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void CompatibilityBlockers_IsolateDeclarationsWithoutLoadingPackageOrCountingExamples()
    {
        using var fixture = ArtifactFixture.Create("throw 'never run loader'\nfunction Get-Outer { function Inner {} }", ".psm1");
        var corpus = Path.Combine(FindCorpusRepositoryRoot(), "Benchmarks", "PowerShellCompilation", "Corpus");
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            . '{{corpus.Replace("'", "''", StringComparison.Ordinal)}}/Corpus.Blockers.ps1'
            $root = '{{fixture.RootPath.Replace("'", "''", StringComparison.Ordinal)}}'
            foreach ($folder in 'Examples','Private','Public','Tests','Tools') {
                $dir = New-Item -ItemType Directory -Path (Join-Path $root $folder) -Force
                Set-Content -LiteralPath (Join-Path $dir.FullName 'one.ps1') -Value 'function Get-Duplicate { return 1 }'
            }
            $inventory = Get-CompatibilitySourceInventory $root -IncludeDefinition
            $outer = $inventory.functions | Where-Object { $_.category -eq 'Module' }
            if ($inventory.topLevelFunctions -ne 6 -or $outer.definition -cne 'function Get-Outer { function Inner {} }') { throw 'Incorrect extraction' }
            $categories = $inventory.functions | ForEach-Object { $_.category } | Sort-Object
            if (($categories -join ',') -ne 'Example,Module,Other,Private,Public,Test') { throw 'Incorrect categories' }
            $rows = @(
                [ordered]@{category='Private';status='Typed'}
                [ordered]@{category='Private';status='Typed'}
                [ordered]@{category='Private';status='Hosted'}
                [ordered]@{category='Public';status='Typed'}
            )
            $summary = @(Get-IsolatedFunctionSummary $rows)
            $group = $summary | Where-Object { $_.category -eq 'Private' -and $_.status -eq 'Typed' }
            if ($summary.Count -ne 3 -or $group['count'] -ne 2) { throw 'Conflated source categories or statuses' }
            """;
        foreach (var host in OperatingSystem.IsWindows() ? new[] { "pwsh", "powershell.exe" } : new[] { "pwsh" })
        {
            var result = Run(host, "-NoProfile", "-NonInteractive", "-Command", command);
            Assert.True(result.ExitCode == 0, host + result.StandardError + result.StandardOutput);
        }
    }

    [Fact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void CompatibilityBlockers_CountInputsByLaneAndSeparateEarlyFailures()
    {
        using var fixture = ArtifactFixture.Create("throw 'must not execute'\nfunction Invoke-Outer { process { function Inner {} ; Get-Date; Get-Date } }");
        var corpus = Path.Combine(FindCorpusRepositoryRoot(), "Benchmarks", "PowerShellCompilation", "Corpus");
        var command = $$"""
            $corpus = '{{corpus.Replace("'", "''", StringComparison.Ordinal)}}'
            $ErrorActionPreference = 'Stop'
            . (Join-Path $corpus 'Corpus.Blockers.ps1')
            $root = '{{fixture.RootPath.Replace("'", "''", StringComparison.Ordinal)}}'
            Set-Content -LiteralPath (Join-Path $root 'Broken.psm1') -Value 'function Bad {'
            $inventory = Get-CompatibilitySourceInventory $root
            if ($inventory.topLevelFunctions -ne 1 -or $inventory.functions[0].name -ne 'Invoke-Outer' -or
                !$inventory.functions[0].processBlock -or ($inventory.functions[0].commands -join ',') -ne 'Get-Date' -or
                ($inventory.parseFailures -join ',') -ne 'Broken.psm1') { throw 'Incorrect source inventory' }
            $counts = Get-CompatibilityFunctionCoverage @{ files = @(@{ units = @(
                [pscustomobject]@{ kind = 'Function'; emitted = $true; decision = 'RuntimeFallback'; retainedHostedSource = $false }
                [pscustomobject]@{ kind = 'Script'; emitted = $true; decision = 'Typed'; retainedHostedSource = $false }
            ) }) }
            if ($counts.total -ne 1 -or $counts.emitted -ne 1 -or $counts.runtimeRouted -ne 1 -or
                $counts.retainedSource -ne 0) { throw 'Incorrect function coverage' }
            function New-Check($id, $features, $plan = $true, $mode = 'Strict') {
                [pscustomobject]@{ id = $id; kind = 'Module'; mode = $mode; resources = 'Declared'
                    status = 'Blocked'; hasPlan = $plan; blockers = $features; firstError = 'blocked'
                    functionCoverage = $counts }
            }
            $rows = @(
                New-Check 'one' @('a','a')
                New-Check 'two' @('b','a')
                New-Check 'three' @('a','b','c')
                New-Check 'early' @('a') $false
                New-Check 'other' @('a') $true 'Hybrid'
            )
            $lanes = Get-CompatibilityBlockers $rows | ConvertTo-Json -Depth 12 | ConvertFrom-Json
            $strict = $lanes | Where-Object mode -eq Strict
            if ($lanes.Count -ne 2 -or $strict.affected[0].inputs -ne 3) { throw 'Diagnostic or lane double counted' }
            if ($strict.withoutPlan.id -ne 'early' -or $strict.coverage.Count -ne 3) { throw 'Early failure misclassified' }
            $pair = $strict.combinations | Where-Object signature -eq 'a + b'
            if ($pair.exact -join ',' -ne 'two' -or $pair.covered -join ',' -ne 'one,two') { throw 'Wrong set coverage' }
            if ($strict.combinations[0].coveredCount -ne 3) { throw 'Wrong priority' }
            """;
        var host = Environment.GetEnvironmentVariable("POWERFORGE_PWSH76_PATH") ?? "pwsh";
        foreach (var executable in OperatingSystem.IsWindows() ? new[] { host, "powershell.exe" } : new[] { host })
        {
            var result = Run(executable, "-NoProfile", "-NonInteractive", "-Command", command);
            Assert.True(result.ExitCode == 0, executable + ": " + result.StandardOutput + result.StandardError);
        }
    }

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
