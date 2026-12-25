# Stored script blocks, arguments without a parameter, script validation, typed assignments, empty objects, the properties PowerShell adds to .NET types and long table headers.
$b = { $q = "set $_"; $n++ }; $q = 'outer'; $n = 0
function G($b) { $q = 'inner'; $n = 5; 1, 2 | ForEach-Object $b; "G q=$q n=$n _=[$_]" }; G $b; "q=$q n=$n"
1, 2 | ForEach-Object $b; "q=$q n=$n _=[$_]"
function Use-H($b) { $q = 'inner'; 1, 2 | Where-Object $b; "H q=$q" }; $w = { $q = 'where'; $_ -gt 1 }; Use-H $w; "q=$q"
$s = { $q = 'sort'; -$_ }; 1, 2 | Sort-Object $s; "q=$q"; $q = 'x'; $b.Invoke(); "invoke q=$q"; $p = { param($a) $q = 'p' ; "a=$a _=$_" }; 7 | ForEach-Object $p; "q=$q"
5 | ForEach-Object { 1 | ForEach-Object $b; "outer _=$_" }; $r = { return "r$_"; 'no' }; 1, 2 | ForEach-Object $r
1, 2 | ForEach-Object -Begin { $z = 1 } -Process $b -End { "z=$z q=$q" }; $pr = @{ n = 'v'; e = { $q = 'calc'; $_ } }; 3 | Select-Object $pr | ForEach-Object v; "q=$q"
function f($a, $b) { "a=[$a] b=[$b] args=[$($args -join '|')] $($args.Count)" }
f -x 5; f -x 5 6; f 1 -x 5 6; f -x; f -x -y 3 4; f 1 2 -x 5; f -x:5 6; f -a 1 -x 5 6
'list'; [pscustomobject]@{} | Format-List; 'table'; [pscustomobject]@{} | Format-Table; 'end'; [pscustomobject]@{}; 'end2'
$o = [pscustomobject]@{ A = 1 }; $p = @($o.PSObject.Properties)[0]; "$($p.IsGettable) $($p.IsSettable) $($p.MemberType) $($p.TypeNameOfValue) $($p.IsInstance)"
function m { param([Array[]]$Q) $Q.Count; $Q[0].GetType().Name; $Q[0].Count }; m -Q @(1, 2), @(3); m -Q 1; m 1, 2
[Array]$z = 5; $z.GetType().Name; $z.Count; ([array]'a').Count; ([Array]$null) -eq $null; [array]$l = [System.Collections.Generic.List[int]]@(1, 2); $l.GetType().Name; ([array]@{ a = 1 }).Count
[Text.Encoding]::GetEncoding('Cyrillic').GetBytes([string][char]0x142) -join ','; [Text.Encoding]::GetEncoding(1250).GetBytes([string][char]0x142) -join ','
function T($Name, $Action) { try { $r = & $Action; "$Name => $(($r | ForEach-Object { "$_" }) -join '|')" } catch { "$Name !! $_" } }
function V { param([ValidateScript({ $_ -gt 2 })][int]$N, [ValidateScript({ if ($_ -eq 'x') { throw 'no x' }; $true }, ErrorMessage = 'bad {0} / {1}')]$S, [ValidateScript({ $_ -in 'a', 'b' })][string[]]$L = 'zz') "$N $S $L" }
T v1 { V 3 }; T v2 { V 1 }; T v3 { V 3 y a, b }; T v4 { V 3 x }; T v5 { V 3 y a, c }; function M { param([ValidateScript({ $false }, ErrorMessage = 'bad {0}')]$S) $S }; T v6 { M 4 }; T v7 { M $null }
$h = @{ d = @{} }; [Array] $h['x'] = foreach ($i in 1) { $i }; $h.x.GetType().Name; [Array] $h['n'] = foreach ($i in @()) { $i }; $null -eq $h['n']; "[$($h['n'].Count)]"; [Array] $h['d']['q'] = 'a'; $h.d.q.Count; [string] $h.s = 5; $h.s.GetType().Name; [int] $h.i = '7'; $h.i + 1; T conv { [int] $h.i = 'x' }
function Use-Completer { param([ArgumentCompleter({ 'a' })][string]$P) $P }; Use-Completer z; Register-ArgumentCompleter -CommandName Use-Completer -ParameterName P -ScriptBlock { 'b' }
$h = [ordered]@{ b = 1; a = 2 }; $h.GetEnumerator().Name -join ','; $h.GetEnumerator() | ForEach-Object { "$($_.Name)=$($_.Value)" }; $h.GetEnumerator() | Sort-Object Name | ForEach-Object Name; ($h.GetEnumerator() | Where-Object Name -eq 'a').Value; $h.GetEnumerator() | Select-Object Name, Value
@{ q = 1 }.GetEnumerator().Name; @($h.GetEnumerator().Name).Count; $h.GetEnumerator().Name[1]; ([datetime]'2024-02-03 04:05:06').DateTime; ([guid]'11111111-1111-1111-1111-111111111111').Guid; [System.DayOfWeek]::Friday.value__
$d = [System.Collections.Generic.Dictionary[string, int]]::new(); $d.Add('k', 1); $null -eq ($d.GetEnumerator() | ForEach-Object { $_.Name }); $d.GetEnumerator() | ForEach-Object { $_.Key }
@(1, 2).Count; $h.GetEnumerator() | Group-Object Name | ForEach-Object { $_.Name }
$o = [pscustomobject]@{ 'Name' = 'n'; 'A quite long header with words that will not fit into what is left' = 'v'; 'Middle' = 12; 'Another.Long.Header.Without.Any.Spaces.In.It.At.All.Really' = 5; Tail = 'q' }
$o | Format-Table; $o
