# Null with -as, ranges of letters, NaN and hidden files in archives
'-- null as'
foreach ($type in [int], [string], [bool], [double], [char], [datetime], [version], [array], [object], [hashtable], [guid], [scriptblock], [int[]], [timespan], [DayOfWeek], [decimal], [xml], [uri], [regex], [string[]], [System.Collections.ArrayList]) { $v = $null -as $type; "$($type.Name) $($null -eq $v) $(if ($null -ne $v) { $v.GetType().Name })" }
$v = $null -as 'int'; $v; $w = (& { }) -as [int]; "[$w]"
'-- ranges'
([char]'a'..[char]'c') -join ','; ([char]'a'..'c') -join ','; ('a'..[char]'c') -join ','; ('a'..'c')[0].GetType().Name; ([char]'a'..[char]'c')[0].GetType().Name; ('c'..'a') -join ','; ('1'..'3') -join ','; ('1'..'3')[0].GetType().Name; ('1'..3) -join ','; ([char]'1'..[char]'3')[0].GetType().Name; ([char]'1'..'3')[0].GetType().Name
try { ('a'..3) -join ',' } catch { "R1 $_" }; try { ([char]'a'..99) -join ',' } catch { "R2 $_" }; try { (97..[char]'c') -join ',' } catch { "R3 $_" }; try { ('aa'..'c') -join ',' } catch { "R4 $_" }; try { ([char]'a'..'10') -join ',' } catch { "R5 $_" }
($null..2) -join ','; (1.6..3.2) -join ','; try { ('1'..'a').Count } catch { "R6 $_" }; foreach ($c in 'x'..'z') { $c }; foreach ($c in [char]'x'..[char]'z') { $c.GetType().Name }; $from = 'b'; $to = [char]'d'; ($from..$to) -join ''; switch ('a'..'b') { 'a' { 'is a' } }
'-- NaN'
$n = [double]::NaN; $f = [float]::NaN; $m = [double]::PositiveInfinity
"$($n -eq $n) $($n -ne $n) $($n -lt 0) $($n -le 0) $($n -gt 0) $($n -ge 0) $($n -le $n) $($n -ge $n)"; "$(0 -lt $n) $(0 -le $n) $(0 -gt $n) $(0 -ge $n) $(0 -eq $n) $(0 -ne $n)"; "$($f -eq $f) $($f -ne $f) $($f -lt 1) $($n -eq $f) $(1.5 -gt $f) $(1d -eq 1)"
try { "$(1d -lt $n)" } catch { "N1 $_" }; "$($n -eq 'NaN') $('NaN' -eq $n) $($n -lt '5')"; "$($n -ceq $n) $($n -cne $n) $($n -clt 1)"
"$(@($n, 1, 2) -eq $n) | $((@($n, 1, 2) -ne $n).Count) | $((@($n, 1, 2) -lt 5) -join ',') | $((@($n, 1, 2) -ge 1) -join ',')"; "$(@($n) -contains $n) $($n -in $n, 1) $(@($n) -notcontains $n)"
if ($n -eq $n) { 'if eq' } else { 'if not eq' }; if ($n -lt 0) { 'if lt' } else { 'if not lt' }; if ($n -ne $n) { 'if ne' }; if (-not ($n -ge 0)) { 'not ge' }; $i = 0; while ($n -gt $i) { 'loop'; break }
"$($m -gt $n) $($m -eq $m) $($m -gt 1) $(-$m -lt 0) $(0.0 -eq -0.0)"
($n, 3, 1 | Sort-Object) -join ','; ($n, $n, 1 | Sort-Object -Unique).Count; ($n, $n | Group-Object).Count; ($n, $n | Get-Unique).Count; ($n, $n, 1 | Select-Object -Unique).Count; (3, $n, 1 | Measure-Object -Maximum -Minimum).Maximum; (Compare-Object $n $n | Measure-Object).Count; switch ($n) { ([double]::NaN) { 'switch' } }
[Math]::Max($n, 1); "$([bool]$n)"; "$(!$n)"
'-- archives'
$d = Join-Path ([IO.Path]::GetTempPath()) "pf-hidden-$PID"; $null = New-Item -ItemType Directory "$d/src/sub", "$d/src/.dot", "$d/src/hid", "$d/src/empty"
foreach ($file in 'a.txt', '.env', 'sub/b.txt', 'sub/h.txt', '.dot/c.txt', 'hid/d.txt', 'hf.txt') { Set-Content "$d/src/$file" $file }
if ($IsWindows) { foreach ($hide in 'sub/h.txt', 'hid', 'hf.txt') { $i = Get-Item "$d/src/$hide"; $i.Attributes = $i.Attributes -bor [IO.FileAttributes]::Hidden } }
function Show-Zip($Path) { if (-not (Test-Path $Path)) { 'no zip'; return }; Add-Type -AssemblyName System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::OpenRead($Path); try { (@($z.Entries.FullName) | ForEach-Object { $_.Replace('\', '/') } | Sort-Object) -join ' ' } finally { $z.Dispose() } }
Compress-Archive "$d/src" "$d/1.zip"; Show-Zip "$d/1.zip"
Compress-Archive "$d/src/*" "$d/2.zip"; Show-Zip "$d/2.zip"
try { Compress-Archive "$d/src/hf.txt" "$d/3.zip" -ErrorAction Stop } catch { "Z1 $($_.Exception.Message.Replace($d, ''))" }; Show-Zip "$d/3.zip"
try { Compress-Archive "$d/src/hid" "$d/4.zip" -ErrorAction Stop } catch { "Z2 $($_.Exception.Message.Replace($d, ''))" }; Show-Zip "$d/4.zip"
try { Compress-Archive -LiteralPath "$d/src/hf.txt", "$d/src/a.txt" "$d/5.zip" -ErrorAction Stop } catch { "Z3 $($_.Exception.Message.Replace($d, ''))" }; Show-Zip "$d/5.zip"
try { Get-ChildItem "$d/src" -Force | Compress-Archive -DestinationPath "$d/6.zip" -ErrorAction Stop } catch { "Z4 $($_.Exception.Message.Replace($d, ''))" }; Show-Zip "$d/6.zip"
try { Compress-Archive "$d/src/.env" "$d/7.zip" -ErrorAction Stop } catch { "Z5 $($_.Exception.Message.Replace($d, ''))" }; Show-Zip "$d/7.zip"
$i = Get-Item "$d/src/sub"; Compress-Archive "$d/src/.dot" "$d/8.zip"; Show-Zip "$d/8.zip"
$null = New-Item -ItemType Directory "$d/src/only"; Set-Content "$d/src/only/.x" 'x'; if ($IsWindows) { $i = Get-Item "$d/src/only/.x"; $i.Attributes = $i.Attributes -bor [IO.FileAttributes]::Hidden }
$number = 9; foreach ($from in "$d/src", "$d/src/*", "$d/src/empty", "$d/src/only", "$d/src/e*") { $number++; Compress-Archive $from "$d/$number.zip"; Show-Zip "$d/$number.zip" }
Compress-Archive "$d/src/empty", "$d/src/a.txt" "$d/20.zip"; Show-Zip "$d/20.zip"; Get-ChildItem "$d/src" | Compress-Archive -DestinationPath "$d/21.zip"; Show-Zip "$d/21.zip"
Remove-Item $d -Recurse -Force
