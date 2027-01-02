#requires -Version 5.1
<#
.SYNOPSIS
    Installs a packaged service or updates its existing registration in place.
.DESCRIPTION
    Validates the new executable before changing registration. Existing service accounts and
    startup modes are retained unless an account change is explicitly requested.
.PARAMETER ServiceName
    Windows service name.
.PARAMETER DisplayName
    Service display name.
.PARAMETER Description
    Service description.
.PARAMETER ConfigPath
    Configuration path for a new registration, or a fallback when preserved arguments have no config option.
.PARAMETER Account
    Explicit account change, or the account for a new service. New services default to LocalSystem.
.PARAMETER Password
    Password for an explicitly selected account.
.PARAMETER BackupPath
    Protected ImagePath backup supplied by the MSI upgrade workflow.
.PARAMETER UpgradeMode
    Enables upgrade behavior and validation.
.PARAMETER PreserveExistingServiceBinPath
    Retains the complete command line from the required protected backup.
.PARAMETER PreserveExistingServiceArguments
    Uses the new executable with the existing arguments and active configuration option.
.PARAMETER Start
    Starts the service after registration succeeds.
.PARAMETER InstallPath
    Folder of the service. Defaults to the folder of this script. Deploy-Service.ps1 runs the script from the package.
.PARAMETER Step
    Registration leaves the description and the recovery actions of an existing service alone, and Settings changes only them.
.PARAMETER CleanupRecordPath
    File that gets the path of the backup folder before the file cleanup moves anything there.
.PARAMETER SkipFileCleanup
    Leaves files that this version no longer ships in place. By default, when ServicePackage.json configures
    FileCleanup, files an earlier version shipped and this one does not are moved to a dated backup folder.
.EXAMPLE
    .\Install-Service.ps1 -UpgradeMode -PreserveExistingServiceArguments -Start
.OUTPUTS
    System.ServiceProcess.ServiceController
#>
[CmdletBinding()]
param(
    [string]$ServiceName = '{{ServiceName}}',
    [string]$DisplayName = '{{DisplayName}}',
    [string]$Description = '{{Description}}',
    [string]$ConfigPath,
    [string]$Account = 'LocalSystem',
    [string]$Password,
    [string]$BackupPath,
    [switch]$UpgradeMode,
    [switch]$PreserveExistingServiceBinPath,
    [switch]$PreserveExistingServiceArguments,
    [switch]$Start,
    [string]$InstallPath,
    [ValidateSet('All', 'Registration', 'Settings')]
    [string]$Step = 'All',
    [string]$CleanupRecordPath,
    [switch]$SkipFileCleanup
)
$ErrorActionPreference = 'Stop'

$binaryRelative = '{{ExecutableRelativePath}}'
$arguments = '{{Arguments}}'
$delayedAutoStart = {{DelayedAutoStart}}
$recoveryConfigured = {{RecoveryConfigured}}
$recoveryEnabled = {{RecoveryEnabled}}
$recoveryResetPeriodSeconds = {{RecoveryResetPeriodSeconds}}
$recoveryRestartDelayMilliseconds = @({{RecoveryRestartDelayMilliseconds}})
$recoveryApplyToNonCrashFailures = {{RecoveryApplyToNonCrashFailures}}
$recoveryFailureMode = '{{RecoveryFailureMode}}'

$scriptRoot = Split-Path -Parent $PSCommandPath
$packageRoot = if ($InstallPath) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallPath).TrimEnd('\') } else { $scriptRoot }
$exePath = Join-Path -Path $packageRoot -ChildPath $binaryRelative

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Service binary not found: $exePath"
}

{{ServiceFunctions}}

function Set-CommandLineOption {
    param(
        [Parameter(Mandatory)]
        [string]$CommandLine,

        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$Value
    )

    $escapedValue = $Value.Replace('"', '\"')
    $tokens = @(Get-CommandLineTokens -CommandLine $CommandLine)
    $found = $false
    for ($index = $tokens.Count - 1; $index -ge 0; $index--) {
        $token = $tokens[$index]
        if ($token.OptionName -ine $Name) { continue }
        $end = $token.Index + $token.Length
        if (-not $token.HasEquals -and $index + 1 -lt $tokens.Count) {
            $end = $tokens[$index + 1].Index + $tokens[$index + 1].Length
        }
        $CommandLine = $CommandLine.Substring(0, $token.Index) + $Name + ' "' + $escapedValue + '"' + $CommandLine.Substring($end)
        $found = $true
    }
    if ($found) { return $CommandLine }

    return ($CommandLine + ' ' + $Name + ' "' + $escapedValue + '"').Trim()
}

