param($Signature, [string]$Path, [string]$ExpectedSigner, [string]$Server, [string]$FallbackUrl = $env:POWERFORGE_TIMESTAMP_FALLBACK)

# Only timestamp an already valid signature by the requested signer. No key operation here.
if ($Signature.Status -ne 'Valid' -or !$Server -or $Signature.TimeStamperCertificate) { return $Signature }
if (!$ExpectedSigner -or $Signature.SignerCertificate.Thumbprint -ne $ExpectedSigner) {
    throw "Cannot timestamp an unexpected signer on '$Path'."
}
$root = [Environment]::GetFolderPath('ProgramFilesX86')
$tool = Get-ChildItem -Path "$root\Windows Kits\10\bin\*\x64\signtool.exe" -File -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if (!$tool) { throw "Signature on '$Path' has no timestamp. Install Windows SDK SignTool for timestamp recovery." }
$servers = @($Server)
if ($FallbackUrl) {
    $fallback = [uri]$FallbackUrl
    if ($fallback.Scheme -ne 'https' -or !$fallback.Host -or $fallback.UserInfo) { throw 'Expected an HTTPS timestamp fallback URL.' }
    $servers += $fallback.AbsoluteUri
}
foreach ($url in $servers) {
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $tool.FullName timestamp /tr $url /td SHA256 $Path 2>&1 | Out-Null
    } finally { $ErrorActionPreference = $previous }
    $current = Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
    if ($current.Status -ne 'Valid' -or $current.SignerCertificate.Thumbprint -ne $ExpectedSigner) {
        throw "Signature validation failed during timestamp recovery for '$Path'."
    }
    if ($current.TimeStamperCertificate) { return $current }
}
throw "Missing timestamp after timestamp-only recovery for '$Path'."
