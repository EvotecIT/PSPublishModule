# WMI
$system = Get-CimInstance Win32_OperatingSystem
"$($system.CimClass.CimClassName) $($system.CreationClassName) $($system.LastBootUpTime.GetType()) $($system -is [ciminstance])"
$system.Caption -eq (Get-CimInstance -Query 'SELECT Caption FROM Win32_OperatingSystem').Caption
$system.PSObject.Properties.Name -join ','
Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $PID" -Property ProcessId, Name | ForEach-Object { $_.ProcessId -eq $PID }
$drive = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID = '$env:SystemDrive'"
"$drive $($drive.DriveType.GetType()) $($drive.Size.GetType())"
$drive | Format-Table DeviceID, DriveType, FileSystem
Get-CimInstance Win32_BIOS -Namespace root/cimv2 | Select-Object Manufacturer | Format-List
Get-CimInstance Win32_ComputerSystem | ForEach-Object { $_.Name -eq $env:COMPUTERNAME }
Get-CimAssociatedInstance $drive -ResultClassName Win32_ComputerSystem | ForEach-Object { $_.CimClass.CimClassName }
(Invoke-CimMethod -InputObject (Get-CimInstance Win32_Process -Filter "ProcessId = $PID") -MethodName GetOwner).User -eq $env:USERNAME
try { Get-CimInstance Win32_Nope -ErrorAction Stop } catch [Microsoft.Management.Infrastructure.CimException] { "$_" }
try { Get-CimInstance -Query 'not a query' -ErrorAction Stop } catch { "$_" }

# Services, only read here
$service = Get-Service EventLog
"$service $($service.Status) $($service.StartType) $($service.CanStop) $($service.ServiceType)"
# A default name gives way to the service that the call names
$PSDefaultParameterValues = @{ '*-Service:Name' = 'pf-no-such' }
Suspend-Service -InputObject $service -WhatIf; Resume-Service -InputObject $service -WhatIf; Stop-Service -InputObject $service -Force -WhatIf
$PSDefaultParameterValues.Clear()
$service | Format-Table -AutoSize
$service | Format-List
Get-Service EventLog | Select-Object Name, DisplayName, Status, @{ n = 'Needs'; e = { $_.ServicesDependedOn.Count } }
(Get-Service -DisplayName $service.DisplayName).Name
(Get-Service Event* -Exclude EventSystem).Name
(Get-Service).Count -gt 10
$service.Status -eq 'Running'; $service.Status -eq [System.ServiceProcess.ServiceControllerStatus]::Running
$service.WaitForStatus('Running', [timespan]::FromSeconds(1))
Get-Service pf-no-such -ErrorAction SilentlyContinue; $Error[0].Exception.Message
foreach ($command in 'Start-Service', 'Stop-Service', 'Restart-Service') { try { & $command pf-no-such -ErrorAction Stop } catch { "$_" } }
try { Set-Service pf-no-such -StartupType Manual -ErrorAction Stop } catch { "$_" }
$h = @(Get-HotFix | Sort-Object HotFixID); $h.Count; $h[0].HotFixID; $h[0].InstalledOn -is [datetime]; @(Get-HotFix $h[0].HotFixID).Count; Get-HotFix KB1 -ErrorVariable e -ErrorAction SilentlyContinue; "$e"; ($h | Select-Object HotFixID, InstalledOn -First 2 | Out-String).Trim()
