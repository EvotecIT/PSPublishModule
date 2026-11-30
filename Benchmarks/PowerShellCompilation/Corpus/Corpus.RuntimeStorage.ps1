# A framework-dependent apphost can load .NET from a different filesystem than
# its executable. Inspect host resolution before accepting Linux timing samples.
function Assert-CorpusRuntimeMount {
    param([string] $Path, [string] $FileSystem)

    if ([string]::IsNullOrWhiteSpace($FileSystem)) {
        throw "Cannot establish runtime filesystem for '$Path'; timing budgets cannot be evaluated."
    }
    if ($FileSystem.Trim() -in @('9p', 'drvfs')) {
        throw "Runtime '$Path' is on $FileSystem; move .NET to a native Linux filesystem before evaluating timing budgets."
    }
}

function Get-CorpusRuntimeStorage {
    param([string] $ArtifactPath, [string] $WorkingDirectory)

    $tracePath = Join-Path $WorkingDirectory ('host-trace-' + [guid]::NewGuid().ToString('N') + '.txt')
    try {
        $probe = Invoke-OwnedProcess -FileName $ArtifactPath -Arguments @() -WorkingDirectory $WorkingDirectory -Environment @{
            DOTNET_HOST_TRACE = '1'
            DOTNET_HOST_TRACEFILE = $tracePath
            COREHOST_TRACE = '1'
            COREHOST_TRACEFILE = $tracePath
            DOTNET_HOST_TRACE_VERBOSITY = '4'
            COREHOST_TRACE_VERBOSITY = '4'
        } -TimeoutSeconds 120
        if ($probe.ExitCode -ne 0) { throw 'Runtime storage probe failed to execute the artifact.' }
        $trace = [IO.File]::ReadAllText($tracePath)
        $pattern = if ($IsLinux) { '(?m)/[^\r\n''"=]*?/(?:libhostfxr|libhostpolicy|libcoreclr|libclrjit)\.so' }
            elseif ($IsWindows) { '(?im)[a-z]:[\\/][^\r\n''"=]*?[\\/](?:hostfxr|hostpolicy|coreclr|clrjit)\.dll' }
            elseif ($IsMacOS) { '(?m)/[^\r\n''"=]*?/(?:libhostfxr|libhostpolicy|libcoreclr|libclrjit)\.dylib' }
            else { throw 'Runtime storage inspection supports Windows, Linux, and macOS.' }
        $paths = @([regex]::Matches($trace, $pattern) |
            ForEach-Object { $_.Value.Trim() } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Sort-Object -Unique)
        $coreClr = @($paths | Where-Object { [IO.Path]::GetFileName($_) -in @('libcoreclr.so', 'coreclr.dll', 'libcoreclr.dylib') })
        if (-not $coreClr.Count) {
            throw 'Host trace did not resolve CoreCLR; timing budgets cannot be evaluated.'
        }
        $mounts = @($paths | ForEach-Object {
            $fileSystem = Get-CorpusRuntimeFileSystem -Path $_ -WorkingDirectory $WorkingDirectory
            [ordered]@{ path = $_; fileSystem = $fileSystem; sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() }
        })
        return [ordered]@{ checked = $true; libraries = $mounts; coreClrVersion = [IO.Path]::GetFileName((Split-Path -Parent $coreClr[0])) }
    } finally {
        if (Test-Path -LiteralPath $tracePath) { Remove-Item -LiteralPath $tracePath -ErrorAction Stop }
    }
}

function Get-CorpusRuntimeFileSystem {
    param([string] $Path, [string] $WorkingDirectory)

    if ($IsLinux) {
        $mount = Invoke-OwnedProcess -FileName 'findmnt' -Arguments @('-n', '-o', 'FSTYPE', '--target', $Path) -WorkingDirectory $WorkingDirectory -TimeoutSeconds 30
        if ($mount.ExitCode -ne 0) { throw "findmnt failed for runtime '$Path'." }
        $fileSystem = $mount.StandardOutput.Trim()
        Assert-CorpusRuntimeMount -Path $Path -FileSystem $fileSystem
        return $fileSystem
    }
    if ($IsWindows) {
        $volumes = @(Get-Volume -FilePath $Path -ErrorAction Stop)
        if ($volumes.Count -ne 1 -or [string]::IsNullOrWhiteSpace($volumes[0].FileSystem)) {
            throw "Cannot establish runtime volume for '$Path'."
        }
        return [string] $volumes[0].FileSystem
    }
    if ($IsMacOS) {
        $disk = Invoke-OwnedProcess -FileName '/bin/df' -Arguments @('-P', $Path) -WorkingDirectory $WorkingDirectory -TimeoutSeconds 30
        if ($disk.ExitCode -ne 0) { throw "df failed for runtime '$Path'." }
        $fields = (($disk.StandardOutput.Trim() -split "`r?`n")[-1] -split '\s+', 6)
        if ($fields.Count -ne 6) { throw "Cannot establish runtime mount for '$Path'." }
        $drives = @([System.IO.DriveInfo]::GetDrives() | Where-Object Name -ceq $fields[5])
        if ($drives.Count -ne 1 -or $drives[0].DriveType -ne [System.IO.DriveType]::Fixed) {
            throw "Cannot establish fixed local runtime storage for '$Path'."
        }
        $fileSystem = $drives[0].DriveFormat
        Assert-CorpusRuntimeMount -Path $Path -FileSystem $fileSystem
        return $fileSystem
    }
    throw 'Runtime storage inspection supports Windows, Linux, and macOS.'
}

function Assert-CorpusRuntimeStorageUnchanged {
    param([object] $Storage, [string] $ArtifactPath, [string] $WorkingDirectory)

    $after = Get-CorpusRuntimeStorage -ArtifactPath $ArtifactPath -WorkingDirectory $WorkingDirectory
    if (($Storage | ConvertTo-Json -Depth 10 -Compress) -cne ($after | ConvertTo-Json -Depth 10 -Compress)) {
        throw 'The artifact runtime changed during timing; samples cannot be accepted.'
    }
}
