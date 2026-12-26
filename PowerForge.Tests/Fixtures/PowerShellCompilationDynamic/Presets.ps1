# Values that $PSDefaultParameterValues supplies, and parameters that keep output, given more than once or shortened.
function f { [CmdletBinding()] param([string]$ErrorV) "ErrorV=$ErrorV" }; f -ErrorV hello
function ts { [CmdletBinding()] param([Parameter(ParameterSetName='A', Mandatory)] $A, [Parameter(ParameterSetName='B', Mandatory)] $B, $C) "$($PSCmdlet.ParameterSetName):$A$B C=$C bound=$(($PSBoundParameters.Keys | Sort-Object) -join ',')" }
$PSDefaultParameterValues = @{ 'ts:B' = 42 }
try { ts } catch { "err $($_.Exception.Message)" }
try { ts -B 5 } catch { "err" }
try { ts -A 1 } catch { "err A $($_.Exception.Message)" }
$PSDefaultParameterValues = @{ 'ForEach-Object:Begin' = {{ 'begin' }}; 'Write-Output:OutVariable' = 'saved' }
1 | ForEach-Object { "p$_" }
Write-Output abc | Out-Null; "saved=$saved"
Write-Output def -OutVariable other | Out-Null; "saved=$saved other=$other"
$PSDefaultParameterValues = @{ 'f:OutVariable' = 'fo'; 'Where-Object:OutVariable' = 'wo' }
$null = f -ErrorV z; "fo=$fo"
1..3 | Where-Object { $_ -gt 1 } | Out-Null; "wo=$wo"
$PSDefaultParameterValues.Clear()
$p = @{ OutVariable = 'splatVar' }; $splatVar = 'untouched'
Write-Output hi @p -OutVariable direct; "splat=$splatVar direct=$direct"
try { Write-Output hi -OutVariable a1 -OutVariable a2 } catch { "dup" }
$ExecutionContext.SessionState.PSVariable.Set(('PSDefault' + 'ParameterValues'), @{ 'Write-Output:NoEnumerate' = $true })
(Write-Output (1, 2) | Measure-Object).Count
function g { [CmdletBinding()] param($ErrorVal) "own=$ErrorVal" }; g -ErrorV x
function hh { [CmdletBinding()] param($Pvx) "own=$Pvx" }; hh -pv x
function k { [CmdletBinding(DefaultParameterSetName='A')] param([Parameter(ParameterSetName='A')] $A, [Parameter(ParameterSetName='B')] $B, [Parameter(Position=0)]$N) "$($PSCmdlet.ParameterSetName):$A|$B|$N" }
$PSDefaultParameterValues = @{ 'k:B' = 1 }; k; k 5; k -A 2
$PSDefaultParameterValues = @{ 'k:B' = 1; 'k:A' = 3 }; k; k -B 7
$PSDefaultParameterValues = @{ 'k:N' = { 'late' } }; k; k 5
$PSDefaultParameterValues = @{ 'ForEach-Object:Begin' = {{ 'b' }}; 'ForEach-Object:End' = {{ 'e' }} }; 1 | ForEach-Object { $_ }; 1 | ForEach-Object -Begin { 'own' } -Process { $_ }; try { 'abc' | ForEach-Object Length } catch { 'member set' }; try { 'abc' | ForEach-Object ToUpper } catch { 'member set' }
$PSDefaultParameterValues = @{ '*:OutVariable' = 'all' }; $q = 1..2 | Where-Object { $_ -gt 1 }; "all=$all"; $sp = @{ ErrorVariable = 'se' }; Get-Item nope @sp -ErrorVariable de -ErrorAction SilentlyContinue; "$($se.Count) $($de.Count)"
