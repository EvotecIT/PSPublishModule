param(
  [string]$RootPath,
  [string]$PackageFileListPath,
  [string]$IncludeB64,
  [string]$ExcludeB64,
  [string]$Thumbprint,
  [string]$PfxPath,
  [string]$PfxBase64,
  [string]$PfxPassword,
  [string]$OverwriteSigned,
  [string]$AllowedThumbprintsB64,
  [string]$Parallelism,
  [string]$PreflightOnly,
  [string]$DependencyPolicy,
  [string]$AllowEmpty,
  [string]$SelectionKind,
  [string]$DependencyRootsPath,
  [string]$VerifiedInventory,
  [string]$InventoryDigest
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# Child-only transport: consume before any provider operation and do not pass secrets
# to descendant tools. The reserved positional PFX arguments are no longer used.
$PfxPath = [Environment]::GetEnvironmentVariable('POWERFORGE_SIGNING_PFX_PATH', 'Process')
$PfxBase64 = [Environment]::GetEnvironmentVariable('POWERFORGE_SIGNING_PFX_BASE64', 'Process')
$PfxPassword = [Environment]::GetEnvironmentVariable('POWERFORGE_SIGNING_PFX_PASSWORD', 'Process')
foreach ($name in @('POWERFORGE_SIGNING_PFX_PATH', 'POWERFORGE_SIGNING_PFX_BASE64', 'POWERFORGE_SIGNING_PFX_PASSWORD')) {
  if (-not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($name, 'Process'))) {
    [Environment]::SetEnvironmentVariable($name, $null, 'Process')
  }
}
function EmitSigningProgress([int]$completed, [int]$total, [string]$detail) {
  $b64 = [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($detail))
  # Write directly so progress never becomes a signature or retry return value.
  [Console]::Out.WriteLine(('PFSIGN::PROGRESS::{0}:{1}:{2}' -f $completed, $total, $b64))
  [Console]::Out.Flush()
}
function DecodeLines([string]$b64) {
  if ([string]::IsNullOrWhiteSpace($b64)) { return @() }
  $text = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($b64))
  return $text -split "`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim() }
}
function Test-CodeSigningCertificate([object]$certificate) {
  if ($null -eq $certificate -or -not $certificate.HasPrivateKey) { return $false }
  $hasEnhancedKeyUsageRestriction = $false
  foreach ($extension in @($certificate.Extensions)) {
    if ($null -eq $extension -or $null -eq $extension.PSObject.Properties['EnhancedKeyUsages']) { continue }
    $usages = @($extension.EnhancedKeyUsages)
    if ($usages.Count -eq 0) { continue }
    $hasEnhancedKeyUsageRestriction = $true
    foreach ($usage in $usages) {
      if ([string]$usage.Value -eq '1.3.6.1.5.5.7.3.3') { return $true }
    }
  }

  return -not $hasEnhancedKeyUsageRestriction
}

