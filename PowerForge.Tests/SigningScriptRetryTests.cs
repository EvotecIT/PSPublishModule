using System.Text;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class SigningScriptRetryTests
{
    [Theory]
    [InlineData(false, false, false, 1, 0, 0, 1)]
    [InlineData(true, false, false, 0, 1, 1, 0)]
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
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void SigningUsesNativeLiteralPathButReportsCanonicalFile(bool overwrite, int expectedResigned)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var result = RunExistingSignatureHarness(
            overwrite, sameSigner: false, timestamped: true, useLongBracketPath: true);

        Assert.Equal(expectedResigned, result.Resigned);
        string path = Assert.Single(result.VerifiedFilePaths);
        Assert.True(path.Length >= 260);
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

        Assert.Equal(1, evidence.Summary.Attempted);
        Assert.Equal(12, evidence.Summary.Failed);
        Assert.False(evidence.Summary.Success);
        Assert.Equal(includePrecheckFailure ? 1 : 0, evidence.Summary.PrecheckFailure);
        Assert.Equal(returnFailedStatus ? 0 : 1, evidence.Summary.SigningException);
        Assert.Equal(0, evidence.Summary.SignedTotal);
        Assert.Empty(evidence.Summary.VerifiedFilePaths);
        Assert.Equal(evidence.PackageFilePaths.OrderBy(path => path), evidence.Summary.FailedFilePaths.OrderBy(path => path));
        Assert.Equal(1, evidence.SigningCallCount);
        Assert.Equal(includePrecheckFailure ? 10 : 11, evidence.Summary.FailedFiles.Count(failure => failure.Contains(
            "not attempted because signing stopped after a failure",
            StringComparison.Ordinal)));
        Assert.Contains(evidence.Summary.FailedFiles, failure => failure.Contains(
            returnFailedStatus ? "HashMismatch" : "hardware provider unavailable", StringComparison.Ordinal));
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
            int resultFailuresBeforeSuccess = 0)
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
                .Select(index => Path.Combine(rootPath, $"File{index:D2}.ps1"))
                .ToArray();
            foreach (var path in packageFilePaths)
            {
                File.WriteAllText(path, "# test");
                if (signingTargetAttributes.HasValue)
                    File.SetAttributes(path, signingTargetAttributes.Value);
            }
            File.WriteAllLines(packageFileListPath, packageFilePaths);

            var script = EmbeddedScripts.Load("Scripts/Signing/Sign-Module.ps1");
            var includeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("*.ps1"));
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
                & ([scriptblock]::Create($scriptText)) `
                  -RootPath $rootPath `
                  -PackageFileListPath $packageFileListPath `
                  -IncludeB64 '{{includeB64}}' `
                  -ExcludeB64 '' `
                  -Thumbprint '0123456789ABCDEF' `
                  -PfxPath '' `
                  -PfxBase64 '' `
                  -PfxPassword '' `
                  -OverwriteSigned '0'
                """;

            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.AddScript(harness);
            var output = powerShell.Invoke().Select(item => item.ToString()).ToArray();

            var summaryLine = Assert.Single(output, line => line.StartsWith("PFSIGN::SUMMARY::", StringComparison.Ordinal));
            var summaryJson = Encoding.UTF8.GetString(Convert.FromBase64String(summaryLine["PFSIGN::SUMMARY::".Length..]));
            var summary = JsonSerializer.Deserialize<ModuleSigningResult>(
                summaryJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            Assert.NotNull(summary);
            return (
                summary!,
                File.ReadAllText(callLogPath).Length,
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

    private static ModuleSigningResult RunExistingSignatureHarness(
        bool overwrite, bool sameSigner, bool timestamped, bool includeUnselectedEntries = false, bool useLongBracketPath = false)
    {
        string rootPath = Directory.CreateDirectory(Path.Combine(
            Path.GetTempPath(),
            "PowerForge.Tests",
            Guid.NewGuid().ToString("N"))).FullName;
        string fileDirectory = useLongBracketPath
            ? Path.Combine(rootPath, new string('a', Math.Max(1, 260 - rootPath.Length)), "[release]")
            : rootPath;
        string packageFilePath = Path.Combine(fileDirectory, "Vendor.ps1");
        string packageFileListPath = Path.Combine(rootPath, "package-files.txt");
        try
        {
            Directory.CreateDirectory(fileDirectory);
            File.WriteAllText(packageFilePath, "# test");
            var packageEntries = new List<string> { packageFilePath };
            if (includeUnselectedEntries)
            {
                packageEntries.Add(Path.Combine(rootPath, "Formats.format.ps1xml"));
                packageEntries.Add(Path.Combine(rootPath, "Files", "Modules", "Vendor", "Vendor.ps1"));
            }
            File.WriteAllLines(packageFileListPath, packageEntries);
            string script = EmbeddedScripts.Load("Scripts/Signing/Sign-Module.ps1");
            string includeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("*.ps1"));
            string excludeB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Modules"));
            string harness = $$"""
                $scriptText = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(script))}}'))
                $rootPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(rootPath))}}'))
                $packageFileListPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(packageFileListPath))}}'))
                $sameSigner = [Convert]::ToBoolean('{{sameSigner}}')
                $timestamped = [Convert]::ToBoolean('{{timestamped}}')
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
                  if (${{(useLongBracketPath ? "true" : "false")}} -and -not $LiteralPath.StartsWith('\\?\')) {
                    throw 'Long files must use an extended Windows path.'
                  }
                  [pscustomobject]@{
                    Status = 'Valid'
                    SignerCertificate = [pscustomobject]@{
                      Thumbprint = $(if ($sameSigner) { 'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB' } else { 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' })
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
                  if (${{(useLongBracketPath ? "true" : "false")}} -and -not $LiteralPath.StartsWith('\\?\')) {
                    throw 'Long files must use an extended Windows path.'
                  }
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
                  -OverwriteSigned '{{(overwrite ? "1" : "0")}}'
                """;

            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.AddScript(harness);
            string summaryLine = powerShell.Invoke().Select(item => item.ToString())
                .Single(line => line.StartsWith("PFSIGN::SUMMARY::", StringComparison.Ordinal));
            Assert.Empty(powerShell.Streams.Error);
            string summaryJson = Encoding.UTF8.GetString(
                Convert.FromBase64String(summaryLine["PFSIGN::SUMMARY::".Length..]));
            return JsonSerializer.Deserialize<ModuleSigningResult>(
                       summaryJson,
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new InvalidOperationException("Signing summary was not produced.");
        }
        finally
        {
            try { Directory.Delete(rootPath, recursive: true); } catch { /* best effort */ }
        }
    }
}
