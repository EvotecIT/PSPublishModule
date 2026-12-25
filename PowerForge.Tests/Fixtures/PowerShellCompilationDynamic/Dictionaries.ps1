# Generic dictionaries displayed, listed, converted and passed on
$d = [System.Collections.Generic.Dictionary[string, int]]::new(); $d.Add('x', 1); $d.Add('yy', 22)
$s = [System.Collections.Generic.SortedDictionary[string, string]]::new(); $s.Add('B', 'b'); $s.Add('A', 'a')
$d; $d | Format-Table; $d | Format-List; $d | Format-Table Key; $d | Format-Table -AutoSize -HideTableHeaders; $s | Out-String
"$d"; $d.Count; ($d.Keys | Sort-Object) -join ','; ($d.Values) -join ','; ($d | Measure-Object).Count
foreach ($e in $d) { $e.GetType().Name }; foreach ($e in $d.GetEnumerator()) { "$($e.Key)=$($e.Value)" }; $d.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { "$($_.Key)=$($_.Value)" }
$d.GetEnumerator() | Select-Object Key, Value | ForEach-Object { "$($_.Key):$($_.Value)" }; $d.GetEnumerator() | Where-Object Value -gt 1 | ForEach-Object Key
$d | ConvertTo-Json -Compress; $s | ConvertTo-Json -Compress; $d | ConvertTo-Csv
function Show($x, $yy) { "$x-$yy" }; Show @d
class Box { [int]$X; [string]$Name }; $b = [System.Collections.Generic.Dictionary[string, object]]::new(); $b['X'] = '4'; $b['Name'] = 'n'
try { $c = [Box]$b; "$($c.X) $($c.Name)" } catch { "E1 $_" }; try { $o = [pscustomobject]$d; $o.x } catch { "E2 $_" }
try { $n = New-Object psobject -Property $b; "$($n.X) $($n.Name)" } catch { "E3 $_" }; try { $h = [hashtable]$d; $h.x } catch { "E4 $_" }; try { $h = @{ q = 1 } + $d; $h.Count } catch { "E5 $_" }
$d | Select-Object Count, Keys | ForEach-Object { "$($_.Count) $($_.Keys)" }; $d.ContainsKey('x'); $d.Remove('x'); $d.Count
$i = [System.Collections.Generic.Dictionary[int, string]]::new(); $i[2] = 'two'; $i; try { $i | ConvertTo-Json -Compress -ErrorAction Stop } catch { 'E6' }; $i.GetEnumerator() | ForEach-Object { $_.Key + 1 }
$empty = [System.Collections.Generic.Dictionary[string, int]]::new(); $empty; "[$empty]"; $empty | ConvertTo-Json -Compress
@($d, $s)[0].Count; $a = @{ inner = $s }; $a | ConvertTo-Json -Compress; $a; $a | Format-List
$i = [System.Collections.Generic.Dictionary[int, string]]::new(); $i[2] = 'two'; $i
'x'
[pscustomobject]@{ Key = 2; Value = 'two' }
'x'
$i.GetEnumerator()
'x'
$i | Format-Table
