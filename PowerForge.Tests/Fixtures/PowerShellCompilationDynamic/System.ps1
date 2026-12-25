# Location, time, variables, commands, processes and blocks.
$root = Join-Path ([IO.Path]::GetTempPath()) "pfsystem$PID"
New-Item $root/inner -ItemType Directory -Force | Out-Null
function Fail($error_) { "error: $($error_.Exception.Message.Replace($root, 'ROOT').Replace([Environment]::NewLine, ' '))" }

'== location'
Set-Location $root
$root = $here = "$PWD"
Set-Location inner -PassThru | ForEach-Object { Split-Path $_.Path -Leaf }
Push-Location ..
"$PWD" -eq $here
Pop-Location
Split-Path (Get-Location) -Leaf
Pop-Location
cd ..
try { Set-Location missing -ErrorAction Stop } catch { Fail $_ }
Set-Content file.txt one
try { Set-Location file.txt -ErrorAction Stop } catch { Fail $_ }
Set-Location ''
"$PWD" -eq $HOME
Set-Location $root
Push-Location inner -PassThru | ForEach-Object { $_.Path -eq (Join-Path $here inner) }
Pop-Location -PassThru | ForEach-Object { $_.Path -eq $here }

'== time'
New-TimeSpan -Hours 1 -Minutes 90
(New-TimeSpan 2024-01-01 2024-01-03).Days
New-TimeSpan -Start 2024-01-01 -End 2024-01-01T01:02:03.004 | ForEach-Object { "$($_.Hours) $($_.Milliseconds)" }
(New-TimeSpan -Days 1.5).TotalDays
(New-TimeSpan).Ticks
(Measure-Command { $inside = 5; 'dropped' }).GetType().Name
$inside

'== variables'
Set-Variable v 5
$v
Get-Variable v -ValueOnly
(Get-Variable v).Value = 7
"$v $((Get-Variable v).Name)"
$outer = 1
function Remove-Inner { $outer = 3; Remove-Variable outer; "[$outer]"; Remove-Variable outer -ErrorAction SilentlyContinue; "[$outer]" }
Remove-Inner
Remove-Variable v
"[$v]"
try { Get-Variable nope -ErrorAction Stop } catch { Fail $_ }
try { Remove-Variable nope -ErrorAction Stop } catch { Fail $_ }
function Set-Far { Set-Variable far 1 -Scope Script; Set-Variable near 2; try { Get-Variable outer -Scope Local -ErrorAction Stop } catch { Fail $_ } }
Set-Far
"$far [$near]"
3, 4 | Set-Variable piped
"$piped $($piped.Count)"
New-Variable fresh 4
$fresh
try { New-Variable fresh 5 -ErrorAction Stop } catch { Fail $_ }
Set-Variable a1, a2 -Value 7
Clear-Variable a1
"[$a1][$a2]"
[int]$typed = 5
Set-Variable typed '7'
$typed.GetType().Name
Get-Variable IsCoreCLR -ValueOnly

'== commands'
function Known { }
$found = Get-Command Known
"$($found.Name) $($found.CommandType) [$($found.Source)] [$($found.Version)] $found"
$found = Get-Command Get-Item
"$($found.Name) $($found.CommandType) $($found.Source) $($found.Version) $($found.Definition.Length -gt 0)" -replace ' (True|False)$'
$found = Get-Command gci
"$($found.Name) $($found.CommandType) $($found.Definition) [$($found.Source)]"
Get-Command Get-Item, Get-FileHash, Where-Object | ForEach-Object { "$($_.Name) $($_.Source)" }
if (Get-Command Get-NothingLikeThis -ErrorAction SilentlyContinue) { 'there' } else { 'not there' }
try { Get-Command nope-nope -ErrorAction Stop } catch { Fail $_ }
if (Get-Command Known -CommandType Cmdlet -ErrorAction Ignore) { 'cmdlet' } else { 'no cmdlet' }
$program = Get-Command dotnet
"$($program.CommandType) $($program.Name -like 'dotnet*') $($program.Source -eq $program.Path) $(Test-Path $program.Source)"
(& $program --version) -match '^\d+\.'

