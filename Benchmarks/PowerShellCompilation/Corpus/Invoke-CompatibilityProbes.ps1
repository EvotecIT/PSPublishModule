#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CliAssemblyPath,
    [Parameter(Mandatory)] [string] $WorkspacePath,
    [Parameter(Mandatory)] [string] $PowerShell76Path,
    [string] $PayloadCachePath,
    [switch] $Offline,
    [switch] $AllowExternalExecution,
    [Parameter(DontShow)] [switch] $CompatibilityWorker
)

$ErrorActionPreference = 'Stop'
if (-not $AllowExternalExecution) { throw 'These local probes execute third-party code. Review the four pinned workflows before opting in.' }
if ($PSVersionTable.PSVersion -lt [version]'7.6') {
    & (Join-Path $PSScriptRoot 'Start-CompatibilityWorker.ps1') -EntryPoint $PSCommandPath -Parameters $PSBoundParameters
    return
}
. (Join-Path $PSScriptRoot 'Corpus.Runner.Common.ps1')
. (Join-Path $PSScriptRoot 'Corpus.Assessment.Acquisition.ps1')
. (Join-Path $PSScriptRoot 'Workflows/Unfamiliar/Unfamiliar.Fixtures.ps1')

function Invoke-CompatibilityObservation {
    param($Entry, [string] $Path, [string] $Root, [bool] $Original, [bool] $Positive, [switch] $Utf8)
    $null = New-Item -ItemType Directory -Path $Root
    $executable = $shell
    $arguments = @('-NoProfile','-NonInteractive','-File')
    if ($Entry.workloadKind -eq 'Module') {
        $arguments += @((Join-Path $PSScriptRoot 'Observe-IndependentModuleWorkflow.ps1'),$Path,$Entry.id,$Root)
    } else {
        if ($Utf8) {
            # The Strict executable sets Console.OutputEncoding to UTF-8. Match
            # that stream contract while keeping the ordinary -File comparison.
            $arguments = @('-NoProfile','-NonInteractive','-CommandWithArgs',
                '[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $values=@($args | Select-Object -Skip 1); & $args[0] @values; exit $LASTEXITCODE',
                $Path)
        } elseif ($Original) { $arguments += $Path } else { $executable = $Path; $arguments = @() }
        $arguments += @(New-UnfamiliarScriptArguments $Entry $Root (Split-Path -Parent $Path) $Positive)
    }
    $process = Invoke-OwnedProcess -FileName $executable -Arguments $arguments -WorkingDirectory $Root -TimeoutSeconds 90 -Environment @{ NO_COLOR = '1' }
    $expectedExit = if ($Entry.id -eq 'check-ipv4-address' -and -not $Positive) { 1 } else { 0 }
    if ($process.ExitCode -ne $expectedExit -or $process.StandardError -or [string]::IsNullOrWhiteSpace($process.StandardOutput)) {
        throw "$($Entry.id) unexpected process result $($process.ExitCode) $($process.StandardError)"
    }
    return $process
}