function Invoke-ServiceRecoveryCommand {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [string]$Operation
    )

    $output = & sc.exe @Arguments 2>&1
    if ($LASTEXITCODE -eq 0) {
        return $true
    }

    $message = "Failed to $Operation for service '$ServiceName' (sc.exe exit $LASTEXITCODE). $($output -join ' ')"
    switch ($recoveryFailureMode) {
        'Fail' { throw $message }
        'Warn' { Write-Warning $message }
        'Skip' { }
        default { Write-Warning $message }
    }
    return $false
}

function Test-ServicePackagePathMatch {
    param(
        [Parameter(Mandatory)]
        [string]$RelativePath,

        [string[]]$Patterns
    )

    # A pattern without a folder separator matches names directly in the service folder.
    # A pattern that matches a folder also matches everything inside it.
    $segments = $RelativePath.Split('\')
    foreach ($pattern in @($Patterns)) {
        if ([string]::IsNullOrWhiteSpace($pattern)) { continue }
        $normalized = $pattern.Trim().Replace('/', '\').Trim('\')
        $depth = $normalized.Split('\').Count
        if ($segments.Count -lt $depth) { continue }
        if ((($segments[0..($depth - 1)]) -join '\') -like $normalized) { return $true }
    }
    return $false
}

function Get-ServicePackageFiles {
    param([Parameter(Mandatory)][string]$Directory)

    # Junctions and symbolic links are never followed, so cleanup cannot leave the service folder.
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { continue }
        if ($item.PSIsContainer) { Get-ServicePackageFiles -Directory $item.FullName } else { $item.FullName }
    }
}

function Test-ServicePackageReparsePath {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$RelativePath
    )

    # True when the file or any folder between it and the service folder is a junction or symbolic link.
    $path = $Root
    foreach ($segment in $RelativePath.Split('\')) {
        $path = Join-Path -Path $path -ChildPath $segment
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($null -eq $item) { return $false }
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { return $true }
    }
    return $false
}

function Write-ServicePackageInstalledFiles {
    param(
        [Parameter(Mandatory)][string]$Path,
        [string[]]$Files
    )

    $installed = @($Files | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
    $state = [ordered]@{ InstalledUtc = [DateTime]::UtcNow.ToString('o'); Files = @($installed) }
    [System.IO.File]::WriteAllText($Path, ($state | ConvertTo-Json -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-ServicePackageFileCleanup {
    param(
        [Parameter(Mandatory)][string]$Root,

        [string]$MetadataPath = (Join-Path -Path $Root -ChildPath 'ServicePackage.json'),

        [string]$ActiveConfig,

        [string]$RecordPath,

        # Records the installed files without moving anything. Files earlier versions shipped stay recorded,
        # so a later install can still retire them.
        [switch]$RecordOnly
    )

    $root = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
    if (-not (Test-Path -LiteralPath $metadataPath -PathType Leaf)) { return }
    $metadata = Get-Content -LiteralPath $metadataPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $cleanup = $metadata.FileCleanup
    if ($null -eq $cleanup -or -not $cleanup.Enabled -or $null -eq $metadata.Files) { return }

    $comparer = [System.StringComparer]::OrdinalIgnoreCase
    $current = New-Object 'System.Collections.Generic.HashSet[string]' -ArgumentList $comparer
    foreach ($file in @($metadata.Files)) { [void]$current.Add(([string]$file).Replace('/', '\').Trim('\')) }
    $rootPrefix = $root + '\'
    # These belong to the administrator, also when a later version no longer ships or makes them, so they are never recorded.
    $configurations = @($metadata.ConfigBootstrapFiles) + $metadata.ConfigBootstrapRetainedFiles
    if ($ActiveConfig) {
        $activePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($root, [Environment]::ExpandEnvironmentVariables($ActiveConfig)))
        if ($activePath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { $configurations += $activePath.Substring($rootPrefix.Length) }
    }
    $shipped = @($current | Where-Object { $_ -notin $configurations })

    $statePath = Join-Path -Path $root -ChildPath 'ServicePackage.Installed.json'
    $previous = @()
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        try {
            $previous = @((Get-Content -LiteralPath $statePath -Raw -Encoding UTF8 | ConvertFrom-Json).Files)
        } catch {
            Write-Warning "The record of previously installed files could not be read ($statePath): $($_.Exception.Message)"
        }
    }
    $protected = @($cleanup.ProtectedPaths) + @('ServicePackage.Installed.json')
    $legacy = @($cleanup.LegacyFiles | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })

    $candidates = New-Object 'System.Collections.Generic.List[string]'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' -ArgumentList $comparer
    foreach ($file in $configurations | Where-Object { $_ }) { [void]$seen.Add($file) }
    foreach ($entry in $previous) {
        $relative = ([string]$entry).Replace('/', '\').Trim('\')
        if ([string]::IsNullOrWhiteSpace($relative)) { continue }
        $fullPath = [System.IO.Path]::GetFullPath((Join-Path -Path $root -ChildPath $relative))
        if (-not $fullPath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        if (Test-ServicePackageReparsePath -Root $root -RelativePath $fullPath.Substring($rootPrefix.Length)) { continue }
        if ((Test-Path -LiteralPath $fullPath -PathType Leaf) -and $seen.Add($fullPath.Substring($rootPrefix.Length))) {
            $candidates.Add($fullPath.Substring($rootPrefix.Length))
        }
    }
    if ($legacy.Count -gt 0) {
        foreach ($fullPath in @(Get-ServicePackageFiles -Directory $root)) {
            $relative = $fullPath.Substring($rootPrefix.Length)
            if ((Test-ServicePackagePathMatch -RelativePath $relative -Patterns $legacy) -and $seen.Add($relative)) {
                $candidates.Add($relative)
            }
        }
    }

    if ($RecordOnly) {
        Write-ServicePackageInstalledFiles -Path $statePath -Files (@($shipped) + @($candidates))
        return
    }

    $retired = @($candidates | Where-Object {
        -not $current.Contains($_) -and -not (Test-ServicePackagePathMatch -RelativePath $_ -Patterns $protected)
    })
    $failed = New-Object 'System.Collections.Generic.List[string]'
    if ($retired.Count -gt 0) {
        $backupRoot = if ([string]::IsNullOrWhiteSpace($cleanup.BackupPath)) { '..\Backup' } else { [string]$cleanup.BackupPath }
        if (-not [System.IO.Path]::IsPathRooted($backupRoot)) { $backupRoot = Join-Path -Path $root -ChildPath $backupRoot }
        $backupRoot = [System.IO.Path]::GetFullPath($backupRoot).TrimEnd('\')
        if ($backupRoot.Equals($root, [System.StringComparison]::OrdinalIgnoreCase) -or
            $backupRoot.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Warning "The file cleanup backup folder is inside the service folder ($backupRoot); old files were left in place."
            Write-ServicePackageInstalledFiles -Path $statePath -Files (@($shipped) + @($candidates))
            return
        }
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $destinationRoot = Join-Path -Path $backupRoot -ChildPath ('{0}-{1}' -f (Split-Path -Leaf $root), $stamp)
        $suffix = 1
        while (Test-Path -LiteralPath $destinationRoot) {
            $destinationRoot = Join-Path -Path $backupRoot -ChildPath ('{0}-{1}-{2}' -f (Split-Path -Leaf $root), $stamp, $suffix)
            $suffix++
        }

        if ($RecordPath) { [System.IO.File]::WriteAllText($RecordPath, $destinationRoot) }
        $moved = 0
        foreach ($relative in $retired) {
            $source = Join-Path -Path $root -ChildPath $relative
            $destination = Join-Path -Path $destinationRoot -ChildPath $relative
            try {
                $destinationDirectory = Split-Path -Parent $destination
                if (-not (Test-Path -LiteralPath $destinationDirectory)) {
                    New-Item -ItemType Directory -Path $destinationDirectory -Force -ErrorAction Stop | Out-Null
                }
                Move-Item -LiteralPath $source -Destination $destination -ErrorAction Stop
                $moved++
                $directory = Split-Path -Parent $source
                while ($directory.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase) -and
                    @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) {
                    Remove-Item -LiteralPath $directory -Force -ErrorAction Stop
                    $directory = Split-Path -Parent $directory
                }
            } catch {
                $failed.Add($relative)
                Write-Warning "Could not move '$relative' to $destinationRoot`: $($_.Exception.Message)"
            }
        }
        if ($moved -gt 0) {
            Write-Host "Moved $moved file(s) that this version no longer ships to $destinationRoot"
        }
    }

    # Files that could not be moved stay recognised, so the next install tries again.
    Write-ServicePackageInstalledFiles -Path $statePath -Files (@($shipped) + @($failed))
}

function Set-ServiceRecovery {
    if (-not $recoveryConfigured) { return }
    $recoveryActions = if ($recoveryEnabled) {
        ($recoveryRestartDelayMilliseconds | ForEach-Object { "restart/$_" }) -join '/'
    } else {
        # Windows PowerShell 5.1 drops empty native arguments. The quoted payload
        # preserves the required empty value for `sc.exe failure ... actions= ""`.
        '""'
    }
    $recoveryActionsConfigured = Invoke-ServiceRecoveryCommand `
        -Arguments @('failure', $ServiceName, 'reset=', [string]$recoveryResetPeriodSeconds, 'actions=', $recoveryActions) `
        -Operation $(if ($recoveryEnabled) { 'configure recovery actions' } else { 'clear recovery actions' })
    if ($recoveryActionsConfigured) {
        [void](Invoke-ServiceRecoveryCommand `
            -Arguments @('failureflag', $ServiceName, $(if ($recoveryEnabled -and $recoveryApplyToNonCrashFailures) { '1' } else { '0' })) `
            -Operation 'configure the recovery failure flag')
    }
}

if ($Step -eq 'Settings') {
    Set-ServiceRecovery
    Set-Service -Name $ServiceName -Description $Description
    return
}

$binaryPathName = '"' + $exePath + '"'
if (-not [string]::IsNullOrWhiteSpace($arguments)) {
    $binaryPathName += ' ' + $arguments
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$service = $null
if ($existing) {
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($ServiceName.Replace("'", "''"))'"
    if ($null -eq $service) {
        throw "Unable to resolve existing service '$ServiceName' for an in-place update."
    }
}
if ($PreserveExistingServiceArguments -and $PreserveExistingServiceBinPath) {
    throw 'Preserve either the existing arguments or the entire command line, not both.'
}
if ($UpgradeMode -and ($PreserveExistingServiceArguments -or $PreserveExistingServiceBinPath) -and -not $service) {
    throw 'The existing service registration is missing; its account cannot be preserved safely.'
}
if ($PreserveExistingServiceArguments -and $service) {
    $previousCommand = $service.PathName
    if ($UpgradeMode -and -not [string]::IsNullOrWhiteSpace($BackupPath)) {
        $previousCommand = (Get-Content -LiteralPath $BackupPath -Raw -ErrorAction Stop).Trim()
    }
    $match = [regex]::Match($previousCommand, '^\s*(?:"[^"\r\n]+\.exe"|[^"\r\n]+?\.exe)(?<arguments>\s.*)?$', 'IgnoreCase')
    if (-not $match.Success) {
        throw 'The existing service executable and arguments could not be resolved safely.'
    }
    $binaryPathName = '"' + $exePath + '"' + $match.Groups['arguments'].Value
}
if ($UpgradeMode -and $PreserveExistingServiceBinPath) {
    if ([string]::IsNullOrWhiteSpace($BackupPath) -or -not (Test-Path -LiteralPath $BackupPath -PathType Leaf)) {
        throw 'The existing service command line backup is required for this upgrade.'
    }

    $preservedBinaryPathName = (Get-Content -LiteralPath $BackupPath -Raw).Trim()
    if ([string]::IsNullOrWhiteSpace($preservedBinaryPathName)) {
        throw 'The existing service command line backup is empty.'
    }

    $binaryPathName = $preservedBinaryPathName
}

if (-not ($UpgradeMode -and $PreserveExistingServiceBinPath)) {
    $hasPreservedConfig = $PreserveExistingServiceArguments -and
        @(Get-CommandLineTokens -CommandLine $binaryPathName | Where-Object { $_.OptionName -match '(?i)^--config(?:-path)?$' }).Count -gt 0
    if (-not [string]::IsNullOrWhiteSpace($ConfigPath) -and -not $hasPreservedConfig) {
        $resolvedConfigPath = $ConfigPath
        if (-not [System.IO.Path]::IsPathRooted($resolvedConfigPath)) {
            $resolvedConfigPath = Join-Path -Path $packageRoot -ChildPath $resolvedConfigPath
        }

        $binaryPathName = Set-CommandLineOption -CommandLine $binaryPathName -Name '--config' -Value $resolvedConfigPath
    }

    if (-not [string]::IsNullOrWhiteSpace($ServiceName)) {
        $binaryPathName = Set-CommandLineOption -CommandLine $binaryPathName -Name '--service-name' -Value $ServiceName
    }
}

$newServiceParams = @{
    Name           = $ServiceName
    BinaryPathName = $binaryPathName
    DisplayName    = $DisplayName
    Description    = $Description
    StartupType    = 'Automatic'
}

$credential = $null
$servicePassword = $Password
if ($Account -eq 'NT AUTHORITY\SYSTEM') { $Account = 'LocalSystem' }
if ($Account -eq 'LocalService') { $Account = 'NT AUTHORITY\LocalService' }
if ($Account -eq 'NetworkService') { $Account = 'NT AUTHORITY\NetworkService' }
$passwordlessAccount = Test-PasswordlessAccount -Name $Account
$changeAccount = $PSBoundParameters.ContainsKey('Account') -and
    ($null -eq $service -or $Account -ne $service.StartName -or $PSBoundParameters.ContainsKey('Password'))
$needsCredential = ($null -eq $service -or $changeAccount) -and
    -not [string]::IsNullOrWhiteSpace($Account) -and -not $passwordlessAccount
if ($needsCredential) {
    if ([string]::IsNullOrWhiteSpace($Password)) {
        $credential = Get-Credential -UserName $Account -Message 'Enter password for service account'
        $servicePassword = $credential.GetNetworkCredential().Password
    } else {
        $securePassword = ConvertTo-SecureString -String $Password -AsPlainText -Force
        $credential = [pscredential]::new($Account, $securePassword)
    }
    $newServiceParams.Credential = $credential
}

if ($existing) {
    if ($existing.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force -ErrorAction Stop
        $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    $changeArguments = @{
        PathName    = $binaryPathName
        DisplayName = $DisplayName
    }
    if ($changeAccount) {
        $changeArguments.StartName = $Account
    }
    if ($changeAccount -and -not [string]::IsNullOrWhiteSpace($servicePassword)) {
        $changeArguments.StartPassword = $servicePassword
    }
    if ($changeAccount -and $passwordlessAccount) { $changeArguments.StartPassword = '' }

    $changeResult = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments $changeArguments
    if ($null -eq $changeResult -or $changeResult.ReturnValue -ne 0) {
        $returnValue = if ($null -eq $changeResult) { 'unknown' } else { $changeResult.ReturnValue }
        throw "Failed to update existing service '$ServiceName' (Win32_Service.Change=$returnValue)."
    }

    if ($Step -eq 'All') { Set-Service -Name $ServiceName -DisplayName $DisplayName -Description $Description }
} else {
    if ($passwordlessAccount -and $Account -notin @('LocalSystem', 'NT AUTHORITY\SYSTEM')) {
        $createArguments = @{
            Name=$ServiceName; DisplayName=$DisplayName; PathName=$binaryPathName
            ServiceType=[byte]16; ErrorControl=[byte]1; StartMode='Automatic'
            DesktopInteract=$false; StartName=$Account; StartPassword=''
        }
        $createResult = Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments $createArguments
        if ($null -eq $createResult -or $createResult.ReturnValue -ne 0) {
            throw "Failed to create passwordless service '$ServiceName' (Win32_Service.Create=$($createResult.ReturnValue))."
        }
        Set-Service -Name $ServiceName -Description $Description
    } else {
        New-Service @newServiceParams | Out-Null
    }
    if ($delayedAutoStart) {
        $output = & sc.exe config $ServiceName start= delayed-auto 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Warning "The service '$ServiceName' starts without a delay (sc.exe exit $LASTEXITCODE). $($output -join ' ')" }
    }
}

if ($Step -eq 'All') { Set-ServiceRecovery }

# The service is stopped or not yet started, so no shipped file is in use. Cleanup is housekeeping:
# a failure is reported and never stops the service from starting.
try {
    Invoke-ServicePackageFileCleanup -Root $packageRoot -MetadataPath (Join-Path -Path $scriptRoot -ChildPath 'ServicePackage.json') `
        -ActiveConfig (Get-ConfigOption $binaryPathName) -RecordPath $CleanupRecordPath -RecordOnly:$SkipFileCleanup
} catch {
    Write-Warning "File cleanup did not finish: $($_.Exception.Message)"
}

if ($Start) {
    if ($service -and $service.StartMode -eq 'Disabled') {
        Write-Verbose 'The existing disabled startup mode is retained; the service remains stopped.'
    } else {
        Start-Service -Name $ServiceName
    }
}

Get-Service -Name $ServiceName
