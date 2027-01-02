#requires -Version 5.1
<#
.SYNOPSIS
    Installs the service from this package, or updates the installed one in the folder it runs from.
.DESCRIPTION
    Run it from the folder of the new package, outside the installation. An update keeps the account, the start mode, the
    command line, the configuration and every file the package doesn't ship. When the new version can't be copied,
    registered or started, the earlier files and registration come back. After an interrupted update, run it again: it
    first undoes what was done.

    Nothing is installed into a folder that ordinary users can change. Keep the package in such a closed folder too.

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
    Gives the folder of an installed service the permissions of a new one, before anything is written there. Permissions
    set inside it are replaced.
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

function Copy-MissingConfig {
    foreach ($file in $configFiles) {
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $file.Target) -Force
        Copy-Item -LiteralPath $file.Source -Destination $file.Target
    }
}

function Remove-MadeConfig {
    $result.CreatedConfigFiles | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Remove-Item -LiteralPath $_ -Force }
}

function Find-Link([string]$Path) {
    # The first link on the way from a path up to the installation folder, which counts too. Permissions set on a link don't
    # reach its target, and files written below it land there.
    while (Test-Inside $Path $InstallPath) {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
        if ($item -and $item.LinkType -in 'Junction', 'SymbolicLink') { return $Path }
        $Path = Split-Path -Parent $Path
    }
}

function Assert-NoLink {
    $links = @(@($replaced | ForEach-Object { Join-Path $InstallPath $_ }) + $result.CreatedConfigFiles | ForEach-Object { Find-Link $_ } | Sort-Object -Unique)
    if ($links) { throw "The package has files where the installation has a link: $($links -join ', '). Replace it with a folder or file." }
}

function Find-ServiceProcess {
    $id = (Get-InstalledService).ProcessId
    if ($id) { $script:processId = $id }
}

function Stop-ServiceProcess {
    Find-ServiceProcess
    Stop-Service -Name $ServiceName -Force
    if ($processId) {
        # The files stay in use until the process is gone.
        Wait-Process -Id $processId -Timeout 60 -ErrorAction SilentlyContinue
        if (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
            throw "The service $ServiceName is stopped, but its process $processId still runs and uses the files. End it, then run Deploy-Service.ps1 again."
        }

        $script:processId = 0
    }
}

function Assert-ServiceRunning {
    Find-ServiceProcess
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
        if ($link = Find-Link $folder) {
            Write-Warning "The service writes to $folder, and $link is a link. Give the account of the service access to its target yourself."
            continue
        }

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
$bootstrapFiles = @($package.ConfigBootstrapFiles) + $package.ConfigBootstrapRetainedFiles | Where-Object { $_ } | Select-Object -Unique
$configSource = @($bootstrapFiles | Where-Object { $ConfigPath -and [IO.Path]::GetFullPath((Join-Path $InstallPath $_)) -eq $ConfigPath })
if (-not $configSource) {
    # A configuration in another folder is made from the file with its name, unless several have it.
    $configSource = @($bootstrapFiles | Where-Object { $ConfigPath -and (Split-Path -Leaf $_) -eq (Split-Path -Leaf $ConfigPath) })
}

$configFiles = @(foreach ($file in $bootstrapFiles) {
    $target = if ($configSource.Count -eq 1 -and $file -eq $configSource[0]) { $ConfigPath } else { Join-Path $InstallPath $file }
    if (-not (Test-Path -LiteralPath $target)) { [pscustomobject]@{ Source = Join-Path $packagePath $file; Target = $target } }
})
$files = @($package.Files | Where-Object { $_ -notin $bootstrapFiles -and (Join-Path $InstallPath $_) -ne $ConfigPath })
$missing = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $packagePath $_) -PathType Leaf) })
if ($missing) {
    throw "The package is incomplete: $($missing -join ', '). Nothing was changed."
}

$replaced = @($files) + 'ServicePackage.Installed.json'
$blocked = @(@($files) + $bootstrapFiles | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $InstallPath $_) -PathType Container) })
if ($blocked) {
    throw "$InstallPath has a folder where the package has a file: $($blocked -join ', '). Nothing was changed."
}

$processId = 0
$result = [pscustomobject]@{
    ServiceName = $ServiceName; InstallPath = $InstallPath; ConfigPath = $ConfigPath; IsNew = -not $service; CreatedConfigFiles = @($configFiles | ForEach-Object { $_.Target })
}

if (-not $PSCmdlet.ShouldProcess("$ServiceName in $InstallPath", "$(if ($service) { 'Update' } else { 'Install' }) the service with $($files.Count) files from $packagePath")) {
    return
}

$ConfirmPreference = 'None'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Installing the service needs an elevated session.'
}

