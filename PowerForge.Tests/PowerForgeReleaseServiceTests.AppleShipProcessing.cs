namespace PowerForge.Tests;

public sealed partial class PowerForgeReleaseServiceTests
{
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, ApplePlatform.iOS)]
    [InlineData(true, ApplePlatform.macOS)]
    [InlineData(true, null, true)]
    [InlineData(true, null, false, false)]
    public void Execute_AppleShipRelease_RunsStoreStepsOnlyForExplicitAppStoreTargets(
        bool wait, ApplePlatform? rejected, bool retry = false, bool journal = true)
    {
        var root = CreateSandbox();
        try
        {
            CreateXcodeProject(root, "CasaRay.xcodeproj", "1.6.0", "14");
            WriteXcodeGenVersionSource(root, "1.6.0", "14");
            var keyPath = Path.Combine(root, "AuthKey_TEST.p8");
            File.WriteAllText(keyPath, "private-key");
            var spec = CreateAppleAutomationSpec(root, keyPath);
            spec.AppleApps!.Automation.VersionSourcePath = "project.yml";
            spec.AppleApps.Automation.MinimumFreeSpaceGB = 0;
            spec.AppleApps.Automation.CleanupBeforeArchive = false;
            spec.AppleApps.Automation.CleanupAfterProcessing = false;
            spec.AppleApps.Automation.WaitForProcessing = wait;
            spec.AppleApps.Automation.WriteReceipt = journal;
            spec.AppleApps.Apps =
            [
                spec.AppleApps.Apps.Single(),
                new AppleAppConfiguration
                {
                    Name = "CasaRay Mac",
                    BundleId = "com.evotecit.casaray",
                    Platform = ApplePlatform.macOS,
                    ArchiveVariant = AppleArchiveVariant.MacCatalyst,
                    ProjectPath = "CasaRay.xcodeproj",
                    Scheme = "CasaRayMac",
                    AppStoreConnectAppId = "6778025328"
                }
            ];
            EnableInternalAppleShipTargets(spec);
            var sourceCommit = CommitAppleShipSource(root);
            var archived = new List<string>();
            var uploaded = new List<string>();
            var prepared = new List<ApplePlatform>();
            var submitted = new List<ApplePlatform>();
            var uploadCompleted = false;
            var service = CreateAppleAutomationService(
                request => CreateReleaseState(request, uploadCompleted ||
                    ((retry || !journal) && uploaded.Count > 0 && request.Platforms.Single() == ApplePlatform.iOS)
                    ? request.Platforms.Single() == rejected ? "INVALID" : "VALID"
                    : null),
                delay: _ => throw new InvalidOperationException("Processing wait started before both uploads."),
                archiveAppleApp: request =>
                {
                    archived.Add(request.Scheme!);
                    if (retry && archived.Count > 1)
                        throw new InvalidOperationException("Mac archive interrupted");
                    if (!journal && archived.Count > 1)
                        Assert.Single(submitted);
                    return CreateSuccessfulArchive(request);
                },
                uploadAppleApp: request =>
                {
                    uploaded.Add(request.BundleId! + ":" + request.ArchivePath);
                    if (uploaded.Count == 2)
                        uploadCompleted = true;
                    var upload = CreateSuccessfulUpload(request);
                    upload.BuildUploadId = "ship-upload-" + uploaded.Count;
                    return upload;
                },
                prepareAppleDistribution: request =>
                {
                    prepared.Add(request.Platform);
                    return CreateSuccessfulPreparation(request);
                },
                generateAppleProject: _ => true,
                getHighestAppleBuildNumber: (_, _, _) => retry && uploaded.Count > 0 ? 14 : 13,
                getAppleBuildUpload: (_, id) => new AppStoreConnectBuildUploadInfo
                {
                    Id = id, State = "COMPLETE", MarketingVersion = "1.6.0", BuildNumber = "14", Platform = "IOS"
                },
                submitAppleReview: request =>
                {
                    submitted.Add(request.Platform);
                    return new AppStoreConnectReviewSubmissionResult
                    {
                        AppId = request.AppId,
                        VersionString = request.VersionString,
                        BuildNumber = request.BuildNumber,
                        Platform = request.Platform
                    };
                },
                checkAppleReleaseReadiness: (_, request) => CreateReadyReleaseReadiness(request));
            var request = new PowerForgeReleaseRequest
            {
                ConfigPath = Path.Combine(root, "powerforge.release.json"),
                PlanOnly = true,
                AppleAction = PowerForgeAppleReleaseAction.Ship,
                AppleMarketingVersion = "1.6.0",
                AppleSourceCommit = sourceCommit,
                AppleShipTestFlightTargets = ["CasaRay Mac"],
                AppleShipAppStoreTargets = ["CasaRay iOS"]
            };
            var planned = service.Execute(spec, request);

            var confirmed = new PowerForgeReleaseRequest
            {
                ConfigPath = request.ConfigPath,
                AppleAction = PowerForgeAppleReleaseAction.Ship,
                AppleMarketingVersion = "1.6.0",
                AppleSourceCommit = sourceCommit,
                AppleShipTestFlightTargets = ["CasaRay Mac"],
                AppleShipAppStoreTargets = ["CasaRay iOS"],
                AppleExpectedPlanSha256 = planned.AppleReceipt!.PlanSha256,
                AppleActionConfirmed = true
            };
            var execution = service.Execute(spec, confirmed);
            if (retry)
            {
                Assert.Contains("Mac archive interrupted", execution.ErrorMessage);
                var resumed = service.Execute(spec, confirmed);
                Assert.Contains("Mac archive interrupted", resumed.ErrorMessage);
                Assert.True(resumed.AppleApps.First().ResumedExistingBuild);
                Assert.Single(uploaded);
                Assert.Empty(prepared);
                Assert.Empty(submitted);
                return;
            }

            if (rejected.HasValue)
            {
                Assert.False(execution.Success);
                Assert.Empty(prepared);
                Assert.Empty(submitted);
                Assert.Equal(2, uploaded.Count);
                Assert.All(execution.AppleReceipt!.Targets, target =>
                {
                    Assert.True(target.UploadPerformed);
                    Assert.DoesNotContain("notAttempted", target.SkippedSteps);
                    if (target.Platform != rejected) Assert.Contains("delivery", target.SkippedSteps);
                });
                return;
            }

            Assert.True(execution.Success, execution.ErrorMessage);
            Assert.Equal(2, archived.Count);
            Assert.Equal(2, uploaded.Count);
            Assert.Equal([ApplePlatform.iOS], prepared);
            Assert.Equal([ApplePlatform.iOS], submitted);
            var mac = Assert.Single(execution.AppleReceipt!.Targets, target => target.Platform == ApplePlatform.macOS);
            Assert.Null(mac.AppReviewSubmissionId);
            Assert.True(mac.UploadPerformed);
        }
        finally
        {
            TryDelete(root);
        }
    }
}
