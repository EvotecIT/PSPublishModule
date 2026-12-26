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
# Pipeline input does not replace a default, and a default block runs only when its value is used.
function pv1 { [CmdletBinding()] param([Parameter(ValueFromPipeline)] $Value, $Other) begin { "b:$Value $($PSBoundParameters.ContainsKey('Value'))" } process { "p:$Value/$Other $($PSBoundParameters.Keys.Count)" } end { "e:$Value" } }
$PSDefaultParameterValues = @{ 'pv1:Value' = 'dflt'; 'pv1:Other' = 'o' }
1, 2 | pv1 -ErrorAction SilentlyContinue; pv1; pv1 -Value x; try { 1 | pv1 -Value x -ErrorAction Stop } catch { 'refused' }
function pn { [CmdletBinding()] param([Parameter(ValueFromPipelineByPropertyName)] $Name, [Parameter(ValueFromPipelineByPropertyName)] $Size) process { "n:$Name s:$Size" } }
$PSDefaultParameterValues = @{ 'pn:Name' = 'dn' }
[pscustomobject]@{ Name = 'a'; Size = 1 }, [pscustomobject]@{ Name = 'b' } | pn -ErrorAction SilentlyContinue; pn
function pm { [CmdletBinding()] param([Parameter(Mandatory, ValueFromPipeline)] [int]$Id) process { "id:$Id" } }
$PSDefaultParameterValues = @{ 'pm:Id' = 7 }; pm; 1, 2 | pm -ErrorAction SilentlyContinue
$PSDefaultParameterValues = @{ 'Write-Output:InputObject' = 'wd'; 'Split-Path:Path' = 'x/y' }
'in' | Write-Output -ErrorVariable e -ErrorAction SilentlyContinue; $e.Count; Write-Output; 'a/b' | Split-Path -Leaf -ErrorVariable e -ErrorAction SilentlyContinue; $e.Count; Split-Path -Leaf
$PSDefaultParameterValues = @{ 'Join-Path:ChildPath' = 'c' }; ('a' | Join-Path) -replace '\\', '/'
$PSDefaultParameterValues = @{ 'Write-Output:OutVariable' = { throw 'unused' } }; Write-Output hi -OutVariable explicit; "ex=$explicit"; $sp = @{ OutVariable = 'spv' }; Write-Output ho @sp; "$spv"
$PSDefaultParameterValues = @{ 'pv1:Value' = { throw 'unused' } }; pv1 -Value 1
$PSDefaultParameterValues = @{ 'pv1:OutVariable' = { 'made' } }; $null = pv1 2; "$made"
function two { [CmdletBinding(DefaultParameterSetName = 'A')] param([Parameter(ParameterSetName = 'A', ValueFromPipeline)] $A, [Parameter(ParameterSetName = 'B')] $B) process { "$($PSCmdlet.ParameterSetName) $A|$B" } }
$PSDefaultParameterValues = @{ 'two:A' = 'da' }; 1 | two -ErrorAction SilentlyContinue; two
$PSDefaultParameterValues = @{ 'Write-Output:OutVariable' = { $PSDefaultParameterValues.Clear(); 'cleared' } }; Write-Output hi | Out-Null; "$cleared $($PSDefaultParameterValues.Count)"
$PSDefaultParameterValues = @{ 'pv1:Other' = { $PSDefaultParameterValues.Clear(); 'gone' } }; pv1 3; $PSDefaultParameterValues.Count
$PSDefaultParameterValues = @{ 'ForEach-Object:Begin' = { $PSDefaultParameterValues.Clear(); { 'first' } } }; 4 | ForEach-Object { $_ }
