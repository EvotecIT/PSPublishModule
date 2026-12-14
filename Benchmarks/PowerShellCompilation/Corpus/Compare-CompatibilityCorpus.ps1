#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $EvidencePath,
    [ValidateNotNullOrEmpty()] [string] $BaselinePath,
    [switch] $RefreshBaseline
)

$ErrorActionPreference = 'Stop'
if (-not $BaselinePath) { $BaselinePath = Join-Path $PSScriptRoot 'compatibility-baseline.win-x64.json' }
. (Join-Path $PSScriptRoot 'Corpus.Runner.Common.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Assessment.Acquisition.ps1')

$selection = Read-AssessmentPacket (Join-Path $PSScriptRoot 'compatibility.net10.json')
$report = Get-Content -LiteralPath $EvidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($report.schemaVersion -ne 1 -or $report.packetSha256 -cne $selection.Sha256 -or
    $report.semanticProfile -cne $selection.Packet.semanticProfile) { throw 'Compatibility evidence belongs to a different packet.' }

# Verify every input and lane before refreshing a floor. A missing row cannot be
# compensated by a duplicate, a different resource mode or a newly passing input.
$expected = @{}
foreach ($source in $selection.Packet.sources) {
    foreach ($path in $source.scripts) {
        $id = [IO.Path]::GetFileNameWithoutExtension($path)
        foreach ($mode in 'Strict','Hybrid') {
            $expected.Add("Script/$mode/Declared/$id", $source.sha256)
        }
    }
}
foreach ($module in $selection.Packet.modules) {
    foreach ($lane in 'Strict/Declared','Hybrid/Declared','Hybrid/CompleteModule') {
        $expected.Add("Module/$lane/$($module.id)", $module.sha256)
    }
}
$typed = [Collections.Generic.List[string]]::new()
$passed = foreach ($row in $report.checks) {
    $key = "$($row.kind)/$($row.mode)/$($row.resources)/$($row.id)"
    if (-not $expected.ContainsKey($key) -or $row.status -cnotin 'Accepted','Blocked' -or $expected[$key] -cne $row.archiveSha256) {
        throw "Invalid compatibility result for $key."
    }
    $expected.Remove($key)
    if ($row.status -ceq 'Accepted') {
        $key
        if ($row.typedUnits -gt 0) { $typed.Add($key) }
    }
}
if ($expected.Count) { throw 'Incomplete compatibility evidence.' }

$baseline = [ordered]@{
    schemaVersion = 1; packetSha256 = $selection.Sha256; platform = $report.platform
    compilerSha256 = $report.compilerSha256; accepted = @($passed | Sort-Object)
    acceptedWithTypedUnits = @($typed | Sort-Object)
}
if ($RefreshBaseline) {
    if ((Test-Path -LiteralPath $BaselinePath) -and (Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json).platform -cne $report.platform) {
        throw 'Use a separate baseline per platform.'
    }
    Write-Utf8Json $BaselinePath $baseline
    return
}
$previous = Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($previous.schemaVersion -ne 1 -or $previous.platform -cne $report.platform -or $previous.packetSha256 -cne $selection.Sha256) {
    throw 'Compatibility baseline belongs to a different packet or platform.'
}
$lost = @($previous.accepted | Where-Object { $_ -cnotin $baseline.accepted })
$gained = @($baseline.accepted | Where-Object { $_ -cnotin $previous.accepted })
$lostTyped = @($previous.acceptedWithTypedUnits | Where-Object { $_ -cnotin $baseline.acceptedWithTypedUnits })
[pscustomobject]@{ lost = $lost; gained = $gained; lostTyped = $lostTyped }
if ($lost.Count) { throw "Previously accepted inputs now blocked: $($lost -join ', ')" }
if ($lostTyped.Count) { throw "No typed units remain for: $($lostTyped -join ', ')" }
