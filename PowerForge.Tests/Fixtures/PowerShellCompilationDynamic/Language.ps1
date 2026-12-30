# Operators, conversions, strings and collections. Compared with PowerShell line by line.
2147483647+1; 7/2; 6/2; (6/2).GetType().Name; 1.0; 1e20; 0.1+0.2; 10mb; '5'+3; 5+'3'; '5'*3; 3.0 -eq 3; -7 % 3; 7 % -3; 5.5 % 2; [long]5 + 1; (2147483647*2).GetType().Name
"$(1.5) $([datetime]'2026-01-02') $(@(1,2)) $([pscustomobject]@{a=1;b='x'})"
[string]$true; @(1,2,3) -join '-'; 'a,b' -split ','; 'ABC' -replace 'b','x'; 'abc' -match '(b)'; $Matches[1]
@(3,1,2) -gt 1; $null -eq @(); (@() -eq $null).Count; $null -eq $null; (,1).Count; $null.Count; 'abc'.Count; (5).Length
[int]2.5; [int]3.5; [int]'0x10'; [bool]'false'; [bool]@(0); [bool]@(0,0); [int]$true; [char]65; [int][char]'A'
'abc' -like 'A*'; 'abc' -clike 'A*'; 'a' -in 'A','b'; @('x','y') -contains 'Y'; 'x' -notin @('x'); 'b' -gt 'A'; 'a' -lt 'B'
'{0:F2}|{1,5}|{2:x}' -f 1234.5,'ab',255; 5 -band 3; 5 -bor 3; 5 -bxor 3; -bnot 5; 1 -shl 4; 256 -shr 2
$a = 1,2,3; $a += 4; $a.Count; $a[-1]; $a[0,2]; $a[1..2]; $a[10] -eq $null; 'hello'[1]; 'hello'[-1]; -join 'hello'[1..3]
$h = @{a=1}; $h.b = 2; $h['c'] = 3; $h.Count; $h.a + $h['b']; $h.ContainsKey('C'); $h.missing -eq $null; ($h.Keys | Sort-Object) -join ','
$o = [ordered]@{z=1;y=2}; $o.Keys; $o[0]; $o['y']; foreach($e in $o.GetEnumerator()){ "$($e.Key)=$($e.Value)" }
$i=5; $i++; $i; ++$i; $i; $j = $i++; "$i $j"; $i -= 3; $i *= 2; $i /= 4; $i; $n = $null; $n += 5; $n; $n ??= 9; $n; $z ??= 'def'; $z
$true ? 'yes' : 'no'; $null ?? 'fallback'; [math]::Max(3,7); [math]::Round(2.567,2); [math]::PI; [string]::IsNullOrEmpty(''); [string]::Join('+', 1,2,3)
'Hello World'.ToUpper().Replace('WORLD','x').Substring(0,3); 'a b  c'.Split(' ').Count; ' x '.Trim().Length; 'abc'.IndexOf('c'); 'x'.PadLeft(3,'.') ; 'abc'.Contains('b')
[int[]]$t = '1','2'; $t[0] + $t[1]; [int]$q = '42'; $q = '43'; $q.GetType().Name; $q + 1
[datetime]'2026-03-04' | ForEach-Object { $_.Year; $_.AddDays(1).Day; $_.ToString('yyyy-MM-dd') }
([datetime]'2026-03-04' - [datetime]'2026-03-01').Days; ([datetime]'2026-03-04').DayOfWeek; [DayOfWeek]'Monday' -eq 1
'a1b22' -replace '\d+','#'; 'John Smith' -replace '(\w+) (\w+)','$2 $1'; [regex]::Matches('a1b2','\d').Value; 'ab' -replace 'a',{ $_.Value.ToUpper() }
1..3 -join ','; 3..1; 'a'..'c'; (1..5)[2]; 1 -is [int]; 'x' -is [string]; '5' -as [int]; 'z' -as [int]; (1,2),(3,4) | ForEach-Object { $_ -join '+' }
$o = [datetimeoffset]'2026-01-02T00:00:00Z'; ($o - [datetimeoffset]'2026-01-01T00:00:00Z').TotalHours; ($o + [timespan]::FromHours(1)).Hour; ([timespan]::FromHours(3) - [timespan]::FromHours(1)).Hours; try { [datetime]'2026-01-02' - '2026-01-01' } catch { "$_" }
([System.Numerics.BigInteger]5 * 3).ToString(); ([timespan]::FromHours(2) / 2).Hours; ([timespan]::FromHours(2) * 2).Hours; try { [guid]::Empty + 1 } catch { "$_" }; $o -gt [datetimeoffset]'2025-01-01'
