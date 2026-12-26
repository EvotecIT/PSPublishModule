$dir = Join-Path ([IO.Path]::GetTempPath()) 'pf-targets'; $null = New-Item $dir -ItemType Directory -Force; Push-Location $dir
'a' > a.txt; 'b' > b.txt; '@{ F = "a" }' > a.psd1; '@{ F = "b" }' > b.psd1
$PSDefaultParameterValues = @{ '*:LiteralPath' = 'b.txt' }
Set-Content -Path a.txt -Value new; Get-Content -Path a.txt; Get-Content b.txt; 'pos'; Get-Content a.txt; Add-Content a.txt more; (Get-Content -Path a.txt).Count
Test-Path nope.txt; Test-Path -Path nope.txt; Remove-Item -Path a.txt; Test-Path -LiteralPath a.txt; Test-Path -LiteralPath b.txt; 'c' | Set-Content -Path c.txt; Get-Content -LiteralPath c.txt
'c.txt' | Get-Content -ErrorVariable e -ErrorAction SilentlyContinue; "$($e.Count)"
$PSDefaultParameterValues = @{ 'Import-PowerShellDataFile:LiteralPath' = 'b.psd1' }; (Import-PowerShellDataFile a.psd1).F; (Import-PowerShellDataFile -Path a.psd1).F; (Import-PowerShellDataFile).F
$PSDefaultParameterValues = @{ '*:Path' = 'b.txt' }; Get-Content -LiteralPath c.txt; Get-Content; Set-Content -LiteralPath c.txt -Value z; Get-Content -LiteralPath b.txt
$PSDefaultParameterValues = @{ 'Get-Content:Path' = 'b.txt'; 'Get-Content:LiteralPath' = 'c.txt' }; try { Get-Content -ErrorAction Stop } catch { 'conflict' }
'needle' > n.txt; $PSDefaultParameterValues = @{ 'Select-String:Path' = 'b.txt' }; (Select-String needle -LiteralPath n.txt).Filename; @("needle x" | Select-String needle -ErrorAction SilentlyContinue).Count
$PSDefaultParameterValues = @{ 'Get-Process:Id' = $PID }; (Get-Process -Name pwsh* -ErrorAction SilentlyContinue | Measure-Object).Count -ge 0; (Get-Process -Id $PID).Id -eq $PID
$PSDefaultParameterValues = @{ 'Out-File:FilePath' = 'b.txt' }; 'o' | Out-File -LiteralPath c.txt; Get-Content -LiteralPath c.txt; Get-Content -LiteralPath b.txt
$PSDefaultParameterValues = @{ 'Start-Sleep:Seconds' = 5 }; $w = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep -Milliseconds 1; $w.ElapsedMilliseconds -lt 3000
$PSDefaultParameterValues = @{ 'Get-TimeZone:Id' = 'UTC' }; (Get-TimeZone -ListAvailable).Count -gt 5
$PSDefaultParameterValues = @{ 'Get-Random:Count' = 2 }; @(Get-Random -Minimum 1 -Maximum 5).Count
$PSDefaultParameterValues = @{ 'Split-Path:Leaf' = $true }; Split-Path x/y -Parent
$PSDefaultParameterValues = @{ 'Get-Date:Format' = 'yyyy' }; Get-Date 2020-01-02 -UFormat '%Y-%m'
$PSDefaultParameterValues.Clear(); Pop-Location; Remove-Item $dir -Recurse
$PSDefaultParameterValues = @{ 'ForEach-Object:InputObject' = 42; 'Where-Object:InputObject' = 43 }
ForEach-Object { "value=$_" }; Where-Object { $_ -gt 1 }; 1 | ForEach-Object { "p$_" } -ErrorAction SilentlyContinue; 5 | Where-Object { $true } -ErrorAction SilentlyContinue; ForEach-Object ToString; Where-Object -Property Foo -EQ $null; 'end'
$PSDefaultParameterValues = @{ 'ForEach-Object:InputObject' = 1, 2 }; ForEach-Object { "all=$_" }
$PSDefaultParameterValues.Clear(); ForEach-Object -InputObject 7 { "v$_" }; ForEach-Object { "none[$_]" }; Where-Object { $true }; Where-Object -InputObject 8 { $_ -eq 8 }
Write-Host 'h1' -InformationAction Ignore; Write-Host 'h2' -InformationAction SilentlyContinue; $InformationPreference = 'Ignore'; Write-Host 'h3'; Write-Host 'h4' -InformationAction Continue; $InformationPreference = 'SilentlyContinue'; Write-Host 'h5' -InformationVariable iv -InformationAction Ignore; "$($iv.Count)"
try { Write-Host h6 -InformationAction Stop } catch { 'stopped' }; 'after'
foreach ($n in @('x', $null), @('x', ''), @('x'), @('x', 'y'), @()) { $m = [pscustomobject]@{}; try { $m | Add-Member -MemberType NoteProperty -Name $n -Value 1 -ErrorAction Stop; 'names ' + (@($m.PSObject.Properties.Name) -join '|') } catch { 'refused' } }
foreach ($n in @('x', $null), @('x', 'y')) { $m = [pscustomobject]@{}; try { $m | Add-Member -NotePropertyName $n -NotePropertyValue 1 -ErrorAction Stop; 'names ' + (@($m.PSObject.Properties.Name) -join '|') } catch { 'refused' } }
[cultureinfo]::CurrentCulture = 'tr-TR'; $f = New-TemporaryFile; Set-Content $f '@{ ID = 1 }'; $t = Import-PowerShellDataFile $f; "$($t.ContainsKey('id')) $($t['id'])"; $d = ConvertFrom-StringData 'ID=1'; "$($d.ContainsKey('id'))"; Remove-Item $f
foreach ($depth in 50, 1000) { $f = New-TemporaryFile; Set-Content $f (("@{a=" * $depth) + "1" + ("}" * $depth)); try { $null = Import-PowerShellDataFile $f; "read $depth" } catch { "refused $depth" }; Remove-Item $f }
