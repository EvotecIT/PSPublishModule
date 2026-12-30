# Numbers, text patterns and the order in which the parts of an expression run.
function Test-Error([scriptblock]$Code) { try { & $Code } catch { 'failed' } }
$big = [ulong]'9007199254740993'
$big % 2; $big + 1; $big * 2; $big - 3; $big / 3; $big / 2
(($big + 1)).GetType().Name
([ulong]3 - 5), ([ulong]::MaxValue + 1), ([ulong]5 + -3), ([ulong]7 / 2) | ForEach-Object { "$_ $($_.GetType().Name)" }
[ulong]'9223372036854775809'; [ulong]'18446744073709551615'
[ulong]::MaxValue -gt [long]::MaxValue; [ulong]::MaxValue -eq '18446744073709551615'
[int]'1kb'; [long]'2mb'; [double]'1.5kb'; [int]' 3KB '; '2kb' * 2; 1 + '1kb'; [decimal]'1kb'; [int]'0x1F'; 1 + '0x10'; [int]'1e3'; 1 + '1.5'
Test-Error { [int]'1xb' }; Test-Error { [int]'kb' }
5 -eq '5'; 1024 -eq '1kb'
'a' -like '[^a]'; 'b' -like '[^a]'; '^' -like '[^a]'; "a`n" -like 'a'; 'c' -like '[a-d]'; ']' -like '[`]]'; '-' -like '[a`-c]'; 'b' -like '[a`-c]'; '\' -like '[\w]'; 'a.b' -like 'a.b'; 'axb' -like 'a.b'; '[x]' -like '`[x`]'; '*' -like '`*'; 'x' -like '`*'
Test-Error { 'a' -like '[' }; Test-Error { 'a' -like '[]' }
('a,b,c' -split ',', -2) -join '|'; ('a,b,c' -split ',', -1) -join '|'; ('a,b,c,d' -split '(,)', -2) -join '|'; ('a,b,c' -split ',', 2) -join '|'; ('a.b.c' -split '.', -2, 'SimpleMatch') -join '|'; ('a,b,c' -split ',', -9) -join '|'
$list = 1, 2; $list.PSObject.BaseObject.GetType().Name; $list.PSObject.BaseObject.Count
$i = 0; ${none} = $null; ${none}?.Substring(($i++)); $i; ${none}?.($i++); $i; ${text} = 'abc'; ${text}?.Substring(1); ${text}?.Length
$i = 0; $a = @(10, 20); $a[$i++] = $i; "$a $i"
$i = 0; $a = @(10, 20); $a[$i++] += $i; "$a $i"
$i = 0; $a = @(10, 20); $a[$i++] = [int]'5'; "$a $i"
$i = 0; $o = [pscustomobject]@{ v0 = 0; v1 = 0 }; $o."v$(($i++))" = $i; "$($o.v0) $($o.v1) $i"

'-- digits and bits'
foreach ($t in '0xffffffff','0xffffffffL','0xffff','0xffffffffffffffff','0b11111111111111111111111111111111','0b1111111111111111','0b11111111','0xff','0x1ffffffff','0b11111111111111111111111111111111L','0xffs','0xffffs','0xffy','0xffu','0xffffffffu','0b1111111111111111111111111111111111111111111111111111111111111111') { try { $r = [long]$t } catch { $r = 'ERR ' + $_ }; "$t = $r" ; try { $r = 0 + $t; $r = "$r $($r.GetType().Name)" } catch { $r = 'ERR ' + $_ }; "  0+ $r" }
foreach ($e in { [ulong]1 -band -1 },{ [ulong]1 -bor -1 },{ [uint32]1 -bor -1 },{ [uint32]1 -band -1 },{ -1 -band [ulong]3 },{ -1 -bxor [uint32]3 },{ [long]-1 -bor [uint32]1 },{ [ulong]8 -bor -1L },{ [uint32]1 -band -1L }) { try { $r = & $e; "$e => $r $($r.GetType().Name)" } catch { "$e => ERR $_" } }
