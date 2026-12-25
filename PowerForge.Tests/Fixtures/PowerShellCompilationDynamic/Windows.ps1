# Registry values and keys, below a key of this run
$root = "HKCU:\Software\PowerForgeTest-$([guid]::NewGuid().ToString('N'))"
$null = New-Item $root
try {
    Test-Path $root; Test-Path "$root\nope"; Test-Path $root -PathType Leaf
    (New-ItemProperty $root -Name A -Value 5 -PropertyType DWord).A
    Set-ItemProperty $root B 'text'; Set-ItemProperty $root D 7; Set-ItemProperty $root E ([string[]]('x', 'y')); Set-ItemProperty $root F 99999999999 -Type QWord
    $values = Get-ItemProperty $root
    "$($values.A.GetType().Name) $($values.B) $($values.D) $($values.E.GetType().Name) $($values.E) $($values.F)"
    ($values.PSObject.Properties | ForEach-Object Name) -join ','
    Get-ItemPropertyValue $root A
    foreach ($action in { Get-ItemProperty $root -Name nope -ErrorAction Stop }, { Get-ItemProperty "$root\nope" -ErrorAction Stop }, { New-ItemProperty $root A -Value 2 -ErrorAction Stop }, { New-Item $root -ErrorAction Stop }) {
        try { & $action } catch { "$_".Replace($root.Substring(6), '') }
    }
    $null = New-ItemProperty $root A -Value 2 -Force; (Get-ItemProperty $root).A
    Rename-ItemProperty $root B C; Remove-ItemProperty $root A
    $key = Get-Item $root; Set-ItemProperty $root L ([long]99999999999); $key.GetValueKind('L'); Set-ItemProperty $root D ([long]5); $key.GetValueKind('D'); Set-ItemProperty $root D 'zz'; $key.GetValueKind('D'); Set-ItemProperty $root H 2.5; $key.GetValue('H')
    (Get-Item $root).Property -join ','
    Set-ItemProperty $root P 1; Set-ItemProperty $root Q 2; Rename-ItemProperty $root P Q; "$((Get-ItemProperty $root).P)|$((Get-ItemProperty $root).Q)"
    Set-ItemProperty $root '(default)' 'd'; Rename-ItemProperty $root '(default)' Kept; (Get-ItemProperty $root).Kept; Rename-ItemProperty $root Kept '(default)'; (Get-ItemProperty $root).'(default)'
    $null = New-Item "$root\k1\k2" -Force; $null = New-Item $root -Name k3
    Get-ChildItem $root | ForEach-Object { "$($_.PSChildName) $($_.SubKeyCount) $($_.ValueCount)" }
    (Get-ChildItem $root -Recurse).Count
    Set-ItemProperty "$root\k3" V 1; Get-ChildItem $root | Get-ItemProperty | ForEach-Object { "$($_.PSChildName) $($_.V)" }
    try { Remove-Item "$root\k1" -Recurse -WhatIf:$false } catch { "$_" }
    Test-Path "$root\k1"
}
finally { Remove-Item $root -Recurse -Force }
Test-Path $root

# COM objects
$files = New-Object -ComObject Scripting.FileSystemObject
$files.GetFolder($env:windir).Name -eq (Split-Path $env:windir -Leaf)
$null -eq $files.Nope
$table = New-Object -ComObject Scripting.Dictionary
$table.Add('a', 1); $table.Item('b') = 5
"$($table.Count) $($table.Item('a')) $($table.Item('b'))"
foreach ($key in $table) { "k$key" }
try { $files.Nope() } catch { "$_" }
try { $null = New-Object -ComObject No.Such.Thing } catch { $_.Exception.Message.Contains('80040154') }

# Functions of Windows, called through C#
Add-Type -Namespace Win -Name Kernel -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint GetCurrentProcessId();'
[Win.Kernel]::GetCurrentProcessId() -eq $PID
foreach ($case in { Get-Service -Name $null }, { Get-Service -InputObject $null }, { Get-Service -DisplayName $null }) { try { & $case } catch { "$_" } }
