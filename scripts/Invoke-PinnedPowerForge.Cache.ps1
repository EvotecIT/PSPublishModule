# The signing operator supplies the trusted digest separately from the cache.
# Never execute from the cache or accept a digest stored beside a binary.
function Get-PinnedCliFingerprint {
    param([string] $Commit, [string] $Sdk, [string] $DotNet)
    if ($Commit -notmatch '^(?:[a-f0-9]{40}|[a-f0-9]{64})$' -or $Sdk -notmatch '^10\.\d+\.\d+([-+][\w.-]+)?$') {
        throw 'The pinned CLI cache requires a verified source commit and .NET 10 SDK.'
    }
    $hostHash = (Get-FileHash -LiteralPath $DotNet -Algorithm SHA256).Hash
    return "1|$Commit|Release|net10.0|$Sdk|$hostHash|$([Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier)"
}

function Save-PinnedCliArchive {
    param([string] $Output, [string] $Directory, [string] $Fingerprint)
    $archive = Join-Path $Directory ("staging-" + [guid]::NewGuid().ToString('N') + '.zip')
    $stamp = Join-Path $Output '.powerforge-build'
    try {
        if (-not [IO.File]::Exists((Join-Path $Output 'PowerForge.Cli.dll'))) { throw 'Missing CLI assembly.' }
        foreach ($entry in Get-ChildItem -LiteralPath $Output -Recurse -Force) {
            if ($entry.LinkType -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Cannot cache linked CLI output.'
            }
        }
        [IO.File]::WriteAllText($stamp, $Fingerprint)
        [IO.Compression.ZipFile]::CreateFromDirectory($Output, $archive, [IO.Compression.CompressionLevel]::Fastest, $false)
        [IO.File]::SetUnixFileMode($archive, [IO.UnixFileMode]384)
        $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        [IO.File]::Move($archive, (Join-Path $Directory "$digest.zip"), $true)
        return $digest
    } finally {
        [IO.File]::Delete($archive)
        [IO.File]::Delete($stamp)
    }
}

function Restore-PinnedCliArchive {
    param([string] $Output, [string] $Directory, [string] $Fingerprint, [string] $Digest)
    if ($Digest -notmatch '\A[0-9a-f]{64}\z') { throw 'Expected an independently pinned CLI cache SHA-256.' }
    $archive = Join-Path $Directory ($Digest.ToUpperInvariant() + '.zip')
    Assert-UnlinkedPath -Path $archive -Name 'Pinned CLI archive'
    Assert-PrivateUnixPath -Path $archive -Directory $false -Description 'Pinned CLI archive'
    if ([IO.Directory]::GetFileSystemEntries($Output).Length) { throw 'CLI extraction requires an empty private directory.' }
    $copy = Join-Path (Split-Path -Parent $Output) 'verified-cli.zip'
    [IO.File]::Copy($archive, $copy)
    try {
        if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ine $Digest) {
            throw 'Pinned CLI cache digest mismatch. Rebuild from the verified source.'
        }
        [IO.Compression.ZipFile]::ExtractToDirectory($copy, $Output)
        $stamp = Join-Path $Output '.powerforge-build'
        if ([IO.File]::ReadAllText($stamp) -cne $Fingerprint) {
            throw 'Pinned CLI cache source or toolchain mismatch. Rebuild from the verified source.'
        }
        [IO.File]::Delete($stamp)
    } finally {
        [IO.File]::Delete($copy)
    }
}

function Get-PinnedCliCache {
    param([string] $Mode)
    if (-not $Mode) { return }
    if (-not $IsMacOS -or ($Mode -ne 'prime' -and $Mode -notmatch '\A[0-9a-f]{64}\z')) {
        throw 'On the signing Mac set POWERFORGE_PINNED_CLI_CACHE to prime or a trusted SHA-256.'
    }
    $root = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.powerforge-pinned-cli'
    Assert-UnlinkedPath -Path $root -Name 'Pinned CLI cache' -AllowMissingLeaf
    if ($Mode -eq 'prime') { [IO.Directory]::CreateDirectory($root, [IO.UnixFileMode]448) | Out-Null }
    Assert-PrivateUnixPath -Path $root -Directory $true -Description 'Pinned CLI cache'
    $sdkFile = Join-Path $temporaryRoot 'sdk-version.txt'
    $code = Invoke-RedactedProcess -FilePath $dotnet -WorkingDirectory $buildToolRoot -Arguments @('--version') `
        -NuGetPackagesPath $nugetPackages -CaptureStandardOutputPath $sdkFile
    if ($code -ne 0) { throw 'Unable to identify the pinned CLI SDK.' }
    $fingerprint = Get-PinnedCliFingerprint -Commit $toolHead -Sdk ([IO.File]::ReadAllText($sdkFile).Trim()) -DotNet $dotnet
    return @{ Directory = $root; Output = $cliOutput; Fingerprint = $fingerprint }
}
