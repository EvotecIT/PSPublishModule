#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ServiceName = '{{ServiceName}}',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

$serviceName = $ServiceName

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne 'Stopped') {
        Stop-Service -Name $serviceName -Force:$Force.IsPresent -ErrorAction SilentlyContinue
    }
    & sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 1
}

# Install-Service.ps1 records the installed files for upgrade cleanup; the record ends with the service.
$installedState = Join-Path -Path (Split-Path -Parent $PSCommandPath) -ChildPath 'ServicePackage.Installed.json'
if (Test-Path -LiteralPath $installedState -PathType Leaf) {
    Remove-Item -LiteralPath $installedState -Force -ErrorAction SilentlyContinue
}

Get-Service -Name $serviceName -ErrorAction SilentlyContinue
