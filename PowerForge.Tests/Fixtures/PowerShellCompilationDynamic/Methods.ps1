# The ForEach and Where methods of lists
class T { [string] Where([string]$x) { return "own $x" } [string] ForEach([scriptblock]$b) { return 'mine' } }
function Get-Given { 1 | ForEach-Object { $args.Count }; 1 | Where-Object { "$args" -eq '' }; 1 | Where-Object { $args.Count -eq 0 }; $b = { $args.Count }; 1 | ForEach-Object $b; & { $args.Count } 1 2; 1 | ForEach-Object { Write-Output @args 'z' }; 1 | ForEach-Object { & { $args.Count } 5 }; $args.Count }
$i = 0
foreach ($c in { $r = (1, 2).ForEach({ , (3, 4) }); "$($r.Count) $($r[0].Count)" }, { (1, 2).ForEach({ param($n) $_ + $n }, 10) }, { (1, 2).ForEach({ param($n, $m) "$_ $n $m" }, 10, 20) },
    { (1, 2).ForEach({ param($n, $m) "$_ <$n> <$m>" }, 10) }, { (1, 2).ForEach({ "$_ $($args.Count) $args" }, 5, 6) }, { (1, 2).ForEach({ param($n) "$n $args" }, 5, 6, 7) }, { (1, 2).ForEach({ param([int]$n) $n + 1 }, '5') },
    { (1, 2).ForEach({ param([int]$n) $n + 1 }, 'x') }, { (1, 2).ForEach({ param($n = 7) $_ + $n }) }, { (1, 2).ForEach({ param($n = 7) $_ + $n }, 1) }, { (1, 2).ForEach({ param($n) "$($n.Count)" }, (1, 2, 3)) },
    { (1, 2).ForEach({ }).Count }, { (1, 2).ForEach({ $null }).Count }, { (1, 2).ForEach({ 1; 2 }).Count }, { (1, 2).ForEach({ , @() }).Count }, { (1, 2).ForEach({ @{ A = 1; B = 2 } }).Count },
    { $t = 0; (1, 2).ForEach({ $t += $_ }); $t }, { (1, 2).ForEach({ return $_; 5 }) }, { (5).ForEach({ $_ * 2 }) }, { 'ab'.ForEach({ $_ + 'c' }) },
    { (1, 2).ForEach([string]).ForEach({ $_ + 'x' }) }, { (1, 2).ForEach('ToString', 'X2') }, { ('a', 'bcd').ForEach('Length') }, { ('a', 'b').ForEach('ToUpper') }, { $b = { param($n) $_ * $n }; (1, 2).ForEach($b, 4) },
    { (1, 2, 3).Where({ $_ -gt 1 }) }, { (1, 2, 3).Where({ $_ -gt 1 }, 'First') }, { (1, 2, 3).Where({ , @() }).Count }, { (1, 2, 3).Where({ 0; 0 }).Count }, { (1, 2, 3).Where({ , @(0) }).Count }, { (1, 2, 3).Where({ }).Count },
    { (1, 2).ForEach({ (3).ForEach({ param($a) $_ + $a }, $_) }) }, { @().ForEach({ 1 }).Count }, { (1, 2).ForEach({ if ($_ -eq 1) { throw 'no' }; $_ }) }, { ((1, 2), (3, 4)).ForEach({ $_.Count }) },
    { function f { (1, 2).ForEach({ "$_ <$args>" }); "$args"; 3 | ForEach-Object { "$_ <$args>" }; (4).ForEach({ "<$args>" }, 6); "$args" }; f 9 8 }, { function g { (1, 2).Where({ "$args" }).Count }; g 9 }, { (1, 2).ForEach({ param([bool]$n) $n }, 'x') },
    { (1, 2).ForEach({ param([Parameter(Mandatory)]$n) "$n" }) }, { (1, 2).ForEach({ param([ValidateRange(1, 5)][int]$n) $n }, 9) }, { (1, 2).ForEach({ param([switch]$n) "$n" }, $true) }, { (1, 2).ForEach({ param([switch]$n, $m) "$n $m" }, 5) },
    { (1, 2).ForEach({ param([string]$n) "<$n>" }, $null) }, { (1, 2).ForEach({ param([int[]]$n) $n.Count }, 5) }, { (1, 2, 3, 4).Where({ $_ -gt 1 }, 'First', 2) }, { (1, 2, 3, 4).Where({ $_ -gt 1 }, 'Last') }, { (1, 2, 3, 4).Where({ $_ -gt 2 }, 'Until') },
    { (1, 2, 3, 4).Where({ $_ -gt 2 }, 'SkipUntil') }, { $a, $b = (1, 2, 3, 4).Where({ $_ -gt 2 }, 'Split'); "$a / $b" },
    { (1, 2, 3).Where({ $_ -gt 1 }, 'Last', 2) }, { (1, 2, 3).Where({ $_ -gt 5 }, 'First').Count }, { (1, 2, 3, 4).Where({ $_ -gt 1 }, 'SkipUntil', 2) }, { (1, 2, 3, 4).Where({ $_ -gt 3 }, 'Until', 2) }, { $a, $b = (1, 2, 3, 4).Where({ $_ -gt 1 }, 'Split', 1); "$a / $b" },
    { (1, 2, 3).Where({ $_ -gt 1 }, 'Default', 1) }, { (1, 2, 3).Where({ $_ -gt 1 }, 'Bad') }, { (1, 2, 3).Where({ $_ -gt 1 }, 'first', 0) }, { (1, 2, 3).Where({ $_ -gt 1 }, 'First', -1) }, { $n = 0; $null = (1, 2, 3).Where({ $n++; $true }, 'First'); $n },
    { (1, 2).Where('x') }, { (1, 2).ForEach('Nope').Count }, { (1, 2).ForEach([int], 3) }, { $o = [pscustomobject]@{ A = 1 }, [pscustomobject]@{ A = 2 }; $o.ForEach('A'); $o.ForEach('A', 7).Count; $o.A }, { ('a,b', 'c').ForEach('Split', ',').Count },
    { @().ForEach('A').Count }, { $null.ForEach('A').Count }, { $null.Where({ 1 }, 'First').Count }, { (, (1, 2)).ForEach('Count') }, { (1, 2, 3).Where({ $_ -eq 2 }, 1) }, { (3).Where({ $true }, 'Split').Count }, { ('ab').ForEach('Length') },
    { @{ A = 1 }.ForEach('A') }, { @{ A = 1 }.ForEach({ $_.A }) }, { $l = [Collections.Generic.List[int]](1, 2); $l.Where({ $_ -gt 1 }, 'First'); $l.ForEach({ $_ * 2 }); 'end' }, { $t = [T]::new(); $t.Where('q'); $t.ForEach({ 1 }) }, { Get-Given 7 8 9 }) {
    $i++; try { "$i $((& $c) -join '|')" } catch { "$i ! $_" }
}
