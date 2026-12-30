# Pipelines, custom objects and the built-in commands, ending with a table.
$d = @(
 [pscustomobject]@{Name='Zed';Dept='IT';Pay=100.5}
 [pscustomobject]@{Name='amy';Dept='HR';Pay=80}
 [pscustomobject]@{Name='Bob';Dept='it';Pay=120}
)
$d | Sort-Object Name | ForEach-Object Name; $d | Sort-Object Pay -Descending | Select-Object -First 1 -ExpandProperty Name
$d | Group-Object Dept | ForEach-Object { "$($_.Name):$($_.Count)" }
$m = $d | Measure-Object Pay -Sum -Average -Maximum -Minimum; $m.Sum; $m.Average; $m.Maximum; $m.Count
$d.Name -join ','; $d.Count; ($d | Where-Object Dept -eq 'IT').Count; $d[0].Pay; $d.Where({$_.Pay -gt 90}).Count; $d.ForEach({$_.Name}) -join ';'
$d | Select-Object Name,@{n='Double';e={$_.Pay*2}} | ForEach-Object { "$($_.Name)=$($_.Double)" }
1..10 | Select-Object -Last 2; 1..10 | Select-Object -Skip 7 -First 2; 3,1,3,2 | Sort-Object -Unique; 1,1,2 | Select-Object -Unique
1..1000000 | Select-Object -First 3
1..3 | ForEach-Object -Begin {'B'} -Process {$_} -End {'E'}; 1..3 | % { if ($_ -eq 2) { return }; $_ }
$o = [pscustomobject]@{A=1}; $o | Add-Member -NotePropertyName B -NotePropertyValue 2; $o.B; $o.A = 5; $o.A; $o.PSObject.Properties.Name -join ','; "$o"
foreach ($p in $o.PSObject.Properties) { "$($p.Name)->$($p.Value)" }; $o.PSObject.Properties['A'].Value; $null -eq $o.PSObject.Properties['Q']
(Join-Path 'a' 'b').Length; Split-Path 'x/y.txt' -Leaf; Split-Path 'x/y.txt'; Test-Path 'definitely-missing'; Test-Path ([IO.Path]::GetTempPath())
$t = Join-Path ([IO.Path]::GetTempPath()) "pfdyn-$([guid]::NewGuid()).txt"; [IO.File]::WriteAllText($t, "l1`nl2"); (Get-Content $t).Count; Get-Content $t -Raw; [IO.File]::Delete($t)
Write-Output 1 2 3; Write-Output 'a','b'; Write-Host 1 2 (3,4); function Rx { param([Parameter(ValueFromRemainingArguments)]$All) $All.Count }; Rx a; Rx a b c
# scoping and errors in functions
function Outer { try { Inner } catch { "o:$($_.Exception.Message)" }; 'done' }; function Inner { throw 'deep' }; Outer
function Stop1 { [CmdletBinding()] param() Write-Error 'nonterm'; 'continued' }; Stop1
function Stop2 { [CmdletBinding()] param() Write-Error 'nonterm'; 'not here' }; try { Stop2 -ErrorAction Stop } catch { "c:$_" }
function WithRet { foreach ($x in 1..3) { switch ($x) { 2 { return "ret$x" } } } }; WithRet
function Fin { try { return 'r' } finally { Write-Host 'cleanup' } }; Fin
$f = { param($a, $b = 5) $a + $b }; & $f 1; & $f 1 2; & $f -b 3 -a 4
$counter = 0; $inc = { $counter++; $counter }; & $inc; & $inc
$a = @(1,2,3); $b = $a; $b[0] = 9; $a[0]; $c = @{x=1}; $d = $c; $d.x = 2; $c.x; $a += 1; $b.Count
$e = @(); $e.Count; $e += 'x'; $e.Count; $s = 'one'; $s += 'two'; $s; $n = 1; $n += '2'; $n; $q = '1'; $q += 2; $q
[pscustomobject]@{a=1}, [pscustomobject]@{a=2} | ForEach-Object { $_.a++; $_.a }
$m = @{ list = [System.Collections.ArrayList]@() }; [void]$m.list.Add(5); $null = $m.list.Add(6); $m.list.Count; $m.list.Add(7)
"$($m.list)" ; "a`tb`"q`" `$x"; 'it''s'; "${s}x $($s.Length)"; "$s.Length"; "$($a[0]) $a[0]"
if ((1,2,3) -contains 2 -and -not ('a' -eq 'b')) { 'logic' }; (1 -eq 1) + 1; [bool]'0'; !0; !!1; -not ''; 1 -and 0
'a','b','c' | ForEach-Object { $i = 0 } { "$i$_"; $i++ } { "total $i" }
$obj = New-Object PSObject -Property @{ Z = 1 }; $obj.Z; $sb = New-Object System.Text.StringBuilder; $null = $sb.Append('ok'); "$sb"; (New-Object System.Collections.Generic.List[int]).Count; New-Object System.Uri 'http://a.b/c' | ForEach-Object Host
$date = [datetime]::new(2026,1,2,3,4,5); "$date"; $date.ToString('s'); '{0:yyyy}' -f $date; ($date + [timespan]::FromDays(1)).Day; $date -gt [datetime]'2025-01-01'; $date -lt '2027-01-01'
[System.IO.Path]::GetExtension('a.txt'); [IO.Path]::Combine('a','b','c'); [guid]::Empty; [string]::Format('{0}-{1}', 1, 'z'); [math]::Pow(2,10); [int]::MaxValue; [char]::IsDigit('5')
1,'a',2.5,$null,$true | ForEach-Object { if ($null -eq $_) { 'null' } else { $_.GetType().Name } }
$k = 'dyn'; $o2 = [pscustomobject]@{ dyn = 'v' }; $o2.$k; $o2."$k"; $o2.('d' + 'yn'); $hh = @{ 1 = 'int'; 'two' = 2 }; $hh[1]; $hh.two; $hh.Keys.Count; foreach ($key in ($hh.Keys | Sort-Object { "$_" })) { "$key" }
$people = 'b 2','a 1' | ForEach-Object { $p = $_ -split ' '; [pscustomobject]@{ N = $p[0]; V = [int]$p[1] } }; $people | Sort-Object V | Select-Object -ExpandProperty N; ($people | Measure-Object V -Sum).Sum; $people | Sort-Object @{Expression='N';Descending=$true} | ForEach-Object N
$people | Group-Object N -AsHashTable | ForEach-Object { $_['a'].V }; $sel = $people | Select-Object N, @{Name='Sq';Expression={ $_.V * $_.V }}; $sel[0].Sq; $people | Where-Object { $_.N -match '^a' } | ForEach-Object { $Matches[0] }
$total = 0; foreach ($row in $people) { $total += $row.V }; "Total: $total"; $x = 5; $r = switch ($x) { {$_ -lt 3} {'low'} {$_ -ge 3} {'high'} }; $r; do { $x--; if ($x -eq 3) { continue }; $x } while ($x -gt 1)
$people
