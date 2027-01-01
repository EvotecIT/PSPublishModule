using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Xml;

namespace PowerForge;

public sealed partial class ManagedModuleRepositoryClient
{
    private static readonly TimeSpan GalleryIndexingDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GalleryReadbackTimeout = TimeSpan.FromSeconds(30);

    private async Task<ManagedModulePackagePublishResult> PublishPowerShellGalleryPackageAsync(
        ManagedModuleRepository repository,
        string package,
        string publishAddress,
        RepositoryCredential? credential,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(Path.GetTempPath(), "PowerForge", "gallery-upload", Guid.NewGuid().ToString("N"));
        var snapshot = Path.Combine(directory, Path.GetFileName(package));
        try
        {
            Directory.CreateDirectory(directory);
            using (var original = File.OpenRead(package))
            using (var copy = CreatePackageFileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await original.CopyToAsync(copy, PackageCopyBufferSize, cancellationToken).ConfigureAwait(false);

            return await PublishPowerShellGallerySnapshotAsync(repository, package, snapshot, publishAddress, credential,
                apiKey, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<ManagedModulePackagePublishResult> PublishPowerShellGallerySnapshotAsync(
        ManagedModuleRepository repository,
        string package,
        string snapshot,
        string publishAddress,
        RepositoryCredential? credential,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = _packageReader.ReadMetadata(snapshot);
        var id = ManagedModulePackageIdentity.RequireSafeId(metadata.Id, nameof(metadata.Id));
        if (!PackageVersionUtility.TryNormalizeExact(metadata.Version, out var version))
            throw new InvalidOperationException($"Package '{id}' has an invalid version for PowerShell Gallery.");
        string expectedHash;
        using (var file = File.OpenRead(snapshot))
        using (var sha256 = SHA256.Create())
            expectedHash = FormatSha256(sha256.ComputeHash(file));
        var readbackDirectory = Path.Combine(Path.GetDirectoryName(snapshot)!, "readback");
        var identity = $"'{id}' version '{version}'";
        var endpoint = DescribeUploadTarget(publishAddress);
        var retryDelays = _options.MaxRetries <= 0 ? Array.Empty<TimeSpan>() : _options.GalleryUploadRetryDelays;
        var attempts = retryDelays.Count + 1;
        for (var attempt = 1; ; attempt++)
        {
            var timer = Stopwatch.StartNew();
            string failure;
            var upload = attempt == 1 ? $"Upload of {identity} to {endpoint}" : $"Upload attempt {attempt}/{attempts} of {identity} to {endpoint}";
            try
            {
                var result = await PublishPackageAttemptAsync(repository, package, snapshot, publishAddress, credential, apiKey,
                    singleAttempt: true, cancellationToken).ConfigureAwait(false);
                // After an upload without an answer, a conflict can mean that the earlier attempt arrived.
                if (attempt == 1 || !result.Duplicate)
                    return result;
                failure = $"{upload} returned HTTP 409 after {OperationDisplay.FormatDuration(timer.Elapsed)}.";
            }
            catch (Exception exception) when (IsAmbiguousGalleryUpload(exception, cancellationToken))
            {
                failure = $"{upload} ended after {OperationDisplay.FormatDuration(timer.Elapsed)} " +
                          $"with no confirmed publication result ({DescribeUploadFailure(exception)}).";
            }

            _logger.Warn($"{failure} Checking the exact public package.");
            if (await VerifyGalleryUploadAsync(repository, id, version, expectedHash, failure, readbackDirectory, cancellationToken).ConfigureAwait(false))
                return ConfirmGalleryUpload(package, publishAddress, identity);

            if (attempt == attempts)
                throw CreateGalleryUploadFailure(repository, failure, $"Gallery returned HTTP 404 for the exact version after {attempts} upload attempt(s).");

            var wait = retryDelays[attempt - 1];
            _logger.Warn($"Gallery does not have {identity}. Uploading the same package again in {OperationDisplay.FormatDuration(wait)} (attempt {attempt + 1}/{attempts}).");
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            // The earlier upload may have become visible during the wait.
            if (wait > GalleryIndexingDelay &&
                await VerifyGalleryUploadAsync(repository, id, version, expectedHash, failure, readbackDirectory, cancellationToken).ConfigureAwait(false))
                return ConfirmGalleryUpload(package, publishAddress, identity);
        }
    }

    private async Task<bool> VerifyGalleryUploadAsync(
        ManagedModuleRepository repository,
        string id,
        string version,
        string expectedHash,
        string failure,
        string directory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // HttpClient copies default headers to requests on other origins too.
        if (_httpClient.DefaultRequestHeaders.Any(header =>
                !header.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase) &&
                !header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
        {
            throw CreateGalleryUploadFailure(repository, failure,
                "Exact Gallery readback was skipped because this HTTP client has additional default headers that could be forwarded to the CDN.");
        }

        var uri = BuildPowerShellGalleryCdnPackageUri(id, version);
        using var readback = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readback.CancelAfter(GalleryReadbackTimeout);

        async Task<ManagedModuleDownloadResult?> ReadExactPackageAsync()
        {
            try
            {
                return await DownloadHttpPackageToFileAsync(repository, uri, id, version, directory, credential: null,
                    allowMissing: false, readback.Token).ConfigureAwait(false);
            }
            catch (ManagedModuleRepositoryException exception) when (exception.StatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        try
        {
            var published = await ReadExactPackageAsync().ConfigureAwait(false);
            if (published is null)
            {
                await Task.Delay(GalleryIndexingDelay, readback.Token).ConfigureAwait(false);
                published = await ReadExactPackageAsync().ConfigureAwait(false);
            }
            if (published is null)
                return false;
            if (string.Equals(published.PackageSha256, expectedHash, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or ManagedModuleRepositoryException or
                                           IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
                                           OperationCanceledException or TimeoutException or XmlException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw CreateGalleryUploadFailure(repository, failure, $"Exact Gallery readback was inconclusive ({DescribeUploadFailure(exception)}).");
        }
        throw CreateGalleryUploadFailure(repository, failure, "The public package bytes differ from the package that was submitted.");
    }

    private ManagedModulePackagePublishResult ConfirmGalleryUpload(string package, string publishAddress, string identity)
    {
        var message = $"Confirmed {identity} on PowerShell Gallery by matching the exact package bytes.";
        _logger.Info(message);
        return new ManagedModulePackagePublishResult { PackagePath = package, PublishSource = publishAddress, Published = true, Message = message };
    }

    private static bool IsAmbiguousGalleryUpload(Exception exception, CancellationToken cancellationToken)
        => !cancellationToken.IsCancellationRequested &&
           (exception is HttpRequestException or OperationCanceledException ||
            exception is ManagedModuleRepositoryException { StatusCode: int statusCode } &&
            (statusCode == 413 || RepositoryRetryTiming.IsTransientStatus((HttpStatusCode)statusCode, includeNotFound: false)));

    private static string DescribeUploadFailure(Exception exception)
    {
        if (exception is ManagedModuleRepositoryException { StatusCode: int statusCode })
            return $"HTTP {statusCode}";
        if (exception is OperationCanceledException or TimeoutException)
            return "request timed out";
        var cause = exception.GetBaseException();
        return cause is SocketException socket
            ? $"socket error {socket.SocketErrorCode}"
            : $"{cause.GetType().Name}, HRESULT 0x{cause.HResult:X8}";
    }

    private static ManagedModuleRepositoryException CreateGalleryUploadFailure(
        ManagedModuleRepository repository, string failure, string readback)
        => new("Publish", repository.Name, repository.Source, $"{failure} {readback}",
            "Check the exact public Gallery version and its bytes before starting a new upload.");
}
