$dir = Join-Path ([IO.Path]::GetTempPath()) 'pf-piped'; $null = New-Item $dir -ItemType Directory -Force; Push-Location $dir
'a' > a.txt; 'b' > b.txt; 'c' > c.txt
$PSDefaultParameterValues = @{ '*:LiteralPath' = 'b.txt' }
'a.txt' | Remove-Item -ErrorAction SilentlyContinue; "a $([IO.File]::Exists("$dir/a.txt")) b $([IO.File]::Exists("$dir/b.txt"))"
[pscustomobject]@{ Path = 'a.txt' } | Remove-Item -ErrorAction SilentlyContinue; "a $([IO.File]::Exists("$dir/a.txt")) b $([IO.File]::Exists("$dir/b.txt"))"
Get-Item -Path a.txt | Remove-Item -ErrorAction SilentlyContinue; "a $([IO.File]::Exists("$dir/a.txt")) b $([IO.File]::Exists("$dir/b.txt"))"
$Error.Clear(); 'a.txt' | Get-Content -ErrorAction SilentlyContinue; $Error.Count
$PSDefaultParameterValues = @{ '*:Path' = 'b.txt' }; $Error.Clear(); 'a.txt' | Get-Content -ErrorAction SilentlyContinue; $Error.Count
Get-Item -LiteralPath c.txt | Remove-Item -ErrorAction SilentlyContinue; "c $([IO.File]::Exists("$dir/c.txt")) b $([IO.File]::Exists("$dir/b.txt"))"
$PSDefaultParameterValues.Clear(); Pop-Location; Remove-Item $dir -Recurse
function Show($m) { @($m.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ',' }
foreach ($do in { $m | Add-Member -NotePropertyName T @{ A = 1; B = 2 } }, { $m | Add-Member @{ A = 5 } -NotePropertyName T }, { $m | Add-Member -NotePropertyName T -NotePropertyValue @{ A = 1 } }, { $m | Add-Member K @{ A = 1 } }, { $m | Add-Member @{ A = 1 } }, { $m | Add-Member -MemberType @('NoteProperty') -Name x -Value 1 }, { $m | Add-Member @('NoteProperty') y 2 }, { $m | Add-Member @('z') 3 }, { $m | Add-Member -MemberType @('NoteProperty', 'ScriptMethod') -Name x -Value 1 }, { $m | Add-Member NoteProperty q @(1, 2) }, { $m | Add-Member -NotePropertyName A 9 -Force }, { $m | Add-Member -NotePropertyMembers @{ C = 3 } }) {
  $m = [pscustomobject]@{ O = 0 }; try { & $do; Show $m } catch { 'refused' }
}
$r = Write-Host hi 6>&1; $r.MessageData.GetType().Name; $r.MessageData.GetType().FullName; $r.MessageData -is [string]; $r.GetType().Name
Write-Host x -InformationVariable iv; $d = $iv[0].MessageData; $null -eq $d.ForegroundColor; $d.ForegroundColor -eq $Host.UI.RawUI.ForegroundColor; $d.BackgroundColor -eq $Host.UI.RawUI.BackgroundColor; $d.ForegroundColor.GetType().Name; "$($d.ForegroundColor) $($d.BackgroundColor)"
Write-Host x -ForegroundColor Red -InformationVariable iv; "$($iv[0].MessageData.ForegroundColor) $($iv[0].MessageData.BackgroundColor -eq $Host.UI.RawUI.BackgroundColor)"
Write-Host x -BackgroundColor Blue -InformationVariable iv; "$($iv[0].MessageData.BackgroundColor)"
"$($Host.UI.RawUI.ForegroundColor) $($Host.UI.RawUI.BackgroundColor)"
