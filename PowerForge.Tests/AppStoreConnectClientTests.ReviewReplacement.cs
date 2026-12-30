using System.Net.Http;
using System.Text.Json;

namespace PowerForge.Tests;

public sealed partial class AppStoreConnectClientTests
{
    private static SequenceResponse ReplacementBuild(string state = "VALID", bool expired = false) => WithdrawalResponse(new
    {
        data = new[] { new { id = "build-29", type = "builds", attributes = new { version = "29", processingState = state, expired },
            relationships = new { preReleaseVersion = new { data = new { type = "preReleaseVersions", id = "train-2" } } } } },
        included = new[] { new { id = "train-2", type = "preReleaseVersions", attributes = new { version = "2.3", platform = "MAC_OS" } } }
    });

    private static SequenceResponse RejectedDraft(bool single = false, string id = "version-2", string state = "DEVELOPER_REJECTED")
    {
        var draft = new { id, type = "appStoreVersions", attributes = new { versionString = "2.3",
            appStoreState = state, platform = "MAC_OS" } };
        return single ? WithdrawalResponse(new { data = draft }) : WithdrawalResponse(new { data = new[] { draft } });
    }

    private static AppleReviewReplacement ReviewedReplacement() => new()
    {
        Previous = new AppStoreConnectReviewWithdrawalPlan
        {
            AppId = "app-1", Platform = ApplePlatform.macOS, AppStoreVersionId = "version-2",
            VersionString = "2.2", BuildNumber = "28", BuildId = "build-28", ReviewSubmissionId = "submission-1"
        },
        Version = "2.3", Build = "29", BuildId = "build-29"
    };

    [Fact]
    public async Task ReviewReplacement_waits_for_rejection_and_verifies_renamed_draft()
    {
        var empty = WithdrawalResponse(new { data = Array.Empty<object>() });
        var responses = WithdrawalInventory().Concat([ReplacementBuild(), empty, empty])
            .Concat(WithdrawalInventory()).Concat([
                ReplacementBuild(), WithdrawalSubmission("CANCELING", true), WithdrawalSubmission("CANCELING", true),
                WithdrawalVersion("WAITING_FOR_REVIEW"), WithdrawalSelectedBuild(),
                WithdrawalVersion("WAITING_FOR_REVIEW"), WithdrawalSelectedBuild(),
                WithdrawalVersion("DEVELOPER_REJECTED"), WithdrawalSelectedBuild(), ReplacementBuild(), empty,
                RejectedDraft(true), RejectedDraft(), WithdrawalSelectedBuild(), ReplacementBuild()
            ]);
        var handler = new SequenceHandler(responses.ToArray());
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var service = new AppStoreConnectReviewSubmissionService(client);
        var plan = await service.PlanReplacementAsync(WithdrawalRequest(), "2.3", "29", "build-29");
        var checkpoints = new List<string>();
        var delays = 0;
        await service.PrepareReplacementAsync(plan, false, false, checkpoints.Add, _ => delays++, 2, TimeSpan.Zero);

        Assert.Equal(1, delays);
        Assert.Equal(["ReviewCancellationStarted", "ReviewRenameStarted", "ReviewReplacementReady"], checkpoints);
        var writes = handler.Methods.Select((method, index) => (method, index)).Where(x => x.method != HttpMethod.Get).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.All(writes, x => Assert.Equal("PATCH", x.method.Method));
        Assert.EndsWith("/reviewSubmissions/submission-1", handler.RequestUris[writes[0].index].AbsolutePath);
        Assert.EndsWith("/appStoreVersions/version-2", handler.RequestUris[writes[1].index].AbsolutePath);
        using var body = JsonDocument.Parse(handler.RequestBodies[writes[1].index]);
        Assert.Equal("2.3", body.RootElement.GetProperty("data").GetProperty("attributes").GetProperty("versionString").GetString());
    }