# Metadata checks do not acquire a private key or test-sign while selecting a signer.
function Get-SigningCertificateRejection([object]$certificate) {
  if ($null -eq $certificate) { return 'not found' }
  if (-not $certificate.HasPrivateKey) { return 'no private key' }
  $now = [DateTime]::UtcNow
  if ($now -lt $certificate.NotBefore.ToUniversalTime()) { return 'not yet valid' }
  if ($now -ge $certificate.NotAfter.ToUniversalTime()) { return 'expired' }
  if (-not (Test-CodeSigningCertificate -certificate $certificate)) { return 'code signing is not permitted by EKU' }
  return $null
}
function Get-CodeSigningCertificateByThumbprint([string]$thumbprint) {
  foreach ($location in @('CurrentUser', 'LocalMachine')) {
    $storeRoot = "Cert:\$location\My"
    $candidate = $null
    if ([System.IO.Path]::DirectorySeparatorChar -eq '\') {
      $candidate = Get-Item -LiteralPath ("{0}\{1}" -f $storeRoot, $thumbprint) -ErrorAction SilentlyContinue
    } else {
      # PowerShell's Cert: drive only exists on Windows. Match the engine's .NET store lookup elsewhere.
      $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', $location)
      try {
        $store.Open('ReadOnly, OpenExistingOnly')
        foreach ($entry in $store.Certificates) {
          if ($null -eq $candidate -and $entry.Thumbprint -eq $thumbprint) {
            $candidate = $entry
          } else {
            $entry.Dispose()
          }
        }
      } catch [System.Security.Cryptography.CryptographicException], [System.PlatformNotSupportedException], [System.UnauthorizedAccessException] {
        if ($candidate) { $candidate.Dispose() }
        EmitSigningProgress 0 0 ("Signing certificate {0} in {1}: certificate store unavailable" -f $thumbprint, $storeRoot)
        continue
      } finally {
        $store.Dispose()
      }
    }
    $reason = Get-SigningCertificateRejection -certificate $candidate
    if (-not $reason) { return $candidate }
    EmitSigningProgress 0 0 ("Signing certificate {0} in {1}: {2}" -f $thumbprint, $storeRoot, $reason)
    if ($candidate -is [System.Security.Cryptography.X509Certificates.X509Certificate2]) { $candidate.Dispose() }
  }
  return $null
}
# OpenAuthenticode returns validated CMS objects (Certificate), not Windows
# Signature/Status objects. Only its explicit NoSignature error means unsigned.
function Get-OpenSigningState([string]$filePath) {
  try {
    $signatures = @(Get-OpenAuthenticodeSignature -LiteralPath $filePath -ErrorAction Stop)
    if ($signatures.Count -eq 0 -or $null -eq $signatures[0].Certificate) {
      throw 'OpenAuthenticode did not return a signer certificate.'
    }
    return [pscustomobject]@{ Status = 'Valid'; SignerCertificate = $signatures[0].Certificate }
  } catch {
    if (($_.FullyQualifiedErrorId -split ',')[0] -eq 'NoSignature') {
      return [pscustomobject]@{ Status = 'NotSigned'; SignerCertificate = $null }
    }
    throw
  }
}
function Get-WindowsSigningPath([string]$filePath) {
  # Authenticode can need the native prefix even when ordinary file reads work.
  if ([System.IO.Path]::DirectorySeparatorChar -ne '\' -or $filePath.Length -lt 260 -or $filePath.StartsWith('\\?\')) {
    return $filePath
  }
  if ($filePath.StartsWith('\\')) { return '\\?\UNC\' + $filePath.Substring(2) }
  return '\\?\' + $filePath
}

function Clear-SigningCloudPlacementAttributes([string]$filePath) {
  if ([System.IO.Path]::DirectorySeparatorChar -ne '\') { return }

  # Cloud providers can propagate FILE_ATTRIBUTE_PINNED or FILE_ATTRIBUTE_UNPINNED
  # into a local staging copy. Authenticode cannot update such a file even when
  # its content is fully hydrated, so remove only those placement hints.
  $cloudPlacementMask = 0x00180000
  $attributes = [int][System.IO.File]::GetAttributes($filePath)
  $normalizedAttributes = $attributes -band (-bnot $cloudPlacementMask)
  if ($normalizedAttributes -ne $attributes) {
    [System.IO.File]::SetAttributes(
      $filePath,
      [System.IO.FileAttributes]$normalizedAttributes)
  }
}
function Test-ExcludedPackagePath([string]$relativePath, [string[]]$exclusions) {
  if ([string]::IsNullOrWhiteSpace($relativePath) -or -not $exclusions -or $exclusions.Count -eq 0) {
    return $false
  }
  $normalizedPath = $relativePath.Replace('\', '/').Trim('/')
  $segments = @($normalizedPath -split '/' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
  foreach ($entry in $exclusions) {
    if ([string]::IsNullOrWhiteSpace($entry)) { continue }
    $normalizedExclusion = $entry.Trim().Trim('"').Replace('\', '/').Trim('/')
    if ([string]::IsNullOrWhiteSpace($normalizedExclusion)) { continue }

    if ($normalizedExclusion.Contains('/')) {
      $wrappedPath = '/' + $normalizedPath + '/'
      $wrappedExclusion = '/' + $normalizedExclusion + '/'
      if ($wrappedPath.IndexOf($wrappedExclusion, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        return $true
      }
      continue
    }

    foreach ($segment in $segments) {
      if ($segment.Equals($normalizedExclusion, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
      }
    }
  }

  return $false
}
function Get-SigningPrecheckDisposition([string]$status, [bool]$overwrite) {
  if ($status -eq 'Valid') {
    if ($overwrite) { return 'Target' }
    return 'Accept'
  }
  if ($status -eq 'NotSigned') { return 'Target' }
  return 'Fail'
}

function EmitError([string]$msg) {
  $b64 = [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(([string]$msg)))
  Write-Output ('PFSIGN::ERROR::' + $b64)
}

function EmitSummary(
  [int]$totalMatched,
  [int]$totalAfterExclude,
  [int]$alreadyByThis,
  [int]$alreadyOther,
  [int]$attempted,
  [int]$notAttempted,
  [int]$signedNew,
  [int]$resigned,
  [int]$failed,
  [int]$precheckFailure,
  [int]$unknownError,
  [int]$signingException,
  [string]$certThumbprint,
  [object[]]$failedFiles,
  [object[]]$failedFilePaths,
  [object[]]$verifiedFilePaths,
  [object[]]$preservedThirdPartySignatures,
  [string[]]$preservedDependencyPaths = @()
) {
  $summary = [ordered]@{
    totalMatched            = $totalMatched
    totalAfterExclude       = $totalAfterExclude
    alreadySignedByThisCert = $alreadyByThis
    alreadySignedOther      = $alreadyOther
    attempted               = $attempted
    notAttempted            = $notAttempted
    signedNew               = $signedNew
    resigned                = $resigned
    failed                  = $failed
    precheckFailure         = $precheckFailure
    unknownError            = $unknownError
    signingException        = $signingException
    certificateThumbprint   = $certThumbprint
    failedFiles             = @($failedFiles | Select-Object -First 25)
    failedFilePaths         = @($failedFilePaths)
    verifiedFilePaths       = @($verifiedFilePaths)
    preservedDependencyPaths = @($preservedDependencyPaths)
    preservedThirdPartySignatures = @($preservedThirdPartySignatures)
  }
  if ($env:POWERFORGE_MODULE_SIGNING_RECEIPTS -and $signedBinaries -and !$failed) {
    $summary.binaryReceipts = @(
      foreach ($entry in $signedBinaries.GetEnumerator()) {
        if ($entry.Value.Source) { @{ key = $entry.Key; path = $entry.Value.Source; digest = $entry.Value.Digest } }
      }
    )
  }
  $json = $summary | ConvertTo-Json -Compress -Depth 6
  $b64 = [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json))
  Write-Output ('PFSIGN::SUMMARY::' + $b64)
  Write-Output ('PFSIGN::COUNT::' + [string]($signedNew + $resigned))
}

function Invoke-WithFileRetry {
  param(
    [Parameter(Mandatory = $true)] [scriptblock]$ScriptBlock,
    [Parameter(Mandatory = $true)] [string]$FilePath,
    [Parameter(Mandatory = $true)] [string]$Action,
    [Parameter(Mandatory = $true)] [int]$Completed,
    [Parameter(Mandatory = $true)] [int]$Total,
    [int]$MaxAttempts = 15
  )

  if ($MaxAttempts -lt 1) { throw 'MaxAttempts must be at least 1.' }
  $delay = 200
  for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
    try {
      return (& $ScriptBlock)
    } catch {
      if ($attempt -ge $MaxAttempts) {
        $message = $_.Exception.Message
        if ([string]::IsNullOrWhiteSpace($message)) {
          $message = 'unknown error'
        }

        throw ('{0} failed for ''{1}'' after {2} attempt(s): {3}' -f $Action, $FilePath, $MaxAttempts, $message)
      }
    }

    EmitSigningProgress -completed $Completed -total $Total -detail ("{0}: retry {1}/{2} for {3}" -f $Action, ($attempt + 1), $MaxAttempts, [IO.Path]::GetFileName($FilePath))
    Start-Sleep -Milliseconds $delay
    $delay = [Math]::Min($delay * 2, 5000)
  }
}

function Add-FailedFile {
  param(
    [Parameter(Mandatory = $true)]
    [AllowEmptyCollection()]
    [System.Collections.Generic.List[string]]$List,
    [Parameter(Mandatory = $true)] [string]$FilePath,
    [string]$Message
  )

  if ([string]::IsNullOrWhiteSpace($Message)) {
    $List.Add($FilePath) | Out-Null
    return
  }
  $List.Add(('{0} :: {1}' -f $FilePath, ($Message -replace '\s+', ' ').Trim())) | Out-Null
}

try {
  if ($DependencyPolicy -and $DependencyPolicy -notin 'Preserve','RequireSigned','SignUnsigned','ReplaceVendor') {
    throw "Unsupported dependency signing policy '$DependencyPolicy'."
  }
  $checkCertificate = $PreflightOnly -eq '1'
  if (-not $checkCertificate) {
    if ([string]::IsNullOrWhiteSpace($RootPath)) { throw "RootPath is required." }
    if (-not (Test-Path -LiteralPath $RootPath)) { throw "RootPath not found: $RootPath" }
    $root = (Resolve-Path -LiteralPath $RootPath).Path
    if ([string]::IsNullOrWhiteSpace($PackageFileListPath)) { throw "PackageFileListPath is required." }
    if (-not (Test-Path -LiteralPath $PackageFileListPath -PathType Leaf)) { throw "Package file list not found: $PackageFileListPath" }
  } else {
    EmitSigningProgress 0 0 'Checking the signing certificate'
  }

  $phaseTimer = [Diagnostics.Stopwatch]::StartNew()
  # Resolve certificate
  if (-not $checkCertificate) {
    EmitSigningProgress 0 0 'Loading signing certificate; the certificate provider may request a PIN or consent'
  }
  $cert = $null
  # Configuration policy and automatic selection were resolved by the shared engine.
  # Recheck the actual provider certificate identity before signing any file.
  $approved = @()
  if (-not [string]::IsNullOrWhiteSpace($AllowedThumbprintsB64)) {
    # Windows PowerShell emits the JSON array as one pipeline object. Enumerate
    # the decoded value separately so one or many identities behave identically.
    $decoded = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($AllowedThumbprintsB64)) | ConvertFrom-Json
    $approved = @($decoded | ForEach-Object { [string]$_ })
  }
  $inputCount = @(@($Thumbprint, $PfxPath, $PfxBase64) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
  if ($inputCount -gt 1) { throw 'Configure only one explicit signing certificate source: thumbprint, PFX path or PFX Base64.' }
  if ($IsMacOS -and (-not [string]::IsNullOrWhiteSpace($PfxBase64) -or -not [string]::IsNullOrWhiteSpace($PfxPath))) {
    throw 'Ephemeral PFX signing is not supported on macOS because private-key import requires a keychain. Use an approved certificate already installed in a certificate store, or sign on Windows or Linux.'
  }
  $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet

  if (-not [string]::IsNullOrWhiteSpace($PfxBase64)) {
    $bytes = [System.Convert]::FromBase64String($PfxBase64)
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes, $PfxPassword, $flags)
  } elseif (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
    $pfxFull = (Resolve-Path -LiteralPath $PfxPath).Path
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfxFull, $PfxPassword, $flags)
  } else {
    $tp = ($Thumbprint -replace '\s', '').ToUpperInvariant()
    if ($approved.Count -gt 0 -and $tp -notin $approved) { throw ("Signing certificate '{0}' is not in AllowedCertificateThumbprints." -f $tp) }
    $cert = Get-CodeSigningCertificateByThumbprint -thumbprint $tp
  }

  if (-not $cert) {
    throw "Code signing certificate not configured or not found. Provide CertificateThumbprint/CertificatePFXPath/CertificatePFXBase64 (and password for PFX)."
  }
  $rejection = Get-SigningCertificateRejection -certificate $cert
  if ($rejection) { throw ("Code signing certificate '{0}' cannot be used: {1}." -f $cert.Thumbprint, $rejection) }
  $thisTp = ($cert.Thumbprint -replace '\s','').ToUpperInvariant()
  if ($approved.Count -gt 0 -and $thisTp -notin $approved) {
    throw ("Signing certificate '{0}' is not in AllowedCertificateThumbprints." -f $thisTp)
  }
  EmitSigningProgress 0 0 ("Selected signing certificate {0}; valid through {1:u}" -f $thisTp, $cert.NotAfter.ToUniversalTime())
  if ($checkCertificate) { exit 0 }
  EmitSigningProgress 0 0 ("Certificate lookup took {0} ms" -f $phaseTimer.ElapsedMilliseconds)
  $phaseTimer.Restart()
  $include = DecodeLines $IncludeB64
  $exclude = DecodeLines $ExcludeB64
  $packageFiles = @(Get-Content -LiteralPath $PackageFileListPath -ErrorAction Stop | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
  $overwrite = -not [string]::IsNullOrWhiteSpace($OverwriteSigned) -and $OverwriteSigned -eq '1'
  $signingParallelism = 1
  $parsedParallelism = 0
  if ([int]::TryParse([string]$Parallelism, [ref]$parsedParallelism) -and $parsedParallelism -gt 1) {
    $signingParallelism = [Math]::Min($parsedParallelism, 32)
  }

  if (-not $include -or $include.Count -eq 0) {
    # Keep defaults aligned with the C# pipeline (PowerForge.Services.ModulePipelineRunner).
    $include = @('*.ps1','*.psm1','*.psd1','*.dll','*.cat')
  }

  # Select signable files only from the final module package file set.
  EmitSigningProgress 0 0 'Selecting files from the finalized module package'
  $pathComparison = if ([System.IO.Path]::DirectorySeparatorChar -eq '\') {
    [System.StringComparison]::OrdinalIgnoreCase
  } else {
    [System.StringComparison]::Ordinal
  }
  $pathComparer = if ([System.IO.Path]::DirectorySeparatorChar -eq '\') {
    [System.StringComparer]::OrdinalIgnoreCase
  } else {
    [System.StringComparer]::Ordinal
  }
  $files = New-Object 'System.Collections.Generic.HashSet[string]' ($pathComparer)
  $rootPrefix = $root.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
  foreach ($candidate in $packageFiles) {
    $candidatePath = if ([System.IO.Path]::IsPathRooted($candidate)) {
      [System.IO.Path]::GetFullPath($candidate)
    } else {
      [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($root, $candidate))
    }

    if (-not $candidatePath.StartsWith($rootPrefix, $pathComparison)) {
      throw "Packaged signing candidate is outside RootPath: $candidatePath"
    }

    $name = [System.IO.Path]::GetFileName($candidatePath)
    foreach ($pat in $include) {
      if ([string]::IsNullOrWhiteSpace($pat)) { continue }
      if ($name -like $pat) {
        [void]$files.Add($candidatePath)
        break
      }
    }
  }
  $all = @($files)
  if ($exclude -and $exclude.Count -gt 0) {
    $all = $all | Where-Object {
      $p = [string]$_
      $relativePath = $p.Substring($rootPrefix.Length)
      return -not (Test-ExcludedPackagePath -relativePath $relativePath -exclusions $exclude)
    }
  }

  if ($AllowEmpty -ne '1' -and (-not $all -or $all.Count -eq 0)) {
    $effectiveExclusions = if ($exclude) { $exclude -join ', ' } else { '(none)' }
    throw (("No packaged files matched for signing under '{0}'. Considered {1} packaged file(s). " +
      "Include patterns [{2}] matched {3} file(s). Exclude paths [{4}] left 0. " +
      "Review Signing.Include and Signing.ExcludePaths. For delivery internals, also check Signing.IncludeInternals.") -f
      $root, @($packageFiles).Count, ($include -join ', '), $files.Count, $effectiveExclusions)
  }

  # Packaging validates the payload. This host only needs to access files selected for signing.
  foreach ($file in $all) {
    if (-not [System.IO.File]::Exists((Get-WindowsSigningPath $file))) {
      throw "Packaged signing candidate was not found: $file"
    }
  }
  $ts = 'http://timestamp.digicert.com'
  $alreadyByThis = 0
  $alreadyOther = 0
  $preStatus = @{}
  $timestampOnly = @{}
  $preDisposition = @{}
  $preservedThirdPartySignatures = New-Object 'System.Collections.Generic.List[object]'
  $attempted = 0
  $signedNew = 0
  $resigned = 0
  $failed = 0
  $unknownError = 0
  $signingException = 0
  $failedFiles = New-Object 'System.Collections.Generic.List[string]'
  $failedFilePaths = New-Object 'System.Collections.Generic.List[string]'
  $precheckFailures = @{}
  $preservedHashes = @{}
  function Get-PayloadDigest($path) {
    $stream = [IO.File]::OpenRead((Get-WindowsSigningPath $path))
    try {
      $algorithm = [Security.Cryptography.SHA256]::Create()
      try { return [Convert]::ToBase64String($algorithm.ComputeHash($stream)) }
      finally { $algorithm.Dispose() }
    } finally { $stream.Dispose() }
  }
  $preserved = New-Object 'System.Collections.Generic.HashSet[string]' ($pathComparer)
  $dependencyRoots = @()
  if ($DependencyRootsPath) { $dependencyRoots = @(Get-Content -LiteralPath $DependencyRootsPath -Encoding UTF8) }
  function Get-DependencyAction($file, $signature, $status) {
    $relative = $file.Substring($rootPrefix.Length).Replace('\','/')
    if ($SelectionKind -eq 'Loaded' -and $DependencyPolicy -ne 'RequireSigned') { return 'Check' }
    $owned = $false
    foreach ($directory in $dependencyRoots) {
      if ($file.StartsWith($directory.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, $pathComparison)) { $owned = $true; break }
    }
    if ($SelectionKind -eq 'Supplemental') { $relative = $file.Replace('\','/') }
    if (-not $owned -and $relative -notmatch '(^|/)Modules/[^/]+/\d+(\.\d+){1,3}(-[^/]+)?/') { return 'Check' }
    if ($status -eq 'NotSigned' -and $DependencyPolicy -ne 'SignUnsigned') {
      if ($DependencyPolicy -eq 'RequireSigned') { throw 'Unsigned bundled dependency' }
      return 'Preserve'
    }
    # SPDX catalogs describe a vendor build. Verify the signed CMS bytes independently
    # of local root trust. Never report these as trusted executable signatures.
    if ($status -in 'UnknownError','NotTrusted' -and $DependencyPolicy -ne 'RequireSigned' -and
        $relative -match '(^|/)_manifest/spdx_\d+\.\d+/manifest\.cat$' -and $signature.SignerCertificate) {
      Add-Type -AssemblyName System.Security
      $cms = New-Object System.Security.Cryptography.Pkcs.SignedCms
      $cms.Decode([IO.File]::ReadAllBytes((Get-WindowsSigningPath $file)))
      if ($cms.ContentInfo.ContentType.Value -ne '1.3.6.1.4.1.311.10.1' -or $cms.SignerInfos.Count -ne 1 -or
          $cms.SignerInfos[0].Certificate.Thumbprint -ne $signature.SignerCertificate.Thumbprint) {
        throw 'Dependency catalog signer mismatch'
      }
      $cms.CheckSignature($true)
      return 'Preserve'
    }
    return 'Check'
  }
  $signingFailureMessage = $null
  $native = $IsWindows -or $PSVersionTable.PSVersion.Major -le 5
  if ($native) {
    if (-not (Get-Command Get-AuthenticodeSignature -ErrorAction SilentlyContinue)) {
      throw "Get-AuthenticodeSignature is not available."
    }
    if (-not (Get-Command Set-AuthenticodeSignature -ErrorAction SilentlyContinue)) {
      throw "Set-AuthenticodeSignature is not available."
    }
  } else {
    if (-not (Get-Command Set-OpenAuthenticodeSignature -ErrorAction SilentlyContinue)) {
      throw "OpenAuthenticode is required on non-Windows for signing. Install the OpenAuthenticode module."
    }
    if (-not (Get-Command Get-OpenAuthenticodeSignature -ErrorAction SilentlyContinue)) {
      throw "OpenAuthenticode is required on non-Windows for signing. Install the OpenAuthenticode module."
    }
  }
  $checkedFiles = 0
  foreach ($f in $all) {
    $checkedFiles++
    EmitSigningProgress 0 0 ("Checking existing signatures {0}/{1}: {2}" -f $checkedFiles, @($all).Count, $f.Substring($rootPrefix.Length))
    try {
      $signingPath = Get-WindowsSigningPath $f
      Clear-SigningCloudPlacementAttributes -filePath $signingPath
      $sig = if ($native) {
        Invoke-WithFileRetry -FilePath $f -Action 'Get-AuthenticodeSignature' -Completed 0 -Total 0 -ScriptBlock {
          Get-AuthenticodeSignature -LiteralPath $signingPath -ErrorAction Stop
        }
      } else {
        Invoke-WithFileRetry -FilePath $f -Action 'Get-OpenAuthenticodeSignature' -Completed 0 -Total 0 -ScriptBlock {
          Get-OpenSigningState -filePath $f
        }
      }
      $status = [string]$sig.Status
      $preStatus[$f] = $status
      if ((Get-DependencyAction $f $sig $status) -eq 'Preserve') {
        $preservedHashes[$f] = Get-PayloadDigest $f
        [void]$preserved.Add($f)
        $preDisposition[$f] = 'Preserve'
        EmitSigningProgress 0 0 ("Preserved dependency without trust verification: $f ($status $($sig.StatusMessage))")
        continue
      }
      $preDisposition[$f] = Get-SigningPrecheckDisposition -status $status -overwrite $overwrite

      if ($status -eq 'Valid') {
        $tp = $null
        if ($null -ne $sig -and $null -ne $sig.SignerCertificate) {
          $tp = [string]$sig.SignerCertificate.Thumbprint
        }
        if (-not [string]::IsNullOrWhiteSpace($tp)) { $tp = ($tp -replace '\s','').ToUpperInvariant() }
        if (-not [string]::IsNullOrWhiteSpace($tp) -and $tp -eq $thisTp) {
          # A failed timestamp request can leave a valid own signature behind.
          # A new release invocation must finish that output rather than accept it.
          if (!$native -and $SelectionKind -eq 'Loaded') {
            # OpenAuthenticode verifies the signer but this adapter cannot attest the
            # timestamp. Keep the final-layout timestamped signing operation.
            $preDisposition[$f] = 'Target'
          } elseif ($native -and $null -eq $sig.PSObject.Properties['TimeStamperCertificate'].Value) {
            $preDisposition[$f] = 'Target'
            if (!$overwrite) { $timestampOnly[$f] = $true }
          } else {
            $alreadyByThis++
          }
        } elseif (-not $tp -or $DependencyPolicy -ne 'ReplaceVendor' -or -not $overwrite) {
          $preDisposition[$f] = 'Accept'
          if ($null -eq $sig.SignerCertificate -or [string]::IsNullOrWhiteSpace($tp)) {
            $preDisposition[$f] = 'Fail'
            $precheckFailures[$f] = 'valid third-party signature did not expose a signer identity'
            continue
          }
          $preservedHashes[$f] = Get-PayloadDigest $f
          $alreadyOther++
          $preservedThirdPartySignatures.Add([ordered]@{
            filePath = $f
            subject = [string]$sig.SignerCertificate.Subject
            thumbprint = $tp
          }) | Out-Null
        }
      } elseif ($preDisposition[$f] -eq 'Fail') {
        $precheckFailures[$f] = "precheck returned status $status $($sig.StatusMessage) $($sig.SignerCertificate.Subject)".Trim()
      }
    } catch {
      $preStatus[$f] = 'PrecheckFailed'
      $preDisposition[$f] = 'Fail'
      $precheckFailures[$f] = "precheck failed: " + $_.Exception.Message
    }
  }

  EmitSigningProgress 0 0 ("Selection and signature checks took {0} ms" -f $phaseTimer.ElapsedMilliseconds)
  $phaseTimer.Restart()
  $targets = @($all | Where-Object { $preDisposition[$_] -eq 'Target' })
  EmitSigningProgress 0 0 ("Signing plan: $($targets.Count) targets, $alreadyOther vendor signatures, $($preserved.Count) preserved dependencies, $($precheckFailures.Count) failures")
  foreach ($entry in $precheckFailures.GetEnumerator()) {
    $failed++
    Add-FailedFile -List $failedFiles -FilePath $entry.Key -Message $entry.Value
    $failedFilePaths.Add([string]$entry.Key) | Out-Null
  }
  if ($precheckFailures.Count) { $signingFailureMessage = 'signature precheck failed' }

  if ($native) {
    # The first file is always signed alone in this session so a hardware token asks for
    # its PIN at most once. The remaining files are signed and timestamped concurrently
    # when the signing command comes from a module that worker runspaces can load.
    $parallel = 1
    $signingModulePath = $null
    if ($signingParallelism -gt 1 -and $targets.Count -gt 1) {
      $signCommand = Get-Command Set-AuthenticodeSignature -ErrorAction SilentlyContinue
      if ($signCommand -and $signCommand.Module -and -not [string]::IsNullOrWhiteSpace($signCommand.Module.Path) -and
          [System.IO.File]::Exists($signCommand.Module.Path)) {
        $signingModulePath = $signCommand.Module.Path
        $parallel = $signingParallelism
      }
    }

    $source = if ($Thumbprint) { 'certificate store' } else { 'PFX' }
    EmitSigningProgress 0 $targets.Count ("Authenticode via PowerShell {0}, {1}, parallelism {2}" -f $PSVersionTable.PSVersion, $source, $parallel)
    # Only selected targets may bypass read-only attributes. This does not
    # change the earlier decision to keep a valid timestamped signature.
    $forceWrite = $overwrite -or $SelectionKind -eq 'Loaded'
    $signTarget = {
      param([string]$FilePath, $Certificate, [string]$TimestampServer, [bool]$Overwrite)
      # A private-key operation may prompt for consent. Never retry it, including
      # in another host, after a failed result, denial or cancellation.
      if ($Overwrite) {
        Set-AuthenticodeSignature -LiteralPath $FilePath -Certificate $Certificate -TimestampServer $TimestampServer -IncludeChain All -HashAlgorithm SHA256 -Force -ErrorAction Stop
      } else {
        Set-AuthenticodeSignature -LiteralPath $FilePath -Certificate $Certificate -TimestampServer $TimestampServer -IncludeChain All -HashAlgorithm SHA256 -ErrorAction Stop
      }
    }
    # Dot-sourced after each file with $f, $r and $signError set by the caller.
    $repairTimestamp = {
      # INCLUDE_TIMESTAMP_RECOVERY
    }
    $recordSigningResult = {
      $wasSigned = $preStatus[$f] -ne 'NotSigned'
      $fileFailure = $null
      if ($signError) {
        $signingException++
        $fileFailure = 'signing failed: ' + $signError
      } else {
        $status = if ($r) { [string]$r.Status } else { 'Unknown' }
        if ($status -eq 'UnknownError') { $unknownError++ }
        if ($status -eq 'Valid' -and $r.PSObject.Properties['TimeStamperCertificate'] -and !$r.TimeStamperCertificate) {
          try {
            $repairPath = Get-WindowsSigningPath $f
            $restoreReadOnly = $forceWrite -and [IO.FileInfo]::new($repairPath).IsReadOnly
            if ($restoreReadOnly) { [IO.FileInfo]::new($repairPath).IsReadOnly = $false }
            try {
              $r = & $repairTimestamp $r $repairPath $cert.Thumbprint $ts
            } finally {
              if ($restoreReadOnly) { [IO.FileInfo]::new($repairPath).IsReadOnly = $true }
            }
          } catch {
            $fileFailure = $_.Exception.Message
          }
        }
        if ($status -eq 'Valid' -and !$fileFailure) {
          if ($wasSigned) { $resigned++ } else { $signedNew++ }
        } elseif (!$fileFailure) {
          $statusMessage = if ($r) { [string]$r.StatusMessage } else { '' }
          $fileFailure = "signing returned status " + $status + " " + $statusMessage
        }
      }
      $binaryKey = $binaryKeys[$f]
      if (!$fileFailure -and $binaryKey -and !$signedBinaries.ContainsKey($binaryKey) -and
          $r.SignerCertificate.Thumbprint -eq $thisTp -and $r.TimeStamperCertificate) {
        $signedBinaries[$binaryKey] = @{ Source = $f; Path = (Get-WindowsSigningPath $f); Digest = (Get-PayloadDigest $f) }
      }
      if ($fileFailure) {
        $failed++
        if (-not $signingFailureMessage) {
          $signingFailureMessage = $fileFailure
          if ($inFlight.Count -gt 0) {
            EmitSigningProgress $processedTargets $targets.Count 'Signing failed, waiting for outstanding operations'
          }
        }
        Add-FailedFile -List $failedFiles -FilePath $f -Message $fileFailure
        $failedFilePaths.Add($f) | Out-Null
      }
    }

    # Dot-sourced with $job set to a finished worker.
    $collectWorker = {
      $f = $job.File
      $r = $null
      $signError = $null
      try {
        $output = $job.Worker.EndInvoke($job.Handle)
        if ($job.Worker.Streams.Error.Count -gt 0) {
          $signError = $job.Worker.Streams.Error[0].Exception.Message
        } elseif ($output.Count -gt 0) {
          $r = $output[$output.Count - 1]
        }
      } catch {
        $inner = $_.Exception
        while ($inner.InnerException) { $inner = $inner.InnerException }
        $signError = $inner.Message
      } finally {
        $job.Worker.Dispose()
      }
      . $recordSigningResult
    }

    # One invocation has one certificate, timestamp server, chain and digest policy.
    # Only eligible unsigned binaries enter this index, after dependency selection.
    $signedBinaries = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $packages = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    if ($VerifiedInventory) {
      $bytes = [IO.File]::ReadAllBytes($VerifiedInventory)
      $sha = [Security.Cryptography.SHA256]::Create()
      try {
        if ([Convert]::ToBase64String($sha.ComputeHash($bytes)) -cne $InventoryDigest) {
          throw 'Package signature inventory changed'
        }
      } finally { $sha.Dispose() }
      foreach ($item in ([Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json)) {
        if (!$packages.ContainsKey($item.key)) { $packages.Add($item.key, [Collections.Generic.List[object]]::new()) }
        $packages[$item.key].Add($item)
      }
    }
    $binaryKeys = @{}
    $unique = [Collections.Generic.List[string]]::new()
    $duplicates = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($candidate in $targets) {
      # Defer timestamp-only work to the inline phase so it cannot unlock parallel signing.
      if ($timestampOnly[$candidate]) { $duplicates.Add($candidate); continue }
      $extension = [IO.Path]::GetExtension($candidate)
      if ($preStatus[$candidate] -eq 'NotSigned' -and $extension -in '.dll','.exe') {
        $key = $extension.ToLowerInvariant() + (Get-PayloadDigest $candidate)
        $binaryKeys[$candidate] = $key
        if (!$seen.Add($key)) { $duplicates.Add($candidate); continue }
        # Rebuilds can clean or replace a package output before module selection.
        # Check only relevant candidates. The copy is independently verified again.
        if ($packages.ContainsKey($key)) {
          foreach ($item in $packages[$key]) {
            if (![IO.File]::Exists($item.path)) { continue }
            if ([IO.File]::GetAttributes($item.path) -band [IO.FileAttributes]::ReparsePoint) { continue }
            if ((Get-PayloadDigest $item.path) -cne $item.digest) { continue }
            $signedBinaries.Add($key, @{ Path = $item.path; Digest = $item.digest })
            break
          }
          if ($signedBinaries.ContainsKey($key)) { $duplicates.Add($candidate); continue }
        }
      }
      $unique.Add($candidate)
    }
    # Drain unique signing jobs before copying any of their outputs.
    $targets = $unique.ToArray() + $duplicates.ToArray()
    $reuseCount = 0
    $processedTargets = 0
    $nextTarget = 0
    $pool = $null
    $inFlight = New-Object 'System.Collections.Generic.List[object]'
    try {
      while ($true) {
        # Collect every finished worker before refilling a slot, so a failure that has
        # already completed always stops new signing work.
        foreach ($job in @($inFlight | Where-Object { $_.Handle.IsCompleted })) {
          [void]$inFlight.Remove($job)
          . $collectWorker
        }

        $canStart = -not $signingFailureMessage -and $nextTarget -lt $targets.Count
        $inline = $nextTarget -eq 0 -or $parallel -le 1 -or $nextTarget -ge $unique.Count
        if ($canStart -and $inline -and $inFlight.Count -eq 0) {
          $f = $targets[$nextTarget]
          $nextTarget++
          EmitSigningProgress $processedTargets $targets.Count ("Signing and timestamping {0}/{1}: {2}" -f ($processedTargets + 1), $targets.Count, $f.Substring($rootPrefix.Length))
          $processedTargets++
          $attempted++
          $r = $null
          $signError = $null
          $binaryKey = $null
          try {
            $signingPath = Get-WindowsSigningPath $f
            Clear-SigningCloudPlacementAttributes -filePath $signingPath
            # INCLUDE_BINARY_REUSE
          } catch {
            $signError = $_.Exception.Message
          }
          . $recordSigningResult
          continue
        }

        if ($canStart -and -not $inline -and $inFlight.Count -lt $parallel) {
          if ($null -eq $pool) {
            $poolState = [System.Management.Automation.Runspaces.InitialSessionState]::CreateDefault2()
            $poolState.ImportPSModule([string[]]@($signingModulePath))
            $pool = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspacePool($poolState)
            [void]$pool.SetMaxRunspaces($parallel)
            $pool.Open()
          }
          $f = $targets[$nextTarget]
          $nextTarget++
          EmitSigningProgress $processedTargets $targets.Count ("Signing and timestamping {0}/{1}: {2}" -f ($processedTargets + 1), $targets.Count, $f.Substring($rootPrefix.Length))
          $processedTargets++
          $attempted++
          try {
            $signingPath = Get-WindowsSigningPath $f
            Clear-SigningCloudPlacementAttributes -filePath $signingPath
            if ($binaryKeys[$f] -and ([IO.Path]::GetExtension($f).ToLowerInvariant() + (Get-PayloadDigest $f)) -cne $binaryKeys[$f]) {
              throw 'Signing target changed'
            }
            $worker = [System.Management.Automation.PowerShell]::Create()
            $worker.RunspacePool = $pool
            [void]$worker.AddScript($signTarget.ToString()).AddArgument($signingPath).AddArgument($cert).AddArgument($ts).AddArgument($forceWrite)
            $inFlight.Add([pscustomobject]@{ File = $f; Worker = $worker; Handle = $worker.BeginInvoke() }) | Out-Null
          } catch {
            $r = $null
            $signError = $_.Exception.Message
            . $recordSigningResult
          }
          continue
        }

        if ($inFlight.Count -eq 0) { break }
        $handles = [System.Threading.WaitHandle[]]@($inFlight | ForEach-Object { $_.Handle.AsyncWaitHandle })
        [void][System.Threading.WaitHandle]::WaitAny($handles)
      }
    } finally {
      foreach ($job in $inFlight) { $job.Worker.Dispose() }
      if ($pool) { $pool.Dispose() }
    }

    if ($reuseCount) { EmitSigningProgress $processedTargets $targets.Count "Reused $reuseCount verified binary signatures" }
    for ($i = $nextTarget; $i -lt $targets.Count; $i++) {
      $failed++
      Add-FailedFile -List $failedFiles -FilePath $targets[$i] -Message ("not attempted because signing stopped after a failure: " + $signingFailureMessage)
      $failedFilePaths.Add($targets[$i]) | Out-Null
    }
  } else {
    $processedTargets = 0
    foreach ($f in $targets) {
      if ($signingFailureMessage) {
        $failed++
        Add-FailedFile -List $failedFiles -FilePath $f -Message ("not attempted because signing stopped after a failure: " + $signingFailureMessage)
        $failedFilePaths.Add($f) | Out-Null
        continue
      }
      EmitSigningProgress $processedTargets $targets.Count ("Signing and timestamping {0}/{1}: {2}" -f ($processedTargets + 1), $targets.Count, $f.Substring($rootPrefix.Length))
      $processedTargets++
      $attempted++
      $wasSigned = $preStatus[$f] -ne 'NotSigned'
      try {
        Clear-SigningCloudPlacementAttributes -filePath $f
        # Set replaces existing signatures; target selection implements OverwriteSigned.
        # Only the read-only verification may retry, never the private-key operation.
        Set-OpenAuthenticodeSignature -LiteralPath $f -Certificate $cert -TimeStampServer $ts -IncludeOption WholeChain -HashAlgorithm SHA256 -ErrorAction Stop | Out-Null
        $r = Invoke-WithFileRetry -FilePath $f -Action 'Get-OpenAuthenticodeSignature' -Completed ($processedTargets - 1) -Total $targets.Count -ScriptBlock {
          $verified = Get-OpenSigningState -filePath $f
          if ($verified.Status -ne 'Valid' -or $verified.SignerCertificate.Thumbprint -ne $thisTp) {
            throw 'OpenAuthenticode did not verify the selected signing identity after signing.'
          }
          $verified
        }

        $status = if ($r) { [string]$r.Status } else { 'Unknown' }
        if ($status -eq 'UnknownError') { $unknownError++ }

        if ($status -eq 'Valid') {
          if ($wasSigned) { $resigned++ } else { $signedNew++ }
        } else {
          $failed++
          $statusMessage = if ($r) { [string]$r.StatusMessage } else { '' }
          $signingFailureMessage = "signing returned status " + $status + " " + $statusMessage
          Add-FailedFile -List $failedFiles -FilePath $f -Message $signingFailureMessage
          $failedFilePaths.Add($f) | Out-Null
        }
      } catch {
        $failed++
        $signingException++
        $signingFailureMessage = 'signing failed: ' + $_.Exception.Message
        Add-FailedFile -List $failedFiles -FilePath $f -Message $signingFailureMessage
        $failedFilePaths.Add($f) | Out-Null
      }
    }
  }

  EmitSigningProgress $attempted $targets.Count ("Signing and timestamping phase took {0} ms" -f $phaseTimer.ElapsedMilliseconds)
  foreach ($item in $preservedHashes.GetEnumerator()) {
    try {
      if ((Get-PayloadDigest $item.Key) -cne $item.Value) { throw 'Preserved dependency changed during signing' }
    } catch {
      $failed++
      if (-not $preserved.Remove($item.Key)) { $alreadyOther-- }
      Add-FailedFile -List $failedFiles -FilePath $item.Key -Message $_.Exception.Message
      $failedFilePaths.Add([string]$item.Key) | Out-Null
    }
  }
  $completionDetail = if ($signingFailureMessage -and $attempted -lt $targets.Count) {
    'Signing stopped after a failure; remaining files were not attempted'
  } elseif ($signingFailureMessage) {
    'Signing stopped after a failure'
  } else { 'Signing attempts finished; checking results' }
  EmitSigningProgress $attempted $targets.Count $completionDetail
  EmitSummary `
    -totalMatched @($files).Count `
    -totalAfterExclude @($all).Count `
    -alreadyByThis $alreadyByThis `
    -alreadyOther $alreadyOther `
    -notAttempted ($targets.Count - $attempted) `
    -attempted $attempted `
    -signedNew $signedNew `
    -resigned $resigned `
    -failed $failed `
    -precheckFailure $precheckFailures.Count `
    -unknownError $unknownError `
    -signingException $signingException `
    -certThumbprint $thisTp `
    -failedFiles @($failedFiles) `
    -failedFilePaths @($failedFilePaths) `
    -verifiedFilePaths @($all | Where-Object { -not $failedFilePaths.Contains($_) -and -not $preserved.Contains($_) }) `
    -preservedDependencyPaths @($preserved) `
    -preservedThirdPartySignatures @($preservedThirdPartySignatures | Where-Object { -not $failedFilePaths.Contains($_.filePath) })

  if ($failed -gt 0) { exit 2 } else { exit 0 }
} catch {
  EmitError $_.Exception.Message
  exit 1
}
 finally {
  $PfxPassword = $null
  $PfxBase64 = $null
  if ($cert -is [System.Security.Cryptography.X509Certificates.X509Certificate2]) { $cert.Dispose() }
}
