using System.Net;
using System.IO.Compression;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class ModulePublisherRepositoryVersionTests
{
    [Theory]
    [InlineData(PublishTool.PSResourceGet, false)]
    [InlineData(PublishTool.PowerShellGet, false)]
    [InlineData(PublishTool.PSResourceGet, true)]
    public void Publish_GalleryChildRetriesOnlyAfterAnExactVersionRead(PublishTool tool, bool committedOnFailure)
        => VerifyNativeGalleryRetry(new NullLogger(), tool, committedOnFailure);

    [Theory]
    [InlineData(PublishTool.PSResourceGet)]
    [InlineData(PublishTool.PowerShellGet)]
    public void Publish_CoordinatedUploadStopsBeforeSendingToAnUnknownEndpoint(PublishTool tool)
        => VerifyNativeGalleryRetry(new NullLogger(), tool, committedOnFailure: false, endpointKnown: false);

    private static void VerifyNativeGalleryRetry(ILogger logger, PublishTool tool, bool committedOnFailure, bool endpointKnown = true)
    {
        var root = Directory.CreateTempSubdirectory("powerforge-gallery-retry-");
        try
        {
            string manifest = Path.Combine(root.FullName, "PSPublishModule.psd1");
            File.WriteAllText(manifest, "@{ ModuleVersion = '3.0.13'; RootModule = 'PSPublishModule.psm1' }");
            File.WriteAllText(Path.Combine(root.FullName, "PSPublishModule.psm1"), "");
            byte[] packageBytes;
            using (var buffer = new MemoryStream())
            {
                using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                {
                    archive.CreateEntryFromFile(manifest, "PSPublishModule.psd1");
                    archive.CreateEntryFromFile(Path.Combine(root.FullName, "PSPublishModule.psm1"), "PSPublishModule.psm1");
                    using var nuspec = new StreamWriter(archive.CreateEntry("PSPublishModule.nuspec").Open());
                    nuspec.Write("<package><metadata><id>PSPublishModule</id><version>3.0.13</version><authors>Test</authors><description>Gallery retry fixture</description></metadata></package>");
                }
                packageBytes = buffer.ToArray();
            }
            var result = new ModuleBuildResult(root.FullName, manifest, new ExportSet([], [], []));
            var events = new List<string>();
            var failures = new List<RepositoryPublishDiagnosticException>();
            const string key = "fixture-secret-R67X";
            string protocol = tool == PublishTool.PowerShellGet ? "PFPWSGET" : "PFPSRG";
            string marker = protocol + "::PUBLISH";
            var report = new RepositoryDiagnosticReport
            {
                RegisteredUri = "https://www.powershellgallery.com/api/v2",
                RepositoryFound = endpointKnown ? true : null,
                Runtime = new RepositoryDiagnosticRuntime { ModuleAvailable = true, SettingsInspection = "Complete" }
            };
            string diagnostic = RepositoryDiagnosticService.Marker + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(report));
            int uploads = 0;
            int reads = 0;
            string publishLocation = endpointKnown ? "https://www.powershellgallery.com/api/v2/package" : "";
            var runner = new StubPowerShellRunner(request =>
            {
                string script = File.ReadAllText(request.ScriptPath!);
                if (!script.Contains(marker, StringComparison.Ordinal) || script.Contains("PFPWSGET::PUBLISHLOCATION::", StringComparison.Ordinal))
                    return new PowerShellRunResult(0, protocol + "::AVAILABLE::1" + Environment.NewLine + diagnostic +
                        Environment.NewLine + "PFPWSGET::PUBLISHLOCATION::" + publishLocation, "", "pwsh.exe");
                events.Add("child upload");
                return ++uploads == 1
                    ? new PowerShellRunResult(1, diagnostic + Environment.NewLine + marker + "::START",
                        $"Error while copying content to a stream. {key}", "pwsh.exe")
                    : new PowerShellRunResult(0, marker + "::OK" + Environment.NewLine + diagnostic, "", "pwsh.exe");
            });
            using var http = new HttpClient(new RetryGalleryFeedHandler(uri =>
            {
                Assert.Contains("PSPublishModule", uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("3.0.13", uri.AbsoluteUri);
                if (uri.AbsolutePath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) ||
                    uri.AbsolutePath.Contains("/package/", StringComparison.OrdinalIgnoreCase))
                {
                    events.Add("read published package");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(packageBytes) };
                }
                events.Add("exact Gallery read");
                bool exists = ++reads == 2 && committedOnFailure;
                return new HttpResponseMessage(exists ? HttpStatusCode.OK : HttpStatusCode.NotFound)
                {
                    Content = new StringContent("<entry xmlns:d=\"http://schemas.microsoft.com/ado/2007/08/dataservices\"><d:Version>3.0.13</d:Version></entry>")
                };
            }));
            var publisher = new ModulePublisher(logger, runner, http, repositoryRetryDelay: (delay, _) =>
                events.Add($"backoff {delay.TotalSeconds:0}s"));
            ModulePublishResult Publish() => publisher.Publish(
                new PublishConfiguration
                {
                    Enabled = true, Destination = PublishDestination.PowerShellGallery,
                    Tool = tool, Force = true, RepositoryName = "PSGallery", ApiKey = key
                },
                CreatePlan(), result, [], includeScriptFolders: true,
                remotePublishAttempted: () => events.Add("record attempt"), remoteSideEffectObserved: null,
                uploadFailed: failure => { failures.Add(failure); events.Add("record failure"); });

            if (!endpointKnown)
            {
                var exception = Assert.Throws<ReleasePreflightException>(() => Publish());
                Assert.Contains("upload endpoint", exception.Message, StringComparison.Ordinal);
                Assert.Empty(events);
                return;
            }

            var publish = Publish();
            Assert.True(publish.Succeeded);
            Assert.Equal("3.0.13", publish.VersionText);
            Assert.DoesNotContain(key, Assert.Single(failures).Message);
            string[] ordered = ["exact Gallery read", "record attempt", "child upload", "record failure", "backoff 30s", "exact Gallery read"];
            Assert.Equal(committedOnFailure ? ordered.Append("read published package") : ordered.Concat(["record attempt", "child upload"]), events);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class RetryGalleryFeedHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request.RequestUri!));
    }
}
