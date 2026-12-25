# Parameter sets without positions, parameters of callbacks, switch clauses and arrays with several dimensions
function A { param([Parameter(ParameterSetName='ByName')][string]$Name) $Name }; try { A 'Ada' } catch { "E0 $_" }
function B { param([Parameter(ParameterSetName='X')][string]$One, [Parameter(ParameterSetName='Y')][int]$Two, [string]$Three) "$($PSCmdlet.ParameterSetName)|$One|$Two|$Three" }; try { B 'a' 'b' } catch { "E1 $_" }
function C { [CmdletBinding(DefaultParameterSetName='Y')] param([Parameter(ParameterSetName='X')][string]$One, [Parameter(ParameterSetName='Y')][string]$Two, [string]$Three) "$($PSCmdlet.ParameterSetName)|$One|$Two|$Three" }; try { C 'a' 'b' } catch { "E2 $_" }; try { C -One q 'b' } catch { "E3 $_" }; try { C 'b' -One q } catch { "E3b $_" }
function D { param([Parameter(ParameterSetName='X', Position=0)][string]$One, [Parameter(ParameterSetName='X')][string]$Two) "$One|$Two" }; try { D 'a' 'b' } catch { "E4 $_" }
function E5 { [CmdletBinding(PositionalBinding=$false)] param([Parameter(ParameterSetName='X')][string]$One) "$One" }; try { E5 'a' } catch { "E5 $_" }
function F { param([Parameter(ParameterSetName='X')][Parameter(ParameterSetName='Y')][string]$One, [Parameter(ParameterSetName='Y', Mandatory)][switch]$S, [string]$T) "$($PSCmdlet.ParameterSetName)|$One|$T" }; try { F 'a' 'b' -S } catch { "E6 $_" }; try { F 'a' 'b' } catch { "E7 $_" }
'-- callbacks'
1 | ForEach-Object { param($prefix = 'item') "$prefix $_" }
1,2 | ForEach-Object { param([int]$n, [string]$s, $p = (Get-Date).Year) "[$n][$($null -eq $s)][$($p -gt 2000)] $_" }
1,2 | Where-Object { param($limit = 1) $_ -gt $limit }
3,1,2 | Sort-Object { param($sign = -1) $sign * $_ }
1 | Select-Object @{ n = 'v'; e = { param($k = 5) $k + $_ } } | ForEach-Object v
$prefix = 'outer'; 1 | ForEach-Object { param($prefix = 'item') $prefix }; $prefix
1 | ForEach-Object { param([int]$a = '7', $b = $a + 1) "$a $b" }; "$a|$b"
1 | ForEach-Object -Begin { param($q = 'b') "begin $q" } -Process { param($q = 'p') "$q" } -End { param($q = 'e') "end $q" }
[regex]::Replace('ab', 'a', { param($m, $r = 'z') "$($m.Value)$r" })
'-- switch'
switch (1) { '01' { 'matched' } default { 'default' } }
switch ('01') { 1 { 'matched' } default { 'default' } }
switch (1) { '1' { 'matched' } 1.0 { 'one' } default { 'default' } }
switch (1.0) { 1 { 'int' } '1.0' { 'text' } default { 'default' } }
switch ($true) { 1 { 'one' } 'True' { 'text' } $true { 'bool' } default { 'default' } }
switch ($null) { $null { 'null' } '' { 'empty' } default { 'default' } }
switch ('') { $null { 'null' } '' { 'empty' } default { 'default' } }
switch ('A') { 'a' { 'a' } } ; switch -CaseSensitive ('A') { 'a' { 'a' } 'A' { 'A' } default { 'd' } }
switch ([DayOfWeek]::Monday) { 'monday' { 'text' } 1 { 'one' } ([DayOfWeek]1) { 'enum' } }
switch (1, 2) { { $_ -gt 1 } { "big $_" } 1 { 'one' } }
switch (, (1, 2)) { '1 2' { 'joined' } default { 'default' } }
switch ('1 2') { (1, 2) { 'joined' } default { 'default' } }
switch (0) { $false { 'false' } $null { 'null' } default { 'default' } }
switch ([datetime]'2024-01-02') { '01/02/2024 00:00:00' { 'date' } default { 'default' } }
switch -Wildcard (10) { '1*' { 'w' } }; switch -Regex (10) { '^1' { 'r' } }; switch -Wildcard ('a') { $null { 'null' } default { 'default' } }
'-- arrays'
$m = [Array]::CreateInstance([int], 2, 2); $m.SetValue(42, 0, 1); $m[0, 1]; $m[1, 1] = 7; $m[1, 1]; $m[1, 1] += 3; $m[1, 1]; $m[1, 1]++; $m[1, 1]
$i = 0; $j = 1; $m[$i, $j]; $m[($i + 1), $j]; $m[-1, -1]; $k = 0, 1; $m[$k]; $m.Rank; $m.Length; $m -join ','
try { $m[5, 5]; 'none' } catch { "A1 $_" }; try { $m[5, 5] = 1 } catch { "A2 $_" }; try { $m[0] ; 'none' } catch { "A3 $_" }; try { $m[0] = 1 } catch { "A4 $_" }; try { $m[0, 1, 1]; 'none' } catch { "A5 $_" }
$g = [Array]::CreateInstance([int], 2, 3); $g[1, 2] = '5'; $g[1, 2]; $g.GetLength(1); foreach ($c in $g) { $c }; $t = [Array]::CreateInstance([string], 1, 2); $t[0, 1] = 4; $t[0, 1].GetType().Name
$r = $m[(0, 1), (1, 0)]; $r -join ','; $jag = @((1, 2), (3, 4)); $jag[0, 1].Count; try { $m['0', '1'] } catch { "A6 $_" }
'-- scopes'
1,2 | ForEach-Object { param($p) "[$p]"; $p = $_ }; "after [$p]"
$p2 = 'x'; 1,2 | ForEach-Object { param($p2) "[$p2]"; $p2 = $_ }; "after [$p2]"
$p3 = 'x'; 1,2 | ForEach-Object { param($p3 = 'd') "[$p3]" }; "after [$p3]"
function F { 1 | ForEach-Object { param($p2 = 'in') $p2 }; "f [$p2]" }; F; "[$p2]"
1 | ForEach-Object { param($n1 = 5) $m1 = $n1 }; "[$n1][$m1]"
1 | Where-Object { param($w = 1) $keep = $w; $true } | Out-Null; "[$w][$keep]"
[int]$t = 3; 1 | ForEach-Object { param([string]$t = 'txt') $t }; "[$t] $($t.GetType().Name)"
$u = 3; 1 | ForEach-Object { param([int]$u = 4) $u }; try { $u = 'text'; "[$u]" } catch { 'typed' }
1 | ForEach-Object { param($a, $b = 2) "$($args.Count) $a $b" }
2 | ForEach-Object { param($v = $_) "v $v" }
3,1 | Sort-Object { param($z = 'q') $script:seen += $z; $_ }; "[$z] $seen"
Set-StrictMode -Version Latest; 1 | ForEach-Object { param($late) $null -eq $late }
