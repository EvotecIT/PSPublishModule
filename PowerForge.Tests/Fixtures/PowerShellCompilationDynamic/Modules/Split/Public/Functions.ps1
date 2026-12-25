function Get-Mod { [CmdletBinding()] param($P = $x) "mod $P x=$x n=$notset helper=$(Get-Helper) $(Invoke-Hidden) name=$($MyInvocation.MyCommand.Name)" }
function Set-Counter { [Alias('counter')] param() $script:Count++; $script:Count }
function Use-Block { param([scriptblock]$B) $x = 'function x'; $local = 'L'; 'before'; & $B; $B.Invoke(); 1 | ForEach-Object $B; Get-Helper }
function Show-Scope { "ea=$ErrorActionPreference v=$VerbosePreference x=$x callervar=$callervar g=$global:x"; Write-Verbose 'vv' }
function Test-Fail { Write-Error 'modfail'; 'after fail' }
function Test-Preview { [CmdletBinding(SupportsShouldProcess)] param() if ($PSCmdlet.ShouldProcess('t')) { 'did' } }
function Test-Pipe { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$I) begin { $n = 0 } process { $n += $I } end { "sum $n" } }
function Stop-It { throw 'stopped in module' }
function Test-Default { param($A = $(if ($script:Count -gt 5) { 'many' } else { 'few' })) $A }
