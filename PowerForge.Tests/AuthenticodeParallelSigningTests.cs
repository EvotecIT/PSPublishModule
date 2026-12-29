using PowerForge;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PowerForge.Tests;

/// <summary>
/// The signing commands come from a module file, as the real Microsoft.PowerShell.Security
/// cmdlets do, so worker runspaces load the same fake commands the calling runspace uses.
/// Each fake call records its start and end time; no private key or timestamp server is used.
/// </summary>
public sealed class AuthenticodeParallelSigningTests
{
    [Fact]
    public void LargeBinaryBatchSerializesKeyOnCallerAndReusesVerifiedFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(null, 10);
        var files = fixture.CreateFiles(Enumerable.Range(0, 40).Select(i => Path.Combine($"rid-{i}", "Common.dll")).ToArray());
        for (int i = 0; i < files.Length; i++) File.WriteAllText(files[i], $"binary-{i % 5}");
        var result = fixture.Sign(files, parallelism: 0);
        Assert.False(result.HadErrors, result.Errors);
        Assert.Equal(files, result.Signatures.Select(s => s.Properties["Path"].Value.ToString()));
        Assert.Equal(5, fixture.ReadCalls().Count);
        for (int i = 0; i < files.Length; i++) Assert.Equal($"binary-{i % 5}-signed", File.ReadAllText(files[i]));
    }

    [Fact]
    public void CallerDispatchStopsQueuedKeyUseAndDrainsWorkersAfterDenial()
    {
        int caller = Environment.CurrentManagedThreadId;
        using var workers = new Barrier(2);
        using var cancellationReported = new ManualResetEventSlim();
        var denied = new InvalidOperationException("The handle is invalid");
        int calls = 0;
        var result = SigningScheduler.RunWithCaller(40, 2, (index, dispatch) =>
        {
            if (index > 0) Assert.True(workers.SignalAndWait(TimeSpan.FromSeconds(10)));
            try
            {
                dispatch(() =>
                {
                    Assert.Equal(caller, Environment.CurrentManagedThreadId);
                    if (++calls == 2) throw denied;
                });
            }
            catch (InvalidOperationException ex) when (ReferenceEquals(ex, denied))
            {
                // Force the queued worker to record its cancellation before the provider failure.
                Assert.True(cancellationReported.Wait(TimeSpan.FromSeconds(10)));
                throw;
            }
            return SigningItemOutcome.Signed;
        }, finished: (_, _, error) =>
        {
            if (error is OperationCanceledException) cancellationReported.Set();
        });
        Assert.Equal(2, calls);
        Assert.Same(denied, result.Failures[0].Error);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Failures[1].Error);
        Assert.Contains(false, result.Attempted);
    }

    [Fact]
    public void CallerDispatchDrainsEvenWhenProgressThrows()
    {
        Assert.Throws<IOException>(() => SigningScheduler.RunWithCaller(40, 2, (_, dispatch) =>
        {
            dispatch(() => { });
            return SigningItemOutcome.Signed;
        }, started: i => { if (i == 1) throw new IOException(); }));
    }

    [Fact]
    public void SignFiles_ParallelPrecheckAndSerialSigningReuseVerifiedBinaryOutputs()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: null);
        var files = fixture.CreateFiles(Enumerable.Range(0, 40).Select(i => $"File{i}.dll").ToArray());
        var result = fixture.Sign(files, parallelism: 1);
        Assert.False(result.HadErrors, result.Errors);
        Assert.Single(fixture.ReadCalls());
        Assert.Equal(files, result.Signatures.Select(s => s.Properties["Path"].Value.ToString()));
        Assert.All(files, file => Assert.Equal("# fixture-signed", File.ReadAllText(file)));
    }

    [Fact]
    public void ExistingUntimestampedBinaryIsRepairedWithoutAKeyOperation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: null);
        var files = fixture.CreateFiles("Retry.dll");
        File.WriteAllText(files[0], "partial-signed");
        var result = fixture.Sign(files, parallelism: 1);
        Assert.False(result.HadErrors, result.Errors);
        Assert.Empty(fixture.ReadCalls());
        Assert.Single(result.Signatures);
        Assert.Equal("timestamped-signed", File.ReadAllText(files[0]));
    }

    [Fact]
    public void SignProofFile_AlwaysUsesTheKeyForIdenticalBinaries()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: null);
        var files = fixture.CreateFiles("First.dll", "Second.dll");
        var result = fixture.Sign(files, parallelism: 1, proof: true);
        Assert.False(result.HadErrors, result.Errors);
        Assert.Equal(2, fixture.ReadCalls().Count);
    }

    [Fact]
    public void SignFiles_UsesExtendedLiteralPathsForLongWindowsFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: null);
        var files = fixture.CreateFiles(Path.Combine(new string('a', Math.Max(1, 260 - fixture.RootLength)), "[release]", "Long.ps1"));
        Assert.True(files[0].Length >= 260);

        var result = fixture.Sign(new[] { files[0], @"\\?\" + files[0] }, parallelism: 1);

        Assert.False(result.HadErrors, result.Errors);
        var signedPath = Assert.Single(result.Signatures).Properties["Path"].Value?.ToString();
        Assert.Equal(@"\\?\" + files[0], signedPath);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void SignFiles_SignsFirstFileAloneThenUpToTheRequestedParallelism(int parallelism)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: null);
        var files = fixture.CreateFiles("One.ps1", "Two.ps1", "Three.ps1", "Four.ps1", "Five.ps1");

        var result = fixture.Sign(files, parallelism);

        Assert.False(result.HadErrors, result.Errors);
        Assert.Equal(files.Length, result.Signatures.Count);
        var calls = fixture.ReadCalls();
        Assert.Equal(files.OrderBy(file => file), calls.Select(call => call.File).OrderBy(file => file));
        var first = Assert.Single(calls, call => call.File == files[0]);
        Assert.All(calls.Where(call => call != first), call => Assert.True(call.Start >= first.End, $"{call.File} started before the first file finished."));
        var overlapping = calls.Any(call => calls.Any(other => other != call && other.Start < call.End && call.Start < other.End));
        Assert.Equal(parallelism > 1, overlapping);
    }

    [Fact]
    public void SignFiles_WorkerFailureIsReportedWithTheFailedFile()
    {
        // Which files start after the failure depends on worker timing; the scheduler test
        // proves the stop contract. This proves a worker-runspace failure surfaces by file.
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: "Two.ps1");
        var files = fixture.CreateFiles("One.ps1", "Two.ps1", "Three.ps1");

        var result = fixture.Sign(files, parallelism: 2);

        Assert.True(result.HadErrors);
        Assert.Contains("Signing denied for Two.ps1", result.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void SignFiles_DeniedFirstSignatureReportsUnattemptedCountWithoutInvalidHandleAdvice()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new SigningModuleFixture(failFile: "One.ps1");
        var result = fixture.Sign(fixture.CreateFiles("One.ps1", "Two.ps1", "Three.ps1"), parallelism: 1);
        Assert.True(result.HadErrors);
        Assert.Contains("Signing denied for One.ps1", result.Errors);
        Assert.Contains(fixture.Logger.Entries, entry => entry.Level == "warn" &&
            entry.Message == "Signing failed for 1 file(s), 2 not attempted.");
    }

    private sealed class SigningModuleFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        internal BufferedLogger Logger { get; } = new();
        private readonly RSA _key = RSA.Create(2048);
        private readonly X509Certificate2 _certificate;
        private readonly string _modulePath;
        private readonly string _logDirectory;

        internal SigningModuleFixture(string? failFile, int delay = 300)
        {
            var request = new CertificateRequest("CN=Parallel signing fixture", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, false));
            _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            _logDirectory = Directory.CreateDirectory(Path.Combine(_root.FullName, "calls")).FullName;
            _modulePath = Path.Combine(_root.FullName, "FakeAuthenticode.psm1");
            File.WriteAllText(_modulePath, $$"""
                function Get-AuthenticodeSignature {
                    [CmdletBinding()] param([string[]]$LiteralPath)
                    foreach ($file in $LiteralPath) {
                        if ($file.Length -ge 260 -and -not $file.StartsWith('\\?\')) {
                            throw 'Long files must use an extended Windows path.'
                        }
                        if ($file.EndsWith('.dll') -and [IO.File]::ReadAllText($file).EndsWith('-signed')) {
                            $signer = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadCertificate([Convert]::FromBase64String('{{Convert.ToBase64String(_certificate.RawData)}}'))
                            [pscustomobject]@{Path=$file; Status='Valid'; SignerCertificate=$signer; TimeStamperCertificate=$(if ([IO.File]::ReadAllText($file) -ne 'partial-signed') { $signer } else { $null })}
                        } else {
                            [pscustomobject]@{ Path = $file; Status = 'NotSigned' }
                        }
                    }
                }
                function Set-AuthenticodeSignature {
                    param([Alias('LiteralPath')][string]$FilePath, $Certificate, $TimestampServer, $IncludeChain, $HashAlgorithm, [switch]$Force)
                    $name = [IO.Path]::GetFileName($FilePath)
                    $log = Join-Path '{{_logDirectory}}' $name
                    [IO.File]::WriteAllText($log + '.start', [DateTime]::UtcNow.Ticks.ToString())
                    if ($name -eq '{{failFile}}') { throw "Signing denied for $name" }
                    [Threading.Thread]::Sleep({{delay}})
                    [IO.File]::WriteAllText($log + '.end', [DateTime]::UtcNow.Ticks.ToString())
                    if ($FilePath.EndsWith('.dll')) { [IO.File]::AppendAllText($FilePath, '-signed') }
                    [pscustomobject]@{ Path = $FilePath; Status = 'Valid'; SignerCertificate=$Certificate; TimeStamperCertificate=$Certificate }
                }
                function Get-ChildItem { [pscustomobject]@{FullName='Invoke-TestTimestamp'} }
                function Invoke-TestTimestamp {
                    if ($args[0] -ne 'timestamp') { throw 'Unexpected operation' }
                    [IO.File]::WriteAllText($args[-1], 'timestamped-signed')
                }
                Export-ModuleMember -Function Get-AuthenticodeSignature, Set-AuthenticodeSignature, Get-ChildItem, Invoke-TestTimestamp
                """);
        }

        internal int RootLength => _root.FullName.Length;

        internal string[] CreateFiles(params string[] names)
            => names.Select(name =>
            {
                var path = Path.Combine(_root.FullName, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "# fixture");
                return path;
            }).ToArray();

        internal (bool HadErrors, string Errors, IReadOnlyList<PSObject> Signatures) Sign(string[] files, int parallelism, bool proof = false)
        {
            var state = InitialSessionState.CreateDefault();
            // In-memory session policy only, so the unsigned fixture module loads in the test host.
            state.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
            state.ImportPSModule(new[] { _modulePath });
            using var runspace = RunspaceFactory.CreateRunspace(state);
            runspace.Open();
            runspace.SessionStateProxy.SetVariable("Service", new AuthenticodeSigningService(Logger));
            runspace.SessionStateProxy.SetVariable("Request", new AuthenticodeSignRequest
            {
                Certificate = _certificate,
                FilePaths = files,
                TimeStampServer = "https://timestamp.example.test",
                MaxDegreeOfParallelism = parallelism
            });
            using var ps = PowerShell.Create();
            ps.Runspace = runspace;
            ps.AddScript(proof
                ? "foreach ($file in $Request.FilePaths) { $Service.SignProofFile($Request.Certificate, $file, $Request.TimeStampServer) }"
                : "$Service.SignFiles($Request)");
            var result = ps.Invoke();
            return (ps.HadErrors, string.Join(Environment.NewLine, ps.Streams.Error), result.ToArray());
        }

        internal IReadOnlyList<(string File, long Start, long End)> ReadCalls()
            => Directory.GetFiles(_logDirectory, "*.start")
                .Select(start =>
                {
                    var name = Path.GetFileNameWithoutExtension(start);
                    var end = Path.Combine(_logDirectory, name + ".end");
                    return (
                        File: Path.Combine(_root.FullName, name),
                        Start: long.Parse(File.ReadAllText(start)),
                        End: File.Exists(end) ? long.Parse(File.ReadAllText(end)) : long.MaxValue);
                })
                .ToArray();

        public void Dispose()
        {
            _certificate.Dispose();
            _key.Dispose();
            try { _root.Delete(true); } catch { /* best effort */ }
        }
    }
}
