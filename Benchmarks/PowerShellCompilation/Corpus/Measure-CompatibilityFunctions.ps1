#requires -Version 5.1
# Run in a fresh pwsh process. Check one authored declaration at a time,
# without importing a package or evaluating its loader or function body.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CliAssemblyPath,
    [Parameter(Mandatory)] [string] $WorkspacePath,
    [Parameter(Mandatory)] [string] $PayloadCachePath,
    [Parameter(DontShow)] [switch] $CompatibilityWorker
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion -lt [version]'7.6') {
    & (Join-Path $PSScriptRoot 'Start-CompatibilityWorker.ps1') -EntryPoint $PSCommandPath -Parameters $PSBoundParameters
    return
}
. (Join-Path $PSScriptRoot 'Corpus.Runner.Common.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Assessment.Acquisition.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Compatibility.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Blockers.ps1')

$directory = Split-Path -Parent (Resolve-Path -LiteralPath $CliAssemblyPath).Path
$hashes = [ordered]@{}
foreach ($name in 'PowerForge.Compiler.Contracts','PowerForge.Compiler') {
    $path = Join-Path $directory "$name.dll"
    $hashes[$name] = (Get-FileHash -LiteralPath $path).Hash
    $assembly = [Reflection.Assembly]::LoadFrom($path)
    if ($assembly.Location -cne $path) { throw "Run in a fresh process with only the requested $name." }
}
$compiler = [PowerForge.PowerShellCompiler]::new()
$selection = Read-AssessmentPacket (Join-Path $PSScriptRoot 'compatibility.net10.json')
$run = (New-Item -ItemType Directory -Path (Join-Path $WorkspacePath ([guid]::NewGuid().ToString('N')))).FullName
$items = Get-CompatibilityInputs $selection.Packet $run $PayloadCachePath -Offline
$probe = Join-Path (New-Item -ItemType Directory -Path (Join-Path $run 'isolated')).FullName 'Probe.psm1'
$rows = [Collections.Generic.List[object]]::new()
$packages = @(foreach ($item in $items | Where-Object kind -eq Module) {
    $inventory = Get-CompatibilitySourceInventory -Root (Join-Path $run "source/$($item.archiveSha256)") -IncludeDefinition
    Write-Host "Checking $($item.id) ($($inventory.topLevelFunctions) declarations)"
    foreach ($entry in $inventory.functions) {
        $row = [ordered]@{
            module = $item.id; file = $entry.file; line = $entry.line; name = $entry.name
            category = $entry.category; status = 'Excluded'; blockers = @()
        }
        $rows.Add($row)
        if ($entry.category -in 'Example','Test') { continue }
        [IO.File]::WriteAllText($probe, $entry.definition, [Text.UTF8Encoding]::new($false))
        $request = [PowerForge.PowerShellCompilationRequest]::new($probe)
        $request.Mode = 'Strict'
        $request.TargetFramework = 'net10.0'
        $request.SemanticProfileId = $selection.Packet.semanticProfile
        $result = $compiler.Check($request)
        $row.status = 'Blocked'
        if ($result.CanProceed) {
            $functions = @($result.Explanation.Files | ForEach-Object Units | Where-Object Kind -eq Function)
            if ($functions.Count -ne 1 -or $functions[0].Name -cne $entry.name) {
                throw "Unexpected isolated plan for $($item.id) $($entry.file):$($entry.line)"
            }
            $row.status = if ($functions[0].Emitted -and $functions[0].Decision -eq 'Typed' -and
                !$functions[0].RuntimeCommandRegions -and !$functions[0].UsesNativeFunctionBinding -and
                !$functions[0].RetainedHostedSource -and !$functions[0].ShapingFallback -and
                !$result.Explanation.RuntimeFallbackUnits) { 'Typed' } else { 'Hosted' }
        } else {
            $row.blockers = @($result.Diagnostics | Where-Object Severity -eq Error | ForEach-Object {
                if ($_.FeatureId) { $_.FeatureId } else { $_.Code.ToString() }
            } | Sort-Object -Unique)
            if (!$row.blockers.Count) { throw "Missing diagnostics for $($item.id) $($entry.name)" }
            if (!$result.Explanation) { $row.status = 'NoPlan' }
        }
    }
    [ordered]@{
        id = $item.id; archiveSha256 = $item.archiveSha256; files = $inventory.files
        parseFailures = $inventory.parseFailures; declarations = $inventory.topLevelFunctions
    }
})
foreach ($name in $hashes.Keys) {
    if ((Get-FileHash -LiteralPath (Join-Path $directory "$name.dll")).Hash -ne $hashes[$name]) {
        throw "The $name assembly changed during assessment."
    }
}
$summary = @(Get-IsolatedFunctionSummary -Rows $rows.ToArray())
$report = Join-Path $run 'isolated-functions.json'
Write-Utf8Json $report ([ordered]@{
    schemaVersion = 1; packetSha256 = $selection.Sha256; assemblies = $hashes
    semanticProfile = $selection.Packet.semanticProfile; hostVersion = $PSVersionTable.PSVersion.ToString()
    packages = $packages; summary = $summary; functions = $rows.ToArray()
})
Write-Host $report
