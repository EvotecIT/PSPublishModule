#requires -Version 5.1
# The shared process runner needs modern .NET. Re-enter the same public script
# once in the requested host, preserving paths, switches and the failure signal.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $EntryPoint,
    [Parameter(Mandatory)] [System.Collections.IDictionary] $Parameters
)

$ErrorActionPreference = 'Stop'
if ($Parameters['CompatibilityWorker']) { throw 'Select PowerShell 7.6 or later to run the compatibility worker.' }
$executable = if ($Parameters['PowerShell76Path']) { $Parameters['PowerShell76Path'] }
    elseif ($env:POWERFORGE_PWSH76_PATH) { $env:POWERFORGE_PWSH76_PATH }
    else { 'pwsh' }
$worker = (Get-Command -Name $executable -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$arguments = @('-NoProfile', '-NonInteractive', '-File', $EntryPoint, '-CompatibilityWorker')
foreach ($key in 'CliAssemblyPath','WorkspacePath','PowerShell76Path','PayloadCachePath','ThrottleLimit') {
    if ($Parameters[$key]) { $arguments += @("-$key", [string] $Parameters[$key]) }
}
foreach ($key in 'Offline','AllowExternalExecution') {
    if ($Parameters[$key]) { $arguments += "-$key" }
}
& $worker @arguments
if ($LASTEXITCODE -ne 0) { throw "Compatibility worker failed with exit code $LASTEXITCODE." }
