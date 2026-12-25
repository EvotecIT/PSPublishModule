# Script blocks kept in variables, positions in single values, and searching what a search found
function Count-It { $n = 0; foreach ($i in $input) { $n++ }; $n }
$block = { ,(1, 2) }; $none = { }; $empty = { ,@() }; $null1 = { $null }; $two = { 1; 2 }; $table = { @{ A = 1; B = 2 } }
"1 $((1 | ForEach-Object $block | Measure-Object).Count) $((1, 2 | ForEach-Object $block | Measure-Object).Count) $((1 | ForEach-Object $none | Measure-Object).Count)"
"2 $(1 | ForEach-Object $empty | Count-It) $(1 | ForEach-Object $null1 | Count-It) $(1 | ForEach-Object $two | Count-It) $(1 | ForEach-Object $table | Count-It)"
"3 $(1 | ForEach-Object -Begin $block -Process $two -End $block | Count-It) $(1 | ForEach-Object $block, $two, $block | Count-It) $(1 | ForEach-Object -Process $block | Count-It)"
$r = 1 | ForEach-Object $block; "4 $($r.Count) $(@(1 | ForEach-Object $block).Count)"
"5 $((1..5 | ForEach-Object { $_ } | ForEach-Object $two | Select-Object -First 3) -join ',')"
"6 $(& $block | Count-It) $(. $block | Count-It) $(@(1, 2, 3 | Where-Object { $_ -gt 1 }).Count) $(1 | ForEach-Object { & $block } | Count-It)"
$value = 42; $date = [datetime]'2024-01-02'; $object = [pscustomobject]@{ A = 1 }
"7 $($null -eq $value[1]) $($value[0]) $($value[-1]) $($null -eq $value[-2]) $($null -eq $value[5]) $($null -eq (2)[1])"
"8 $($null -eq $date[1]) $($date[0].Year) $($null -eq $object[1]) $($object[0].A) $($object[-1].A) $($null -eq $true[3]) $($null -eq [DayOfWeek]::Monday[1])"
"9 $($null -eq $value['x']) $($null -eq $value['1']) <$($value['0'])> $($null -eq $value[1.2]) <$($value[0.4])>"
"10 <$($value[0, 1] -join ',')> $(@($value[0, 1]).Count) $(@($value[1, 2]).Count) $(@($value[0, 0]).Count)"
try { $x = $value[$null]; "11 <$x>" } catch { "11 $_" }
try { $x = $object['A']; "12 <$x>" } catch { "12 $_" }
$x = $value[1]; "13 $($null -eq $x)"; $x = $null; try { $x[0] } catch { "14 $_" }
try { $value[1] = 3; '15 set' } catch { "15 $_" }
$folder = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()); $null = New-Item $folder -ItemType Directory
$file = Join-Path $folder 'needle.txt'; Set-Content $file 'hello world', 'hello there', 'bye'
"16 $(@(Select-String -Path $file -Pattern hello | Select-String -Pattern needle).Count) $(@(Select-String -Path $file -Pattern hello | Select-String -Pattern '^hello').Count)"
$m = Select-String -Path $file -Pattern hello | Select-String -Pattern there
"17 $($m.Filename) $($m.LineNumber) $($m.Line) $($m.Pattern) $($m.Matches.Count) $($m.Matches[0].Value) $($m.Path -eq $file)"
$first = Select-String -Path $file -Pattern hello; $second = $first | Select-String -Pattern world
"18 $([object]::ReferenceEquals($first[0], $second)) $($first[0].Pattern) $($first[0].Matches[0].Value)"
"19 $(@($first | Select-String -Pattern world -NotMatch).Count) $(($first | Select-String -Pattern world -NotMatch).LineNumber) $($first | Select-String -Pattern hello -Quiet) $(@($first | Select-String -Pattern hello -List).Count)"
$first | Select-String -Pattern there -Raw
$first | Select-String -Pattern HELLO -CaseSensitive | ForEach-Object { 'no' }; ($first | Select-String -Pattern 'o' -AllMatches | ForEach-Object { $_.Matches.Count }) -join ','
$t = 'one', 'two' | Select-String o | Select-String tw; "20 $($t.Line) $($t.LineNumber) $($t.Path) $($t.Pattern)"
"21 $(@(Select-String -InputObject $first[0] -Pattern needle).Count) $(@(Select-String -InputObject $first[0] -Pattern world).Count) $(@(Select-String -InputObject $first -Pattern needle).Count)"
"22 $(@($first | Select-String -SimpleMatch 'hello w', 'e t').Count)"
Remove-Item $folder -Recurse
foreach ($c in { (1, 2)[$null] }, { 'ab'[$null] }, { $value[@(0)] }, { $value['-1'] }, { $value[$false] }, { $x = $value[1]; @($x).Count }, { @($value[1]).Count }, { $value[1] | ForEach-Object { 'seen' } },
    { foreach ($i in $value[1]) { 'loop' } }, { $a = @{ K = $value[1] }; $null -eq $a.K }, { '<' + $value[1] + '>' }, { if ($value[1]) { 1 } else { 2 } }, { $value[1] ?? 'none' }) { try { "$c => $(& $c)" } catch { "$c !! $_" } }
$b = { 'b' }; $p = { "p$_" }; $e = { 'e' }
foreach ($c in { 1, 2 | ForEach-Object $b, $p }, { 1, 2 | ForEach-Object $b, $p, $e }, { 1, 2 | ForEach-Object $b, $p, $p, $e }, { 1, 2 | ForEach-Object -Begin $b -Process $p, $e }, { 1, 2 | ForEach-Object -Begin $b -Process $p, $p, $e },
  { 1, 2 | ForEach-Object -Process $p, $p -End $e }, { 1, 2 | ForEach-Object -Begin $b -Process $p, $p -End $e }, { 1, 2 | ForEach-Object $b $p $e }, { 1, 2 | ForEach-Object $b $p }, { ForEach-Object $b, $p, $e }, { 1, 2 | ForEach-Object @($p) }, { 1, 2 | ForEach-Object -End $e -Process $p },
  { 1, 2 | ForEach-Object { 'b' } { "p$_" } { 'e' } }, { 1, 2 | ForEach-Object { 'b' } { "p$_" } }, { 1, 2 | ForEach-Object { 'b' }, { "p$_" }, { 'e' } }, { $l = $b, $p, $e; 1, 2 | ForEach-Object $l }, { $f = Get-Item nope -ErrorAction Ignore; $f ?? 'none' }, { $n = & { }; $n ??= 3; $n }, { (& { }) ?? 'none' }, { $z = $null; $z ?? (& { }) ?? 5 }) { "$c => $((& $c) -join ' ')" }
Set-StrictMode -Version Latest
foreach ($c in { $value[0] }, { $value[-1] }, { $value[1] }, { $value['x'] }, { $value[0, 1] }, { $value[$null] }) { try { "$c => $(& $c)" } catch { "$c !! $_" } }
