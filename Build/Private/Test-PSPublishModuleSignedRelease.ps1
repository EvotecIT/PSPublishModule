[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

$context = Get-Content -LiteralPath $env:POWERFORGE_CONTEXT -Raw | ConvertFrom-Json
$releaseVersion = [string]$context.ResolvedVersion
if ($releaseVersion -notmatch '^(?<numeric>[0-9]+(?:\.[0-9]+){2,3})(?:-[0-9A-Za-z.-]+)?$') {
    throw "Signed release validation requires a resolved version. Received '$releaseVersion'."
}
$version = [version]$Matches.numeric
$assemblyVersion = [version]::new($version.Major, $version.Minor, $version.Build, [Math]::Max(0, $version.Revision))
$internalAssemblyVersions = @{
    'PowerForge.ConsoleUi' = [version]'1.0.0.0'
    'PowerForge.ConsoleUi.Terminal' = [version]'1.0.0.0'
}
$config = Get-Content -LiteralPath $context.ConfigPath -Raw | ConvertFrom-Json
$thumbprint = $config.Packages.CertificateThumbprint
if ($thumbprint -notmatch '^[0-9a-fA-F]{40}$') {
    throw 'Signed release validation requires the configured code-signing certificate thumbprint.'
}

function Assert-SignedAssembly([string] $Path, [string] $Name, [version] $Version, [string] $Location) {
    $identity = [Reflection.AssemblyName]::GetAssemblyName($Path)
    if ($identity.Name -ne $Name -or $identity.Version -ne $Version) {
        throw "$Location has assembly identity $($identity.FullName). Expected $Name $Version."
    }
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).FileVersion
    if ($fileVersion -ne $Version.ToString() -and !($Version.Revision -eq 0 -and $fileVersion -eq $Version.ToString(3))) {
        throw "$Location has file version $fileVersion. Expected $Version."
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.Thumbprint -ne $thumbprint -or !$signature.TimeStamperCertificate) {
        throw "$Location lacks a valid timestamped signature from the configured certificate ($($signature.Status))."
    }
}

function Assert-SignedArchiveEntry($Entry, [string] $Artifact, [version] $Version) {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($Entry, $tempAssembly, $true)
    $name = [IO.Path]::GetFileNameWithoutExtension($Entry.Name)
    Assert-SignedAssembly $tempAssembly $name $Version "$Artifact/$($Entry.FullName)"
}

function Get-PrimaryAssembly([string] $PackageId) {
    switch ($PackageId) {
        'PowerForge.Build' { return 'PowerForge.Cli' }
        'PowerForge.Web.Build' { return 'PowerForge.Web.Cli' }
        'PowerForge.ModuleLoader' { return 'PowerForge.ModuleLoader.V4' }
    }
    return $PackageId -replace '\.Runtime$', ''
}

function Assert-SignedModule($Archives, [string] $ModuleRoot) {
    $assemblies = @('PSPublishModule', 'PowerForge', 'PowerForge.Abstractions', 'PowerForge.Apple', 'PowerForge.Compiler', 'PowerForge.Compiler.Contracts', 'PowerForge.DotNet',
        'PowerForge.Integrations', 'PowerForge.Modules', 'PowerForge.PowerShell', 'PowerForge.Release', 'PowerForge.Signing', 'PowerForge.Versioning')
    $paths = [ordered]@{}
    foreach ($name in $assemblies + @($internalAssemblyVersions.Keys)) {
        $expected = if ($internalAssemblyVersions.ContainsKey($name)) { $internalAssemblyVersions[$name] } else { $assemblyVersion }
        foreach ($edition in @('Core', 'Default')) {
            $paths["Lib/$edition/$name.dll"] = $expected
        }
    }
    foreach ($edition in @('Core', 'Desktop')) {
        $paths["Loader/$edition/PowerForge.ModuleLoader.V4.dll"] = [version]'4.0.0.0'
    }

    if (!$ModuleRoot -or !$Archives) { throw 'Expected the staged module directory and module ZIPs.' }
    foreach ($relativePath in $paths.Keys) {
        Assert-SignedAssembly (Join-Path $ModuleRoot $relativePath) ([IO.Path]::GetFileNameWithoutExtension($relativePath)) $paths[$relativePath] $relativePath
    }

    foreach ($asset in $Archives) {
        $archive = [IO.Compression.ZipFile]::OpenRead($asset.StagedPath)
        try {
            foreach ($relativePath in $paths.Keys) {
                $entry = $archive.GetEntry("PSPublishModule/$relativePath")
                if (!$entry) { throw "$($asset.StagedPath) is missing $relativePath." }
                Assert-SignedArchiveEntry $entry $asset.StagedPath $paths[$relativePath]
            }
        } finally { $archive.Dispose() }
    }
}

function Assert-SignedPackages($Packages) {
    if (!$Packages) { throw 'Expected staged NuGet packages.' }
    $firstParty = $internalAssemblyVersions.Clone()
    foreach ($asset in $Packages) {
        $firstParty[(Get-PrimaryAssembly $asset.PackageId)] = $assemblyVersion
    }
    # The loader keeps its contract identity whatever package version carries it.
    if ($firstParty.ContainsKey('PowerForge.ModuleLoader.V4')) { $firstParty['PowerForge.ModuleLoader.V4'] = [version]'4.0.0.0' }
    foreach ($asset in $Packages) {
        $archive = [IO.Compression.ZipFile]::OpenRead($asset.StagedPath)
        try {
            $nuspec = @($archive.Entries | Where-Object Name -like '*.nuspec')
            if ($nuspec.Count -ne 1) { throw "$($asset.StagedPath) must contain exactly one nuspec." }
            $reader = [IO.StreamReader]::new($nuspec[0].Open())
            try { [xml]$metadata = $reader.ReadToEnd() } finally { $reader.Dispose() }
            if ($metadata.package.metadata.id -ne $asset.PackageId -or
                $metadata.package.metadata.version -ne $releaseVersion) {
                throw "$($asset.StagedPath) does not declare $($asset.PackageId) $releaseVersion."
            }
            $primary = (Get-PrimaryAssembly $asset.PackageId) + '.dll'
            if (!($archive.Entries | Where-Object Name -eq $primary)) {
                throw "$($asset.StagedPath) is missing $primary."
            }
            foreach ($entry in $archive.Entries) {
                $name = [IO.Path]::GetFileNameWithoutExtension($entry.Name)
                if ($entry.Name -like '*.dll' -and $firstParty.ContainsKey($name)) {
                    Assert-SignedArchiveEntry $entry $asset.StagedPath $firstParty[$name]
                }
            }
        } finally { $archive.Dispose() }
    }
}

$scratch = Join-Path ([IO.Path]::GetTempPath()) ('pspublishmodule-signatures-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($scratch)
$tempAssembly = Join-Path $scratch 'assembly.dll'
try {
    if ($context.ModuleSelected) {
        $archives = @($context.AssetEntries | Where-Object { $_.Category -eq 0 -and $_.StagedPath -like '*.zip' })
        Assert-SignedModule $archives $context.ModuleStagingPath
    }
    if ($context.PackagesSelected) {
        $packages = @($context.AssetEntries | Where-Object { $_.IsFinalPackageOutput -and $_.Path -like '*.nupkg' })
        Assert-SignedPackages $packages
    }
    "Verified staged DLL versions and signatures for $releaseVersion."
} finally {
    [IO.Directory]::Delete($scratch, $true)
}
