# Statement errors, try/catch/finally, loops and switch. The last error stops the script.
$ErrorActionPreference = 'Continue'
try { [int]::Parse('x') } catch [FormatException] { $_.Exception.GetType().Name; $_.Exception.Message; "$_" }
try { [int]::Parse('x') } catch { $_.Exception.Message; "$_" }
try { throw 'boom' } catch { "$_"; $_.Exception.Message }
try { [int]'x' } catch { "$_" }
try { 1/0 } catch { "$_" }; try { 1/0 } catch [DivideByZeroException] { 'dz' }
try { $null.Foo() } catch { "$_" }; try { 'a'.Nope() } catch { "$_" }; try { $n=$null; $n[0] } catch { "$_" }
try { Write-Error 'we' -ErrorAction Stop } catch { "$_" }
try { throw [ArgumentException]::new('arg') } catch [ArgumentException] { "A:$($_.Exception.Message)" }
try { try { throw 'in' } finally { 'fin' } } catch { "outer $_" }
try { try { throw 'one' } catch { throw 'two' } } catch { "$_" }; try { try { throw 'r' } catch { throw } } catch { "re $_" }
function Bad { [int]::Parse('q'); 'after bad' }; Bad; try { Bad; 'no' } catch { 'caught bad' }; 'next'
$v = 7; $v = [int]::Parse('zz'); $v
foreach ($i in 1..4) { if ($i -eq 2) { continue }; if ($i -eq 4) { break }; $i }
foreach ($i in 1..3) { try { if ($i -eq 2) { continue }; "t$i" } finally { "f$i" } }
$i = 0; while ($true) { $i++; if ($i -gt 3) { break } }; $i; do { $i-- } while ($i -gt 0); $i; do { $i++ } until ($i -ge 2); $i
for ($k = 0; $k -lt 5; $k += 2) { if ($k -eq 2) { continue }; "k$k" }
switch (3) { 1 {'one'} 3 {'three'} 3 {'again'} default {'d'} }; switch ('abc') { 'ABC' {'ci'; break} 'abc' {'no'} }; switch (1,2,9) { 1 {'a'} 2 {'b'; continue} default {"d$_"} }
switch -Wildcard ('file.txt') { '*.txt' {'txt'} 'f*' {'f'} }; switch -Regex ('a12') { '(\d+)' { $Matches[1] } }; switch (5) { {$_ -gt 3} {'big'} }
$r = if ($true) { 'v1' } else { 'v2' }; $r; $r = foreach ($q in 1..3) { $q * 2 }; $r -join ','; $r = switch (1) { 1 { 'sw' } }; $r
$ErrorActionPreference = 'SilentlyContinue'; 1/0; 'silent'
$ErrorActionPreference = 'Stop'; try { 1/0 } catch { 'stop' }
$a,$b,$c = 1,2,3,4; "$a $b $c"; $a,$b = $b,$a; "$a $b"
$x = $y = 5; "$x$y"; $env:PFDYN = 'e'; $env:PFDYN; "$env:PFDYN!"; [int]::TryParse('12',[ref]$x); $x
function Early { foreach ($z in 1..5) { if ($z -eq 3) { return $z } } }; Early
Write-Host 'host' -NoNewline; Write-Host ' done'; Write-Warning 'w'; Write-Verbose 'hidden'
$list = [System.Collections.Generic.List[string]]::new(); $list.Add('a'); $list.Add('b'); $list.Count; $list -join ','; $set = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase); $set.Add('A'); $set.Add('a')
$sbd = [System.Text.StringBuilder]::new(); [void]$sbd.Append('x').Append(1); $sbd.ToString()
1/0
'unreached'
