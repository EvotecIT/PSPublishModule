# Leaving code that makes a value, and less common forms of values, blocks and parameters.
function r1 { 'before'; $x = if ($true) { return 5 }; 'after'; "x=$x" }
"r1: " + ((r1) -join ',')
function r2 { $x = foreach ($i in 1..3) { if ($i -eq 2) { return "r$i" }; $i }; 'end' }
"r2: " + ((r2) -join ',')
function r3 { "a$(return 7)b"; 'more' }
"r3: " + ((r3) -join ',')
function r4 { $x = 1; $y = @(1; return 9; 3); 'z' }
"r4: " + ((r4) -join ',')
function r5 { $x = $(try { return 'try' } finally { 'fin' }); 'n' }
"r5: " + ((r5) -join ',')
function r6 { $x = switch (1) { 1 { return } }; 'no' }
"r6: " + ((r6) -join ',')
function r7 { $x = & { return 3 }; "x=$x" }
"r7: " + ((r7) -join ',')
function r8 { Write-Output 1 $(if ($true) { return 'q' }) ; 'w' }
function r9 { $null = if ($true) { return 'z' }; 'w' }
"r9: " + ((r9) -join ',')
1..3 | % { $v = if ($_ -eq 2) { return "s$_" }; "it$_" }
class K { [int] M() { $x = if ($true) { return 4 }; return 5 } }
[K]::new().M()
$a = New-Object 'object[,]' 2,3; $a[1,2] = 'x'; $a[1,2]; $a.Rank; $a.GetLength(1); $a.Length; "$($a.GetType())"
$b = [int[,]]::new(2,2); $b[0,1] = 7; ($b | % { $_ }) -join ','
[string]::IsNullOrEmpty([NullString]::Value); [string]::Concat('a',[NullString]::Value,'b'); $null -eq [NullString]::Value; "[$([NullString]::Value)]"
$n=[NullString]::Value
$sb = { begin { 'b' } process { "p$_" } end { 'e' } }
(1..2 | & $sb) -join ','
(1..2 | & { process { $_ * 2 } }) -join ','
& $sb
$sb.InvokeReturnAsIs() -join ','
1..2 | ForEach-Object $sb
(,(3,4) | & { param([Parameter(ValueFromPipeline)]$q) process { "q$q" } })
$PSDefaultParameterValues['Write-Output:NoEnumerate'] = $true
(Write-Output (1,2) | Measure-Object).Count
$PSDefaultParameterValues.Clear()
$PSDefaultParameterValues = @{ 'dflt:B' = 'given'; 'd*:C' = { 'calc' }; '*:ErrorAction' = 'SilentlyContinue' }
function dflt { [CmdletBinding()] param($A,$B,$C) "A=$A B=$B C=$C " + (($PSBoundParameters.Keys | Sort-Object) -join ',') }
dflt -A 1; dflt -B own
function plain { param($B) "plain $B" }; $PSDefaultParameterValues['plain:B']='x'; plain
Get-Item nope; "quiet"
$PSDefaultParameterValues['Disabled']=$true; dflt; $PSDefaultParameterValues.Remove('Disabled')
"$($PSDefaultParameterValues.Count)"
$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath('x\y.txt') -replace [regex]::Escape($PWD.Path),'~'
$ExecutionContext.SessionState.Path.CurrentLocation.Path -eq $PWD.Path
$ExecutionContext.SessionState.Path.Combine('a','b')
$zz=5; $ExecutionContext.SessionState.PSVariable.GetValue('zz'); $ExecutionContext.SessionState.PSVariable.Set('zz',6); $zz
"$($ExecutionContext.SessionState.LanguageMode)"
function ec { [CmdletBinding()] param() $PSCmdlet.GetUnresolvedProviderPathFromPSPath('q') -replace [regex]::Escape($PWD.Path),'~'; $PSCmdlet.SessionState.PSVariable.GetValue('zz') }; ec
@([pscustomobject]@{n=1;m='a'},[pscustomobject]@{n=2;m='b'}) | Where-Object -Property n -EQ -Value 2 | % m
@([pscustomobject]@{n=1;m='a'},[pscustomobject]@{n=2;m='b'}) | Where-Object m -Value b -CEQ | % m
1..3 | ForEach-Object -MemberName ToString | % { $_.GetType().Name }
'a','b' | ForEach-Object -MemberName Replace -ArgumentList a,z
'a','b' | ForEach-Object Replace a z
12345678901234567890123; (12345678901234567890123).GetType().Name; 5n
$foo = 'data'; $d = data { @{ x = 1 } }; $d.x; data named { 'q' }; $named
function b1 { foreach ($i in 1..2) { $x = if (1) { "p$i"; if ($i -eq 1) { continue }; 'q'; break }; 'no' }; 'end' }
"b1: " + ((b1) -join ',')
function b2 { foreach ($i in 1..2) { $x = @("p$i"; continue) }; 'end' }
"b2: " + ((b2) -join ',')
function ob { [CmdletBinding()] param([Obsolete('use B')]$A, [Obsolete()]$C, $B) "A=$A" }
ob -A 1; ob -B 2; ob -C 1
"l1`nl2" | Set-Content t.txt
switch -File t.txt { 'l1' { "one $_" } default { "d $_" } }
switch -Regex -File ./t.txt { '^l(\d)' { $Matches[1] } }
function rr([ref]$R) { $R.Value = 5 }; $v = 1; rr ([ref]$v); $v
$o=[pscustomobject]@{P=1}; $r=[ref]$o.P; $r.Value=3; $o.P; $r.Value
1..2 | % { process { "x$_" } }
{ process { "y$_" } }.Invoke()
[System.Management.Automation.ActionPreference]::Stop
[System.Management.Automation.ActionPreference]$ap = 'Continue'; "$ap"
1..2 | ForEach-Object -Begin {'b'} -Process {"p$_"} -OutVariable z | Out-Null; $z -join ','
'x' | ForEach-Object Length
Remove-Item t.txt
function tt { $x = try { return 'in' } catch { 'c' } finally { 'f' }; 'after' }
(tt) -join ','
$y = if ($true) { 'script'; return 'top' }; 'unreachable'
