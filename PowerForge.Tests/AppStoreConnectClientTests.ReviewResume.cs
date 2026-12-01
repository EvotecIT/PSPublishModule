using System.Net;

namespace PowerForge.Tests;

public sealed partial class AppStoreConnectClientTests
{
    [Fact]
    public async Task ReviewSubmissionService_verifies_existing_exact_submission_without_a_second_write()
    {
        var handler = new SequenceHandler(
            new SequenceResponse(HttpStatusCode.OK, """
                {"data":[{"id":"version-1","attributes":{"versionString":"1.0.1","platform":"IOS","appVersionState":"WAITING_FOR_REVIEW"}}]}
                """),
            new SequenceResponse(HttpStatusCode.OK, """
                {"data":[{"id":"build-5","attributes":{"version":"5","processingState":"VALID","expired":false},
                "relationships":{"preReleaseVersion":{"data":{"type":"preReleaseVersions","id":"pre-1"}}}}],
                "included":[{"id":"pre-1","type":"preReleaseVersions","attributes":{"version":"1.0.1","platform":"IOS"}}]}
                """),
            new SequenceResponse(HttpStatusCode.OK, """{"data":{"type":"builds","id":"build-5"}}"""),
            new SequenceResponse(HttpStatusCode.OK, """
                {"data":[{"id":"submission-1","type":"reviewSubmissions","attributes":{"platform":"IOS","state":"WAITING_FOR_REVIEW","submitted":true}}]}
                """),
            new SequenceResponse(HttpStatusCode.OK, """
                {"data":[{"id":"item-1","type":"reviewSubmissionItems",
                "relationships":{"appStoreVersion":{"data":{"type":"appStoreVersions","id":"version-1"}}}}]}
                """),
            new SequenceResponse(HttpStatusCode.OK, """{"data":{"type":"builds","id":"build-5"}}"""));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);

        var result = await new AppStoreConnectReviewSubmissionService(client).SubmitAsync(new AppStoreConnectReviewSubmissionRequest
        {
            AppId = "app-1", VersionString = "1.0.1", BuildNumber = "5", CheckReadiness = true
        });

        Assert.Equal("build-5", result.Build!.Id);
        Assert.Equal("submission-1", result.ReviewSubmission.Id);
        Assert.Equal("item-1", result.ReviewSubmissionItem!.Id);
        Assert.Equal(6, handler.Methods.Count);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }
}
