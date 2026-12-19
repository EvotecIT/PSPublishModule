using System.Management.Automation;

namespace PowerForge.Tests;

public sealed class TimestampSigningTests
{
    [Theory]
    [InlineData(null, " default ", "default")]
    [InlineData(" ", "default", "default")]
    [InlineData(" explicit ", "default", "explicit")]
    [InlineData(null, null, null)]
    public void RecoveryOptionsPreferExplicitSettings(string? value, string? environment, string? expected)
        => Assert.Equal(expected, SigningRecoverySettings.Resolve(value, environment));

    [Theory]
    [InlineData("http://backup.test")]
    [InlineData("https://user:password@backup.test")]
    [InlineData("invalid")]
    public void RejectsUnsafeFallbackBeforeSigning(string url)
        => Assert.Throws<ArgumentException>(() => SigningRecoverySettings.Timestamp(url));

    [Theory]
    [InlineData("Valid", "expected", 1, 1, true)]
    [InlineData("Valid", "expected", 2, 2, true)]
    [InlineData("Valid", "expected", 3, 2, false)]
    [InlineData("Valid", "other", 1, 0, false)]
    [InlineData("UnknownError", "expected", 1, 0, false)]
    public void TimestampOnlyRecoveryChecksSignerAndNeverCallsPrivateKey(
        string status, string signer, int successAt, int attempts, bool success)
    {
        using var ps = PowerShell.Create();
        var script = EmbeddedScripts.Load("Scripts/Signing/Repair-Timestamp.ps1");
        ps.AddScript($$$"""
            $ErrorActionPreference = 'Stop'
            $script:attempts = 0
            function Get-ChildItem { [pscustomobject]@{FullName='Invoke-TestTimestamp'} }
            function Invoke-TestTimestamp {
                if ($args[0] -ne 'timestamp' -or $args[1] -ne '/tr' -or $args[4] -ne 'SHA256') { throw 'Unexpected operation' }
                if ($script:attempts -eq 1 -and $args[2] -ne 'https://backup.test/') { throw 'Wrong fallback' }
                $script:attempts++
            }
            function Get-AuthenticodeSignature {
                [pscustomobject]@{ Status='Valid'; SignerCertificate=@{Thumbprint='expected'}; TimeStamperCertificate=($script:attempts -ge {{{successAt}}}) }
            }
            $sig = [pscustomobject]@{Status='{{{status}}}'; SignerCertificate=@{Thumbprint='{{{signer}}}'} }
            try {
                $result = & {
            {{{script}}}
                } $sig 'fixture.dll' 'expected' 'https://primary.test' 'https://backup.test'
                [bool]$result.TimeStamperCertificate
            } catch {
                if ($_.Exception.Message -notmatch '^(Cannot timestamp an unexpected signer|Missing timestamp after)') { throw }
                $false
            }
            $script:attempts
            """);
        var output = ps.Invoke();
        Assert.Empty(ps.Streams.Error);
        Assert.Equal(2, output.Count);
        Assert.Equal(success, output[0].BaseObject);
        Assert.Equal(attempts, output[1].BaseObject);
    }
}
