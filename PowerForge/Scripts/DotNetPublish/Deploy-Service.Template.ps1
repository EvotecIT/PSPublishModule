#requires -Version 5.1
<#
.SYNOPSIS
    Installs the service from this package, or updates the installed one in the folder it runs from.
.DESCRIPTION
    Run it from the folder of the new package, outside the installation. An update keeps the account, the start mode, the
    command line, the configuration and every file the package doesn't ship. When the new version can't be copied,
    registered or started, the earlier files and registration come back. After an interrupted update, run it again.

    Nothing from the installation runs with the rights of this session, because others may be able to change it. Keep the
    package in a folder that only administrators can change.

    Configuration files that the package makes from an example are copied only when they are missing. A new service whose
    configuration was just made that way isn't started.

    Don't use it for a service that was installed by an MSI.
.PARAMETER InstallPath
    Folder of a new service.
.PARAMETER ServiceName
    Windows service name.
.PARAMETER ConfigPath
    Configuration file of a new service, or of an installed one whose command line names none.
.PARAMETER Account
    Account of a new service, or a change of the account. New services default to LocalSystem.
.PARAMETER Password
    Password of the account. It is asked for when the account needs one.
.PARAMETER ProtectFolder
    Gives the folder of an installed service the permissions of a new one. Permissions set inside it are replaced.
.EXAMPLE
    .\Deploy-Service.ps1 -WhatIf
.OUTPUTS
    An object with ServiceName, InstallPath, ConfigPath, IsNew and CreatedConfigFiles.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallPath,
    [string]$ServiceName = '{{ServiceName}}',
    [string]$ConfigPath,
    [string]$Account,
    [string]$Password,
    [switch]$ProtectFolder
)
$ErrorActionPreference = 'Stop'

{{ServiceFunctions}}

function Get-ConfigOption([string]$CommandLine) {
    # The path in --config or --config-path, without quotes.
    $tokens = @(Get-CommandLineTokens -CommandLine $CommandLine)
    for ($index = 0; $index -lt $tokens.Count; $index++) {
        $token = $tokens[$index]
        if ($token.OptionName -notin '--config', '--config-path') { continue }
        $text = $CommandLine.Substring($token.Index, $token.Length)
        if ($token.HasEquals) { return $text.Substring($text.IndexOf('=') + 1).Trim('"') }
        if ($index + 1 -lt $tokens.Count) { return $CommandLine.Substring($tokens[$index + 1].Index, $tokens[$index + 1].Length).Trim('"') }
    }
}

function Get-InstalledService {
    Get-CimInstance -ClassName Win32_Service -Filter "Name='$($ServiceName.Replace("'", "''"))'"
}

function Test-Inside([string]$Path, [string]$Folder) {
    "$Path\".StartsWith("$Folder\", [StringComparison]::OrdinalIgnoreCase)
}

function Copy-PackageFile([string]$From, [string]$To, [string[]]$Files) {
    foreach ($file in $Files) {
        $target = Join-Path $To $file
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath (Join-Path $From $file) -Destination $target -Force
    }
}

function Assert-ServiceRunning {
    # A configuration that the new version refuses ends the service right after its start.
    Start-Sleep -Seconds 5
    if ((Get-Service -Name $ServiceName).Status -ne 'Running') {
        throw "The service $ServiceName stopped right after its start. The Application event log has the reason."
    }
}

function Resolve-AccountSid([string]$Name) {
    if ($Name -match '^S-1-[\d-]+$') { return $Name }

    # These names are the same in every language of Windows only for the service manager.
    switch ($Name -replace '^NT AUTHORITY\\') {
        { $_ -in '', 'LocalSystem', 'SYSTEM' } { return 'S-1-5-18' }
        'LocalService' { return 'S-1-5-19' }
        'NetworkService' { return 'S-1-5-20' }
    }

    if ($Name -like 'NT SERVICE\*') {
        # Known to Windows only after the service exists, but the identifier follows from the name.
        $sid = [regex]::Match("$(& sc.exe showsid $Name.Substring(11))", 'S-1-5-80(-\d+){5}').Value
        if ($sid) { return $sid }
    }

    try {
        return ([Security.Principal.NTAccount]($Name -replace '^\.\\', "$env:COMPUTERNAME\")).Translate([Security.Principal.SecurityIdentifier]).Value
    } catch {
        throw "The account $Name can't be found, so it can't get its permissions: $($_.Exception.Message)"
    }
}

function New-FolderRule([string]$Sid, [string]$Rights) {
    New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.SecurityIdentifier]$Sid), $Rights, 'ContainerInherit, ObjectInherit', 'None', 'Allow'
}

