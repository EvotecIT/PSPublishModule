using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class AppStoreConnectClientTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScreenshotSyncService_uploads_approved_duo_png_or_reuses_its_library_image(bool alreadyPlaced)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PowerForge.Tests", Guid.NewGuid().ToString("N")));
        try
        {
            var bytes = new byte[24];
            new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }.CopyTo(bytes, 0);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), 1398);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), 2034);
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "01-home.png"), bytes);
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var readyImage = Image("PREPARE_FOR_SUBMISSION", "duo-spec", Array.Empty<object>());
            var placed = new
            {
                data = new[]
                {
                    new { id = "placement-1", attributes = new { state = "PARENT_PREPARE_FOR_SUBMISSION" },
                        relationships = new { image = new { data = new { id = "image-1" } } } }
                },
                included = new[] { readyImage }
            };
            var empty = Ok(new { data = Array.Empty<object>() });
            var placements = alreadyPlaced ? Ok(placed) : empty;
            var responses = new List<SequenceResponse>
            {
                Ok(new { data = new[] { new { id = "loc-1", attributes = new { locale = "en-US" } } } }),
                placements,
                new(HttpStatusCode.OK, """
                    {"data":[{"attributes":{"placementTypes":[{"placementTypeId":"APP_SCREENSHOT",
                    "specMappings":[{"placementGroupId":"IPHONE_DUO_PROFILE","specs":["duo-spec"]}]}],
                    "imageSpecs":[{"specId":"duo-spec","dimensions":{"minWidth":1398,"maxWidth":1398,"minHeight":2034,"maxHeight":2034},
                    "maxFileSize":5000000,"fileExtensions":[".png"]}]}}]}
                    """),
                Ok(new { data = new { id = "library-1" } })
            };
            if (alreadyPlaced)
            {
                responses.Add(Ok(new { data = readyImage }));
                responses.Add(placements);
            }
            else
            {
                responses.Add(empty);
                responses.Add(Ok(new { data = Image("AWAITING_UPLOAD", null, new object[]
                {
                    new { method = "PUT", url = "https://uploads.apple.example/part", offset = 0, length = bytes.Length }
                }) }));
                responses.Add(new SequenceResponse(HttpStatusCode.NoContent, ""));
                responses.Add(Ok(new { data = readyImage }));
                responses.Add(Ok(new { data = readyImage }));
                responses.Add(empty);
                responses.Add(Ok(new { data = new { id = "placement-1" } }));
                responses.Add(new SequenceResponse(HttpStatusCode.NoContent, ""));
            }

            responses.Add(Ok(placed));
            var handler = new SequenceHandler(responses.ToArray());
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
            using var client = new AppStoreConnectClient(CreateCredential(), http);
            var request = new AppStoreConnectScreenshotSyncRequest
            {
                BaseDirectory = root.FullName,
                ReplaceExisting = true,
                Spec = new AppStoreConnectScreenshotSyncSpec
                {
                    AppId = "app-1", VersionId = "version-1", VersionString = "1.0", Platform = ApplePlatform.iOS, Locale = "en-US",
                    ScreenshotSets = [new() { ScreenshotDisplayType = "IPHONE_DUO_PROFILE", Path = "." }]
                }
            };
            var result = await new AppStoreConnectScreenshotSyncService(client, (_, _) => Task.CompletedTask).SyncAsync(request);

            Assert.All(handler.RequestUris, uri => Assert.DoesNotContain("appScreenshotSets", uri.AbsolutePath));
            if (alreadyPlaced)
            {
                Assert.Empty(Assert.Single(result.ScreenshotSets).Uploaded);
                Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
            }
            else
            {
                Assert.Equal("placement-1", Assert.Single(Assert.Single(result.ScreenshotSets).Uploaded).Screenshot.Id);
                Assert.Equal(bytes, handler.RequestBodyBytes[6]);
                using var commit = JsonDocument.Parse(handler.RequestBodies[7]);
                Assert.Single(commit.RootElement.GetProperty("data").GetProperty("attributes").EnumerateObject());
                Assert.Contains("loc-1", handler.RequestBodies[10], StringComparison.Ordinal);
                Assert.Contains("IPHONE_DUO_PROFILE", handler.RequestBodies[10], StringComparison.Ordinal);
                Assert.Contains("placement-1", handler.RequestBodies[11], StringComparison.Ordinal);
            }

            object Image(string state, string? specId, object[] operations)
                => new
                {
                    id = "image-1", type = "appAssetLibraryImages",
                    attributes = new { fileName = "01-home.png", fileSize = bytes.Length,
                        state, specId, referenceName = $"sha256-{sha256}", uploadOperations = operations }
                };
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static SequenceResponse Ok(object value) => new(HttpStatusCode.OK, JsonSerializer.Serialize(value));
}
