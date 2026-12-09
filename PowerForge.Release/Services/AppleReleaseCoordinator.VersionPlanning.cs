using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

internal sealed partial class AppleReleaseCoordinator
{
    private static PowerForgeAppleVersionReceipt SelectAppleVersion(
        PowerForgeAppleReleasePlan plan,
        PowerForgeAppleVersionReceipt approved)
    {
        if (string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            throw new InvalidOperationException($"Apple version source path is required for {plan.Action}.");
        var source = new AppleReleaseVersionSourceService();
        var approvedContent = ReadApprovedMutationInputText(plan, plan.VersionSourcePath!);
        var versioning = source.Update(
            plan.VersionSourcePath!,
            approvedContent,
            approved.MarketingVersion,
            approved.BuildNumber,
            approved.HighestRemoteBuildNumber,
            whatIf: false);
        versioning.RequestedMarketingVersion = approved.RequestedMarketingVersion;
        versioning.MarketingVersionPattern = approved.MarketingVersionPattern;
        versioning.HighestRemoteMarketingVersion = approved.HighestRemoteMarketingVersion;
        versioning.HighestReservedBuildNumber = approved.HighestReservedBuildNumber;
        versioning.ReusedUnreleasedMarketingVersion = approved.ReusedUnreleasedMarketingVersion;
        versioning.SourcePath = approved.SourcePath;
        foreach (var app in plan.Apps)
        {
            app.MarketingVersion = versioning.MarketingVersion;
            app.BuildNumber = versioning.BuildNumber;
        }

        return versioning;
    }

    private PowerForgeAppleAppReleaseResult[] RunAppleVersion(PowerForgeAppleReleasePlan plan)
    {
        var generatedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<PowerForgeAppleAppReleaseResult>();
        foreach (var app in plan.Apps)
        {
            var result = new PowerForgeAppleAppReleaseResult
            {
                Plan = app,
                Success = true,
                SkippedSteps = new[] { "archive", "upload", "distribution", "review", "release" }
            };
            if (string.IsNullOrWhiteSpace(app.DotNetPublishInstallerId) &&
                !string.Equals(Path.GetExtension(plan.VersionSourcePath), ".xcconfig", StringComparison.OrdinalIgnoreCase) &&
                generatedProjects.Add(app.ProjectPath))
            {
                var generationPlan = new PowerForgeAppleAppReleaseTargetPlan
                {
                    Name = app.Name,
                    ProjectPath = app.ProjectPath,
                    GenerateProjectIfMissing = true,
                    RegenerateProject = true,
                    XcodeGenExecutable = app.XcodeGenExecutable,
                    ProjectGenerationTimeoutSeconds = app.ProjectGenerationTimeoutSeconds
                };
                AppleReleaseAppState.AssertMutationAllowed(plan, _appleAppStateRoot);
                result.ProjectGenerated = _generateAppleProject(generationPlan);
            }
            results.Add(result);
        }

        return results.ToArray();
    }

    private PowerForgeAppleVersionReceipt PlanAppleVersion(PowerForgeAppleReleasePlan plan, bool whatIf)
    {
        if (string.IsNullOrWhiteSpace(plan.VersionSourcePath))
            throw new InvalidOperationException($"Apple version source path is required for {plan.Action}.");
        if (string.IsNullOrWhiteSpace(plan.RequestedMarketingVersion))
            throw new InvalidOperationException($"Requested Apple marketing version is required for {plan.Action}.");

        var source = new AppleReleaseVersionSourceService();
        var approvedContent = ReadApprovedMutationInputText(plan, plan.VersionSourcePath!);
        var current = source.Read(plan.VersionSourcePath!, approvedContent);
        if (!long.TryParse(current.BuildNumber, out var currentBuild) || currentBuild < 0)
            throw new InvalidOperationException($"Apple version source build number '{current.BuildNumber}' is not a non-negative integer.");

        var storeApps = plan.Apps.Where(UsesAppStoreConnect).ToArray();
        var requested = plan.RequestedMarketingVersion!.Trim();
        if (plan.Action == PowerForgeAppleReleaseAction.Ship && plan.AdoptExistingBuild)
        {
            if (!string.Equals(requested, current.MarketingVersion, StringComparison.OrdinalIgnoreCase) || currentBuild <= 0)
                throw new InvalidOperationException("Apple Ship adoption requires the exact marketing version and a positive build number in the checked-in Apple version source.");

            current.RequestedMarketingVersion = requested;
            current.PreviousMarketingVersion = current.MarketingVersion;
            current.PreviousBuildNumber = current.BuildNumber;
            current.SourcePath = PathNormalization.GetRelativePath(plan.ProjectRoot, plan.VersionSourcePath!).Replace('\\', '/');
            return current;
        }

        var resumed = ResolveApprovedAppleShipVersion(plan, current, requested);
        if (resumed is not null)
            return resumed;
        var isPattern = requested.IndexOf("X", StringComparison.OrdinalIgnoreCase) >= 0;
        var highestRemote = 0L;
        AppleReleaseMarketingVersionResolution? resolution = null;
        if (storeApps.Length > 0)
        {
            var credential = CreateAppStoreConnectCredential(plan);
            if (isPattern)
            {
                var inventories = storeApps
                    .Select(app => _getAppleVersionInventory(credential, app.AppStoreConnectAppId!, app.Platform))
                    .ToArray();
                highestRemote = GetHighestRemoteBuildNumber(
                    inventories.SelectMany(static inventory => inventory.Builds));
                resolution = AppleReleaseMarketingVersionResolver.Resolve(
                    requested,
                    current.MarketingVersion,
                    inventories.SelectMany(static inventory => inventory.AppStoreVersions),
                    inventories.SelectMany(static inventory => inventory.Builds));
            }
            else
            {
                highestRemote = storeApps
                    .Select(app => _getHighestAppleBuildNumber(credential, app.AppStoreConnectAppId!, app.Platform))
                    .DefaultIfEmpty(0)
                    .Max();
            }
        }
        else if (isPattern)
        {
            resolution = AppleReleaseMarketingVersionResolver.Resolve(
                requested,
                current.MarketingVersion,
                Array.Empty<AppStoreConnectVersionInfo>(),
                Array.Empty<AppStoreConnectBuildInfo>());
        }

        var requestedVersion = resolution?.MarketingVersion ?? requested;
        var highestReserved = AppleReleaseAppState.HighestReserved(plan, plan.SourceCommit, currentBuild, _appleAppStateRoot);
        var allocationFloor = Math.Max(highestRemote, highestReserved);
        var nextBuild = string.Equals(current.MarketingVersion, requestedVersion, StringComparison.OrdinalIgnoreCase) &&
                        currentBuild > allocationFloor
            ? currentBuild
            : checked(Math.Max(currentBuild, allocationFloor) + 1);
        var receipt = source.Update(
            plan.VersionSourcePath!,
            approvedContent,
            requestedVersion,
            nextBuild.ToString(System.Globalization.CultureInfo.InvariantCulture),
            highestRemote,
            whatIf);
        receipt.RequestedMarketingVersion = requested;
        receipt.HighestReservedBuildNumber = highestReserved;
        receipt.MarketingVersionPattern = resolution?.Pattern;
        receipt.HighestRemoteMarketingVersion = resolution?.HighestRemoteMarketingVersion;
        receipt.ReusedUnreleasedMarketingVersion = resolution?.ReusedUnreleasedMarketingVersion == true;
        receipt.SourcePath = PathNormalization.GetRelativePath(plan.ProjectRoot, plan.VersionSourcePath!).Replace('\\', '/');
        return receipt;
    }

    private static long GetHighestAppleBuildNumber(
        AppStoreConnectApiCredential credential,
        string appId,
        ApplePlatform platform)
    {
        using var client = new AppStoreConnectClient(credential);
        return GetHighestRemoteBuildNumber(GetAppleBuildInventory(client, appId, platform));
    }

    private static PowerForgeAppleRemoteVersionInventory GetAppleVersionInventory(
        AppStoreConnectApiCredential credential,
        string appId,
        ApplePlatform platform)
    {
        using var client = new AppStoreConnectClient(credential);
        var builds = GetAppleBuildInventory(client, appId, platform);
        return new PowerForgeAppleRemoteVersionInventory
        {
            AppStoreVersions = client.GetVersionsAsync(appId, platform: platform, limit: 200)
                .GetAwaiter()
                .GetResult(),
            Builds = builds
        };
    }

    private static AppStoreConnectBuildInfo[] GetAppleBuildInventory(
        AppStoreConnectClient client,
        string appId,
        ApplePlatform platform)
    {
        var expectedPlatform = AppStoreConnectClient.ToAppStoreConnectPlatform(platform);
        var builds = client.GetBuildsWithPreReleaseVersionAsync(appId, limit: 200)
            .GetAwaiter()
            .GetResult();
        AppleReleaseMarketingVersionResolver.ValidateRemoteEvidence(
            Array.Empty<AppStoreConnectVersionInfo>(),
            builds);

        return builds
            .Where(build => string.Equals(build.Platform, expectedPlatform, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static long GetHighestRemoteBuildNumber(IEnumerable<AppStoreConnectBuildInfo> builds)
    {
        var highest = 0L;
        foreach (var build in builds)
        {
            if (string.IsNullOrWhiteSpace(build.Version) ||
                !long.TryParse(
                    build.Version,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var number) ||
                number < 0)
            {
                throw new InvalidOperationException(
                    $"App Store Connect build number '{build.Version ?? "<missing>"}' is not a non-negative integer. Resolve the incompatible remote build before automatic version selection.");
            }

            highest = Math.Max(highest, number);
        }

        return highest;
    }
}