Assert-NoLink
if (-not $ProtectFolder -and ($service -or -not $protection)) {
    # Who can change the folder could redirect what is written there with the rights of this session.
    $existing = $InstallPath
    while (-not (Test-Path -LiteralPath $existing)) { $existing = Split-Path -Parent $existing }
    $open = @(@($existing) + @($files | ForEach-Object { Split-Path -Parent (Join-Path $InstallPath $_) }) | Sort-Object -Unique |
        Where-Object { (Test-Path -LiteralPath $_) -and (Get-OpenAccess $_) -eq 'change' })
    if ($open) {
        $advice = if ($protection) {
            'Add -ProtectFolder, which leaves the installation to SYSTEM, administrators and the account of the service.'
        } else {
            "Leave it to SYSTEM and administrators first, and give the account of the service only the access it needs: icacls.exe '$InstallPath' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F'"
        }

        throw "Ordinary users can change files in $($open -join ', '), so nothing is installed there. $advice"
    }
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
    if (-not $Password -and -not (Test-PasswordlessAccount $Account) -and (-not $service -or $service.StartName -ne $Account -or (Test-Path -LiteralPath (Join-Path $InstallPath '.rollback\Update')))) {
        # Asked before anything stops. Undoing an interrupted update can bring back another account.
        $Password = (Get-Credential -UserName $Account -Message "Password of the account for the service $ServiceName").GetNetworkCredential().Password
    }

    $installer.Account = $Account
    if ($Password) { $installer.Password = $Password }
}

$installScript = Join-Path $packagePath 'Install-Service.ps1'
$folders = @()
if (-not $service) {
    $registered = $false
    try {
        if ($protection) { Protect-InstallFolder $accountSid }
        Assert-NoLink
        Copy-PackageFile $packagePath $InstallPath $files
        Copy-MissingConfig
        if ($protection) {
            $folders = @(Get-WritableFolder)
            Protect-InstallFolder $accountSid $folders
        }

        $null = & $installScript @installer -Start:(-not $configFiles)
        $registered = $true
    } finally {
        # Another attempt would take an example that nobody edited for the configuration, and start the service.
        if (-not $registered) { Remove-MadeConfig }
    }

    if ($configFiles) {
        Write-Warning "Edit $($result.CreatedConfigFiles -join ', '), then run: Start-Service '$ServiceName'"
    } else {
        Assert-ServiceRunning
    }

    if ($protection) { Write-OpenFolderWarning $folders }
    return $result
}

function New-UnfinishedFolder([string]$Path) {
    # It gets its real name when it is complete, so an interruption can't leave a part that passes for all of it.
    if (Test-Path -LiteralPath "$Path.unfinished") { Remove-Item -LiteralPath "$Path.unfinished" -Recurse -Force }
    New-Item -ItemType Directory -Path "$Path.unfinished"
}

function Remove-FinishedFolder([string]$Path) {
    Move-Item -LiteralPath $Path -Destination "$Path.unfinished"
    Remove-Item -LiteralPath "$Path.unfinished" -Recurse -Force
}

function Save-EarlierVersion {
    $null = New-UnfinishedFolder $updatePath
    $null = New-Item -ItemType Directory -Path "$updatePath.unfinished\Files"
    $existing = @($replaced | Where-Object { Test-Path -LiteralPath (Join-Path $InstallPath $_) -PathType Leaf })
    Copy-PackageFile $InstallPath "$updatePath.unfinished\Files" $existing
    [IO.File]::WriteAllLines("$updatePath.unfinished\Files.txt", [string[]]$existing)
    [IO.File]::WriteAllLines("$updatePath.unfinished\Added.txt", [string[]]@($replaced | Where-Object { $_ -notin $existing }))
    Move-Item -LiteralPath "$updatePath.unfinished" -Destination $updatePath
}

function Get-StoredFile {
    # A retired file is listed before it is moved here, so after an interruption it can still be in its place.
    [IO.File]::ReadAllLines("$updatePath\Files.txt") | Where-Object { Test-Path -LiteralPath (Join-Path "$updatePath\Files" $_) -PathType Leaf }
}

function Undo-Update {
    # Puts back the files and the registration. Returns whether the earlier account still needs its password.
    [IO.File]::ReadAllLines("$updatePath\Added.txt") | ForEach-Object { Join-Path $InstallPath $_ } |
        Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Remove-Item -LiteralPath $_ -Force }
    Copy-PackageFile "$updatePath\Files" $InstallPath @(Get-StoredFile)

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
        throw "The files of the earlier version are back, but not the registration of the service $ServiceName (Win32_Service.Change=$($change.ReturnValue)). It is in $rollbackPath\Service.json."
    }

    Remove-FinishedFolder $updatePath
    $needsPassword
}

