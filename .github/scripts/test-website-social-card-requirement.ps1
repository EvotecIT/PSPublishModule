$ErrorActionPreference = 'Stop'

# Shadows the dotnet executable so restore, build and tool failures can be reproduced in any order.
function dotnet {
    $verb = [string]$args[0]
    $calls.Add($verb)
    $result = switch ($verb) {
        'restore' { if ($calls.Where({ $_ -eq 'restore' }).Count -le $case.RestoreFailures) { 1, 'error NU1301: feed unavailable' } else { 0, 'Restored' } }
        'build' { if ($case.BuildFails) { 1, 'error CS1002: ; expected' } else { 0, 'Build succeeded' } }
        'run' { $case.Run }
    }
    $global:LASTEXITCODE = $result[0]
    $result | Select-Object -Skip 1
}

$checker = Join-Path $PSScriptRoot 'Test-WebsiteSocialCardRequirement.ps1'
$cases = @(
    @{ Name = 'required'; Run = @(0, 'true'); Calls = 'restore,build,run'; Result = $true },
    @{ Name = 'not-required'; Run = @(0, 'false'); Calls = 'restore,build,run'; Result = $false },
    @{ Name = 'restore-recovers'; RestoreFailures = 2; Run = @(0, 'true'); Calls = 'restore,restore,restore,build,run'; Result = $true; Log = 'NU1301' },
    @{ Name = 'restore-keeps-failing'; RestoreFailures = 9; Calls = 'restore,restore,restore'; Error = 'Package restore'; Log = 'NU1301' },
    @{ Name = 'compile-error'; BuildFails = $true; Calls = 'restore,build'; Error = 'did not build'; Log = 'CS1002' },
    @{ Name = 'tool-error'; Run = @(1, 'Pipeline config not found'); Calls = 'restore,build,run'; Error = 'Unable to determine'; Log = 'Pipeline config not found' },
    @{ Name = 'unexpected-answer'; Run = @(0, 'maybe'); Calls = 'restore,build,run'; Error = 'Unable to determine'; Log = 'maybe' }
)
$failures = [Collections.Generic.List[string]]::new()
foreach ($case in $cases) {
    $calls = [Collections.Generic.List[string]]::new()
    $failure = ''
    $result = $null
    $transcript = Join-Path ([IO.Path]::GetTempPath()) ('pf-social-card-requirement-' + [Guid]::NewGuid().ToString('N') + '.log')
    # The transcript sees what the workflow log would show, including lines written straight to the host.
    Start-Transcript -LiteralPath $transcript | Out-Null
    try {
        $result = & $checker -RunnerRoot runner -WebsiteRoot site -PipelineConfig site/pipeline.json -PipelineMode ci -RetryDelaySeconds 0
    } catch { $failure = [string]$_ } finally { Stop-Transcript | Out-Null }
    $log = Get-Content -Raw -LiteralPath $transcript
    [IO.File]::Delete($transcript)

    $passed = ($calls -join ',') -eq $case.Calls -and $result -eq $case.Result
    $passed = $passed -and $(if ($case.Error) { $failure.Contains($case.Error) } else { $failure -eq '' })
    if ($case.Log) { $passed = $passed -and $log.Contains($case.Log) }
    if ($passed) { Write-Host "PASS: $($case.Name)" } else {
        $failures.Add($case.Name)
        Write-Host "FAIL: $($case.Name); calls=$($calls -join ','); result=$result; error=$failure"
    }
}
if ($failures.Count -gt 0) { throw "Social card requirement checks failed: $($failures -join ', ')" }
$global:LASTEXITCODE = 0
