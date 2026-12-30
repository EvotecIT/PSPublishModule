# Both ends of the input, typed dictionaries, types given by name and wildcards over lists
'-- first and last'
foreach ($select in { 1..10 | Select-Object -First 2 -Last 2 }, { 1..3 | Select-Object -First 2 -Last 2 }, { 1..3 | Select-Object -First 5 -Last 5 }, { 1..10 | Select-Object -First 2 -Last 2 -Skip 3 }, { 1..10 | Select-Object -First 2 -Last 2 -Skip 7 },
    { 1..10 | Select-Object -Last 2 -Skip 3 }, { 1..10 | Select-Object -First 0 -Last 2 }, { 1..10 | Select-Object -First 2 -Last 0 }, { 1..10 | Select-Object -Last 0 }, { 1, 1, 2, 3, 3 | Select-Object -First 2 -Last 2 -Unique }, { 1, 1, 2, 3, 3 | Select-Object -First 2 -Unique },
    { 1, 1, 2, 3, 3 | Select-Object -Last 3 -Unique }, { 1, 1, 2, 3, 3 | Select-Object -Skip 1 -Unique }, { 1..5 | Select-Object -SkipLast 1 -Unique }, { 1, 1, 2 | Select-Object -Index 0, 1 -Unique }, { 1..3 | Select-Object -First 1 -Last 1 | ForEach-Object { $_ * 2 } }) { try { "$select = $(& $select)" } catch { "$select ! $_" } }
$n = 0; 1..10 | ForEach-Object { $n++; $_ } | Select-Object -First 2 -Last 0 | Out-Null; $n
1..6 | ForEach-Object { [Console]::Write("<$_>"); $_ } | Select-Object -First 1 -Last 1 | ForEach-Object { [Console]::Write("[$_]") }; ''
'-- dictionaries'
$d = [System.Collections.Generic.Dictionary[string, int]]::new(); $d['answer'] = '42'; $d['answer'].GetType().Name; $d[5] = 6; $d['5']; $d['answer'] += '1'; $d['answer']; $d.answer = '7'; $d.answer; $d.other = '8'; $d['other']; try { $d['x'] = 'no' } catch { "D1 $($_.Exception.GetType().Name)" }; $d.Count; $d['n'] = $null; $d['n']
$e = [System.Collections.Generic.Dictionary[int, string]]::new(); $e['3'] = 4; $e[3].GetType().Name; $e['3']; $e[3]; try { $e['q'] = 1 } catch { "D2 $($_.Exception.GetType().Name)" }; $e[9] -eq $null; $e.ContainsKey(9)
$s = [System.Collections.Generic.SortedDictionary[string, datetime]]::new(); $s['d'] = '2024-01-02'; $s['d'].Year
$o = [ordered]@{ a = 1 }; $o['b'] = '2'; $o[0] = 'z'; $o.Values -join ','; $h = @{}; $h[1] = 'i'; $h['1'] = 's'; $h.Count; $h[[long]1] = 'l'; $h.Count
$l = [System.Collections.Generic.List[int]]::new(); $l.Add('4'); $l[0] = '5'; $l[0]
$k = [System.Collections.Generic.Dictionary[string, object]]::new(); $k['a'] = 1; $k['a'].GetType().Name; $k['a', 'zz'] -join '|'
$en = [System.Collections.Generic.Dictionary[System.DayOfWeek, int]]::new(); $en['Monday'] = '1'; $en['Monday']; $en[[DayOfWeek]::Monday]; $en.Monday
'-- types'
$typeName = 'System.String'; 'hello' -is $typeName; 'hello' -isnot $typeName; 5 -is 'int'; 5 -is 'string'; $list = 'System.Collections.Generic.List[int]'; try { 5 -is 'No.Such' } catch { "T1 $_" }; try { 5 -is $null } catch { "T2 $_" }; $null -is 'string'; try { 5 -is 5 } catch { "T3 $_" }; @(1) -is 'array'; 5 -is [ValueType]
class Own { }; [Own]::new() -is 'Own'; $as = 'int'; ('5' -as $as) + 1; try { '5' -as 'No.Such' } catch { "T4 $_" }; '5' -as [int]
([type]'datetime').Name; ([type]'string[]').Name; @('a') -is 'object[]'; , [string[]]'a' -is 'string[]'; ([type]'Int').Name
'-- wildcards'
$found = @(1, 2) -like '*'; $found[0] -is [string]; (@(1, 2) -notlike '1')[0].GetType().Name; (@(1, 2) -clike '1*')[0].GetType().Name; (@(1, 2) -cnotlike '1')[0].GetType().Name; (@(1, 2) -match '1')[0].GetType().Name; (@(1, 2) -notmatch '1')[0].GetType().Name; (@(1, 2) -eq 1)[0].GetType().Name; (@(1, 2) -in 1); (@(1, 2) -cmatch '1')[0].GetType().Name
$r = @($null, 'a') -like '*'; $r.Count; $null -eq $r[0]; $r2 = @($null, 'a') -notlike 'a'; $r2.Count; $null -eq $r2[0]; (@([datetime]'2024-01-02') -like '*2024*')[0]; 1 -like '1'; (@() -like '*').Count; (@(1, 2) -like '9').Count; (@($true) -like 'T*')[0].GetType().Name
$files = Get-Item $PSCommandPath; (@($files) -like '*')[0].GetType().Name; ([System.Collections.ArrayList](1, 2) -like '1').GetType().Name
$ev = @(1, @(2, 3)) -like '2*'; $ev[0]
'-- more dictionaries'
try { $e['q']; 'none' } catch { "D3 $($_.Exception.GetType().Name)" }; $e[8] = $null; $null -eq $e[8]; $e['3', '9'] -join '|'; try { $d[$null] = 1 } catch { "D4 $($_.Exception.GetType().Name)" }; $d.Keys -join ','; try { $e.word = 'x' } catch { "D5 $($_.Exception.GetType().Name)" }; $e.Count
$g = [System.Collections.Generic.Dictionary[string, string[]]]::new(); $g['a'] = 1, 2; $g['a'].GetType().Name; $g['a'][0].GetType().Name; $g['b'] = 'x'; $g['b'].Count
