#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CliAssemblyPath,
    [Parameter(Mandatory)] [string] $WorkspacePath,
    [string] $PayloadCachePath,
    [ValidateRange(1,8)] [int] $ThrottleLimit = 2,
    [switch] $Offline,
    [Parameter(DontShow)] [switch] $CompatibilityWorker
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion -lt [version]'7.6') {
    & (Join-Path $PSScriptRoot 'Start-CompatibilityWorker.ps1') -EntryPoint $PSCommandPath -Parameters $PSBoundParameters
    return
}
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'Corpus.Runner.Common.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Assessment.Acquisition.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Compatibility.ps1')

$cli = (Resolve-Path -LiteralPath $CliAssemblyPath).Path
$compiler = Join-Path (Split-Path -Parent $cli) 'PowerForge.Compiler.dll'
$cliHash = (Get-FileHash -LiteralPath $cli).Hash
$compilerHash = (Get-FileHash -LiteralPath $compiler).Hash
$selection = Read-AssessmentPacket (Join-Path $PSScriptRoot 'compatibility.net10.json')
$profileId = $selection.Packet.semanticProfile
$workspace = [IO.Path]::GetFullPath($WorkspacePath)
if (-not $PayloadCachePath) { $PayloadCachePath = Join-Path $workspace 'payloads' }
$run = (New-Item -ItemType Directory -Path (Join-Path $workspace ([guid]::NewGuid().ToString('N')))).FullName
Write-Host "Compatibility run $run"
$items = @(Get-CompatibilityInputs $selection.Packet $run $PayloadCachePath -Offline:$Offline)
$helpers = $PSScriptRoot
$rows = @($items | ForEach-Object -ThrottleLimit $ThrottleLimit -Parallel {
    $ErrorActionPreference = 'Stop'
    . (Join-Path $using:helpers 'Corpus.Runner.Common.ps1')
    . (Join-Path $using:helpers 'Corpus.Compatibility.ps1')
    . (Join-Path $using:helpers 'Corpus.Blockers.ps1')
    $item = $_
    Write-Host "Checking $($item.id)"
    Invoke-CompatibilityCheck $item $using:cli $using:run $using:profileId Strict Declared
    Invoke-CompatibilityCheck $item $using:cli $using:run $using:profileId Hybrid Declared
    if ($item.kind -eq 'Module') {
        Invoke-CompatibilityCheck $item $using:cli $using:run $using:profileId Hybrid CompleteModule
    }
} | Sort-Object kind, mode, resources, id)
if ((Get-FileHash -LiteralPath $cli).Hash -ne $cliHash -or (Get-FileHash -LiteralPath $compiler).Hash -ne $compilerHash) {
    throw 'The compiler changed during the compatibility run.'
}
$report = [ordered]@{
    schemaVersion = 1; packetId = $selection.Packet.packetId; packetSha256 = $selection.Sha256
    semanticProfile = $profileId; cliSha256 = $cliHash; compilerSha256 = $compilerHash
    platform = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
    summary = @(Get-CompatibilitySummary $rows)
    checks = $rows
}
Write-Utf8Json (Join-Path $run 'compatibility.json') $report
. (Join-Path $PSScriptRoot 'Corpus.Blockers.ps1')
Write-Utf8Json (Join-Path $run 'module-source-inventory.json') ([ordered]@{
    packetSha256 = $selection.Sha256
    modules = @(foreach ($item in $items | Where-Object kind -eq Module) {
        $root = Join-Path $run "source/$($item.archiveSha256)"
        [ordered]@{
            id = $item.id; archiveSha256 = $item.archiveSha256
            inventory = Get-CompatibilitySourceInventory -Root $root
        }
    })
})
Write-Utf8Json (Join-Path $run 'blockers.json') ([ordered]@{
    packetSha256 = $selection.Sha256; compilerSha256 = $compilerHash
    lanes = @(Get-CompatibilityBlockers $rows)
})
$report.summary | ForEach-Object { [pscustomobject] $_ } | Format-Table kind,mode,resources,submitted,accepted,acceptedWithTypedUnits,blocked,errors
if ($rows.Count -ne 350 -or $rows.status -contains 'Error') { throw 'Incomplete compatibility evidence. Inspect compatibility.json.' }