$workspace = [IO.Path]::GetFullPath($WorkspacePath)
if (-not $PayloadCachePath) { $PayloadCachePath = Join-Path $workspace 'payloads' }
$run = (New-Item -ItemType Directory -Path (Join-Path $workspace ([guid]::NewGuid().ToString('N')))).FullName
Write-Host "Compatibility probes $run"
$cli = (Resolve-Path -LiteralPath $CliAssemblyPath).Path
$shell = (Resolve-Path -LiteralPath $PowerShell76Path).Path
$identity = Invoke-OwnedProcess $shell @('-NoProfile','-NonInteractive','-Command','$PSVersionTable.PSVersion.ToString()') $run
if ($identity.ExitCode -ne 0 -or $identity.StandardOutput.Trim() -notmatch '^7\.6\.\d+$') { throw 'Use the PowerShell 7.6 host.' }
$packet = Read-AssessmentPacket (Join-Path $PSScriptRoot 'compatibility.net10.json')
$scriptPacket = Read-AssessmentPacket (Join-Path $PSScriptRoot 'unfamiliar-workflows.net10.json')
$modulePacket = Read-AssessmentPacket (Join-Path $PSScriptRoot 'independent-readiness.net10.json')
$entries = @($scriptPacket.Packet.workloads | Where-Object id -in 'check-ipv4-address','count-characters')
$entries += @($modulePacket.Packet.workloads | Where-Object id -in 'PSIni','PSFolderSize')
if ($entries.Count -ne 4 -or @($entries.id | Sort-Object -Unique).Count -ne 4) { throw 'Missing or duplicate probe entries.' }
$compiler = Join-Path (Split-Path -Parent $cli) 'PowerForge.Compiler.dll'
$report = [ordered]@{
    schemaVersion = 1; packetSha256 = $packet.Sha256
    cliSha256 = (Get-FileHash -LiteralPath $cli).Hash; compilerSha256 = (Get-FileHash -LiteralPath $compiler).Hash
    hostVersion = $identity.StandardOutput.Trim(); hostSha256 = (Get-FileHash -LiteralPath $shell).Hash
    platform = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier; workflows = @()
}
$targets = foreach ($entry in $entries) {
    [pscustomobject]@{ entry = $entry; mode = 'Hybrid' }
    if ($entry.id -in 'check-ipv4-address','count-characters') { [pscustomobject]@{ entry = $entry; mode = 'Strict' } }
}
foreach ($target in $targets) {
    $entry = $target.entry
    $record = [ordered]@{ id = $entry.id; payloadSha256 = $entry.acquisition.sha256; mode = $target.mode; built = $false; equivalent = $false; cases = @() }
    $report.workflows += $record
    Write-Host "Checking and building $($entry.id) in $($target.mode)"
    try {
        $module = $entry.workloadKind -eq 'Module'
        $resources = if ($module) { 'CompleteModule' } else { 'Declared' }
        if ($module) {
            $pin = $packet.Packet.modules | Where-Object id -eq $entry.id
            if ($pin.sha256 -ne $entry.acquisition.sha256) { throw 'Module probe and analysis payloads differ.' }
            $entry.acquisition.url = "https://cdn.powershellgallery.com/packages/$($pin.id).$($pin.version).nupkg".ToLowerInvariant()
        }
        $payload = Get-VerifiedPayload $entry $PayloadCachePath -OfflineMode:$Offline
        $scope = (New-Item -ItemType Directory -Path (Join-Path $run "$($entry.id)-$($target.mode)")).FullName
        $root = Get-AssessmentSourceRoot $entry $payload (Join-Path $scope 'source')
        $source = Assert-ContainedPath $root (Join-Path $root $entry.entryPoint) 'Probe entry'
        $record.sourceSha256 = (Get-FileHash -LiteralPath $source).Hash.ToLowerInvariant()
        $review = Join-Path $scope 'review.json'
        $output = Join-Path $scope 'artifact'
        $options = @('--mode',$target.mode,'--framework','net10.0','--semantic-profile',$packet.Packet.semanticProfile,
            '--resource-mode',$resources,'--out',$output,'--output','json')
        $check = Invoke-OwnedProcess dotnet (@($cli,'powershell','check',$source) + $options + @('--write-review',$review)) $scope
        $null = ConvertFrom-CorpusCliProcess $check -Label 'Probe eligibility'
        $build = Invoke-OwnedProcess dotnet (@($cli,'powershell','build',$source) + $options + @('--reviewed-check',$review,'--no-build-cache')) $scope
        $artifact = (ConvertFrom-CorpusCliProcess $build -Label 'Probe build').result
        $path = Assert-ContainedPath $output $artifact.artifactPath 'Probe artifact'
        if (-not $artifact.succeeded -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'No compiled artifact.' }
        $record.built = $true
        $record.buildMilliseconds = $build.DurationMilliseconds
        $record.primaryBytes = (Get-Item -LiteralPath $path).Length
        $record.outputBytes = (Get-ChildItem -LiteralPath $output -File -Recurse | Measure-Object Length -Sum).Sum
        $record.emittedUnits = $artifact.manifest.emittedUnits
        $record.runtimeRoutedUnits = $artifact.manifest.runtimeRoutedUnits
        $record.allowsPowerShellRuntimeEvaluation = $artifact.manifest.allowsPowerShellRuntimeEvaluation
        $record.dependencyClosureVerified = $artifact.manifest.dependencyClosureVerified
        if ($target.mode -eq 'Strict' -and ($record.emittedUnits -lt 1 -or $record.runtimeRoutedUnits -ne 0 -or
            $record.allowsPowerShellRuntimeEvaluation -or -not $record.dependencyClosureVerified)) {
            throw 'The Strict artifact lacks runtime-independent emission proof.'
        }
        $cases = if ($module) { $true } else { $true, $false }
        foreach ($positive in $cases) {
            $default = Invoke-CompatibilityObservation $entry $source (Join-Path $scope "original-$positive") $true $positive
            $original = if ($target.mode -eq 'Strict') {
                Invoke-CompatibilityObservation $entry $source (Join-Path $scope "utf8-$positive") $true $positive -Utf8
            } else { $default }
            $withdrawn = "$root.withdrawn"
            Move-Item -LiteralPath $root -Destination $withdrawn
            try {
                $generated = Invoke-CompatibilityObservation $entry $path (Join-Path $scope "generated-$positive") $false $positive
            } finally { Move-Item -LiteralPath $withdrawn -Destination $root }
            $record.cases += [ordered]@{
                positive = $positive; originalMilliseconds = $original.DurationMilliseconds; generatedMilliseconds = $generated.DurationMilliseconds
                exitCode = $original.ExitCode; matched = $original.StandardOutput.Equals($generated.StandardOutput, [StringComparison]::Ordinal)
                matchedDefaultHost = $default.StandardOutput.Equals($generated.StandardOutput, [StringComparison]::Ordinal)
            }
        }
        $record.equivalent = @($record.cases | Where-Object { -not $_.matched }).Count -eq 0
    } catch { $record.error = $_.Exception.Message }
}
Write-Utf8Json (Join-Path $run 'probes.json') $report
if ($report.compilerSha256 -ne (Get-FileHash -LiteralPath $compiler).Hash -or $report.cliSha256 -ne (Get-FileHash -LiteralPath $cli).Hash -or
    $report.hostSha256 -ne (Get-FileHash -LiteralPath $shell).Hash) { throw 'Compiler or PowerShell changed during the probes.' }
if ($report.workflows.equivalent -contains $false) { throw 'Incomplete or differing observations. Inspect probes.json.' }