function Complete-Update {
    # The retired files go to the backup folder only when nothing can need them back, and not where others could redirect them with a link.
    $retired = @(Get-StoredFile | Where-Object { $_ -notin $replaced })
    if ($retired) {
        try {
            $backupPath = Get-BackupFolder $InstallPath $package.FileCleanup.BackupPath
            $existing = $backupPath
            while (-not (Test-Path -LiteralPath $existing)) { $existing = Split-Path -Parent $existing }
            if ((Get-OpenAccess $existing) -eq 'change') { throw "Others can change $existing." }

            Copy-PackageFile "$updatePath\Files" $backupPath $retired
            Write-Host "Moved $($retired.Count) file(s) that this version no longer ships to $backupPath"
        } catch {
            $keptPath = "$rollbackPath-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
            Move-Item -LiteralPath $rollbackPath -Destination $keptPath
            Write-Warning "The service is updated, but the files that this version no longer ships could not be moved to the backup folder. They are in $keptPath\Update\Files: $($_.Exception.Message)"
            return
        }
    }

    Remove-FinishedFolder $rollbackPath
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

# .rollback has the registration and state before the update, and in Update the replaced and retired files, until they are
# back or the new version runs. An interrupted update leaves it behind. Only administrators can change it, because it says which
# program and account the service gets back.
$rollbackPath = Join-Path $InstallPath '.rollback'
$updatePath = "$rollbackPath\Update"
if ((Test-Path -LiteralPath $rollbackPath) -and -not (Test-AdministratorFolder $rollbackPath)) {
    throw "Others than administrators can change $rollbackPath, so it can't be trusted as the earlier version. Check it and delete it. Nothing was changed."
}

if (Test-Path -LiteralPath $updatePath) {
    Write-Warning "An earlier update of the service $ServiceName wasn't finished. Its files are put back first. If this run stops before that, solve the problem it names and run it again."
}

# A configuration that the new version refuses is found before anything stops, unless it is made only now.
$isConfigMade = $ConfigPath -in $result.CreatedConfigFiles
if ($protection -and -not $isConfigMade) { $folders = @(Get-WritableFolder) }
$dependents = @((Get-Service -Name $ServiceName).DependentServices | Where-Object { $_ -and $_.Status -ne 'Stopped' } | ForEach-Object { $_.Name })
if (-not (Test-Path -LiteralPath $rollbackPath)) {
    Set-Permission (New-UnfinishedFolder $rollbackPath) (New-AdministratorAcl)
    [pscustomobject]@{
        PathName = $service.PathName; StartName = $service.StartName; DisplayName = $service.DisplayName; State = $service.State; Dependents = $dependents
    } | ConvertTo-Json | Set-Content -LiteralPath "$rollbackPath.unfinished\Service.json" -Encoding UTF8
    Move-Item -LiteralPath "$rollbackPath.unfinished" -Destination $rollbackPath
}

$earlier = Get-Content -LiteralPath "$rollbackPath\Service.json" -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $Account -and $service.StartName -ne $earlier.StartName -and -not (Test-PasswordlessAccount $earlier.StartName)) {
    throw "An earlier update left the service $ServiceName with the account $($service.StartName) instead of $($earlier.StartName). Set $($earlier.StartName) with its password in services.msc, or choose the account with -Account, then run Deploy-Service.ps1 again. Nothing was changed."
}

# Undoing an interrupted update brings the earlier account back, so that one needs the permissions.
if ($ProtectFolder -and -not $Account) { $accountSid = Resolve-AccountSid $earlier.StartName }

$dependents = @(@($earlier.Dependents) + $dependents | Where-Object { $_ } | Sort-Object -Unique)
$starts = $earlier.State -ne 'Stopped' -and $service.StartMode -ne 'Disabled'
$isProtected = $false
try {
    Stop-ServiceProcess
    if ($ProtectFolder) {
        $isProtected = $true
        Protect-InstallFolder $accountSid $folders
        Assert-NoLink
    }

    if (Test-Path -LiteralPath $updatePath) { $null = Undo-Update }
    Save-EarlierVersion
    Copy-PackageFile $packagePath $InstallPath $files
    Copy-MissingConfig
    if ($protection -and $isConfigMade) {
        $folders = @(Get-WritableFolder)
        if ($ProtectFolder) { Protect-InstallFolder $accountSid $folders }
    }

    $null = & $installScript @installer -UpgradeMode -PreserveExistingServiceArguments -Step Registration -RetiredPath "$updatePath\Files" -Start:$starts
    if ($starts) { Assert-ServiceRunning }

    # The description and the recovery actions change only now, because the earlier ones can't be read and put back reliably.
    $null = & $installScript -ServiceName $ServiceName -InstallPath $InstallPath -Step Settings
} catch {
    $reason = $_.Exception.Message
    Write-Warning "The update failed, so the earlier version is put back: $reason"
    $needsPassword = $false
    if (Test-Path -LiteralPath $updatePath) {
        Stop-ServiceProcess
        $needsPassword = Undo-Update
    }

    Remove-MadeConfig
    if ($isProtected) {
        try {
            Protect-InstallFolder (Resolve-AccountSid $earlier.StartName) $folders
        } catch {
            Write-Warning "The permissions of $InstallPath are incomplete. Check that $($earlier.StartName) can open it: $($_.Exception.Message)"
        }
    }

    # .rollback stays until the earlier version runs, so that another attempt still knows its state.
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

    Remove-FinishedFolder $rollbackPath
    throw $reason
}

if ($starts) { Start-Dependent }
Complete-Update
if ($protection) {
    Write-OpenFolderWarning (@($InstallPath) + $(if ($ConfigPath) { Split-Path -Parent $ConfigPath }) + $folders)
}

$result
