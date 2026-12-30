# Values that count as false, and the order in which properties start
$sun = [DayOfWeek]::Sunday; $mon = [DayOfWeek]::Monday; $none = [IO.FileAttributes]0
"1 $([bool]$sun) $([bool]$mon) $([bool]$none) $(!$sun) $(-not $mon)"
if ($sun) { '2 true' } else { '2 false' }
"3 $($sun -and $true) $($sun -or $false) $($sun -xor $true)"
[bool]$typed = $sun; "4 $typed"
function Test-It([bool]$Flag) { $Flag }; "5 $(Test-It $sun) $(Test-It $mon)"
"6 $(@($sun) -as [bool]) $([bool]@($sun)) $([bool]@($sun, $sun)) $($sun -as [bool])"
"7 $(@($sun, $mon | Where-Object { $_ }).Count) $($sun ? 'a' : 'b')"
while ($sun) { '8 loop'; break }; "8 $([Convert]::ToBoolean(0)) $($true -eq $sun) $($sun -eq $false) $($false -eq $sun)"
"9 $([bool][ConsoleColor]::Black) $([bool][Reflection.BindingFlags]::Default) $([bool][long]0) $([bool][char]0) $([bool]'0')"
class C { [int]$A = $this.B; [int]$B = 42 }
"10 $([C]::new().A) $([C]::new().B)"
class D { [int]$A = 5; [int]$B = $this.A + 1; [int]$C = $this.B + 1; [int]$E = $this.F; [int]$F = 3 }
$d = [D]::new(); "11 $($d.A) $($d.B) $($d.C) $($d.E) $($d.F)"
class G { static [int]$N = 0; [int]$A = ++[G]::N; [string]$S = "$($this.A)-$([G]::N)"; [int]$B = ++[G]::N; G() { $this.S += "|$($this.B)" } }
"12 $([G]::new().S) $([G]::new().S)"
class Parent { [string]$X = "x$($this.Y)"; [string]$Y = 'y'; [string] Name() { return 'base' } }
class Child : Parent { [string]$Z = 'z' }
$c = [Child]::new(); "13 <$($c.X)> <$($c.Y)> <$($c.Z)>"
class H { [string]$A = $this.B; [string]$B = 'b'; H([string]$b) { $this.B = $b }
    H() { } }
"14 <$([H]::new('q').A)> <$([H]::new('q').B)> <$([H]::new().B)>"
class J { [object]$A = $this.B; [object]$B = @(1, 2); $L = $this.K; $K = 'k' }
$j = [J]::new(); "15 $($null -eq $j.A) $($j.B.Count) $($null -eq $j.L) $($j.K)"
