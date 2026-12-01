using System.Net.Http;
using System.Text.Json;

namespace PowerForge;

public sealed partial class AppStoreConnectClient
{
    internal const string IphoneDuoScreenshotGroup = "IPHONE_DUO_PROFILE";

    private const string LibraryImageType = "appAssetLibraryImages";
    private const string LibraryPlacementType = "appAssetLibraryPlacements";

    internal static bool IsDuoScreenshotGroup(string value)
        => string.Equals(value, IphoneDuoScreenshotGroup, StringComparison.OrdinalIgnoreCase);

    internal Task<DuoScreenshotPlacement[]> GetDuoScreenshotPlacementsAsync(
        string localizationId, CancellationToken cancellationToken)
        => GetArrayAsync(
            $"appStoreVersionLocalizations/{Uri.EscapeDataString(localizationId)}/placements" +
            $"?filter%5BplacementType%5D=APP_SCREENSHOT&filter%5BplacementGroup%5D={IphoneDuoScreenshotGroup}" +
            "&sort=placementGroupPosition&include=image&limit=200",
            ParseDuoScreenshotPlacement, cancellationToken);

    internal async Task<string> GetAppAssetLibraryIdAsync(string appId, CancellationToken cancellationToken)
        => await GetSingleAsync($"apps/{Uri.EscapeDataString(appId)}/assetLibrary", item => GetString(item, "id"),
                cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"App Store Connect returned no asset library for app '{appId}'.");

    internal async Task<DuoImageSpec[]> GetDuoScreenshotSpecsAsync(CancellationToken cancellationToken)
    {
        var specsByResource = await GetArrayAsync(
            $"appAssetLibraryRefData?filter%5BplacementProfileGroups%5D={IphoneDuoScreenshotGroup}&filter%5BplacementTypes%5D=APP_SCREENSHOT",
            item =>
            {
                var attributes = GetAttributes(item);
                var allowed = attributes.GetProperty("placementTypes").EnumerateArray()
                    .Where(type => GetString(type, "placementTypeId") == "APP_SCREENSHOT")
                    .SelectMany(type => type.GetProperty("specMappings").EnumerateArray())
                    .Where(mapping => GetString(mapping, "placementGroupId") == IphoneDuoScreenshotGroup)
                    .SelectMany(mapping => mapping.GetProperty("specs").EnumerateArray())
                    .Select(id => id.GetString())
                    .ToHashSet(StringComparer.Ordinal);
                return attributes.GetProperty("imageSpecs").EnumerateArray()
                    .Where(spec => allowed.Contains(GetString(spec, "specId")))
                    .Select(ParseDuoImageSpec).ToArray();
            }, cancellationToken).ConfigureAwait(false);
        return specsByResource.SelectMany(static specs => specs).ToArray();
    }

    private static DuoImageSpec ParseDuoImageSpec(JsonElement spec)
    {
        var dimensions = spec.GetProperty("dimensions");
        return new DuoImageSpec(spec.GetProperty("specId").GetString()!,
            dimensions.GetProperty("minWidth").GetInt32(), dimensions.GetProperty("maxWidth").GetInt32(),
            dimensions.GetProperty("minHeight").GetInt32(), dimensions.GetProperty("maxHeight").GetInt32(),
            spec.GetProperty("maxFileSize").GetInt64(),
            spec.GetProperty("fileExtensions").EnumerateArray().Select(extension => extension.GetString()!).ToArray());
    }

    internal Task<DuoLibraryImage[]> FindDuoLibraryImagesAsync(
        string libraryId, string referenceName, CancellationToken cancellationToken)
        => GetArrayAsync(
            $"appAssetLibraries/{Uri.EscapeDataString(libraryId)}/images?filter%5BreferenceName%5D={Uri.EscapeDataString(referenceName)}",
            ParseDuoLibraryImage, cancellationToken);

    internal Task<DuoLibraryImage?> GetDuoLibraryImageAsync(string imageId, CancellationToken cancellationToken)
        => GetSingleAsync($"{LibraryImageType}/{Uri.EscapeDataString(imageId)}", ParseDuoLibraryImage, cancellationToken);

    internal Task<DuoLibraryImage> ReserveDuoLibraryImageAsync(
        string libraryId, string fileName, long fileSize, string referenceName, CancellationToken cancellationToken)
        => PostSingleAsync(LibraryImageType, new
        {
            data = new
            {
                type = LibraryImageType,
                attributes = new { fileName, fileSize, referenceName, category = "APP_SCREENSHOTS_AND_PREVIEWS" },
                relationships = new { assetLibrary = AssetLibraryLink("appAssetLibraries", libraryId) }
            }
        }, ParseDuoLibraryImage, cancellationToken);

    internal async Task UploadDuoLibraryImageAsync(
        DuoLibraryImage image, AppStoreConnectScreenshotUploadSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (image.UploadOperations.Length == 0)
            throw new InvalidOperationException($"Asset library reservation '{image.Id}' has no upload operations.");
        foreach (var operation in image.UploadOperations)
            await ExecuteUploadOperationAsync(snapshot, operation, cancellationToken).ConfigureAwait(false);
        snapshot.ValidateUnchanged();
        using var response = await SendJsonAsync(new HttpMethod("PATCH"), $"{LibraryImageType}/{Uri.EscapeDataString(image.Id)}",
            new { data = new { type = LibraryImageType, id = image.Id, attributes = new { uploaded = true } } },
            cancellationToken).ConfigureAwait(false);
    }

