namespace PowerForge;

public sealed partial class AppStoreConnectScreenshotSyncService
{
    private async Task<(AppStoreConnectScreenshotSetSyncResult Result, string[] Ids, string[] Hashes)> SyncDuoSetAsync(
        AppStoreConnectScreenshotSyncRequest request,
        string localizationId,
        PlannedScreenshotSet planned,
        ScreenshotSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var existing = planned.ExistingScreenshots;
        var files = planned.Preflighted.Files;
        var desiredHashes = files.Select(snapshot.GetSha256).ToArray();
        if (desiredHashes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new InvalidOperationException("The approved iPhone Duo set contains duplicate images.");

        var wanted = new HashSet<string>(desiredHashes, StringComparer.OrdinalIgnoreCase);
        var retained = existing
            .Where(screenshot => screenshot.SourceFileChecksum is { } hash && wanted.Contains(hash))
            .GroupBy(screenshot => screenshot.SourceFileChecksum!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var stale = existing.Where(screenshot => !retained.Values.Contains(screenshot)).ToArray();
        if (stale.Length > 0 && !request.ReplaceExisting)
            throw new InvalidOperationException("The iPhone Duo group contains placements outside the approved set. Review an explicit replacement plan.");

        var specs = await _client.GetDuoScreenshotSpecsAsync(cancellationToken).ConfigureAwait(false);
        var prepared = files.Select((file, index) => new
        {
            File = file,
            Hash = desiredHashes[index],
            SpecIds = FindDuoSpecIds(file, specs)
        }).ToArray();
        var libraryId = await _client.GetAppAssetLibraryIdAsync(request.Spec.AppId, cancellationToken).ConfigureAwait(false);
        var images = new Dictionary<string, AppStoreConnectClient.DuoLibraryImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in prepared)
        {
            snapshot.ValidateUnchanged();
            if (retained.TryGetValue(item.Hash, out var placement) && !string.IsNullOrWhiteSpace(placement.AssetToken))
            {
                var image = await _client.GetDuoLibraryImageAsync(placement.AssetToken!, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Asset library image '{placement.AssetToken}' was not found.");
                var ready = await WaitForDuoImageAsync(image, cancellationToken).ConfigureAwait(false);
                ValidateDuoImage(ready, item.SpecIds, item.Hash, item.File);
                continue;
            }

            images[item.Hash] = await FindOrUploadDuoImageAsync(
                libraryId, item.File, item.Hash, item.SpecIds, cancellationToken).ConfigureAwait(false);
        }

        // Recheck the approved placement identities after potentially slow uploads.
        var current = await _client.GetDuoScreenshotPlacementsAsync(localizationId, cancellationToken).ConfigureAwait(false);
        if (!current.Select(static item => item.Id).SequenceEqual(existing.Select(static item => item.Id), StringComparer.Ordinal))
            throw new InvalidOperationException("The iPhone Duo placements changed during upload. Review the current placements before retrying.");

        foreach (var screenshot in stale)
        {
            snapshot.ValidateUnchanged();
            await _client.DeleteDuoScreenshotPlacementAsync(screenshot.Id, cancellationToken).ConfigureAwait(false);
        }

        var desiredIds = new List<string>(files.Length);
        var uploaded = new List<AppStoreConnectScreenshotUploadResult>();
        foreach (var item in prepared)
        {
            snapshot.ValidateUnchanged();
            if (retained.TryGetValue(item.Hash, out var placement))
            {
                desiredIds.Add(placement.Id);
                continue;
            }

            var image = images[item.Hash];
            var id = await _client.CreateDuoScreenshotPlacementAsync(localizationId, image.Id, cancellationToken).ConfigureAwait(false);
            desiredIds.Add(id);
            uploaded.Add(new AppStoreConnectScreenshotUploadResult
            {
                FilePath = snapshot.GetSourcePath(item.File),
                SourceFileChecksum = item.Hash,
                Screenshot = new AppStoreConnectScreenshotInfo
                {
                    Id = id, FileName = Path.GetFileName(item.File), FileSize = image.FileSize,
                    AssetToken = image.Id, SourceFileChecksum = item.Hash, AssetDeliveryState = "COMPLETE"
                }
            });
        }

        if (!existing.Select(static screenshot => screenshot.Id).SequenceEqual(desiredIds, StringComparer.Ordinal))
            await _client.OrderDuoScreenshotPlacementsAsync(localizationId, desiredIds.ToArray(), cancellationToken).ConfigureAwait(false);

        await WaitForDuoPlacementsAsync(localizationId, desiredIds, desiredHashes, snapshot, cancellationToken).ConfigureAwait(false);
        var result = new AppStoreConnectScreenshotSetSyncResult
        {
            ScreenshotDisplayType = AppStoreConnectClient.IphoneDuoScreenshotGroup,
            ScreenshotSetId = localizationId,
            Path = planned.Preflighted.Folder,
            DeletedCount = stale.Length,
            Uploaded = uploaded.ToArray()
        };
        return (result, desiredIds.ToArray(), desiredHashes);
    }

    private static HashSet<string> FindDuoSpecIds(string file, AppStoreConnectClient.DuoImageSpec[] specs)
    {
        if (!AppStoreConnectScreenshotSyncConfigValidator.TryReadPngDimensions(file, out var width, out var height))
            throw new InvalidOperationException($"iPhone Duo screenshot '{Path.GetFileName(file)}' must be a PNG.");
        var ids = specs.Where(spec => spec.Matches(width, height, new FileInfo(file).Length, Path.GetExtension(file)))
            .Select(static spec => spec.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0)
            throw new InvalidOperationException($"Apple has no iPhone Duo screenshot specification for '{Path.GetFileName(file)}' ({width}x{height}).");
        return ids;
    }

    private async Task<AppStoreConnectClient.DuoLibraryImage> FindOrUploadDuoImageAsync(
        string libraryId, string file, string sha256, HashSet<string> specIds, CancellationToken cancellationToken)
    {
        var referenceName = $"sha256-{sha256.ToLowerInvariant()}";
        using var snapshot = AppStoreConnectScreenshotUploadSnapshot.Capture(file, sha256);
        var matches = await _client.FindDuoLibraryImagesAsync(libraryId, referenceName, cancellationToken).ConfigureAwait(false);
        var image = matches.FirstOrDefault(image => image.ReferenceName == referenceName &&
            image.FileSize == snapshot.Length && (image.CanPlace || image.State is "AWAITING_UPLOAD" or "UPLOAD_COMPLETE"));
        if (image is { State: "AWAITING_UPLOAD", UploadOperations.Length: 0 })
            image = await _client.GetDuoLibraryImageAsync(image.Id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The pending asset library reservation disappeared.");

        image ??= await _client.ReserveDuoLibraryImageAsync(
            libraryId, Path.GetFileName(file), snapshot.Length, referenceName, cancellationToken).ConfigureAwait(false);
        if (image.State == "AWAITING_UPLOAD")
            await _client.UploadDuoLibraryImageAsync(image, snapshot, cancellationToken).ConfigureAwait(false);

        var ready = await WaitForDuoImageAsync(image, cancellationToken).ConfigureAwait(false);
        ValidateDuoImage(ready, specIds, sha256, file);
        return ready;
    }

    private static void ValidateDuoImage(AppStoreConnectClient.DuoLibraryImage image, HashSet<string> specIds, string sha256, string file)
    {
        if (!image.CanPlace || image.SpecId is null || !specIds.Contains(image.SpecId) ||
            !string.Equals(image.ReferenceName, $"sha256-{sha256}", StringComparison.OrdinalIgnoreCase) ||
            image.FileSize != new FileInfo(file).Length)
            throw new InvalidOperationException($"Apple asset '{image.Id}' does not match the approved iPhone Duo image or specification.");
    }

    private async Task<AppStoreConnectClient.DuoLibraryImage> WaitForDuoImageAsync(
        AppStoreConnectClient.DuoLibraryImage image, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_replacementInventoryTimeout);
        try
        {
            while (!image.CanPlace)
            {
                if (image.State is not ("AWAITING_UPLOAD" or "UPLOAD_COMPLETE"))
                    throw new InvalidOperationException($"App Store Connect image '{image.Id}' is in state '{image.State}'.");
                await _delay(ReplacementInventoryPollInterval, timeout.Token).ConfigureAwait(false);
                image = await _client.GetDuoLibraryImageAsync(image.Id, timeout.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The uploaded asset library image disappeared.");
            }

            return image;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"App Store Connect image '{image.Id}' is still processing. Retry from the same approved PNGs.");
        }
    }

    private async Task WaitForDuoPlacementsAsync(string localizationId, IReadOnlyList<string> ids, string[] sha256,
        ScreenshotSnapshot snapshot, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_replacementInventoryTimeout);
        try
        {
            while (true)
            {
                if (await DuoPlacementsMatchAsync(localizationId, ids, sha256, snapshot, timeout.Token).ConfigureAwait(false))
                    return;

                await _delay(ReplacementInventoryPollInterval, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("App Store Connect did not return the expected active iPhone Duo placements in order.");
        }
    }

    private async Task<bool> DuoPlacementsMatchAsync(string localizationId, IReadOnlyList<string> ids, string[] sha256,
        ScreenshotSnapshot snapshot, CancellationToken cancellationToken)
    {
        snapshot.ValidateUnchanged();
        var placements = await _client.GetDuoScreenshotPlacementsAsync(localizationId, cancellationToken).ConfigureAwait(false);
        var actual = placements.Select(static placement => placement.ToScreenshot()).ToArray();
        return actual.Select(static screenshot => screenshot.Id).SequenceEqual(ids, StringComparer.Ordinal) &&
               actual.Select(static screenshot => screenshot.SourceFileChecksum).SequenceEqual(sha256, StringComparer.OrdinalIgnoreCase) &&
               actual.All(static screenshot => screenshot.AssetDeliveryState == "COMPLETE");
    }
}