function Write-Security($Item, $Acl) {
    # Set-Acl would also write the audit entries of a protected folder, which needs a privilege of its own.
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        [IO.FileSystemAclExtensions]::SetAccessControl($Item, $Acl)
    } else {
        $Item.SetAccessControl($Acl)
    }
}

function Set-Permission($Item, $Acl) {
    try {
        Write-Security $Item $Acl
    } catch {
        # Somebody left the administrators out. They can still take it over.
        $null = & takeown.exe /F $Item.FullName /A 2>&1
        Write-Security $Item $Acl
    }

    # A user who created something here before owns it, and an owner can always change the permissions.
    if ((Get-Acl -LiteralPath $Item.FullName).GetOwner([Security.Principal.SecurityIdentifier]) -ne $administrators) {
        $owner = New-Object $Acl.GetType().FullName
        $owner.SetOwner($administrators)
        Write-Security $Item $owner
    }
}

function Reset-Permission([string]$Path) {
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force | Where-Object { $_.FullName -ne $rollbackPath }) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            Write-Warning "$($item.FullName) is a link. Its permissions and its target are left as they are."
            continue
        }

        $acl = if ($item.PSIsContainer) { New-Object Security.AccessControl.DirectorySecurity } else { New-Object Security.AccessControl.FileSecurity }
        $acl.SetAccessRuleProtection($false, $false)
        Set-Permission $item $acl
        if ($item.PSIsContainer) { Reset-Permission $item.FullName }
    }
}

function New-AdministratorAcl {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-FolderRule $administrators 'FullControl'))
    $acl.AddAccessRule((New-FolderRule 'S-1-5-18' 'FullControl'))
    $acl
}

function Test-AdministratorFolder([string]$Path) {
    $acl = Get-Acl -LiteralPath $Path
    $others = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -notin 'S-1-5-18', "$administrators" }
    -not $others -and $acl.GetOwner([Security.Principal.SecurityIdentifier]) -eq $administrators
}

function Protect-InstallFolder([string]$AccountSid, [string[]]$WritableFolders) {
    $null = New-Item -ItemType Directory -Path $InstallPath -Force
    $acl = New-AdministratorAcl
    foreach ($sid in @($AccountSid) + $readerSids | Where-Object { $_ -notin 'S-1-5-18', "$administrators" }) {
        $acl.AddAccessRule((New-FolderRule $sid 'ReadAndExecute'))
    }

    Set-Permission (Get-Item -LiteralPath $InstallPath -Force) $acl
    Reset-Permission $InstallPath
    foreach ($folder in $WritableFolders | Where-Object { $AccountSid -ne 'S-1-5-18' -and (Test-Inside $_ $InstallPath) }) {
        $null = New-Item -ItemType Directory -Path $folder -Force
        $acl = Get-Acl -LiteralPath $folder
        $acl.AddAccessRule((New-FolderRule $AccountSid 'Modify'))
        Set-Permission (Get-Item -LiteralPath $folder -Force) $acl
    }
}

