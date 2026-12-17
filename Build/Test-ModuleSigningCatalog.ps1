param([Parameter(Mandatory)][string]$Catalog, [Parameter(Mandatory)][string]$Scratch, [string]$VendorDll)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Scratch ([Guid]::NewGuid().ToString('N'))
$module = Join-Path $root 'O365Config\Package\Unpacked\Modules\O365Config'
$target = Join-Path $module 'Files\Modules\MicrosoftTeams\7.8.0\_manifest\spdx_2.2\manifest.cat'
$inventory = Join-Path $root 'files.txt'
$worker = Join-Path $PSScriptRoot '..\PowerForge\Scripts\Signing\Sign-Module.ps1'
try {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($Catalog, $target)
    $hash = (Get-FileHash -LiteralPath $target).Hash
    $state = Get-AuthenticodeSignature -LiteralPath $target
    if ($state.Status -notin 'UnknownError','NotTrusted','Valid') { throw $state.StatusMessage }
    $files = @($target)
    if ($VendorDll) {
        $binary = Join-Path $module 'Files\Modules\MicrosoftTeams\7.8.0\bin\Microsoft.IdentityModel.JsonWebTokens.dll'
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($binary))
        [IO.File]::Copy($VendorDll, $binary)
        $binaryHash = (Get-FileHash -LiteralPath $binary).Hash
        if ((Get-AuthenticodeSignature -LiteralPath $binary).Status -ne 'Valid') { throw 'Expected a trusted DLL' }
        $files += $binary
    }
    [IO.File]::WriteAllLines($inventory, [string[]]$files)
    function Get-Item {
        [CmdletBinding()]param([string]$LiteralPath)
        [pscustomobject]@{ Thumbprint = 'B' * 40; Subject = 'CN=Fixture'; NotBefore = [datetime]::Now.AddDays(-1)
            NotAfter = [datetime]::Now.AddDays(1); HasPrivateKey = $true; Extensions = @() }
    }
    function Set-AuthenticodeSignature { throw 'Unexpected write to a vendor catalog' }
    $output = & $worker -RootPath $module -PackageFileListPath $inventory -Thumbprint ('B' * 40) -OverwriteSigned '1'
    $summary = $output | Where-Object { $_ -like 'PFSIGN::SUMMARY::*' }
    if (!$summary) { throw ($output -join [Environment]::NewLine) }
    $result = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($summary.Substring('PFSIGN::SUMMARY::'.Length))) | ConvertFrom-Json
    if ($VendorDll -and ($binary -notin $result.verifiedFilePaths -or
        (Get-FileHash -LiteralPath $binary).Hash -ne $binaryHash)) { throw 'Vendor binary changed or was not verified' }
    if ($result.attempted -or $result.failed -or $result.totalMatched -ne $files.Count -or
        ($state.Status -ne 'Valid' -and ($target -in $result.verifiedFilePaths -or
        $target -notin $result.preservedDependencyPaths)) -or
        (Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw ($result | ConvertTo-Json -Depth 5) }
    "PowerShell $($PSVersionTable.PSVersion) preserved $hash with status $($state.Status), trusted signatures $($result.verifiedFilePaths.Count)"
} finally {
    if ([IO.Directory]::Exists($root)) { Remove-Item -LiteralPath $root -Recurse -ErrorAction Stop }
}
