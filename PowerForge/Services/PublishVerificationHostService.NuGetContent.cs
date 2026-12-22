using System.Net.Http;
using System.Text.Json;
using NuGet.Packaging;
using NuGet.Versioning;

namespace PowerForge;

public sealed partial class PublishVerificationHostService
{
    // Older reports have only an identity and keep their original availability probe.
    // New reports bind both the version listing and the actual content, even on duplicate pushes.
    private async Task<PublishVerificationResult> VerifyNuGetContentAsync(
        Uri uri, NuGetPackageIdentity identity, string expectedHash, CancellationToken token)
    {
        var label = $"{identity.Id} {identity.Version}";
        bool indexed = false;
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(token);
        transfer.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            using var index = await _httpClient.GetAsync(new Uri(uri, "../index.json"),
                HttpCompletionOption.ResponseHeadersRead, transfer.Token).ConfigureAwait(false);
            if (!index.IsSuccessStatusCode) return RegistryFailure(label, index);
            using (var stream = await FrameworkCompatibility.ReadAsStreamAsync(index.Content, transfer.Token).ConfigureAwait(false))
            using (var json = await JsonDocument.ParseAsync(stream, cancellationToken: transfer.Token).ConfigureAwait(false))
            {
                var wanted = NuGetVersion.Parse(identity.Version);
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Array)
                    return NotVisible($"{label} version listing was incomplete.");
                indexed = versions.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String &&
                    NuGetVersion.TryParse(item.GetString(), out var version) && wanted.Equals(version));
            }
            if (!indexed) return NotVisible($"{label} is waiting for indexing.");

            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, transfer.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var failure = RegistryFailure(label, response);
                failure.Indexed = true;
                return failure;
            }

            // Do not buffer hundreds of megabytes for each concurrent tool download.
            var path = Path.Combine(Path.GetTempPath(), $"pf-check-{Guid.NewGuid():N}.nupkg");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            using var content = await FrameworkCompatibility.ReadAsStreamAsync(response.Content, transfer.Token).ConfigureAwait(false);
            await content.CopyToAsync(file, 81920, transfer.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long length && file.Length != length)
                throw new IOException("Incomplete registry download.");
            file.Position = 0;
            try
            {
                using var package = new PackageArchiveReader(file, leaveStreamOpen: true);
                await package.ValidatePackageEntriesAsync(transfer.Token).ConfigureAwait(false);
                var actual = package.GetIdentity();
                var signature = await package.GetPrimarySignatureAsync(transfer.Token).ConfigureAwait(false);
                if (signature != null)
                    await package.ValidateIntegrityAsync(signature.SignatureContent, transfer.Token).ConfigureAwait(false);
                bool match = string.Equals(actual.Id, identity.Id, StringComparison.OrdinalIgnoreCase) &&
                    actual.Version.Equals(NuGetVersion.Parse(identity.Version)) &&
                    string.Equals(package.GetContentHash(transfer.Token), expectedHash, StringComparison.Ordinal);
                var result = match ? Verified($"{label} is indexed and matches the submitted content.")
                    : Failed($"{label} does not match the submitted package.");
                result.Indexed = result.Downloaded = true;
                result.ContentVerified = match;
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new PublishVerificationResult { Status = PublishVerificationStatus.Failed, Indexed = true,
                    Downloaded = true, Summary = $"{label} package validation failed ({ex.GetType().Name})." };
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            var pending = NotVisible($"{label} registry read failed ({ex.GetType().Name}).");
            pending.Indexed = indexed;
            return pending;
        }
    }

    private static PublishVerificationResult RegistryFailure(string label, HttpResponseMessage response)
    {
        var result = ProbeFailed(label, response.StatusCode);
        var retry = response.Headers.RetryAfter;
        result.RetryNotBeforeUtc = retry?.Date ?? (DateTimeOffset.UtcNow + retry?.Delta);
        return result;
    }
}