function Get-WritableFolder {
    $folders = @($protection.WritablePaths)
    if ($protection.WritablePathsCommand) {
        # The new version knows which folders its configuration names.
        $arguments = @($protection.WritablePathsCommand)
        if ($ConfigPath) { $arguments += '--config', $ConfigPath }
        $folders += @(& (Join-Path $packagePath $package.ExecutablePath) @arguments)
        if ($LASTEXITCODE -ne 0) { throw "The new version can't read its configuration $ConfigPath." }
    }

    $folders | Where-Object { $_ } | ForEach-Object {
        $folder = [IO.Path]::GetFullPath([IO.Path]::Combine($InstallPath, $_)).TrimEnd('\')
        # A folder beside the program is in the package here, and in the installation later.
        if (Test-Inside $folder $packagePath) { $InstallPath + $folder.Substring($packagePath.Length) } else { $folder }
    } | Sort-Object -Unique
}

function Get-OpenAccess([string]$Path) {
    # What Users, Authenticated Users, Everyone or Interactive can do in the folder.
    $rights = 0
    (Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -in 'S-1-5-32-545', 'S-1-5-11', 'S-1-1-0', 'S-1-5-4' } |
        ForEach-Object { $rights = $rights -bor [int]$_.FileSystemRights }

    # Create, append, delete, change permissions or owner and their generic forms; then read.
    if ($rights -band 0x500D0046) { 'change' } elseif ($rights -band 0x80000001) { 'read' }
}

function Write-OpenFolderWarning([string[]]$Folders) {
    $named = @()
    foreach ($folder in $Folders | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Sort-Object -Unique) {
        $access = Get-OpenAccess $folder
        if (-not $access -or ($named | Where-Object { Test-Inside $folder $_ })) { continue }
        $named += $folder
        $advice = if (Test-Inside $folder $InstallPath) {
            'Use -ProtectFolder to leave it to SYSTEM, administrators and the account of the service.'
        } else {
            'It is outside the installation, so change its permissions yourself.'
        }

        Write-Warning "Ordinary users can $access files in $folder, which the service $ServiceName uses. $advice"
    }
}

# Loading the module under -WhatIf would list its aliases.
& { $WhatIfPreference = $false; Import-Module CimCmdlets }
$administrators = [Security.Principal.SecurityIdentifier]'S-1-5-32-544'
$packagePath = (Split-Path -Parent $PSCommandPath).TrimEnd('\')
$package = Get-Content -LiteralPath (Join-Path $packagePath 'ServicePackage.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$protection = $package.Deployment.ProtectedFolder
if ($ProtectFolder -and -not $protection) {
    throw "-ProtectFolder isn't available: the package doesn't say which folders the service writes to."
}

$service = Get-InstalledService
if ($service) {
    $match = [regex]::Match($service.PathName, '^\s*(?:"(?<exe>[^"]+)"|(?<exe>.+?\.exe))(?<arguments>\s.*)?$', 'IgnoreCase')
    $program = $match.Groups['exe'].Value
    if (-not $program.EndsWith("\$($package.ExecutablePath)", [StringComparison]::OrdinalIgnoreCase)) {
        throw "The service $ServiceName runs '$($service.PathName)', which isn't the $($package.ExecutablePath) of this package."
    }

    $currentPath = $program.Substring(0, $program.Length - $package.ExecutablePath.Length - 1)
    if ($InstallPath -and $InstallPath.TrimEnd('\') -ne $currentPath) {
        throw "The service $ServiceName runs from $currentPath. Leave -InstallPath out to update it there."
    }

    $InstallPath = $currentPath
    $registeredConfig = Get-ConfigOption $match.Groups['arguments'].Value
} else {
    if (-not $InstallPath) { $InstallPath = [Environment]::ExpandEnvironmentVariables($package.Deployment.InstallPath) }
    $registeredConfig = if (-not $ConfigPath) { Get-ConfigOption "$($package.Arguments)" }
}

$InstallPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallPath).TrimEnd('\')
if (Test-Inside $InstallPath $packagePath) {
    throw "$packagePath can't be installed into itself. Run Deploy-Service.ps1 from the package of the new version, outside the installation."
}

$givenConfig = $ConfigPath
if ($registeredConfig) {
    $ConfigPath = [Environment]::ExpandEnvironmentVariables($registeredConfig)
}

if ($ConfigPath) {
    $ConfigPath = [IO.Path]::GetFullPath([IO.Path]::Combine($InstallPath, $ConfigPath))
    if ($service -and $givenConfig -and $registeredConfig -and [IO.Path]::GetFullPath([IO.Path]::Combine($InstallPath, $givenConfig)) -ne $ConfigPath) {
        throw "The service $ServiceName uses the configuration $ConfigPath. Leave -ConfigPath out to keep it."
    }
}

# A configuration is made only when it is missing. An example can be in use as the configuration too, and then it isn't replaced.
$bootstrapFiles = @($package.ConfigBootstrapFiles) + $package.ConfigBootstrapRetainedFiles | Where-Object { $_ }
$configFiles = @(foreach ($file in $bootstrapFiles) {
    $isConfig = $ConfigPath -and (Split-Path -Leaf $file) -eq (Split-Path -Leaf $ConfigPath)
    $target = if ($isConfig) { $ConfigPath } else { Join-Path $InstallPath $file }
    if (-not (Test-Path -LiteralPath $target)) { [pscustomobject]@{ Source = Join-Path $packagePath $file; Target = $target } }
})
$files = @($package.Files | Where-Object { $_ -notin $bootstrapFiles -and (Join-Path $InstallPath $_) -ne $ConfigPath })
$missing = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $packagePath $_) -PathType Leaf) })
if ($missing) {
    throw "The package is incomplete: $($missing -join ', '). Nothing was changed."
}

