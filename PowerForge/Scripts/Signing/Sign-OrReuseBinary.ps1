$extension = [IO.Path]::GetExtension($f)
$binaryKey = $binaryKeys[$f]
if ($binaryKey -and ($extension.ToLowerInvariant() + (Get-PayloadDigest $f)) -cne $binaryKey) { throw 'Signing target changed' }
if ($binaryKey -and $signedBinaries.ContainsKey($binaryKey)) {
  $entry = $signedBinaries[$binaryKey]
  $temporary = Get-WindowsSigningPath ([IO.Path]::Combine([IO.Path]::GetDirectoryName($f), [guid]::NewGuid().ToString('N') + $extension))
  [IO.File]::Copy($entry.Path, $temporary)
  try {
    [IO.FileInfo]::new($temporary).IsReadOnly = $false
    if ((Get-PayloadDigest $temporary) -cne $entry.Digest) { throw 'Signed binary changed before reuse' }
    $r = Get-AuthenticodeSignature -LiteralPath $temporary -ErrorAction Stop
    if ($r.Status -ne 'Valid' -or $r.SignerCertificate.Thumbprint -ne $thisTp -or !$r.TimeStamperCertificate) {
      throw 'Cannot reuse binary without a valid matching timestamped signature'
    }
    if (($extension.ToLowerInvariant() + (Get-PayloadDigest $f)) -cne $binaryKey) { throw 'Signing target changed' }
    if ((Get-PayloadDigest $temporary) -cne $entry.Digest) { throw 'Binary changed during verification' }
    $readOnly = [IO.FileInfo]::new($signingPath).IsReadOnly
    if ($readOnly -and !$forceWrite) { throw "Signing target is read-only: '$f'." }
    if ($readOnly) { [IO.FileInfo]::new($signingPath).IsReadOnly = $false }
    try {
      [IO.File]::Replace($temporary, $signingPath, [System.Management.Automation.Language.NullString]::Value)
    } finally {
      if ($readOnly) { [IO.FileInfo]::new($signingPath).IsReadOnly = $true }
    }
    if ((Get-PayloadDigest $f) -cne $entry.Digest) { throw 'Reused binary failed final validation' }
    $reuseCount++
  } finally {
    if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
  }
} elseif ($timestampOnly[$f]) {
  $r = Get-AuthenticodeSignature -LiteralPath $signingPath -ErrorAction Stop
  if ($r.Status -ne 'Valid' -or $r.SignerCertificate.Thumbprint -ne $thisTp) {
    throw 'Signature changed before timestamp recovery'
  }
} else {
  $r = & $signTarget $signingPath $cert $ts $forceWrite
}