    internal Task<string> CreateDuoScreenshotPlacementAsync(
        string localizationId, string imageId, CancellationToken cancellationToken)
        => PostSingleAsync(LibraryPlacementType, new
        {
            data = new
            {
                type = LibraryPlacementType,
                attributes = new { placementType = "APP_SCREENSHOT", placementGroup = IphoneDuoScreenshotGroup },
                relationships = new
                {
                    image = AssetLibraryLink(LibraryImageType, imageId),
                    appStoreVersionLocalization = AssetLibraryLink("appStoreVersionLocalizations", localizationId)
                }
            }
        }, item => item.GetProperty("id").GetString()!, cancellationToken);

    internal async Task OrderDuoScreenshotPlacementsAsync(
        string localizationId, string[] placementIds, CancellationToken cancellationToken)
    {
        const string type = "appAssetLibraryPlacementOrderingRequests";
        using var response = await SendJsonAsync(HttpMethod.Post, type, new
        {
            data = new
            {
                type,
                attributes = new { placementGroup = IphoneDuoScreenshotGroup },
                relationships = new
                {
                    orderedPlacements = new { data = placementIds.Select(id => new { type = LibraryPlacementType, id }).ToArray() },
                    appStoreVersionLocalization = AssetLibraryLink("appStoreVersionLocalizations", localizationId)
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal Task DeleteDuoScreenshotPlacementAsync(string placementId, CancellationToken cancellationToken)
        => DeleteAssetLibraryResourceAsync(LibraryPlacementType, placementId, cancellationToken);

    private async Task DeleteAssetLibraryResourceAsync(string type, string id, CancellationToken cancellationToken)
    {
        using var response = await SendJsonAsync(HttpMethod.Delete, $"{type}/{Uri.EscapeDataString(id)}",
            null, cancellationToken).ConfigureAwait(false);
    }

    private static object AssetLibraryLink(string type, string id) => new { data = new { type, id } };

    private static DuoScreenshotPlacement ParseDuoScreenshotPlacement(JsonElement item, JsonElement page)
    {
        var imageId = item.GetProperty("relationships").GetProperty("image").GetProperty("data").GetProperty("id").GetString();
        var image = page.GetProperty("included").EnumerateArray().Single(candidate =>
            GetString(candidate, "type") == LibraryImageType && GetString(candidate, "id") == imageId);
        return new DuoScreenshotPlacement(item.GetProperty("id").GetString()!,
            GetString(GetAttributes(item), "state"), ParseDuoLibraryImage(image));
    }

    private static DuoLibraryImage ParseDuoLibraryImage(JsonElement item)
    {
        var attributes = GetAttributes(item);
        attributes.TryGetProperty("imageAsset", out var image);
        return new DuoLibraryImage(item.GetProperty("id").GetString()!, GetString(attributes, "referenceName"),
            GetString(attributes, "fileName"), GetInt64(attributes, "fileSize"), GetString(attributes, "state"),
            GetString(attributes, "specId"), GetInt64(image, "width"), GetInt64(image, "height"),
            GetUploadOperations(attributes, "uploadOperations"));
    }

    internal sealed record DuoLibraryImage(string Id, string? ReferenceName, string? FileName, long? FileSize,
        string? State, string? SpecId, long? Width, long? Height, AppStoreConnectUploadOperation[] UploadOperations)
    {
        internal bool CanPlace => State is "PREPARE_FOR_SUBMISSION" or "READY_FOR_REVIEW" or
            "WAITING_FOR_REVIEW" or "IN_REVIEW" or "ACCEPTED" or "APPROVED";
    }

    internal sealed record DuoScreenshotPlacement(string Id, string? State, DuoLibraryImage Image)
    {
        internal AppStoreConnectScreenshotInfo ToScreenshot() => new()
        {
            Id = Id, FileName = Image.FileName, FileSize = Image.FileSize,
            SourceFileChecksum = Image.ReferenceName?.StartsWith("sha256-", StringComparison.Ordinal) == true
                ? Image.ReferenceName.Substring("sha256-".Length) : null,
            AssetToken = Image.Id,
            ImageAssetWidth = Image.Width,
            ImageAssetHeight = Image.Height,
            AssetDeliveryState = Image.CanPlace && (State == "ACTIVE" || State is
                "PARENT_PREPARE_FOR_SUBMISSION" or "PARENT_READY_FOR_REVIEW" or "PARENT_WAITING_FOR_REVIEW" or
                "PARENT_IN_REVIEW" or "PARENT_ACCEPTED" or "PARENT_APPROVED") ? "COMPLETE" : State
        };
    }

    internal sealed record DuoImageSpec(string Id, int MinWidth, int MaxWidth, int MinHeight, int MaxHeight,
        long MaxFileSize, string[] FileExtensions)
    {
        internal bool Matches(int width, int height, long length, string extension)
            => width >= MinWidth && width <= MaxWidth && height >= MinHeight && height <= MaxHeight &&
               length <= MaxFileSize && FileExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }
}
