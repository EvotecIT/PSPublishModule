using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class SigningScriptRetryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadOnlyTimestampRepairRestoresAttributesEvenOnFailure(bool fail)
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = RunExistingSignatureHarness(false, true, false,
            selection: "Loaded", readOnly: true, failTimestamp: fail);
        Assert.Equal(fail ? 1 : 0, result.Failed);
        Assert.Equal(1, result.Attempted);
    }

    [Fact]
    public void UnsignedReadOnlyLoadedRootCanBeSignedWithoutReplacingValidSignatures()
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = RunExistingSignatureHarness(false, false, false, dependencyStatus: "NotSigned",
            selection: "Loaded", readOnly: true);
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Attempted);
    }

    [Fact]
    public void OpenAuthenticodeLoadedRootRequiresTimestampRequestWhenTimestampIsUnproven()
    {
        if (!OperatingSystem.IsWindows()) return;
        var evidence = RunExistingSignatureHarness(false, true, false, selection: "Loaded", openSigner: true);
        Assert.Equal(0, evidence.Failed);
        Assert.Equal(1, evidence.Resigned);
        Assert.Single(evidence.VerifiedFilePaths);
    }

    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    public void ManifestLoadedRootVerifiesTimestampAndHonorsReplacement(
        bool overwrite, bool timestamped, int attempts)
    {
        if (!OperatingSystem.IsWindows()) return;
        var evidence = RunExistingSignatureHarness(overwrite, true, timestamped, selection: "Loaded");
        Assert.Equal(0, evidence.Failed);
        Assert.Equal(attempts, evidence.Attempted);
        Assert.Equal(attempts, evidence.Resigned);
        Assert.Single(evidence.VerifiedFilePaths);
    }

    [Theory]
    [InlineData(false, false, false, 1, 0, 0, 1)]
    [InlineData(true, false, false, 1, 0, 0, 1)]
    [InlineData(false, true, true, 0, 0, 0, 0)]
    [InlineData(false, true, false, 0, 1, 1, 0)]
    public void ExistingSignature_PreservesVendorAndCompleteSignatures_AndRepairsOwnedTimestamp(
        bool overwrite,
        bool sameSigner,
        bool timestamped,
        int expectedAlreadyOther,
        int expectedAttempted,
        int expectedResigned,
        int expectedPreserved)
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        var evidence = RunExistingSignatureHarness(overwrite, sameSigner, timestamped);

        Assert.Equal(expectedAlreadyOther, evidence.AlreadySignedOther);
        Assert.Equal(sameSigner && timestamped ? 1 : 0, evidence.AlreadySignedByThisCert);
        Assert.Equal(expectedAttempted, evidence.Attempted);
        Assert.Equal(expectedResigned, evidence.Resigned);
        Assert.Equal(expectedPreserved, evidence.PreservedThirdPartySignatures.Length);
        if (expectedPreserved > 0)
        {
            ModuleSigningPreservedSignature signature = Assert.Single(evidence.PreservedThirdPartySignatures);
            Assert.Equal("CN=Vendor", signature.Subject);
            Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", signature.Thumbprint);
        }
    }

    [Fact]
    public void SigningSkipsUnavailablePackageFilesOutsideItsSelection()
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        var result = RunExistingSignatureHarness(
            overwrite: false, sameSigner: false, timestamped: true, includeUnselectedEntries: true);

        Assert.Equal(0, result.Attempted);
        Assert.Equal("CN=Vendor", Assert.Single(result.PreservedThirdPartySignatures).Subject);
    }

    [Theory]
    [InlineData(false, 0, 259)]
    [InlineData(true, 1, 260)]
    [InlineData(true, 1, 261)]
    [InlineData(false, 0, 300)]
    public void SigningUsesNativeLiteralPathButReportsCanonicalFile(bool overwrite, int expectedResigned, int length)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var result = RunExistingSignatureHarness(
            overwrite, sameSigner: true, timestamped: true, targetLength: length);

        Assert.Equal(expectedResigned, result.Resigned);
        string path = Assert.Single(result.VerifiedFilePaths);
        Assert.Equal(length, path.Length);
        Assert.Contains("[release]", path, StringComparison.Ordinal);
        Assert.False(path.StartsWith(@"\\?\", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SigningFailureStopsBatchAndReportsEveryUnfulfilledFile(
        bool includePrecheckFailure,
        bool returnFailedStatus)
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        var evidence = RunSigningProviderFailureHarness(
            includePrecheckFailure: includePrecheckFailure,
            includeNonCompatibilitySigningFailure: returnFailedStatus);

        Assert.Equal(includePrecheckFailure ? 0 : 1, evidence.Summary.Attempted);
        Assert.Equal(12, evidence.Summary.Failed);
        Assert.False(evidence.Summary.Success);
        Assert.Equal(includePrecheckFailure ? 1 : 0, evidence.Summary.PrecheckFailure);
        Assert.Equal(includePrecheckFailure || returnFailedStatus ? 0 : 1, evidence.Summary.SigningException);
        Assert.Equal(0, evidence.Summary.SignedTotal);
        Assert.Empty(evidence.Summary.VerifiedFilePaths);
        Assert.Equal(evidence.PackageFilePaths.OrderBy(path => path), evidence.Summary.FailedFilePaths.OrderBy(path => path));
        Assert.Equal(includePrecheckFailure ? 0 : 1, evidence.SigningCallCount);
        Assert.Equal(11, evidence.Summary.FailedFiles.Count(failure => failure.Contains(
            "not attempted because signing stopped after a failure",
            StringComparison.Ordinal)));
        Assert.Contains(evidence.Summary.FailedFiles, failure => failure.Contains(
            includePrecheckFailure || returnFailedStatus ? "HashMismatch" : "hardware provider unavailable", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CertificateLookupFallsBackToLocalMachineWhenCurrentUserCopyIsUnsuitable(
        bool currentUserHasPrivateKey,
        bool currentUserHasCodeSigningEku)
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        var evidence = RunSigningProviderFailureHarness(
            includePrecheckFailure: false,
            includeNonCompatibilitySigningFailure: false,
            currentUserHasPrivateKey,
            currentUserHasCodeSigningEku,
            currentUserHasEkuRestriction: true);

        Assert.Equal(2, evidence.CertificateLookupPaths.Length);
        Assert.Contains("Cert:\\CurrentUser\\My", evidence.CertificateLookupPaths[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cert:\\LocalMachine\\My", evidence.CertificateLookupPaths[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CertificateLookupAcceptsCurrentUserCopyWithoutEkuRestriction()
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        var evidence = RunSigningProviderFailureHarness(
            includePrecheckFailure: false,
            includeNonCompatibilitySigningFailure: false,
            currentUserHasPrivateKey: true,
            currentUserHasCodeSigningEku: false,
            currentUserHasEkuRestriction: false);

        var lookupPath = Assert.Single(evidence.CertificateLookupPaths);
        Assert.Contains("Cert:\\CurrentUser\\My", lookupPath, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0x00080000)]
    [InlineData(0x00100000)]
    [InlineData(0x00180000)]
    public void CloudPlacementAttributesAreClearedBeforeSigning(int cloudAttribute)
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        FileAttributes stagedAttributes = FileAttributes.Archive | (FileAttributes)cloudAttribute;
        var evidence = RunSigningProviderFailureHarness(
            includePrecheckFailure: false,
            includeNonCompatibilitySigningFailure: false,
            signingSucceeds: true,
            signingTargetAttributes: stagedAttributes);

        Assert.Equal(12, evidence.Summary.SignedNew);
        Assert.Equal(0, evidence.Summary.Failed);
        Assert.Equal(12, evidence.SigningCallCount);
        Assert.Equal(12, evidence.Summary.VerifiedFilePaths.Length);
        Assert.All(evidence.SigningTargetAttributes, attributes =>
        {
            Assert.Equal(0, attributes & cloudAttribute);
            Assert.NotEqual(0, attributes & (int)FileAttributes.Archive);
        });
    }

    [Fact]
    public void ReturnedUnknownErrorStopsWithoutRetryEvenWhenNextCallWouldSucceed()
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;

        const int pinnedAttribute = 0x00080000;
        var evidence = RunSigningProviderFailureHarness(
            includePrecheckFailure: false,
            includeNonCompatibilitySigningFailure: false,
            signingSucceeds: true,
            signingTargetAttributes: FileAttributes.Archive | (FileAttributes)pinnedAttribute,
            resultFailuresBeforeSuccess: 1);

        Assert.Equal(0, evidence.Summary.SignedNew);
        Assert.Equal(12, evidence.Summary.Failed);
        Assert.Equal(1, evidence.Summary.Attempted);
        Assert.Equal(1, evidence.Summary.UnknownError);
        Assert.Equal(0, evidence.Summary.SigningException);
        Assert.Equal(1, evidence.SigningCallCount);
        Assert.Empty(evidence.Summary.VerifiedFilePaths);
        Assert.Equal(evidence.PackageFilePaths.OrderBy(path => path), evidence.Summary.FailedFilePaths.OrderBy(path => path));
        Assert.All(evidence.SigningTargetAttributes, attributes =>
        {
            Assert.Equal(0, attributes & pinnedAttribute);
            Assert.NotEqual(0, attributes & (int)FileAttributes.Archive);
        });
        Assert.Equal(11, evidence.Summary.FailedFiles.Count(failure => failure.Contains(
            "not attempted because signing stopped after a failure", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(1, "none", 2)]
    [InlineData(3, "none", 2)]
    [InlineData(1, "package", 1)]
    [InlineData(3, "package", 1)]
    [InlineData(1, "different-policy", 2)]
    [InlineData(1, "deleted", 2)]
    [InlineData(1, "rebuilt", 2)]
    [InlineData(1, "wrong-signer", 1)]
    [InlineData(1, "missing-timestamp", 1)]
    public void ModuleSigning_ReusesOnlyIdenticalUnsignedBinaryTargets(int workers, string source, int calls)
    {
        if (!OperatingSystem.IsWindows()) return;
        var evidence = RunSigningProviderFailureHarness(false, false, signingSucceeds: true, binaries: true, workers: workers, source: source);
        Assert.Equal(calls, evidence.SigningCallCount);
        if (source is "wrong-signer" or "missing-timestamp")
        {
            Assert.True(evidence.Summary.Failed > 0);
            Assert.Contains(evidence.Summary.FailedFiles, failure => failure.Contains("Cannot reuse binary"));
            return;
        }
        Assert.Empty(evidence.Summary.FailedFiles);
        Assert.Equal(0, evidence.Summary.Failed);
        Assert.Equal(12, evidence.Summary.SignedNew);
    }

    private static (
        ModuleSigningResult Summary,
        int SigningCallCount,
        string[] PackageFilePaths,
        string[] CertificateLookupPaths,
        int[] SigningTargetAttributes)
        RunSigningProviderFailureHarness(
            bool includePrecheckFailure,
            bool includeNonCompatibilitySigningFailure,
            bool currentUserHasPrivateKey = true,
            bool currentUserHasCodeSigningEku = true,
            bool currentUserHasEkuRestriction = true,
            bool signingSucceeds = false,
            FileAttributes? signingTargetAttributes = null,
            int resultFailuresBeforeSuccess = 0, bool binaries = false, int workers = 1, string source = "none")
    {
        var rootPath = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N"))).FullName;
        var packageFileListPath = Path.Combine(rootPath, "package-files.txt");
        var callLogPath = Path.Combine(rootPath, "signing-calls.txt");
        var signingAttributeLogPath = Path.Combine(rootPath, "signing-attributes.txt");
        var certificateLookupLogPath = Path.Combine(rootPath, "certificate-lookups.txt");
        try
        {
            var packageFilePaths = Enumerable.Range(1, 12)
                .Select(index => Path.Combine(rootPath, $"File{index:D2}.{(binaries ? "dll" : "ps1")}"))
                .ToArray();
            foreach (var path in packageFilePaths)
            {
                File.WriteAllText(path, binaries && path == packageFilePaths[0] ? "distinct" : "# test");
                if (signingTargetAttributes.HasValue)
                    File.SetAttributes(path, signingTargetAttributes.Value);
            }
            if (binaries) new FileInfo(packageFilePaths[^1]).IsReadOnly = true;
            File.WriteAllLines(packageFileListPath, packageFilePaths);

            var script = EmbeddedScripts.Load("Scripts/Signing/Sign-Module.ps1");
            string inventory = "", digest = "";
            if (source != "none")
            {
                var cache = new SignedFileCache();
                var package = Path.Combine(rootPath, "package.dll");
                File.WriteAllText(package, "# test");
                const string certificate = "0123456789ABCDEF";
                string policy = AuthenticodeSigningService.WindowsPolicy(certificate, "SHA256", "All",
                    "http://timestamp.digicert.com", SigningRecoverySettings.Timestamp(null), true);
                cache.Sign(package, policy, path => { File.AppendAllText(path, "-signed"); return path; }, path => path, out _);
                var bytes = ModuleSigningReceipts.PackageInventory([cache], certificate,
                    new SigningOptionsConfiguration { OverwriteSigned = source != "different-policy" });
                if (bytes != null)
                {
                    inventory = Path.Combine(rootPath, "inventory.json");
                    File.WriteAllBytes(inventory, bytes);
                    digest = SignedFileCache.Digest(inventory);
                    if (source == "deleted") File.Delete(package);
                    if (source == "rebuilt") File.WriteAllText(package, "different-signed");
                }
            }
            var includeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(binaries ? "*.dll" : "*.ps1"));
            var precheckFailurePath = includePrecheckFailure ? packageFilePaths[0] : string.Empty;
            var harness = $$"""
                $scriptText = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(script))}}'))
                $rootPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(rootPath))}}'))
                $packageFileListPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(packageFileListPath))}}'))
                $callLogPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(callLogPath))}}'))
                $signingAttributeLogPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(signingAttributeLogPath))}}'))
                $certificateLookupLogPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(certificateLookupLogPath))}}'))
                $precheckFailurePath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(precheckFailurePath))}}'))
                $includeNonCompatibilitySigningFailure = [Convert]::ToBoolean('{{includeNonCompatibilitySigningFailure}}')
                $currentUserHasPrivateKey = [Convert]::ToBoolean('{{currentUserHasPrivateKey}}')
                $currentUserHasCodeSigningEku = [Convert]::ToBoolean('{{currentUserHasCodeSigningEku}}')
                $currentUserHasEkuRestriction = [Convert]::ToBoolean('{{currentUserHasEkuRestriction}}')
                $signingSucceeds = [Convert]::ToBoolean('{{signingSucceeds}}')
                $resultFailuresBeforeSuccess = [Convert]::ToInt32('{{resultFailuresBeforeSuccess}}')
                $script:firstSigningCall = $true
                $script:signingCallNumber = 0
                function Get-Item {
                  [CmdletBinding()]
                  param([string]$LiteralPath)
                  [IO.File]::AppendAllText($certificateLookupLogPath, $LiteralPath + [Environment]::NewLine)
                  $isCurrentUser = $LiteralPath -like 'Cert:\CurrentUser\My\*'
                  [pscustomobject]@{
                    Thumbprint = '0123456789ABCDEF'
                    NotBefore = [DateTime]::Now.AddDays(-1)
                    NotAfter = [DateTime]::Now.AddDays(1)
                    HasPrivateKey = if ($isCurrentUser) { $currentUserHasPrivateKey } else { $true }
                    Extensions = if ($isCurrentUser -and -not $currentUserHasEkuRestriction) {
                      @()
                    } else {
                      @([pscustomobject]@{
                        EnhancedKeyUsages = if (-not $isCurrentUser -or $currentUserHasCodeSigningEku) {
                          @([pscustomobject]@{ Value = '1.3.6.1.5.5.7.3.3' })
                        } else {
                          @([pscustomobject]@{ Value = '1.3.6.1.5.5.7.3.1' })
                        }
                      })
                    }
                  }
                }
                function Get-AuthenticodeSignature {
                  [CmdletBinding()]
                  param([Alias('LiteralPath')][string]$FilePath)
                  if ([IO.File]::ReadAllText($FilePath).EndsWith('-signed')) {
                    $identity = if ('{{source}}' -eq 'wrong-signer') { 'OTHER' } else { '0123456789ABCDEF' }
                    $timestamp = if ('{{source}}' -ne 'missing-timestamp') { 'tsa' }
                    return [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{Thumbprint=$identity}; TimeStamperCertificate = $timestamp }
                  }
                  $status = if ($FilePath -eq $precheckFailurePath) { 'HashMismatch' } else { 'NotSigned' }
                  [pscustomobject]@{ Status = $status; SignerCertificate = $null }
                }
                function Set-AuthenticodeSignature {
                  [CmdletBinding()]
                  param(
                    [Alias('LiteralPath')][string]$FilePath,
                    [object]$Certificate,
                    [string]$TimestampServer,
                    [object]$IncludeChain,
                    [string]$HashAlgorithm,
                    [switch]$Force
                  )
                  [IO.File]::AppendAllText($callLogPath, 'x')
                  [IO.File]::AppendAllText(
                    $signingAttributeLogPath,
                    ([int][IO.File]::GetAttributes($FilePath)).ToString() + [Environment]::NewLine)
                  $script:signingCallNumber++
                  if ($script:signingCallNumber -le $resultFailuresBeforeSuccess) {
                    return [pscustomobject]@{
                      Status = 'UnknownError'
                      StatusMessage = 'Access was denied because of a security violation.'
                    }
                  }
                  if ($signingSucceeds -and $FilePath.EndsWith('.dll')) {
                    [IO.File]::AppendAllText($FilePath, '-signed')
                    return [pscustomobject]@{Status='Valid'; SignerCertificate=$Certificate; TimeStamperCertificate='tsa'}
                  }
                  if ($signingSucceeds) {
                    return [pscustomobject]@{ Status = 'Valid'; StatusMessage = '' }
                  }
                  if ($includeNonCompatibilitySigningFailure -and $script:firstSigningCall) {
                    $script:firstSigningCall = $false
                    return [pscustomobject]@{ Status = 'HashMismatch'; StatusMessage = 'file is not retryable' }
                  }
                  throw 'hardware provider unavailable'
                }
                function Start-Sleep { param([int]$Milliseconds) }
                if ({{workers}} -gt 1) {
                    $module = Join-Path $rootPath 'TestSigning.psm1'
                    @'
                function Set-AuthenticodeSignature {
                  [CmdletBinding()]param([string]$LiteralPath,$Certificate,$TimestampServer,$IncludeChain,$HashAlgorithm,[switch]$Force)
                  [IO.File]::AppendAllText((Join-Path $PSScriptRoot 'signing-calls.txt'),'x')
                  [IO.File]::AppendAllText($LiteralPath,'-signed')
                  [pscustomobject]@{Status='Valid';SignerCertificate=$Certificate;TimeStamperCertificate='tsa'}
                }
                '@ | Set-Content -LiteralPath $module
                    Import-Module $module -Force -ErrorAction Stop
                }
                & ([scriptblock]::Create($scriptText)) `
                  -RootPath $rootPath `
                  -PackageFileListPath $packageFileListPath `
                  -IncludeB64 '{{includeB64}}' `
                  -ExcludeB64 '' `
                  -Thumbprint '0123456789ABCDEF' `
                  -PfxPath '' `
                  -PfxBase64 '' `
                  -PfxPassword '' `
                  -VerifiedInventory '{{inventory.Replace("'", "''")}}' `
                  -InventoryDigest '{{digest}}' `
                  -Parallelism '{{workers}}' `
                  -OverwriteSigned '{{(binaries ? "1" : "0")}}'
                """;

            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.AddScript(harness);
            var output = powerShell.Invoke().Select(item => item.ToString()).ToArray();
            if (binaries)
            {
                var duplicate = new FileInfo(packageFilePaths[^1]);
                try
                {
                    Assert.True(duplicate.IsReadOnly);
                    Assert.Equal(source is "wrong-signer" or "missing-timestamp" ? "# test" : "# test-signed",
                        File.ReadAllText(duplicate.FullName));
                }
                finally { duplicate.IsReadOnly = false; }
            }

            var summaryLine = Assert.Single(output, line => line.StartsWith("PFSIGN::SUMMARY::", StringComparison.Ordinal));
            var summaryJson = Encoding.UTF8.GetString(Convert.FromBase64String(summaryLine["PFSIGN::SUMMARY::".Length..]));
            var summary = JsonSerializer.Deserialize<ModuleSigningResult>(
                summaryJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            Assert.NotNull(summary);
            return (
                summary!,
                File.Exists(callLogPath) ? File.ReadAllText(callLogPath).Length : 0,
                packageFilePaths,
                File.ReadAllLines(certificateLookupLogPath),
                File.Exists(signingAttributeLogPath)
                    ? File.ReadAllLines(signingAttributeLogPath).Select(int.Parse).ToArray()
                    : Array.Empty<int>());
        }
        finally
        {
            try { Directory.Delete(rootPath, recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("UnknownError", "Preserve", false, 0, 0)]
    [InlineData("UnknownError", "RequireSigned", false, 1, 0)]
    [InlineData("UnknownError", "Preserve", true, 1, 0)]
    [InlineData("HashMismatch", "Preserve", false, 1, 0)]
    [InlineData("NotSigned", "Preserve", false, 0, 0)]
    [InlineData("NotSigned", "SignUnsigned", false, 0, 1)]
    [InlineData("NotSigned", "RequireSigned", false, 1, 0)]
    [InlineData("Valid", "ReplaceVendor", false, 0, 1)]
    public void BundledDependencyPolicySeparatesIntegrityFromTrust(
        string status, string policy, bool corrupt, int failed, int attempted)
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = RunExistingSignatureHarness(true, false, true,
            dependencyStatus: status, policy: policy, corrupt: corrupt);
        Assert.Equal(failed, result.Failed);
        Assert.Equal(attempted, result.Attempted);
        if (failed == 0 && attempted == 0)
        {
            Assert.Single(result.PreservedDependencyPaths);
            Assert.Empty(result.VerifiedFilePaths);
        }
        if (failed == 1 && !corrupt && status == "UnknownError")
            Assert.Contains("Untrusted root", Assert.Single(result.FailedFiles));
    }

    [Fact]
    public void CustomDependencyRootEnforcesDeclaredOwnership()
    {
        if (!OperatingSystem.IsWindows()) return;
        var normal = RunExistingSignatureHarness(true, false, false, dependencyStatus: "NotSigned", customRoot: true);
        Assert.Single(normal.PreservedDependencyPaths);
        Assert.Equal(0, normal.Attempted);
        var strict = RunExistingSignatureHarness(true, false, false, dependencyStatus: "NotSigned",
            selection: "Supplemental", policy: "RequireSigned", customRoot: true);
        Assert.Equal(1, strict.PrecheckFailure);
        Assert.Equal(0, strict.Attempted);
    }

    [Theory]
    [InlineData("Preserve", 0, 1, 0)]
    [InlineData("RequireSigned", 1, 0, 0)]
    [InlineData("SignUnsigned", 0, 0, 1)]
    public void SupplementalFileBelowVersionRootUsesFullDestination(string policy, int failed, int preserved, int signed)
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = RunExistingSignatureHarness(true, false, false, dependencyStatus: "NotSigned",
            selection: "Supplemental", policy: policy, nestedRoot: true);
        Assert.Equal(failed, result.PrecheckFailure);
        Assert.Equal(preserved, result.PreservedDependencyPaths.Length);
        Assert.Equal(signed, result.SignedNew);
        Assert.Equal(signed, result.Attempted);
    }

    [Fact]
    public void MandatoryLoadedContentSignsUnsignedDependencyAndHonorsExplicitTrustEnforcement()
    {
        if (!OperatingSystem.IsWindows()) return;
        var normal = RunExistingSignatureHarness(true, false, false, dependencyStatus: "NotSigned", selection: "Loaded");
        Assert.Equal(1, normal.SignedNew);
        Assert.Empty(normal.PreservedDependencyPaths);
        var strict = RunExistingSignatureHarness(true, false, false, dependencyStatus: "NotSigned",
            selection: "Loaded", policy: "RequireSigned");
        Assert.Equal(1, strict.PrecheckFailure);
        Assert.Equal(0, strict.Attempted);
    }

    [Fact]
    public void SupplementalSelectionWithNoSignableFilesIsAnEmptySuccess()
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = RunExistingSignatureHarness(false, false, false, emptySupplement: true);
        Assert.True(result.Success);
        Assert.Equal(0, result.TotalMatched);
        Assert.Empty(result.VerifiedFilePaths);
    }

    private static ModuleSigningResult RunExistingSignatureHarness(
        bool overwrite, bool sameSigner, bool timestamped, bool includeUnselectedEntries = false, int targetLength = 0,
        string? dependencyStatus = null, string policy = "Preserve", bool corrupt = false, bool emptySupplement = false, string selection = "Package", bool customRoot = false, bool nestedRoot = false, bool openSigner = false, bool readOnly = false, bool failTimestamp = false)
    {
        string rootPath = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N"))).FullName;
        string fileDirectory = rootPath;
        if (targetLength > 0)
        {
            string parent = Path.Combine(rootPath, "[release]");
            int padding = targetLength - Path.Combine(parent, "Vendor.ps1").Length - 1;
            fileDirectory = Path.Combine(parent, new string('a', padding));
        }
        string packageFilePath = Path.Combine(fileDirectory, "Vendor.ps1");
        string vendorThumbprint = new string('A', 40);
        if (dependencyStatus != null)
        {
            fileDirectory = Path.Combine(rootPath, "Files", "Modules", "MicrosoftTeams", "7.8.0", "_manifest", "spdx_2.2");
            if (nestedRoot) fileDirectory = Path.Combine(rootPath, "Modules", "Foo", "1.0", "bin");
            if (customRoot) fileDirectory = Path.Combine(rootPath, "ThirdParty", "Vendor");
            packageFilePath = Path.Combine(fileDirectory, dependencyStatus == "NotSigned" ? "Vendor.dll" : "manifest.cat");
        }
        string packageFileListPath = Path.Combine(rootPath, "package-files.txt");
        try
        {
            Directory.CreateDirectory(fileDirectory);
            File.WriteAllText(packageFilePath, "# test");
            if (dependencyStatus == "UnknownError")
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=Fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                vendorThumbprint = cert.Thumbprint;
                var cms = new SignedCms(new ContentInfo(new Oid("1.3.6.1.4.1.311.10.1"), new byte[] { 0x30, 0x00 }));
                cms.ComputeSignature(new CmsSigner(cert) { IncludeOption = X509IncludeOption.EndCertOnly });
                byte[] bytes = cms.Encode();
                if (corrupt) bytes[^1] ^= 1;
                File.WriteAllBytes(packageFilePath, bytes);
            }
            if (readOnly) File.SetAttributes(packageFilePath, FileAttributes.ReadOnly);
            byte[] original = File.ReadAllBytes(packageFilePath);
            var packageEntries = new List<string> { packageFilePath };
            if (includeUnselectedEntries)
            {
                packageEntries.Add(Path.Combine(rootPath, "Formats.format.ps1xml"));
                packageEntries.Add(Path.Combine(rootPath, "Files", "Modules", "Vendor", "Vendor.ps1"));
            }
            File.WriteAllLines(packageFileListPath, packageEntries);
            string script = EmbeddedScripts.Load("Scripts/Signing/Sign-Module.ps1");
            string includeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(emptySupplement ? "*.cat" : dependencyStatus == null ? "*.ps1" : "*"));
            string excludeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(dependencyStatus == null ? "Modules" : "unused"));
            string harness = $$"""
                $scriptText = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(script))}}'))
                $rootPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(nestedRoot ? fileDirectory : rootPath))}}'))
                $packageFileListPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(packageFileListPath))}}'))
                $dependencyRootsPath = ''
                if ([Convert]::ToBoolean('{{customRoot}}')) {
                  $dependencyRootsPath = [IO.Path]::Combine($rootPath, 'dependencies.txt')
                  [IO.File]::WriteAllText($dependencyRootsPath, [IO.Path]::Combine($rootPath, 'ThirdParty', 'Vendor'))
                }
                if ([Convert]::ToBoolean('{{openSigner}}')) {
                  $scriptText = $scriptText.Replace('$native = $IsWindows -or $PSVersionTable.PSVersion.Major -le 5', '$native = $false')
                  function Get-OpenAuthenticodeSignature {
                    [CmdletBinding()] param([string]$LiteralPath)
                    [pscustomobject]@{ Certificate = (Get-Item -LiteralPath $LiteralPath) }
                  }
                  function Set-OpenAuthenticodeSignature {
                    [CmdletBinding()] param($LiteralPath, $Certificate, $TimeStampServer, $IncludeOption, $HashAlgorithm)
                    if (!$TimeStampServer) { throw 'Expected a timestamp request' }
                  }
                }
                $sameSigner = [Convert]::ToBoolean('{{sameSigner}}')
                $timestamped = [Convert]::ToBoolean('{{timestamped}}')
                function Get-ChildItem { [pscustomobject]@{FullName='Invoke-TestTimestamp'} }
                function Invoke-TestTimestamp {
                  if ($args[0] -ne 'timestamp') { throw 'Unexpected operation' }
                  if ([IO.FileInfo]::new($args[-1]).IsReadOnly) { throw 'Timestamp target still read-only' }
                  if ([Convert]::ToBoolean('{{failTimestamp}}')) { return }
                  $script:timestamped = $true
                }
                function Get-Item {
                  [CmdletBinding()]
                  param([string]$LiteralPath)
                  [pscustomobject]@{
                    Thumbprint = 'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB'
                    Subject = 'CN=Publisher'
                    NotBefore = [DateTime]::Now.AddDays(-1)
                    NotAfter = [DateTime]::Now.AddDays(1)
                    HasPrivateKey = $true
                    Extensions = @()
                  }
                }
                function Get-AuthenticodeSignature {
                  [CmdletBinding()]
                  param([string]$LiteralPath)
                  if (${{(targetLength >= 260 ? "true" : "false")}} -and -not $LiteralPath.StartsWith('\\?\')) {
                    throw 'Long files must use an extended Windows path.'
                  }
                  [pscustomobject]@{
                    Status = '{{dependencyStatus ?? "Valid"}}'
                    StatusMessage = 'Untrusted root'
                    SignerCertificate = [pscustomobject]@{
                      Thumbprint = $(if ($sameSigner) { 'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB' } else { '{{vendorThumbprint}}' })
                      Subject = 'CN=Vendor'
                    }
                    TimeStamperCertificate = $(if ($timestamped) { [pscustomobject]@{ Subject = 'CN=Timestamp fixture' } } else { $null })
                  }
                }
                function Set-AuthenticodeSignature {
                  [CmdletBinding()]
                  param(
                    [string]$LiteralPath,
                    [object]$Certificate,
                    [string]$TimestampServer,
                    [object]$IncludeChain,
                    [string]$HashAlgorithm,
                    [switch]$Force
                  )
                  if (${{(targetLength >= 260 ? "true" : "false")}} -and -not $LiteralPath.StartsWith('\\?\')) {
                    throw 'Long files must use an extended Windows path.'
                  }
                  if ([IO.FileInfo]::new($LiteralPath).IsReadOnly -and !$Force) { throw 'Read-only target requires Force' }
                  if ($sameSigner -and !$timestamped -and !$Force) { throw 'Unexpected new signature' }
                  [pscustomobject]@{ Status = 'Valid'; StatusMessage = '' }
                }
                & ([scriptblock]::Create($scriptText)) `
                  -RootPath $rootPath `
                  -PackageFileListPath $packageFileListPath `
                  -IncludeB64 '{{includeB64}}' `
                  -ExcludeB64 '{{excludeB64}}' `
                  -Thumbprint 'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB' `
                  -PfxPath '' `
                  -PfxBase64 '' `
                  -PfxPassword '' `
                  -DependencyRootsPath $dependencyRootsPath `
                  -SelectionKind '{{selection}}' `
                  -AllowEmpty '{{(emptySupplement ? "1" : "0")}}' `
                  -DependencyPolicy '{{policy}}' `
                  -OverwriteSigned '{{(overwrite ? "1" : "0")}}'
                """;

            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.AddScript(harness);
            string summaryLine = powerShell.Invoke().Select(item => item.ToString())
                .Single(line => line.StartsWith("PFSIGN::SUMMARY::", StringComparison.Ordinal));
            Assert.Empty(powerShell.Streams.Error);
            Assert.Equal(original, File.ReadAllBytes(packageFilePath));
            if (readOnly) Assert.True(new FileInfo(packageFilePath).IsReadOnly);
            string summaryJson = Encoding.UTF8.GetString(
                Convert.FromBase64String(summaryLine["PFSIGN::SUMMARY::".Length..]));
            return JsonSerializer.Deserialize<ModuleSigningResult>(
                       summaryJson,
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new InvalidOperationException("Signing summary was not produced.");
        }
        finally
        {
            if (readOnly && File.Exists(packageFilePath)) File.SetAttributes(packageFilePath, FileAttributes.Normal);
            try { Directory.Delete(rootPath, recursive: true); } catch { /* best effort */ }
        }
    }
}
