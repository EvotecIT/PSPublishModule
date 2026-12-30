# Commands whose output, errors or order is kept, and leaving a value from every kind of statement.
function a { [CmdletBinding()] param($Verb, $Outer) "$Verb $Outer" }; a -Verb x -Oute y
function w { [CmdletBinding()] param([string]$ErrorV) $ErrorV }
$s = @{ ErrorVariable = 'ev'; ErrorAction = 'SilentlyContinue'; Path = 'nope' }; Get-Item @s; $ev.Count
1..3 | Where-Object { $_ -gt 1 } -OutVariable big | Out-Null; $big -join ','
$rows = [pscustomobject]@{n=1;s='a'},[pscustomobject]@{n=2;s='b'}
($rows | Where-Object -Property n -EQ -Value 2).s; ($rows | Where-Object n -EQ 1).s; ($rows | Where-Object -Value 'b' -Property s -Like).n
$rows | ForEach-Object -MemberName s; 'a,b' | ForEach-Object Split ','; 'abc' | ForEach-Object -MemberName Substring -ArgumentList 1, 1
& { [CmdletBinding()] param() Write-Warning 'w1'; Write-Information 'i1' } -WarningVariable wv -InformationVariable iv -WarningAction SilentlyContinue; "$wv $iv $($wv[0].GetType().Name)"
class K { [int] M([int]$x) { $r = if ($x -gt 1) { return 9 } else { 2 }; return $r } [string] V() { foreach ($i in 1..3) { $z = if ($i -eq 2) { break }; }; return "i$i" } }
[K]::new().M(5); [K]::new().M(0); [K]::new().V()
$out = foreach ($i in 1..4) { $q = switch ($i) { 2 { continue } 3 { 'three' } default { "d$i" } }; "$i=$q" }; $out -join ' '
:outer foreach ($i in 1..3) { foreach ($j in 1..3) { $t = if ($j -eq 2) { continue outer } else { $j }; "$i$j" } }
function deep { $x = @(1; $(if ($true) { return 'gone' })); 'no' }; "[$(deep)]"
function chk { [CmdletBinding()] param() try { Get-Item nope -ErrorAction Stop } catch { 'c' }; Write-Error 'late' }; chk -ErrorVariable +ce -ErrorAction SilentlyContinue; $ce.Count -ge 2
Write-Output 1 2 -OutVariable oo | ForEach-Object { "$_ $($oo.Count)" }
$ErrorActionPreference = 'Stop'; try { Write-Error 'x' -ErrorVariable z9 } catch { "$($_.Exception.Message) $($z9.Count)" }
$x = & { process { "p$_" } }; $x; 1..2 | & { begin { 'b' } process { $_ } end { 'e' } }