    [Theory]
    [InlineData("PROCESSING", false)]
    [InlineData("VALID", true)]
    public async Task ReviewReplacement_refuses_build_drift_before_cancellation(string processing, bool expired)
    {
        var empty = WithdrawalResponse(new { data = Array.Empty<object>() });
        var handler = new SequenceHandler(WithdrawalInventory().Concat([ReplacementBuild(), empty, empty])
            .Concat(WithdrawalInventory()).Append(ReplacementBuild(processing, expired)).ToArray());
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var service = new AppStoreConnectReviewSubmissionService(client);
        var plan = await service.PlanReplacementAsync(WithdrawalRequest(), "2.3", "29", "build-29");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PrepareReplacementAsync(plan, false, false, _ => Assert.Fail("Unexpected write"), _ => { }, 1, TimeSpan.Zero));
        Assert.Contains("VALID", error.Message);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewReplacement_resumes_ambiguous_writes_by_readback_only(bool renamed)
    {
        var handler = new SequenceHandler(renamed
            ? [RejectedDraft(), WithdrawalSelectedBuild(), ReplacementBuild()]
            : [WithdrawalVersion("WAITING_FOR_REVIEW"), WithdrawalSelectedBuild()]);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var service = new AppStoreConnectReviewSubmissionService(client);
        var checkpoints = new List<string>();
        var task = service.PrepareReplacementAsync(ReviewedReplacement(), true, renamed,
            checkpoints.Add, _ => { }, 1, TimeSpan.Zero);
        if (renamed)
        {
            await task;
            Assert.Equal(["ReviewReplacementReady"], checkpoints);
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() => task);
            Assert.Empty(checkpoints);
        }
        var paths = handler.RequestUris.Select(uri => uri.AbsolutePath).ToArray();
        Assert.Equal(renamed ? 3 : 2, paths.Length);
        Assert.EndsWith("/apps/app-1/appStoreVersions", paths[0]);
        Assert.EndsWith("/appStoreVersions/version-2/relationships/build", paths[1]);
        if (renamed) Assert.EndsWith("/builds", paths[2]);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task ReviewReplacement_never_submits_a_mixed_draft()
    {
        var handler = new SequenceHandler(RejectedDraft(), ReplacementBuild(), WithdrawalSelectedBuild("build-29"),
            WithdrawalSubmission("READY_FOR_REVIEW"), WithdrawalItems(), WithdrawalItems(additionalItem: true));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new AppStoreConnectReviewSubmissionService(client)
            .SubmitAsync(new AppStoreConnectReviewSubmissionRequest
            {
                AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
                Replacement = ReviewedReplacement(), CheckReadiness = false
            }));
        Assert.Contains("only the exact", error.Message);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewReplacement_preparation_refuses_changed_identity_or_selection(bool wrongVersion)
    {
        var handler = new SequenceHandler(RejectedDraft(id: wrongVersion ? "other" : "version-2"),
            ReplacementBuild(), WithdrawalSelectedBuild("unreviewed"));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AppStoreConnectReleasePreparationService(client).PrepareAsync(new AppStoreConnectReleasePreparationRequest
            {
                AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
                Replacement = ReviewedReplacement(), SelectBuild = true, CreateVersion = false
            }));
        Assert.Contains(wrongVersion ? "approved replacement version" : "selected build changed", error.Message);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public void ReviewReplacement_ship_hash_binds_the_item_and_exact_replacement()
    {
        var replacement = ReviewedReplacement();
        var receipt = new PowerForgeAppleReleaseReceipt
        {
            Action = PowerForgeAppleReleaseAction.Ship, ShipRun = new AppleShipRun { Replacement = replacement }
        };
        var original = AppleReleaseSpecInputs.ComputeApplePlanSha256(receipt);
        replacement.Previous.ReviewSubmissionItemId = "other";
        Assert.NotEqual(original, AppleReleaseSpecInputs.ComputeApplePlanSha256(receipt));
        replacement.Previous.ReviewSubmissionItemId = "";
        replacement.BuildId = "other";
        Assert.NotEqual(original, AppleReleaseSpecInputs.ComputeApplePlanSha256(receipt));
    }

