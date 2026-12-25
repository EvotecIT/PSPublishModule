# Places in arrays with several dimensions, and linked folders in archives
'-- bounds'
$m = [Array]::CreateInstance([int], 2, 3); $m[1, 2] = 7; $n = [Array]::CreateInstance([int], [int[]](2, 2), [int[]](1, 5)); $n[1, 5] = 9
foreach ($version in 2, 3) {
    Set-StrictMode -Version $version; "v$version"
    foreach ($at in (0, 2), (1, 2), (0, 3), (2, 0), (-1, -1), (-2, -3), (-3, 0), (0, -4), ('1', '2'), (0.6, 1)) { try { $x = $m[$at[0], $at[1]]; "$at => [$x]" } catch { "$at => $_" } }
    try { "one [$($m[0])]" } catch { "one $_" }; try { "three [$($m[0, 0, 0])]" } catch { "three $_" }; try { "pairs $($m[(0, 0), (1, 2)] -join ',')" } catch { "pairs $_" }; try { "bad $($m[(0, 0), (1, 9)] -join ',')" } catch { "bad $_" }
    try { "low [$($n[1, 5])] [$($n[0, 0])]" } catch { "low $_" }; try { "low2 [$($n[2, 6])]" } catch { "low2 $_" }; try { "low3 [$($n[-1, -1])]" } catch { "low3 $_" }
    try { $m[0, 3] = 1; 'set' } catch { "set $_" }; try { "word [$($m['a', 0])]" } catch { "word $_" }; try { "null [$($m[$null, 0])]" } catch { "null $_" }
    $p = 1, 2; try { "p [$($p[5])]" } catch { "p $_" }; try { "pp [$($p[0, 5] -join ',')]" } catch { "pp $_" }
}
Set-StrictMode -Off; "off [$($m[0, 3])] [$($m[0, -1])]"
$n[2, 6] = 26; $n[2, 5] = 25; "$($n[-1, -1]) $($n[-1, -2]) $($n[-2, -2])"; $n[-1, -1] = 99; $n[2, 6]; $o = [Array]::CreateInstance([int], [int[]](2, 2), [int[]](-1, -1)); $o[-1, -1] = 1; $o[0, 0] = 4; "$($o[-1, -1]) $($o[0, 0])"
'-- links'
$d = Join-Path ([IO.Path]::GetTempPath()) "pf-links-$PID"; $null = New-Item -ItemType Directory "$d/src/sub", "$d/other/deep"; Set-Content "$d/src/a.txt" a; Set-Content "$d/src/sub/b.txt" b; Set-Content "$d/other/o.txt" o; Set-Content "$d/other/deep/p.txt" p
function Show-Zip($Path) { if (-not (Test-Path $Path)) { 'no zip'; return }; Add-Type -AssemblyName System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::OpenRead($Path); try { $all = @($z.Entries.FullName); "$($all.Count): " + ((($all | ForEach-Object { $_.Replace('\', '/') } | Sort-Object) -join ' ')[0..300] -join '') } finally { $z.Dispose() } }
function Add-Link($Path, $Target) { if ($IsWindows) { $null = cmd /c mklink /J ([IO.Path]::GetFullPath($Path)) ([IO.Path]::GetFullPath($Target)) } else { $null = [IO.Directory]::CreateSymbolicLink($Path, $Target) } }
Add-Link "$d/src/linked" "$d/other"; $null = New-Item -ItemType Directory "$d/src/only"; Add-Link "$d/src/only/link" "$d/other"
Compress-Archive "$d/src" "$d/1.zip"; Show-Zip "$d/1.zip"; Compress-Archive "$d/src/*" "$d/2.zip"; Show-Zip "$d/2.zip"; Compress-Archive "$d/src/linked" "$d/3.zip"; Show-Zip "$d/3.zip"
Add-Link "$d/src/loop" "$d/src"; Compress-Archive "$d/src" "$d/4.zip"; Show-Zip "$d/4.zip"; Compress-Archive "$d/src/loop" "$d/5.zip"; Show-Zip "$d/5.zip"
Remove-Item "$d/src/loop", "$d/src/linked", "$d/src/only/link"; (Get-ChildItem "$d/other").Count; Remove-Item $d -Recurse -Force