$blocked = @(@($files) + $bootstrapFiles | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $InstallPath $_) -PathType Container) })
if ($blocked) {
    throw "$InstallPath has a folder where the package has a file: $($blocked -join ', '). Nothing was changed."
}

if (-not $PSCmdlet.ShouldProcess("$ServiceName in $InstallPath", "$(if ($service) { 'Update' } else { 'Install' }) the service with $($files.Count) files from $packagePath")) {
    return
}

$ConfirmPreference = 'None'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Installing the service needs an elevated session.'
}

if ($protection) {
    if (-not $service -and (Test-Path -LiteralPath $InstallPath) -and (Get-ChildItem -LiteralPath $InstallPath -Force | Select-Object -First 1) -and
        -not (@($package.ExecutablePath) + $bootstrapFiles | Where-Object { Test-Path -LiteralPath (Join-Path $InstallPath $_) })) {
        throw "$InstallPath has files of something else, and the installation would take it over. Choose an empty folder."
    }

    if ($service -and $Account -and -not $ProtectFolder -and -not (Get-OpenAccess $InstallPath)) {
        throw "Only chosen accounts can open $InstallPath. Add -ProtectFolder, which gives $Account its permissions."
    }

    if (-not $service -or $ProtectFolder) {
        $accountSid = Resolve-AccountSid $(if ($Account -or -not $service) { $Account } else { $service.StartName })
        $readerSids = @($protection.ReadAccess | Where-Object { $_ } | ForEach-Object { Resolve-AccountSid $_ })
    }
}

$installer = @{ ServiceName = $ServiceName; InstallPath = $InstallPath }
if ($ConfigPath -and ($givenConfig -or -not $service)) { $installer.ConfigPath = $ConfigPath }
if ($Account) {
    if (-not $Password -and -not (Test-PasswordlessAccount $Account) -and (-not $service -or $service.StartName -ne $Account)) {
        # Asked before anything stops.
        $Password = (Get-Credential -UserName $Account -Message "Password of the account for the service $ServiceName").GetNetworkCredential().Password
    }

    $installer.Account = $Account
    if ($Password) { $installer.Password = $Password }
}