'== blocks'
$q = 1
Invoke-Command { $q = 2; "in $q" }
$q
Invoke-Command -ScriptBlock { param($a, $b) "$a-$b" } -ArgumentList 1, 2
Invoke-Command { "$args" } -ArgumentList (1, 2)
$kept = 'shown' | Out-Host
"[$kept]"
$total = 0
(1..3).ForEach({ $total += $_ })
$total
$seen = 0
(1..4).Where({ $seen++; $_ -gt 2 })
$seen

'== random'
Get-Random -Minimum 5 -Maximum 6
(1..10 | Get-Random -Count 3).Count
(1..10 | Get-Random -Count 3 | Sort-Object -Unique).Count
(Get-Random -InputObject 1, 2, 3 -Count 9).Count
(Get-Random -Maximum 1.5).GetType().Name
(Get-Random -Maximum 5000000000).GetType().Name
(Get-Random).GetType().Name
try { Get-Random -Minimum 5 -Maximum 2 } catch { Fail $_ }
(New-Guid).GetType().Name
New-Guid -Empty | ForEach-Object ToString

'== processes'
$self = Get-Process -Id $PID
"$($self.Id -eq $PID) $($self.Name -eq $self.ProcessName) $(Test-Path $self.Path) $($self.WS.GetType().Name) $($self.CPU.GetType().Name)"
$self | Select-Object id, cpu, name | ForEach-Object { $_.PSObject.Properties.Name -join ' ' }
$self | Where-Object Id -eq $PID | Select-Object @{ n = 'Same'; e = { $_.Id -eq $PID } }
$self | Sort-Object WS | ForEach-Object { $_.Id -eq $PID }
try { Get-Process no-such-process -ErrorAction Stop } catch { Fail $_ }
try { Get-Process -Id 999999999 -ErrorAction Stop } catch { Fail $_ }
@(Get-Process 'no-such-*').Count
try { Stop-Process -Name no-such-process -ErrorAction Stop } catch { Fail $_ }
$shell, $code, $wait = if ($IsWindows) { 'cmd', '/c exit 3', '/c ping -n 10 127.0.0.1 >nul' } else { 'sh', '-c "exit 3"', '-c "sleep 10"' }
(Start-Process $shell -Arg $code -PassThru -Wait -NoNewWindow).ExitCode
$long = Start-Process $shell $wait -PassThru -NoNewWindow -WorkingDirectory ([IO.Path]::GetTempPath())
Wait-Process -Id $long.Id -Time 1 -ErrorAction SilentlyContinue
$long.HasExited
$long | Stop-Process
Wait-Process -Id $long.Id -ErrorAction SilentlyContinue
$long.HasExited
try { Start-Process no-such-program -NoNewWindow } catch { (Fail $_) -replace 'the error: .*' }

'== streams'
Write-Progress -Activity a -Status b -PercentComplete 5
$InformationPreference = 'Ignore'
Write-Host 'not shown'
$InformationPreference = 'Continue'
Set-Location ([IO.Path]::GetTempPath())
Remove-Item $root -Recurse

foreach ($command in { Get-Process -Id $PID -Name x }, { Stop-Process -Id 999999 -Name x }, { Wait-Process -Id $PID -Name x }) { try { & $command } catch { "$_" } }
try { Wait-Process -Id $PID -ErrorAction Stop } catch { "$_" }
$both = 1..2 | ForEach-Object { Start-Process $shell $wait -PassThru -NoNewWindow }; $watch = [Diagnostics.Stopwatch]::StartNew()
$both | Wait-Process -Timeout 2 -ErrorAction SilentlyContinue; $watch.Elapsed.TotalSeconds -lt 3.8; $both | Stop-Process
