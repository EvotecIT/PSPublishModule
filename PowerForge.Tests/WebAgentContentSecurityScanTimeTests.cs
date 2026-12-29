using System.Diagnostics;
using System.Net;
using System.Text;
using PowerForge.Web;

namespace PowerForge.Tests;

/// <summary>Runs timed scans alone, because a time limit means little while other tests use the processor.</summary>
[CollectionDefinition("Scan time", DisableParallelization = true)]
public sealed class ScanTimeCollection;

/// <summary>Checks that scan time does not grow quadratically with the content.</summary>
[Collection("Scan time")]
public sealed class WebAgentContentSecurityScanTimeTests
{
    [Fact]
    public void Scan_MapsManyRepeatedCommandLinesWithoutQuadraticPrefixRescans()
    {
        using var handler = new RegistryHandler();
        using var scanner = new WebAgentContentSecurityScanner(new HttpClient(handler));
        var content = string.Join('\n', Enumerable.Repeat("npm install --global safe-package@1.0.0", 20_000));
        var root = Directory.CreateTempSubdirectory("pf-agent-content-").FullName;
        File.WriteAllText(Path.Combine(root, "llms.txt"), content);
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var result = scanner.Scan(new WebAgentContentSecurityOptions
            {
                SiteRoot = root,
                Files = ["llms.txt"],
                MaxArtifactBytes = 2 * 1024 * 1024
            });
            stopwatch.Stop();

            Assert.True(result.Success, string.Join(" | ", result.Findings.Select(static finding => finding.Message)));
            Assert.Equal(1, result.PackageReferenceCount);
            Assert.Equal(1, handler.RequestCount);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Scan took {stopwatch.Elapsed}.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RegistryHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"versions":{"1.0.0":{}}}""", Encoding.UTF8, "application/json")
            });
        }
    }
}