$result = [pscustomobject]@{
    ServiceName = $ServiceName; InstallPath = $InstallPath; ConfigPath = $ConfigPath; IsNew = -not $service; CreatedConfigFiles = @($configFiles | ForEach-Object { $_.Target })
}
$installScript = Join-Path $packagePath 'Install-Service.ps1'
$folders = @()
if (-not $service) {
    if ($protection) { Protect-InstallFolder $accountSid }
    Copy-PackageFile $packagePath $InstallPath $files
    foreach ($file in $configFiles) {
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $file.Target) -Force
        Copy-Item -LiteralPath $file.Source -Destination $file.Target
    }

    if ($protection) {
        $folders = @(Get-WritableFolder)
        Protect-InstallFolder $accountSid $folders
    }

    $null = & $installScript @installer -Start:(-not $configFiles)
    if ($configFiles) {
        Write-Warning "Edit $($result.CreatedConfigFiles -join ', '), then run: Start-Service '$ServiceName'"
    } else {
        Assert-ServiceRunning
    }

    if ($protection) { Write-OpenFolderWarning $folders }
    return $result
}

function Remove-Rollback {
    # Renamed first, so that an interruption can't leave a part of it that passes for the earlier version.
    Move-Item -LiteralPath $rollbackPath -Destination $unfinishedPath
    Remove-Item -LiteralPath $unfinishedPath -Recurse -Force
}

function Start-Dependent {
    # In any order, because Windows first starts what a service depends on.
    foreach ($name in $dependents) {
        try {
            Start-Service -Name $name
        } catch {
            Write-Warning "The service $name, which depends on $ServiceName, doesn't start again: $($_.Exception.Message)"
        }
    }
}

function Get-CleanupFolder {
    # Where Install-Service.ps1 moves files that the new version no longer ships.
    if (-not $package.FileCleanup) { return }
    $backupPath = [IO.Path]::GetFullPath([IO.Path]::Combine($InstallPath, $package.FileCleanup.BackupPath))
    if (Test-Path -LiteralPath $backupPath) {
        Get-ChildItem -LiteralPath $backupPath -Directory -Filter "$(Split-Path -Leaf $InstallPath)-*" | ForEach-Object { $_.FullName }
    }
}

# What the update replaces. An interrupted update leaves the folder behind, and it still has the version that worked.
# Only administrators can change it, because it says which program and account the service gets back.
$rollbackPath = Join-Path $InstallPath '.rollback'
$unfinishedPath = "$rollbackPath.unfinished"
$replaced = @($files) + 'ServicePackage.Installed.json'
if (Test-Path -LiteralPath $unfinishedPath) {
    Remove-Item -LiteralPath $unfinishedPath -Recurse -Force
}

$dependents = @((Get-Service -Name $ServiceName).DependentServices | Where-Object { $_ -and $_.Status -ne 'Stopped' } | ForEach-Object { $_.Name })
if (Test-Path -LiteralPath $rollbackPath) {
    if (-not (Test-AdministratorFolder $rollbackPath)) {
        throw "Others than administrators can change $rollbackPath, so it can't be trusted as the earlier version. Check it and delete it. Nothing was changed."
    }
} else {
    Set-Permission (New-Item -ItemType Directory -Path $unfinishedPath) (New-AdministratorAcl)
    if (Get-ChildItem -LiteralPath $unfinishedPath -Force) { throw "Somebody else writes to $unfinishedPath. Nothing was changed." }
    $null = New-Item -ItemType Directory -Path "$unfinishedPath\Files"
    Copy-PackageFile $InstallPath "$unfinishedPath\Files" @($replaced | Where-Object { Test-Path -LiteralPath (Join-Path $InstallPath $_) -PathType Leaf })
    [pscustomobject]@{
        PathName = $service.PathName; StartName = $service.StartName; DisplayName = $service.DisplayName; State = $service.State
        Dependents = $dependents; CleanupFolders = @(Get-CleanupFolder)
    } | ConvertTo-Json | Set-Content -LiteralPath "$unfinishedPath\Service.json" -Encoding UTF8
    Move-Item -LiteralPath $unfinishedPath -Destination $rollbackPath
}

