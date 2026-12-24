Import-Module $PSScriptRoot\..\Base\Base.psm1
function Get-Wrapped { param($N) "[$(Get-BaseName $N)]" }
function Get-Internal { 'internal' }
function Join-All { [CmdletBinding()] param([Parameter(ValueFromPipeline)][string]$Item, [scriptblock]$With) begin { $all = @() } process { $all += & $With $Item } end { $all -join '+' } }
Export-ModuleMember -Function Get-Wrapped, Join-All
