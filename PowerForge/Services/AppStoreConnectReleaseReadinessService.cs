namespace PowerForge;

/// <summary>
/// Checks App Store Connect Distribution readiness for one platform version.
/// </summary>
public sealed partial class AppStoreConnectReleaseReadinessService
{
    private readonly AppStoreConnectClient _client;

    /// <summary>
    /// Initializes a release readiness service.
    /// </summary>
    public AppStoreConnectReleaseReadinessService(AppStoreConnectClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <summary>
    /// Checks whether version, build, metadata, and screenshots satisfy the requested readiness contract.
    /// </summary>
    public async Task<AppStoreConnectReleaseReadinessResult> CheckAsync(
        AppStoreConnectReleaseReadinessRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.AppId))
            throw new ArgumentException("AppId is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.VersionString))
            throw new ArgumentException("VersionString is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Locale))
            throw new ArgumentException("Locale is required.", nameof(request));

        if ((request.MetadataLocales?.Length ?? 0) > 0 || (request.ScreenshotSpecs?.Length ?? 0) > 0)
            return await CheckLocalesAsync(request, cancellationToken).ConfigureAwait(false);

        var common = await ReadCommonStateAsync(request, cancellationToken).ConfigureAwait(false);
        return await CheckLocaleAsync(request, common, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AppStoreConnectReleaseReadinessResult> ReadCommonStateAsync(
        AppStoreConnectReleaseReadinessRequest request, CancellationToken cancellationToken)
    {
        var checks = new List<AppStoreConnectReleaseReadinessCheck>();
        var version = (await _client.GetVersionsAsync(
            request.AppId,
            request.VersionString,
            request.Platform,
            limit: 10,
            cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        AddCheck(checks, "version", version is not null, version is null
            ? $"App Store version '{request.VersionString}' was not found for platform '{request.Platform}'."
            : $"App Store version '{request.VersionString}' exists for platform '{request.Platform}'.");

        AppStoreConnectBuildInfo? build = null;
        string? selectedBuildId = null;

        if (version is not null)
        {
            AddCheck(checks, "version.copyright", !string.IsNullOrWhiteSpace(version.Copyright),
                string.IsNullOrWhiteSpace(version.Copyright)
                    ? "The App Store version is missing its required publisher copyright notice."
                    : "The App Store version has a publisher copyright notice.");
            if (!string.IsNullOrWhiteSpace(request.BuildNumber))
            {
                build = (await _client.GetBuildsAsync(
                    request.AppId,
                    request.BuildNumber,
                    limit: 20,
                    marketingVersion: request.VersionString,
                    platform: request.Platform,
                    cancellationToken: cancellationToken).ConfigureAwait(false)).FirstOrDefault();
                AddCheck(checks, "build", build is not null, build is null
                    ? $"Build '{request.BuildNumber}' was not found for version '{request.VersionString}' and platform '{request.Platform}'."
                    : $"Build '{request.BuildNumber}' exists for version '{request.VersionString}' and platform '{request.Platform}'.");

                if (build is not null && request.RequireValidBuild)
                {
                    var valid = string.Equals(build.ProcessingState, "VALID", StringComparison.OrdinalIgnoreCase) && build.Expired != true;
                    AddCheck(checks, "build.valid", valid, valid
                        ? $"Build '{request.BuildNumber}' is VALID and not expired."
                        : $"Build '{request.BuildNumber}' is not selectable: processing state '{build.ProcessingState ?? "unknown"}', expired '{build.Expired?.ToString() ?? "unknown"}'.");
                }

                if (request.RequireSelectedBuild)
                {
                    selectedBuildId = await _client.GetVersionBuildIdAsync(version.Id, cancellationToken).ConfigureAwait(false);
                    var selected = build is not null && string.Equals(selectedBuildId, build.Id, StringComparison.OrdinalIgnoreCase);
                    AddCheck(checks, "build.selected", selected, selected
                        ? $"Build '{request.BuildNumber}' is selected for Distribution."
                        : $"Build '{request.BuildNumber}' is not selected for Distribution.");
                }
            }
        }
        return new AppStoreConnectReleaseReadinessResult
        {
            Version = version, Build = build, SelectedBuildId = selectedBuildId, Checks = checks.ToArray()
        };
    }

    private async Task<AppStoreConnectReleaseReadinessResult> CheckLocaleAsync(
        AppStoreConnectReleaseReadinessRequest request,
        AppStoreConnectReleaseReadinessResult common,
        CancellationToken cancellationToken)
    {
        var checks = common.Checks.ToList();
        var version = common.Version;
        var build = common.Build;
        var selectedBuildId = common.SelectedBuildId;
        AppStoreConnectVersionLocalizationInfo? localization = null;
        var screenshotReadiness = Array.Empty<AppStoreConnectReleaseScreenshotSetReadiness>();
        if (version is not null)
        {
            localization = (await _client.GetVersionLocalizationsAsync(
                version.Id,
                request.Locale,
                limit: 10,
                cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            AddCheck(checks, "localization", localization is not null, localization is null
                ? $"Localization '{request.Locale}' was not found for App Store version '{version.Id}'."
                : $"Localization '{request.Locale}' exists.");

            if (localization is null && request.RequireScreenshots)
                screenshotReadiness = ResolveRequiredScreenshotTypes(request).Select(displayType =>
                    new AppStoreConnectReleaseScreenshotSetReadiness { Locale = request.Locale, ScreenshotDisplayType = displayType }).ToArray();
            if (localization is not null)
            {
                CheckLocalizedMetadata(checks, localization, request);
                if (request.RequireScreenshots)
                    screenshotReadiness = await CheckScreenshotsAsync(checks, localization.Id, request, cancellationToken).ConfigureAwait(false);
            }
        }

        return new AppStoreConnectReleaseReadinessResult
        {
            AppId = request.AppId.Trim(),
            VersionString = request.VersionString.Trim(),
            BuildNumber = string.IsNullOrWhiteSpace(request.BuildNumber) ? null : request.BuildNumber!.Trim(),
            Platform = request.Platform,
            IsReady = checks.Count > 0 && checks.All(static check => check.Passed),
            Version = version,
            Build = build,
            SelectedBuildId = selectedBuildId,
            Localization = localization,
            ScreenshotSets = screenshotReadiness,
            Checks = checks.ToArray()
        };
    }

    private static void CheckLocalizedMetadata(
        List<AppStoreConnectReleaseReadinessCheck> checks,
        AppStoreConnectVersionLocalizationInfo localization,
        AppStoreConnectReleaseReadinessRequest request)
    {
        CheckField(checks, "metadata.description", request.RequireDescription, localization.Description, "description");
        CheckField(checks, "metadata.keywords", request.RequireKeywords, localization.Keywords, "keywords");
        CheckField(checks, "metadata.supportUrl", request.RequireSupportUrl, localization.SupportUrl, "support URL");
        CheckField(checks, "metadata.marketingUrl", request.RequireMarketingUrl, localization.MarketingUrl, "marketing URL");
        CheckField(checks, "metadata.promotionalText", request.RequirePromotionalText, localization.PromotionalText, "promotional text");
        CheckField(checks, "metadata.whatsNew", request.RequireWhatsNew, localization.WhatsNew, "what's new text");
    }

    private async Task<AppStoreConnectReleaseScreenshotSetReadiness[]> CheckScreenshotsAsync(
        List<AppStoreConnectReleaseReadinessCheck> checks,
        string localizationId,
        AppStoreConnectReleaseReadinessRequest request,
        CancellationToken cancellationToken)
    {
        var requiredTypes = ResolveRequiredScreenshotTypes(request);
        if (requiredTypes.Length == 0)
        {
            AddCheck(checks, "screenshots.configured", false, "No required screenshot display types were configured.");
            return Array.Empty<AppStoreConnectReleaseScreenshotSetReadiness>();
        }

        var sets = requiredTypes.All(AppStoreConnectClient.IsDuoScreenshotGroup)
            ? Array.Empty<AppStoreConnectScreenshotSetInfo>()
            : await _client.GetScreenshotSetsAsync(localizationId, limit: 200, cancellationToken).ConfigureAwait(false);
        var result = new List<AppStoreConnectReleaseScreenshotSetReadiness>();
        foreach (var displayType in requiredTypes)
        {
            var set = sets.FirstOrDefault(candidate =>
                string.Equals(candidate.ScreenshotDisplayType, displayType, StringComparison.OrdinalIgnoreCase));
            var isDuo = AppStoreConnectClient.IsDuoScreenshotGroup(displayType);
            if (set is null && !isDuo)
            {
                AddCheck(checks, $"screenshots.{displayType}", false, $"Screenshot set '{displayType}' was not found.");
                result.Add(new AppStoreConnectReleaseScreenshotSetReadiness { Locale = request.Locale, ScreenshotDisplayType = displayType });
                continue;
            }

            var screenshots = isDuo
                ? (await _client.GetDuoScreenshotPlacementsAsync(localizationId, cancellationToken).ConfigureAwait(false))
                    .Select(static placement => placement.ToScreenshot()).ToArray()
                : await _client.GetScreenshotsAsync(set!.Id, limit: 200, cancellationToken).ConfigureAwait(false);
            var deliveryStates = screenshots
                .Select(static screenshot => screenshot.AssetDeliveryState)
                .Where(static state => !string.IsNullOrWhiteSpace(state))
                .Select(static state => state!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static state => state, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var fileNames = screenshots
                .Select(static screenshot => screenshot.FileName)
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name!)
                .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            result.Add(new AppStoreConnectReleaseScreenshotSetReadiness
            {
                Locale = request.Locale,
                ScreenshotDisplayType = displayType,
                ScreenshotSetId = isDuo ? localizationId : set!.Id,
                Count = screenshots.Length,
                AssetDeliveryStates = deliveryStates,
                FileNames = fileNames,
                Screenshots = screenshots.Select(static screenshot => new AppStoreConnectReleaseScreenshotAssetReadiness
                {
                    Id = screenshot.Id,
                    FileName = screenshot.FileName,
                    FileSize = screenshot.FileSize,
                    SourceFileChecksum = screenshot.SourceFileChecksum,
                    AssetDeliveryState = screenshot.AssetDeliveryState
                }).ToArray()
            });

            var enough = screenshots.Length >= Math.Max(1, request.MinimumScreenshotsPerSet);
            AddCheck(checks, $"screenshots.{displayType}.count", enough, enough
                ? $"Screenshot set '{displayType}' has {screenshots.Length} screenshot(s)."
                : $"Screenshot set '{displayType}' has {screenshots.Length} screenshot(s), below required minimum {Math.Max(1, request.MinimumScreenshotsPerSet)}.");

            if (isDuo)
            {
                var requiredDimensions = request.ScreenshotSpec?.ScreenshotSets
                    .FirstOrDefault(mapping => AppStoreConnectClient.IsDuoScreenshotGroup(mapping.ScreenshotDisplayType))
                    ?.AllowedDimensions ?? Array.Empty<string>();
                var seenDimensions = screenshots.Where(screenshot => screenshot.AssetDeliveryState == "COMPLETE")
                    .Select(screenshot => $"{screenshot.ImageAssetWidth}x{screenshot.ImageAssetHeight}")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = requiredDimensions.Where(static dimension => !string.IsNullOrWhiteSpace(dimension))
                    .Select(static dimension => dimension.Trim())
                    .Where(dimension => !seenDimensions.Contains(dimension))
                    .ToArray();
                if (missing.Length > 0)
                    AddCheck(checks, $"screenshots.{displayType}.dimensions", false,
                        $"iPhone Duo screenshots are missing these display sizes: {string.Join(", ", missing)}.");
            }

            if (request.RequireCompleteScreenshots)
            {
                var complete = screenshots.Length > 0 &&
                               screenshots.All(static screenshot => string.Equals(screenshot.AssetDeliveryState, "COMPLETE", StringComparison.OrdinalIgnoreCase));
                AddCheck(checks, $"screenshots.{displayType}.complete", complete, complete
                    ? $"Screenshot set '{displayType}' assets are COMPLETE."
                    : $"Screenshot set '{displayType}' assets are not all COMPLETE.");
            }
        }

        return result.ToArray();
    }

    private static string[] ResolveRequiredScreenshotTypes(AppStoreConnectReleaseReadinessRequest request)
    {
        var configured = request.RequiredScreenshotDisplayTypes ?? Array.Empty<string>();
        if (configured.Length == 0 && request.ScreenshotSpec is not null)
            configured = request.ScreenshotSpec.ScreenshotSets.Select(static set => set.ScreenshotDisplayType).ToArray();

        return configured
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(static value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void CheckField(
        List<AppStoreConnectReleaseReadinessCheck> checks,
        string name,
        bool required,
        string? value,
        string label)
    {
        if (!required)
            return;

        var present = !string.IsNullOrWhiteSpace(value);
        AddCheck(checks, name, present, present
            ? $"Localized {label} is present."
            : $"Localized {label} is missing.");
    }

    private static void AddCheck(
        List<AppStoreConnectReleaseReadinessCheck> checks,
        string name,
        bool passed,
        string message)
    {
        checks.Add(new AppStoreConnectReleaseReadinessCheck
        {
            Name = name,
            Passed = passed,
            Message = message
        });
    }
}
