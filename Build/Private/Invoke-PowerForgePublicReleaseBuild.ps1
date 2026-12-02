[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $RequestPath,
    [Parameter(Mandatory)] [string] $ResultPath,
    [Parameter(Mandatory)] [string] $EngineReadyPath
)

$ErrorActionPreference = 'Stop'
$request = Import-Clixml -LiteralPath $RequestPath
Import-Module -Name $request.ModuleHostPath -Force
[IO.File]::WriteAllText($EngineReadyPath, '')
$request.Remove('ModuleHostPath')
Invoke-PowerForgeRelease @request -Confirm:$false | Export-Clixml -LiteralPath $ResultPath
