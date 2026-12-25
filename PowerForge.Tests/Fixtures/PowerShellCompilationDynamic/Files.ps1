# File and folder commands. Everything happens in one new folder under the temporary folder.
$r = [IO.Path]::Combine([IO.Path]::GetTempPath(), "pf-$([guid]::NewGuid())"); $null = New-Item -ItemType Directory $r
function Show { process { "$_".Replace($r, 'R').Replace('\', '/') } }
function Try-It($Name, $Action) { "== $Name"; try { & $Action | Show } catch { "ERR $_" | Show } }
$ErrorActionPreference = 'Stop'
Try-It new { (New-Item -ItemType Directory -Path "$r/d1/d2").FullName; (New-Item "$r/f.txt").Name; New-Item -ItemType File -Path $r -Name n.txt -Value 'hey' | ForEach-Object Name; (New-Item -ItemType Directory "$r/d1" -Force).Name; (New-Item "$r/deep/x.txt" -Force -Value 5).Length; [IO.File]::ReadAllText("$r/n.txt") }
Try-It new-exists { New-Item "$r/f.txt" }; Try-It new-folder { New-Item -ItemType Directory "$r/d1" }; Try-It new-parent { New-Item "$r/nodir/x.txt" }
Try-It content { Set-Content "$r/s.txt" 'a', 'b'; Get-Content "$r/s.txt"; 'x', 'y' | Set-Content "$r/s.txt"; Add-Content "$r/s.txt" 'z'; (Get-Content "$r/s.txt") -join '|'; Set-Content "$r/s.txt" 'q' -NoNewline; [IO.File]::ReadAllBytes("$r/s.txt") -join ','; Set-Content "$r/u.txt" 'é' -Encoding utf8BOM; [IO.File]::ReadAllBytes("$r/u.txt")[0..4] -join ','; Set-Content "$r/u.txt" 'é' -Encoding Unicode; [IO.File]::ReadAllBytes("$r/u.txt")[0..3] -join ','; [int](Get-Content "$r/u.txt" -Raw)[0]; Set-Content "$r/u.txt" 1.5; Get-Content "$r/u.txt"; Set-Content "$r/u.txt" 'v' -PassThru; @() | Set-Content "$r/u.txt"; Get-Content "$r/u.txt"; Set-Content "$r/u.txt" $null; (Get-Item "$r/u.txt").Length; Set-Content "$r/u.txt" ([pscustomobject]@{ a = 1 }); Get-Content "$r/u.txt"; Add-Content "$r/new.txt" 1, 2; Get-Content "$r/new.txt" }
Try-It content-folder { Set-Content "$r/no/x.txt" 'a' }; Try-It content-missing { Get-Content "$r/nope" }; Try-It content-dir { Set-Content "$r/d1" 'x' }; Try-It content-wild { Set-Content "$r/none*.txt" 'zz' }
Try-It out { 'a', 'b' | Out-File "$r/o.txt"; 'c' | Out-File "$r/o.txt" -Append; (Get-Content "$r/o.txt") -join '|'; 'c' | Out-File "$r/o.txt" -NoNewline; Get-Content "$r/o.txt" -Raw; [pscustomobject]@{ a = 1; b = 'two' } | Out-File "$r/o.txt"; (Get-Content "$r/o.txt") -join '~'; 1.5 | Out-File "$r/o.txt"; Get-Content "$r/o.txt" }; Try-It out-clobber { 'c' | Out-File "$r/o.txt" -NoClobber }; Try-It out-folder { 'c' | Out-File "$r/nono/o.txt" }
'b.txt', 'A.txt', 'c.log', 'd2/deep.txt' | ForEach-Object { $null = New-Item "$r/d1/$_" }; $null = New-Item "$r/d1/zz/in" -ItemType Directory
Try-It list { Get-ChildItem "$r/d1" | ForEach-Object Name | Sort-Object; '-file'; Get-ChildItem "$r/d1" -File | Sort-Object Name | ForEach-Object Name; '-directory'; (Get-ChildItem "$r/d1" -Directory).Name; '-name'; Get-ChildItem "$r/d1" -Name -Recurse | Sort-Object; '-one'; Get-ChildItem "$r/f.txt"; '-depth'; Get-ChildItem $r -Depth 1 -Directory | ForEach-Object Name | Sort-Object }
Try-It list-order { Get-ChildItem "$r/d1"; '-'; Get-ChildItem "$r/d1" -Recurse; '-filter'; Get-ChildItem "$r/d1" -Filter *.txt -Recurse; '-include'; Get-ChildItem "$r/d1" -Include *.txt -Recurse; '-exclude'; Get-ChildItem "$r/d1" -Exclude *.txt; '-'; Get-ChildItem "$r/d1" -Exclude *.txt, d2 -Recurse; '-wildcard'; Get-ChildItem "$r/d1/*.txt"; Get-ChildItem "$r/d1/d*"; '-'; Get-ChildItem "$r/d1/*.txt" -Recurse; '-'; Get-ChildItem "$r/miss*"; Get-ChildItem "$r/d1" -Include *.txt; Get-ChildItem "$r/d1/*" -Include *.txt }
Try-It list-missing { Get-ChildItem "$r/missing" }
Try-It item { $i = Get-Item "$r/n.txt"; $i.Extension; $i.BaseName; $i.Directory.FullName; $i.PSIsContainer; $i.PSChildName; $i.Length; (Get-Item "$r/d1").Parent.FullName; (Get-Item "$r/d1").PSIsContainer; Get-Item "$r/d1/*.txt"; "$i"; (Get-Item "$r/d1").BaseName }; Try-It item-missing { Get-Item "$r/nope" }
Try-It copy { Copy-Item "$r/n.txt" "$r/cp.txt"; Test-Path "$r/cp.txt"; Copy-Item "$r/n.txt" "$r/d1"; Test-Path "$r/d1/n.txt"; Copy-Item "$r/d1" "$r/c2" -Recurse; (Get-ChildItem "$r/c2" -Recurse).Count; Copy-Item "$r/d1" "$r/c2" -Recurse; Test-Path "$r/c2/d1/d2/deep.txt"; Copy-Item "$r/d1" "$r/c3"; @(Get-ChildItem "$r/c3").Count; Copy-Item "$r/d1/*.txt" "$r/c3"; (Get-ChildItem "$r/c3").Name -join ','; Copy-Item "$r/n.txt" "$r/cp5.txt" -PassThru; Get-ChildItem "$r/d1" -File | Copy-Item -Destination "$r/deep"; @(Get-ChildItem "$r/deep").Count }
Try-It copy-missing { Copy-Item "$r/nope" "$r/q" }; Try-It copy-parent { Copy-Item "$r/n.txt" "$r/zz9/n.txt" }; Try-It copy-self { Copy-Item "$r/n.txt" "$r/n.txt" }; Try-It copy-onto { Copy-Item "$r/d1" "$r/n.txt" }
Try-It move { Move-Item "$r/cp.txt" "$r/mv.txt"; Test-Path "$r/cp.txt"; Move-Item "$r/mv.txt" "$r/c3"; Test-Path "$r/c3/mv.txt"; Move-Item "$r/n.txt" "$r/f.txt" -Force; Test-Path "$r/n.txt"; Get-Content "$r/f.txt"; Move-Item "$r/c3" "$r/c5"; Move-Item "$r/c5" "$r/c2"; Test-Path "$r/c2/c5/mv.txt"; Rename-Item "$r/f.txt" 'g.txt'; Test-Path "$r/g.txt" }; Try-It move-exists { Move-Item "$r/s.txt" "$r/g.txt" }; Try-It rename-exists { Rename-Item "$r/s.txt" 'g.txt' }; Try-It move-missing { Move-Item "$r/zip" "$r/c5" }; Try-It rename-path { Rename-Item "$r/s.txt" 'a/b' }
Try-It resolve { $null = New-Item "$r/k/a.txt" -Force; $p = Resolve-Path "$r/k"; "$p"; $p.Path; Resolve-Path "$r/k/*" | ForEach-Object Path; @(Resolve-Path "$r/none*").Count; (Resolve-Path "$r/k/../k").Path; Convert-Path "$r/k"; Join-Path $p 'z'; (Get-Location).Path -eq [Environment]::CurrentDirectory; Get-ChildItem $p }; Try-It resolve-missing { Resolve-Path "$r/none" }; Try-It resolve-null { Resolve-Path $null }
Try-It special { Set-Content -LiteralPath "$r/[x].txt" 'b'; Get-Content -LiteralPath "$r/[x].txt"; Test-Path "$r/[x].txt"; Get-ChildItem $r -Filter '[*' | Remove-Item; Test-Path -LiteralPath "$r/[x].txt" }
Try-It remove { Remove-Item "$r/g.txt"; Test-Path "$r/g.txt"; Remove-Item "$r/miss*"; Remove-Item "$r/d1/*.txt" -Confirm:$false; (Get-ChildItem "$r/d1").Name -join ','; (Get-Item "$r/s.txt").IsReadOnly = $true; try { Remove-Item "$r/s.txt" } catch { "$_" }; Test-Path "$r/s.txt"; Remove-Item "$r/s.txt" -Force; Test-Path "$r/s.txt"; Get-ChildItem $r -File | Remove-Item; @(Get-ChildItem $r -File).Count; "$r/d1", "$r/c2" | Remove-Item -Recurse; Get-ChildItem $r | ForEach-Object Name | Sort-Object }; Try-It remove-missing { Remove-Item "$r/g.txt" }; Try-It remove-empty { Remove-Item '' }
Try-It readonly { Set-Content "$r/ro.txt" 'x'; (Get-Item "$r/ro.txt").IsReadOnly = $true; Set-Content "$r/ro.txt" 'y' -Force; Get-Content "$r/ro.txt" }
Remove-Item $r -Recurse -Force; Test-Path $r

# How files are displayed, and commands working together.
$dir = [IO.Path]::Combine([IO.Path]::GetTempPath(), "pf-$([guid]::NewGuid())"); $null = New-Item -ItemType Directory "$dir/sub"; Set-Content "$dir/a.txt" 'x'; (Get-Item "$dir/a.txt").LastWriteTime = [datetime]'2026-01-02 03:04'; (Get-Item "$dir/sub").LastWriteTime = [datetime]'2026-01-02 13:04'; $null = New-Item "$dir/sub/b.txt"; (Get-Item "$dir/sub/b.txt").LastWriteTime = [datetime]'2026-11-12 13:04'; (Get-Item "$dir/sub").LastWriteTime = [datetime]'2026-01-02 13:04'
(Get-ChildItem $dir | Out-String).Replace($dir, 'DIR'); (Get-ChildItem $dir -Recurse | Format-Table | Out-String).Replace($dir, 'DIR'); Get-ChildItem $dir | Format-Table Name, Length; Get-ChildItem $dir | Select-Object Name, Length; (Resolve-Path . | Out-String).Trim().Split("`n")[0].Trim()
Remove-Item $dir -Recurse
$r = [IO.Path]::Combine([IO.Path]::GetTempPath(), "pf-$([guid]::NewGuid())"); $null = New-Item -ItemType Directory "$r/a/b"
Set-Content "$r/h.txt", "$r/v.txt" 'x'; (Get-Item "$r/h.txt").Attributes = 'Hidden'
Remove-Item "$r/*.txt" -ErrorAction SilentlyContinue; Get-ChildItem $r -Force -Name
Test-Path "$r/h*"; Resolve-Path "$r/h*" | ForEach-Object { Split-Path $_ -Leaf }; try { Get-Content "$r/h*" } catch { "$_" | Show }
"$r/h.txt", "$r/a" | Get-Item -Force | ForEach-Object Name
Get-ChildItem $r -Force | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.Name; $_.Extension }
Get-ChildItem $r -Recurse | Select-Object -First 1 | ForEach-Object Name
$x = Get-ChildItem $r -File -Force; $x.Name; $x.Count
@{ a = 1; b = @(1, 2) } | ConvertTo-Json -Depth 3 | Set-Content "$r/c.json"; $c = Get-Content "$r/c.json" -Raw | ConvertFrom-Json; $c.b.Count; $c.a++; $c.a
(Get-Content "$r/c.json" | ConvertFrom-Json).b[1]
Get-ChildItem $r -File | Sort-Object Length -Descending | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB, 2) } } | Format-Table -AutoSize
$data = 1..3 | ForEach-Object { [pscustomobject]@{ Id = $_; Name = "n$_"; Pct = $_ / 3 } }; $data | Format-Table | Out-File "$r/t.txt"; Get-Content "$r/t.txt"
$data | Format-List Id, Pct; Write-Output 'before'; $data | Format-Table Id; Write-Host 'host'; $data[0]
'a', 'b' > $null; Set-Content "$r/e.txt" ''; (Get-Item "$r/e.txt").Length; Get-Content "$r/e.txt" | Measure-Object | ForEach-Object Count
Remove-Item $r -Recurse -Force; Test-Path $r

