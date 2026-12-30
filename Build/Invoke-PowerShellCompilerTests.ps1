#requires -Version 5.1
<#
.SYNOPSIS
Runs one part of the complete compiler test suite and records its result.
.DESCRIPTION
Test methods are discovered from the built test assembly, so new tests are included
without a list to maintain. Every part takes an equal share of the sorted methods.
A selected method without any result counts as a problem, also when the test host stops early.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Name,
    [Parameter(Mandatory)] [string] $ResultsPath,
    [ValidateRange(1, 64)] [int] $Part = 1,
    [ValidateRange(1, 64)] [int] $PartCount = 1,
    [string] $Filter = 'Category=PowerShellCompilation|Category=PowerShellCompilerGate|FullyQualifiedName~PowerShellCompilation|FullyQualifiedName~PowerShellDynamicCompilation',
    [ValidateRange(1, 32)] [int] $MaxParallelThreads = 4
)

$ErrorActionPreference = 'Stop'
if ($Part -gt $PartCount) { throw "Part $Part does not exist when the suite has $PartCount parts." }
$ResultsPath = [IO.Path]::GetFullPath($ResultsPath)
New-Item -ItemType Directory -Path $ResultsPath -Force | Out-Null
$project = Join-Path $PSScriptRoot '../PowerForge.Tests/PowerForge.Tests.csproj'
$common = @($project, '-c', 'Release', '--no-build', '--no-restore', '--nologo')

$listing = @(& dotnet test @common --list-tests --filter $Filter)
if ($LASTEXITCODE -ne 0) { throw "Compiler tests could not be listed (exit $LASTEXITCODE)." }
# Theory rows share the name before their arguments.
$methods = [string[]] @($listing | Where-Object { $_ -match '^\s+PowerForge\.Tests\.' } |
    ForEach-Object { ($_.Trim() -split '\(', 2)[0] } | Select-Object -Unique)
[Array]::Sort($methods, [StringComparer]::Ordinal)
$selected = @(for ($index = $Part - 1; $index -lt $methods.Count; $index += $PartCount) { $methods[$index] })
if ($selected.Count -eq 0) { throw 'No compiler tests were found.' }
Write-Host "Running $($selected.Count) of $($methods.Count) compiler test methods."

# The selection is longer than a Windows command line allows.
$settingsPath = Join-Path $ResultsPath "$Name.runsettings"
$expression = [Security.SecurityElement]::Escape(($selected | ForEach-Object { "FullyQualifiedName=$_" }) -join '|')
Set-Content -LiteralPath $settingsPath -Value "<RunSettings><RunConfiguration><TestCaseFilter>$expression</TestCaseFilter></RunConfiguration></RunSettings>"
$trxPath = Join-Path $ResultsPath "$Name.trx"
Remove-Item -LiteralPath $trxPath -ErrorAction Ignore
& dotnet test @common --settings $settingsPath --logger "trx;LogFileName=$Name.trx" --results-directory $ResultsPath `
    --blame-hang-timeout 30min --blame-hang-dump-type none -- "xUnit.MaxParallelThreads=$MaxParallelThreads"
$exitCode = $LASTEXITCODE

$results = @(if (Test-Path -LiteralPath $trxPath) {
    [xml] $trx = Get-Content -LiteralPath $trxPath -Raw
    $trx.TestRun.Results.UnitTestResult
})
$reported = @($results | ForEach-Object { ($_.testName -split '\(', 2)[0] } | Select-Object -Unique)
$failed = @($results | Where-Object outcome -notin 'Passed', 'NotExecuted' |
    ForEach-Object { ($_.testName -split '\(', 2)[0] } | Sort-Object -Unique)
$missing = @($selected | Where-Object { $_ -cnotin $reported })
$passed = $exitCode -eq 0 -and $failed.Count -eq 0 -and $missing.Count -eq 0
[ordered]@{
    name = $Name
    passed = $passed
    methods = $selected.Count
    cases = $results.Count
    failed = $failed
    missing = $missing
} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $ResultsPath "$Name.json")

Write-Host "$($results.Count) cases ran; $($failed.Count) methods failed and $($missing.Count) have no result."
if (-not $passed) {
    $failed | ForEach-Object { Write-Host "Failed: $_" }
    $missing | ForEach-Object { Write-Host "No result: $_" }
    throw "Compiler tests did not pass (exit $exitCode)."
}
