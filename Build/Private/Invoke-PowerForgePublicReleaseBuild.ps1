[CmdletBinding()]
param([Parameter(Mandatory)] [string] $RequestPath, [Parameter(Mandatory)] [string] $ResultPath)

$ErrorActionPreference = 'Stop'
$request = Import-Clixml -LiteralPath $RequestPath
Import-Module -Name $request.ModuleHostPath -Force
$request.Remove('ModuleHostPath')
Invoke-PowerForgeRelease @request -Confirm:$false | Export-Clixml -LiteralPath $ResultPath
