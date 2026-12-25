# The order in which commands start, receive and finish, and values given by name instead of through the pipeline.
function Get-Early { begin { 'begin' } process { } end { 'end' } }
function Show-Each { begin { 'B' } process { "[$_]" } end { 'E' } }
Get-Early | Write-Output
Get-Early | Show-Each
1 | ForEach-Object -Begin { 'first' } -Process { $_ } | Write-Output
1 | ForEach-Object -Begin { 'first' } -Process { $_ } | Sort-Object -Descending
try { 1 | ForEach-Object { throw 'stop' } | Out-Null } catch { "caught $_" }
"$(Measure-Object -InputObject 1, 2, 3 | ForEach-Object Count) $((1, 2, 3 | Measure-Object).Count)"
"$(@(Sort-Object -InputObject 3, 1, 2)) $(@(Sort-Object -InputObject 3).Count)"
$group = Group-Object -InputObject 1, 1; "$($group.Count) $($group.Name)"
Where-Object -InputObject 5 -FilterScript { $_ -gt 3 }
(Where-Object -InputObject 1, 5 -FilterScript { $_ -gt 3 }) -join ','
(ForEach-Object -InputObject 1, 5 -Process { "<$_>" }) -join ','
$object = [pscustomobject]@{ a = 1, 2, 3; b = 'x' }
@(Select-Object -InputObject $object -ExpandProperty a).Count
(Select-Object -InputObject $object -Property b).b
@(Select-Object -InputObject 1, 2, 3 -First 1).Count
$rows = 1..3 | ForEach-Object { [pscustomobject]@{ N = $_; M = $_ % 2; K = 'same' } }
($rows | Sort-Object @{ Expression = 'N'; Descending = $false } -Descending).N -join ','
($rows | Sort-Object @{ Expression = 'M'; Ascending = $true }, @{ Expression = 'N'; Descending = $true }).N -join ','
($rows | Sort-Object @{ Expression = 'M' }, N -Descending).N -join ','
$table = $rows | Group-Object K, M -AsHashTable -AsString
($table.Keys | Sort-Object) -join ';'
$sum = @() | Measure-Object -Sum -Average -Maximum; "$($sum.Sum) $($sum.Sum.GetType().Name) $($null -eq $sum.Average) $($null -eq $sum.Maximum) $($sum.Count)"
(, (1, 2) | Write-Output | Measure-Object).Count
(, (1, 2) | Write-Output -NoEnumerate | Measure-Object).Count
$n = 1; ('a', 'bb', 'ccc' | Where-Object Length -eq ($n++)) -join ','; $n
$words = 'a', 'bb'; ($words | Where-Object Length -In 1, 3) -join ','
1kb..1kb | ForEach-Object { $_ }
foreach ($i in 0x1..0x2) { $i }
$x = [pscustomobject]@{ N = 1 }; $shown = $x | Format-Table N; $list = $x | Format-List N; $x.N = 2; ($shown | Out-String).Trim(); ($list | Out-String).Trim()
('abc' | Format-Table Length | Out-String).Trim()
('abc', $x | Format-Table N | Out-String).Trim()
ConvertTo-Json -InputObject @(1, 2) -AsArray -Compress
ConvertTo-Json -InputObject 1 -AsArray -Compress
ConvertTo-Json -InputObject @(1, 2) -Compress

# Names that are only known at run time, and lists in the place of a limit
$each = 'ForEach'; (1, 2).$each({ $_ * 2 }); $where = 'Where'; (1, 2, 3).$where({ $_ -gt 1 }); @($null.ForEach({ 1 })).Count
$add = 'Add'; $list = [System.Collections.ArrayList]::new(); $null = $list.$add(3); $list.Count
(Get-Random @('a', 'b')) -in 'a', 'b'; $many = 1..50; $null = Get-Random -InputObject $many -Count 50; "$many" -eq "$(1..50)"
$found = 5; ('found' | Get-Variable).Value

Compare-Object 'a', 'b' 'B', 'A' -IncludeEqual | ForEach-Object { "$($_.InputObject)$($_.SideIndicator)" }
$gone = 3; $cleared = Clear-Variable gone -PassThru; $cleared.Name; $null -eq $cleared.Value

$parts = @('a,b', 'c,d').Split(','); $parts.Count; $parts[2]; @('x').ToUpper().GetType().Name; @(@([IO.MemoryStream]::new(), [IO.MemoryStream]::new()).Flush()).Count
