param(
    [Parameter(Mandatory)][ValidateSet('Prepare', 'Reserve', 'Submit')][string] $Action,
    [Parameter(Mandatory)][string] $ToolPath,
    [Parameter(Mandatory)][string] $ProfilePath,
    [Parameter(Mandatory)][string] $ReleaseTag,
    [string] $DeliveryReleaseId,
    [Parameter(Mandatory)][string] $OutputPath,
    [ValidateSet('winget', 'store', 'all')][string] $Channel = 'all',
    [string] $ManifestName = 'release-manifest.json',
    [string] $ChecksumsName = 'SHA256SUMS.txt'
)

$ErrorActionPreference = 'Stop'
$profileFullPath = (Resolve-Path -LiteralPath $ProfilePath).Path
$profile = Get-Content -LiteralPath $profileFullPath -Raw | ConvertFrom-Json
$identity = "$env:GITHUB_REPOSITORY`n$ProfilePath`n$ReleaseTag"
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity))).ToLowerInvariant()
$artifactPrefix = "catalog-update-$($digest.Substring(0, 24))-"
$receiptPath = Join-Path $OutputPath 'catalog-update.json'
. "$PSScriptRoot/catalog-update-receipt.ps1"
function Invoke-Catalog([string[]] $Arguments) {
    & dotnet $ToolPath release catalog @Arguments --config $profileFullPath --out $OutputPath
    if ($LASTEXITCODE -ne 0) { throw "Catalog command failed: $($Arguments[0]). Inspect the retained receipt and workflow log." }
}

if ($Action -eq 'Prepare') {
    if ($ReleaseTag -notmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$') { throw 'Use a release tag containing letters, numbers, dots, underscores and hyphens.' }
    foreach ($name in @($ManifestName, $ChecksumsName)) {
        if ($name -notmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$') { throw 'Release metadata names must be safe basenames.' }
    }
    if ([string]::IsNullOrWhiteSpace($DeliveryReleaseId)) { $DeliveryReleaseId = '' }
    if ($Channel -ne 'winget' -and !$DeliveryReleaseId) { throw 'Store preparation requires a delivery release ID.' }
    $previous = Get-TrustedCatalogArtifact $artifactPrefix
    $restoreRoot = "$OutputPath-restored"
    if (Test-Path -LiteralPath $restoreRoot) { throw 'Catalog restore scratch directory already exists.' }
    if ($previous) {
        & gh run download $previous.workflow_run.id --repo $env:GITHUB_REPOSITORY --name $previous.name --dir $restoreRoot
        if ($LASTEXITCODE -ne 0) { throw 'Cannot restore the previous catalog receipt.' }
    }
    try {
        $assetRoot = "$OutputPath-assets"
        if (Test-Path -LiteralPath $assetRoot) { throw 'Catalog asset scratch directory already exists.' }
        New-Item -ItemType Directory -Path $assetRoot | Out-Null
        try {
            & gh release download $ReleaseTag --repo $env:GITHUB_REPOSITORY --dir $assetRoot --pattern '*.msi' --pattern $ManifestName --pattern $ChecksumsName
            if ($LASTEXITCODE -ne 0) { throw 'Cannot download the published signed release assets.' }
            $prepare = @('prepare', '--manifest', (Join-Path $assetRoot $ManifestName), '--checksums', (Join-Path $assetRoot $ChecksumsName),
                '--asset-root', $assetRoot, '--channel', $Channel)
            if ($DeliveryReleaseId) { $prepare += @('--delivery-release', $DeliveryReleaseId) }
            if ($previous) { $prepare += @('--resume-from', $restoreRoot) }
            Invoke-Catalog -Arguments $prepare
            if ($previous -and (Test-Path -LiteralPath (Join-Path $restoreRoot 'workflow-history.json'))) {
                Copy-Item -LiteralPath (Join-Path $restoreRoot 'workflow-history.json') -Destination $OutputPath
            }
            Confirm-CatalogHistory $OutputPath
        } finally {
            # This sibling was created empty above and holds only downloads from this invocation.
            Remove-Item -LiteralPath $assetRoot -Recurse
        }
    } finally { if (Test-Path -LiteralPath $restoreRoot) { Remove-Item -LiteralPath $restoreRoot -Recurse } }
    # Preparation is complete: retain its receipt even if remote preflight rejects authentication.
    "artifact-prefix=$artifactPrefix" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Append -Encoding utf8
    $preflight = @('submit', '--channel', $Channel)
    if ($env:CATALOG_EXECUTE -eq 'true' -or $env:CATALOG_VERIFY_AUTHENTICATION -eq 'true') { $preflight += '--require-authentication' }
    Invoke-Catalog -Arguments $preflight
} elseif ($Action -eq 'Reserve') {
    # Catch submissions made outside this workflow before persisting a reservation.
    if ($Channel -ne 'store') {
        $receipt = Get-Content -LiteralPath (Join-Path $OutputPath 'catalog-update.json') -Raw | ConvertFrom-Json
        if ($receipt.Winget.State -eq 'Prepared') {
            $id = $receipt.PackageIdentifier
            $version = $receipt.PackageVersion
            # PowerForge validated the identity during preparation. Keep each component
            # one URI segment even for identifiers such as Microsoft.VCRedist.2015+.x64.
            if ($id -isnot [string] -or !$id.Contains('.') -or $version -isnot [string]) {
                throw 'Invalid WinGet package identity for duplicate check.'
            }
            $segments = @($id.Substring(0, 1).ToLowerInvariant()) + $id.Split('.') + @($version)
            $path = ($segments | ForEach-Object {
                if ([string]::IsNullOrWhiteSpace($_) -or $_ -match '[\p{Cc}"/\\]' -or $_ -in '.', '..') {
                    throw 'Unsafe WinGet path segment.'
                }
                [uri]::EscapeDataString($_)
            }) -join '/'
            $api = 'https://api.github.com'
            $null = Invoke-RestMethod "$api/repos/microsoft/winget-pkgs/contents/manifests/$path" -SkipHttpErrorCheck -StatusCodeVariable code -TimeoutSec 30
            if ($code -eq 200) { throw "WinGet already contains $id $version." }
            if ($code -ne 404) { throw 'Cannot verify WinGet catalog state.' }
            $query = [uri]::EscapeDataString("repo:microsoft/winget-pkgs is:pr is:open in:title ""$id"" ""$version""")
            $result = Invoke-RestMethod "$api/search/issues?q=$query" -TimeoutSec 30
            if ($result.incomplete_results -ne $false -or $null -eq $result.total_count) { throw 'Incomplete WinGet PR search.' }
            if ($result.total_count -gt 0) { throw "Possible open WinGet PR for $id $version. Check Microsoft before submitting." }
        }
    }
    $reservationKey = [Guid]::NewGuid().ToString('N')
    Invoke-Catalog -Arguments @('reserve', '--channel', $Channel, '--reservation-key', $reservationKey)
    "reservation-key=$reservationKey" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Append -Encoding utf8
} else {
    if ([string]::IsNullOrWhiteSpace($env:CATALOG_RESERVATION_KEY)) { throw 'Missing archived catalog reservation.' }
    Invoke-Catalog -Arguments @('submit', '--channel', $Channel, '--execute', '--reservation-key', $env:CATALOG_RESERVATION_KEY)
}
