using System.Text;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed class ModuleSigningProgressTests
{
    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 3)]
    public void SigningScript_StreamsReadRetriesAndStopsProgressAtSigningFailure(bool overwrite, bool failSigning, int failAt)
    {
        if (Path.DirectorySeparatorChar != '\\') return;
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var files = new[] { Path.Combine(root.FullName, "One.psm1"), Path.Combine(root.FullName, "Two.ps1"), Path.Combine(root.FullName, "Three.ps1") };
            foreach (var file in files) File.WriteAllText(file, "# signing progress fixture");
            string caller = Path.Combine(root.FullName, "Caller.ps1");
            File.WriteAllText(caller, "# retained caller outside the signing file list");
            var updates = new List<(int Completed, int Total, string Detail)>();
            var runner = new CallbackRunner(request =>
            {
                // Replace only external certificate/provider operations in the actual signing script.
                // No certificate store lookup, private key, network timestamp or real signing can run.
                var fixtures = $$"""
                function Get-Item {
                  [CmdletBinding()] param([string]$LiteralPath)
                  if ($LiteralPath -notlike 'Cert:*') { throw 'Unexpected metadata lookup' }
                  [pscustomobject]@{ HasPrivateKey=$true; Extensions=@(); Thumbprint='ABC'; NotBefore=[DateTime]::Now.AddDays(-1); NotAfter=[DateTime]::Now.AddDays(1) }
                }
                $script:readCalls=0
                function Get-AuthenticodeSignature {
                  [CmdletBinding()] param([Alias('LiteralPath')][string]$FilePath)
                  $script:readCalls++
                  if ($script:readCalls -eq 2) { throw 'Transient signature read failure' }
                  [pscustomobject]@{ Status='NotSigned'; SignerCertificate=$null }
                }
                $script:calls=0
                function Set-AuthenticodeSignature {
                  [CmdletBinding()] param([Alias('LiteralPath')][string]$FilePath,[object]$Certificate,[string]$TimestampServer,[object]$IncludeChain,[string]$HashAlgorithm,[switch]$Force)
                  $script:calls++
                  if ($script:calls -gt {{failAt}} -and ${{(failSigning ? "true" : "false")}}) { throw 'Signing continued after failure' }
                  [pscustomobject]@{Status=$(if($script:calls -eq {{failAt}} -and ${{(failSigning ? "true" : "false")}}){'UnknownError'}else{'Valid'});StatusMessage='fixture'}
                }
                function Start-Sleep { param([int]$Milliseconds) }
                """;
                var script = File.ReadAllText(request.ScriptPath!);
                script = script.Replace("$ErrorActionPreference = 'Stop'", fixtures + Environment.NewLine + "$ErrorActionPreference = 'Stop'");
                File.WriteAllText(request.ScriptPath!, script, new UTF8Encoding(true));
                return new PowerShellRunner().Run(request);
            });
            var operations = new PowerShellModulePipelineHostedOperations(runner, new NullLogger(), isWindows: true);
            ModuleSigningResult Sign() => operations.SignModuleOutput("Demo", root.FullName, files, ["*.psm1", "*.ps1"], [],
                new SigningOptionsConfiguration { CertificateThumbprint = "ABC", OverwriteSigned = overwrite },
                (completed, total, detail) => updates.Add((completed, total, detail)));
            ModuleSigningResult result;
            if (failSigning)
            {
                var failure = Assert.Throws<ModuleSigningException>(() => Sign());
                result = Assert.IsType<ModuleSigningResult>(failure.Result);
                Assert.Equal(failAt, result.Attempted);
                Assert.Equal(failAt - 1, result.SignedNew);
                Assert.Equal(4 - failAt, result.Failed);
                Assert.Equal(1, result.UnknownError);
                Assert.Equal(0, result.SigningException);
                Assert.Equal(files.Take(failAt - 1).OrderBy(path => path), result.VerifiedFilePaths.OrderBy(path => path));
                Assert.Equal(files.Skip(failAt - 1).OrderBy(path => path), result.FailedFilePaths.OrderBy(path => path));
                if (failAt == 2)
                    Assert.DoesNotContain(updates, update => update.Detail == "Signing and timestamping 3/3: Three.ps1");
                var completion = Assert.Single(updates, update => update.Detail.StartsWith("Signing stopped after a failure"));
                Assert.Equal(failAt, completion.Completed);
                Assert.Equal(3, completion.Total);
                Assert.Equal(failAt < 3 ? "Signing stopped after a failure; remaining files were not attempted" : "Signing stopped after a failure", completion.Detail);
            }
            else
            {
                result = Sign();
                Assert.Equal(3, result.SignedNew);
                Assert.Equal(3, result.Attempted);
                Assert.Equal(0, result.Failed);
                Assert.Contains(updates, update => update.Detail == "Signing and timestamping 3/3: Three.ps1");
            }
            Assert.Contains(updates, update => update.Detail.StartsWith("Loading signing certificate"));
            Assert.DoesNotContain(caller, result.VerifiedFilePaths);
            Assert.DoesNotContain(caller, result.FailedFilePaths);
            Assert.DoesNotContain(updates, update => update.Detail.Contains("Caller.ps1", StringComparison.Ordinal));
            Assert.Contains(updates, update => update.Detail.StartsWith("Checking existing signatures 3/3"));
            var retry = Assert.Single(updates, update => update.Detail.Contains("retry 2/15"));
            Assert.StartsWith("Get-AuthenticodeSignature:", retry.Detail);
            Assert.Equal(0, retry.Completed);
            Assert.Equal(0, retry.Total);
            Assert.Contains(updates, update => update.Completed == 1 && update.Total == 3 && update.Detail == "Signing and timestamping 2/3: Two.ps1");
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SigningScript_SignsFirstFileAloneThenTheRestConcurrently()
    {
        if (Path.DirectorySeparatorChar != '\\') return;
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var files = new[] { "One.ps1", "Two.ps1", "Three.ps1", "Four.ps1" }.Select(name => Path.Combine(root.FullName, name)).ToArray();
            foreach (var file in files) File.WriteAllText(file, "# parallel signing fixture");
            var calls = Directory.CreateDirectory(Path.Combine(root.FullName, "calls")).FullName;
            // The signing command comes from a module file, as the real cmdlet does, so worker
            // runspaces load it too. Each call records its start and end; nothing is really signed.
            var modulePath = Path.Combine(root.FullName, "FakeAuthenticode.psm1");
            File.WriteAllText(modulePath, $$"""
                function Set-AuthenticodeSignature {
                  param([Alias('LiteralPath')][string]$FilePath,[object]$Certificate,[string]$TimestampServer,[object]$IncludeChain,[string]$HashAlgorithm,[switch]$Force)
                  $log = Join-Path '{{calls}}' ([IO.Path]::GetFileName($FilePath))
                  [IO.File]::WriteAllText($log + '.start', [DateTime]::UtcNow.Ticks.ToString())
                  [Threading.Thread]::Sleep(300)
                  [IO.File]::WriteAllText($log + '.end', [DateTime]::UtcNow.Ticks.ToString())
                  [pscustomobject]@{ Status = 'Valid'; StatusMessage = 'fixture' }
                }
                Export-ModuleMember -Function Set-AuthenticodeSignature
                """);
            var runner = new CallbackRunner(request =>
            {
                var fixtures = $$"""
                function Get-Item {
                  [CmdletBinding()] param([string]$LiteralPath)
                  if ($LiteralPath -notlike 'Cert:*') { throw 'Unexpected metadata lookup' }
                  [pscustomobject]@{ HasPrivateKey=$true; Extensions=@(); Thumbprint='ABC'; NotBefore=[DateTime]::Now.AddDays(-1); NotAfter=[DateTime]::Now.AddDays(1) }
                }
                function Get-AuthenticodeSignature {
                  [CmdletBinding()] param([Alias('LiteralPath')][string]$FilePath)
                  [pscustomobject]@{ Status='NotSigned'; SignerCertificate=$null }
                }
                Import-Module '{{modulePath}}' -Force
                # Fixed here so POWERFORGE_SIGNING_PARALLELISM on the machine cannot make the run serial.
                $Parallelism = '4'
                """;
                var script = File.ReadAllText(request.ScriptPath!);
                script = script.Replace("$ErrorActionPreference = 'Stop'", fixtures + Environment.NewLine + "$ErrorActionPreference = 'Stop'");
                File.WriteAllText(request.ScriptPath!, script, new UTF8Encoding(true));
                return new PowerShellRunner().Run(request);
            });
            var operations = new PowerShellModulePipelineHostedOperations(runner, new NullLogger(), isWindows: true);

            var result = operations.SignModuleOutput("Demo", root.FullName, files, ["*.ps1"], [],
                new SigningOptionsConfiguration { CertificateThumbprint = "ABC" }, null);

            Assert.Equal(4, result.SignedNew);
            Assert.Equal(0, result.Failed);
            var spans = files.ToDictionary(
                file => Path.GetFileName(file),
                file =>
                {
                    var log = Path.Combine(calls, Path.GetFileName(file));
                    return (Start: long.Parse(File.ReadAllText(log + ".start")), End: long.Parse(File.ReadAllText(log + ".end")));
                });
            var first = spans["One.ps1"];
            Assert.All(spans.Where(span => span.Key != "One.ps1"), span => Assert.True(span.Value.Start >= first.End, $"{span.Key} started before the first file finished."));
            var rest = spans.Where(span => span.Key != "One.ps1").Select(span => span.Value).ToArray();
            Assert.Contains(rest, span => rest.Any(other => other != span && other.Start < span.End && span.Start < other.End));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Signing_StreamsMilestonesBeforeTheRequiredHostReturns()
    {
        var updates = new List<(int Completed, int Total, string Detail)>();
        var runner = new CallbackRunner(request =>
        {
            Assert.Equal(PowerShellHostRequirement.WindowsPowerShell, request.HostRequirement);
            Assert.False(request.PreferPwsh);
            Assert.NotNull(request.OutputLineReceived);
            request.OutputLineReceived!(Line(0, 0, "Loading signing certificate"));
            request.OutputLineReceived(Line(0, 2, "Signing and timestamping 1/2: Test.psm1"));
            request.OutputLineReceived("PFSIGN::PROGRESS::bad");
            request.OutputLineReceived("ordinary output");
            Assert.Contains(updates, update => update.Detail.Contains("1/2"));
            var summary = new ModuleSigningResult { Attempted = 2, SignedNew = 2 };
            return new PowerShellRunResult(0,
                "PFSIGN::SUMMARY::" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(summary))),
                string.Empty, "powershell.exe");
        });
        var operations = new PowerShellModulePipelineHostedOperations(runner, new NullLogger(), isWindows: true);
        var result = operations.SignModuleOutput("Demo", Path.GetTempPath(), ["Test.psm1"], ["*.psm1"], [],
            new SigningOptionsConfiguration { CertificateThumbprint = "synthetic-metadata-only" },
            (completed, total, detail) => updates.Add((completed, total, detail)));
        Assert.Equal(2, result.SignedNew);
        Assert.Contains(updates, update => update == (0, 2, "Signing and timestamping 1/2: Test.psm1"));
        Assert.DoesNotContain(updates, update => update.Detail.Contains("ordinary output"));
    }

    [Theory]
    [InlineData("PFSIGN::PROGRESS::-1:2:ZmlsZQ==")]
    [InlineData("PFSIGN::PROGRESS::3:2:ZmlsZQ==")]
    [InlineData("PFSIGN::PROGRESS::0:0:invalid base64")]
    public void Signing_RejectsMalformedMilestones(string line)
        => Assert.False(ModuleSigningProgressProtocol.TryParse(line, out _, out _, out _));

    private static string Line(int completed, int total, string detail)
        => $"PFSIGN::PROGRESS::{completed}:{total}:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(detail));

    private sealed class CallbackRunner(Func<PowerShellRunRequest, PowerShellRunResult> run) : IPowerShellRunner
    {
        public PowerShellRunResult Run(PowerShellRunRequest request) => run(request);
    }
}