    private static SequenceResponse ReplacementBinding(string state, string id = "version-2")
        => WithdrawalResponse(new
        {
            data = new { id, type = "appStoreVersions",
                attributes = new { versionString = "2.3", appStoreState = state, platform = "MAC_OS" },
                relationships = new { app = new { data = new { type = "apps", id = "app-1" } },
                    build = new { data = new { type = "builds", id = "build-29" } } } }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewReplacement_active_item_requires_authoritative_binding(bool matches)
    {
        const string state = "IN_REVIEW";
        var handler = new SequenceHandler(RejectedDraft(state: state), ReplacementBuild(), WithdrawalSelectedBuild("build-29"),
            WithdrawalSubmission(state), WithdrawalItems("alias"), ReplacementBinding(state, matches ? "version-2" : "other"),
            WithdrawalSelectedBuild("build-29"));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var task = new AppStoreConnectReviewSubmissionService(client).SubmitAsync(new AppStoreConnectReviewSubmissionRequest
        {
            AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
            Replacement = ReviewedReplacement(), CheckReadiness = false
        });
        if (matches) Assert.Equal(state, (await task).ReviewSubmission.State);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.EndsWith("/appStoreVersions/alias", handler.RequestUris[5].AbsolutePath);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ReviewReplacement_skips_unrelated_active_submissions_and_rejects_mixed_matches(
        bool unrelatedVersion, bool mixedMatch)
    {
        const string state = "IN_REVIEW";
        var submissions = WithdrawalResponse(new
        {
            data = new[] { "other", "replacement" }.Select(id => new
            {
                type = "reviewSubmissions", id, attributes = new { state, platform = "MAC_OS" }
            })
        });
        var responses = new List<SequenceResponse>
        {
            RejectedDraft(state: state), ReplacementBuild(), WithdrawalSelectedBuild("build-29"), submissions
        };
        if (unrelatedVersion)
        {
            responses.Add(WithdrawalItems("unrelated"));
            responses.Add(ReplacementBinding(state, "different-version"));
        }
        else
        {
            responses.Add(WithdrawalResponse(new { data = new[] { new { id = "event", type = "reviewSubmissionItems" } } }));
        }
        responses.Add(WithdrawalItems("alias", additionalItem: mixedMatch));
        responses.Add(ReplacementBinding(state));
        responses.Add(WithdrawalSelectedBuild("build-29"));
        var handler = new SequenceHandler(responses.ToArray());
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var task = new AppStoreConnectReviewSubmissionService(client).SubmitAsync(new AppStoreConnectReviewSubmissionRequest
        {
            AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
            Replacement = ReviewedReplacement(), CheckReadiness = false
        });
        if (mixedMatch)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => task);
            Assert.Contains("only the exact", error.Message);
        }
        else Assert.Equal("replacement", (await task).ReviewSubmission.Id);
        Assert.EndsWith("/reviewSubmissions/other/items", handler.RequestUris[4].AbsolutePath);
        Assert.EndsWith("/reviewSubmissions/replacement/items", handler.RequestUris[unrelatedVersion ? 6 : 5].AbsolutePath);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("mixed")]
    [InlineData("wrong-build")]
    [InlineData("no-checkpoint")]
    [InlineData("changed-item")]
    public async Task ReviewReplacement_resumes_only_the_exact_prepared_draft(string scenario)
    {
        const string ready = "READY_FOR_REVIEW";
        var handler = new SequenceHandler(RejectedDraft(state: ready),
            WithdrawalSelectedBuild(scenario == "wrong-build" ? "build-28" : "build-29"), ReplacementBuild(),
            WithdrawalSubmission(ready), WithdrawalItems(additionalItem: scenario == "mixed"), ReplacementBinding(ready),
            RejectedDraft(state: ready), ReplacementBuild(), WithdrawalSelectedBuild("build-29"),
            WithdrawalSubmission(ready, true), WithdrawalItems(additionalItem: scenario == "changed-item"), ReplacementBinding(ready),
            WithdrawalSubmission("WAITING_FOR_REVIEW", true), WithdrawalSubmission("IN_REVIEW", true), WithdrawalSelectedBuild("build-29"));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var service = new AppStoreConnectReviewSubmissionService(client);
        var plan = ReviewedReplacement();
        var task = service.PrepareReplacementAsync(plan, true, true, _ => Assert.Fail("Unexpected checkpoint"),
            _ => { }, 1, TimeSpan.Zero, previouslyPrepared: scenario != "no-checkpoint");
        if (scenario is "mixed" or "wrong-build" or "no-checkpoint")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => task);
            Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
            return;
        }
        var draft = Assert.IsType<ReplacementDraft>(await task);
        var checkpointed = false;
        var submit = service.SubmitAsync(new AppStoreConnectReviewSubmissionRequest
        {
            AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
            Replacement = plan, ResumedDraft = draft, CheckReadiness = false,
            BeforeReplacementSubmission = () => checkpointed = true
        });
        if (scenario == "changed-item") await Assert.ThrowsAsync<InvalidOperationException>(() => submit);
        else Assert.Equal("IN_REVIEW", (await submit).ReviewSubmission.State);
        Assert.Equal(scenario == "resume", checkpointed);
        Assert.Equal(scenario == "resume" ? 1 : 0, handler.Methods.Count(m => m != HttpMethod.Get));
    }

    [Fact]
    public async Task ReviewReplacement_confirms_submission_and_selected_build_after_write()
    {
        var bound = ReplacementBinding("DEVELOPER_REJECTED");
        var handler = new SequenceHandler(RejectedDraft(), ReplacementBuild(), WithdrawalSelectedBuild("build-29"),
            WithdrawalSubmission("READY_FOR_REVIEW", id: "new-review"), WithdrawalItems(), WithdrawalItems(), bound,
            WithdrawalSubmission("WAITING_FOR_REVIEW", true, "new-review"),
            WithdrawalSubmission("IN_REVIEW", true, "new-review"), WithdrawalSelectedBuild("build-29"));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.appstoreconnect.apple.com/v1/") };
        using var client = new AppStoreConnectClient(CreateCredential(), http);
        var checkpointed = false;
        var result = await new AppStoreConnectReviewSubmissionService(client).SubmitAsync(new AppStoreConnectReviewSubmissionRequest
        {
            AppId = "app-1", Platform = ApplePlatform.macOS, VersionString = "2.3", BuildNumber = "29",
            Replacement = ReviewedReplacement(), CheckReadiness = false,
            BeforeReplacementSubmission = () =>
            {
                Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
                checkpointed = true;
            }
        });
        Assert.True(checkpointed);
        Assert.Equal("IN_REVIEW", result.ReviewSubmission!.State);
        Assert.Single(handler.Methods, method => method != HttpMethod.Get);
    }
}