$earlier = Get-Content -LiteralPath "$rollbackPath\Service.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$dependents = @(@($earlier.Dependents) + $dependents | Where-Object { $_ } | Sort-Object -Unique)
$starts = $earlier.State -ne 'Stopped' -and $service.StartMode -ne 'Disabled'
$isProtected = $false
try {
    Stop-Service -Name $ServiceName -Force
    if ($service.ProcessId) {
        # The files stay in use until the process is gone.
        Wait-Process -Id $service.ProcessId -Timeout 60 -ErrorAction SilentlyContinue
    }

    Copy-PackageFile $packagePath $InstallPath $files
    foreach ($file in $configFiles) {
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $file.Target) -Force
        Copy-Item -LiteralPath $file.Source -Destination $file.Target
    }

    if ($protection) { $folders = @(Get-WritableFolder) }
    if ($ProtectFolder) {
        $isProtected = $true
        Protect-InstallFolder $accountSid $folders
    }

    $null = & $installScript @installer -UpgradeMode -PreserveExistingServiceArguments -Step Registration -Start:$starts
    if ($starts) { Assert-ServiceRunning }

    # The description and the recovery actions change only now, because the earlier ones can't be read and put back reliably.
    $null = & $installScript -ServiceName $ServiceName -InstallPath $InstallPath -Step Settings
} catch {
    $reason = $_.Exception.Message
    Write-Warning "The update failed, so the earlier version is put back: $reason"
    Stop-Service -Name $ServiceName -Force -ErrorAction Continue
    @($replaced | Where-Object { -not (Test-Path -LiteralPath "$rollbackPath\Files\$_") } | ForEach-Object { Join-Path $InstallPath $_ }) + $result.CreatedConfigFiles |
        Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Remove-Item -LiteralPath $_ -Force }
    foreach ($folder in @(Get-CleanupFolder | Where-Object { $_ -notin $earlier.CleanupFolders })) {
        Copy-PackageFile $folder $InstallPath @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($folder.Length + 1) })
        Remove-Item -LiteralPath $folder -Recurse -Force
    }

    Copy-PackageFile "$rollbackPath\Files" $InstallPath @(Get-ChildItem -LiteralPath "$rollbackPath\Files" -Recurse -File -Force | ForEach-Object { $_.FullName.Substring("$rollbackPath\Files\".Length) })

    $arguments = @{ PathName = $earlier.PathName }
    if ($earlier.DisplayName) { $arguments.DisplayName = $earlier.DisplayName }
    $needsPassword = $false
    if ((Get-InstalledService).StartName -ne $earlier.StartName) {
        $needsPassword = -not (Test-PasswordlessAccount $earlier.StartName)
        if (-not $needsPassword) {
            $arguments.StartName = $earlier.StartName
            $arguments.StartPassword = ''
        }
    }

    $change = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments $arguments
    if ($change.ReturnValue -ne 0) {
        throw "$reason The files of the earlier version are back, but not the registration of the service $ServiceName (Win32_Service.Change=$($change.ReturnValue)). It is in $rollbackPath\Service.json."
    }

    if ($isProtected) {
        try {
            Protect-InstallFolder (Resolve-AccountSid $earlier.StartName) $folders
        } catch {
            Write-Warning "The permissions of $InstallPath are incomplete. Check that $($earlier.StartName) can open it: $($_.Exception.Message)"
        }
    }

    # The earlier version stays in .rollback until it runs, so that another attempt still knows it.
    $startCommand = "Start-Service '$(@($ServiceName) + $dependents -join "', '")'"
    if ($needsPassword) {
        throw "$reason The earlier version is back, but the service $ServiceName is stopped and still has the account $Account. Set the account $($earlier.StartName) with its password in services.msc$(if ($starts) { ", then run: $startCommand" })."
    }

    if ($starts) {
        try {
            Start-Service -Name $ServiceName
        } catch {
            throw "$reason The earlier version is back, but it doesn't start: $($_.Exception.Message) Check the service in services.msc, then run: $startCommand"
        }

        Start-Dependent
    }

    Remove-Rollback
    throw $reason
}

if ($starts) { Start-Dependent }
Remove-Rollback
if ($protection) {
    Write-OpenFolderWarning (@($InstallPath) + $(if ($ConfigPath) { Split-Path -Parent $ConfigPath }) + $folders)
}

$result