'-- line ends and which path'
$place = Join-Path ([IO.Path]::GetTempPath()) "which-$PID"; $null = New-Item $place -ItemType Directory
"a`r`nb" | Out-File $place/a.txt -NoNewline; (Get-Content $place/a.txt -Raw).Length
'a', 'b' | Out-File $place/b.txt -NoNewline; Get-Content $place/b.txt -Raw
[pscustomobject]@{ Path = "$place/a.txt"; LiteralPath = "$place/b.txt" } | Remove-Item; (Get-ChildItem $place).Name
Push-Location $place; (Get-ChildItem).Name; (gci -Recurse).Name; Pop-Location
"$PWD" -eq $PWD.Path
Remove-Item $place -Recurse

'-- searches that answer yes or no'
$place = Join-Path ([IO.Path]::GetTempPath()) "search-$PID"; $null = New-Item $place -ItemType Directory
Set-Content $place/1.txt 'a1', 'a2'; Set-Content $place/2.txt 'b'
Select-String zz -Path $place/*.txt -Quiet; Select-String b -Path $place/*.txt -Quiet; Get-ChildItem $place | Select-String a -Quiet; @('q' | Select-String z -Quiet).Count
(Select-String a -Path $place/1.txt -Quiet -List).Line; 'a1', 'a2' | Select-String a -Quiet
Select-String a -Path $place/1.txt -List | Remove-Item; Test-Path $place/1.txt
$row = [pscustomobject]@{ N = 1 }; & { $row; $row.N = 2; $row } | ConvertTo-Csv; $row.N = 1; & { $row; $row.N = 2; $row } | Export-Csv $place/2.txt; Get-Content $place/2.txt
Remove-Item $place -Recurse

'-- adding follows the encoding that a file has'
$place = Join-Path ([IO.Path]::GetTempPath()) "marked-$PID.txt"
foreach ($encoding in 'Unicode', 'BigEndianUnicode', 'utf8BOM', 'utf32', 'ascii') { Set-Content $place 'a' -Encoding $encoding; Add-Content $place "$([char]233)"; [IO.File]::ReadAllBytes($place) -join ' '; 'b' >> $place; [IO.File]::ReadAllBytes($place) -join ' ' }
Tee-Object -InputObject 7 $place; Get-Content $place; $all = Tee-Object -InputObject 1, 2 -Variable copy; $all.Count; $copy.Count
Remove-Item $place
