using System.Net.Http;
using System.Text.RegularExpressions;

namespace PowerForge;

internal static class RepositoryUploadRetry
{
    private static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90) };
    private static readonly Regex HttpStatus = new(
        @"(?ix)\b(?:HTTP(?:/\d(?:\.\d)?)?(?:\s+(?:error|status(?:\s+code)?))?|(?:response\s+)?status(?:\s*code)?(?:\s+does\s+not\s+indicate\s+success)?)\s*[:=]?\s*[\[('""\s]*(?<code>[45]\d\d)\b|\((?<code>[45]\d\d)(?:\s+[^)]{1,40})?\)|\b(?<code>[45]\d\d)\s*\((?:[^)]{2,55})\)",
        RegexOptions.CultureInvariant);
    private static readonly Regex PermanentFailure = new(
        @"(?i)\b(?:unauthorized|forbidden|conflict|bad request|unprocessable entity|validation failed|invalid package)\b|\b(?:invalid|expired|revoked)\s+(?:API\s*key|token)\b|\b(?:API\s*key|token)\b[^.\r\n]{0,80}\b(?:invalid|expired|revoked)\b|already (?:exists|available|been pushed)|feed already contains|cannot be published as the current version",
        RegexOptions.CultureInvariant);
    private static readonly Regex TransportFailure = new(
        @"(?i)error while copying content to a stream|connection (?:was |has been )?(?:unexpectedly )?(?:reset|closed|aborted)|underlying connection was closed|connection.*forcibly closed|\btime(?:d out|out)\b|\b(?:request timeout|too many requests|internal server error|bad gateway|service unavailable|gateway timeout)\b",
        RegexOptions.CultureInvariant);

    internal static bool IsTransient(string detail)
    {
        if (PermanentFailure.IsMatch(detail))
            return false;
        var statuses = HttpStatus.Matches(detail).Cast<Match>()
            .Select(match => int.Parse(match.Groups["code"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        return statuses.Length > 0
            ? statuses.All(status => status is 408 or 413 or 429 || status >= 500)
            : TransportFailure.IsMatch(detail);
    }

    internal static bool IsPublicGalleryEndpoint(string? endpoint)
        => string.IsNullOrWhiteSpace(endpoint) ||
           Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
           (uri.Host.Equals("www.powershellgallery.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("powershellgallery.com", StringComparison.OrdinalIgnoreCase)) &&
           new[] { "/api/v2", "/api/v2/package", "/api/v3/index.json" }.Contains(
               uri.AbsolutePath.TrimEnd('/'), StringComparer.OrdinalIgnoreCase);

    /// <summary>A null result means the package was verified after an ambiguous upload.</summary>
    internal static RepositoryPublishResult? Execute(
        Func<RepositoryPublishResult> upload,
        Func<bool> exactVersionExists,
        Action<RepositoryPublishDiagnosticException>? attemptFailed,
        ILogger logger,
        CancellationToken cancellationToken,
        Action<TimeSpan, CancellationToken>? delay = null,
        bool requireInitialAbsence = false,
        Func<bool>? verifyPublishedPackage = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool initiallyAbsent = false;
        try
        {
            initiallyAbsent = !exactVersionExists();
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsLookupFailure(error))
        {
            logger.Verbose(error.Message);
            if (requireInitialAbsence)
                throw new ReleasePreflightException("The Gallery could not verify that this version is available to publish.",
                    "Run Publish again once the Gallery read endpoint is available.", error);
        }
        if (requireInitialAbsence && !initiallyAbsent)
            throw new ReleasePreflightException("This version already exists on the PowerShell Gallery.",
                "Choose a new version for this release. A completed upload can be resumed from its checkpoint.");

        bool uploadWasAmbiguous = false;
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = upload();
                if (attempt > 0)
                    logger.ReleaseStatus(ReleaseStatusKind.Success, "PowerShell Gallery",
                        $"Upload succeeded on attempt {attempt + 1} · continuing the release.");
                return result;
            }
            catch (RepositoryPublishDiagnosticException error)
            {
                attemptFailed?.Invoke(error);
                bool conflictAfterAmbiguity = uploadWasAmbiguous &&
                    HttpStatus.Matches(error.PublishDetail ?? error.Message).Cast<Match>()
                        .Any(static match => match.Groups["code"].Value == "409");
                if (!(error.IsTransientUpload || conflictAfterAmbiguity) || !IsPublicGalleryEndpoint(error.Report.RegisteredUri))
                    throw;
                uploadWasAmbiguous = true;
                error.VerifyGalleryVersionOnRetry = true;
                bool terminalAttempt = attempt == Backoff.Length || conflictAfterAmbiguity;

                if (!terminalAttempt)
                {
                    var wait = Backoff[attempt];
                    logger.ReleaseStatus(ReleaseStatusKind.Warning, "PowerShell Gallery",
                        $"{error.ShortPublishDetail()} · checking the exact version in {wait.TotalSeconds:0}s (attempt {attempt + 2}/{Backoff.Length + 1}).");
                    if (delay is null)
                        Task.Delay(wait, cancellationToken).GetAwaiter().GetResult();
                    else
                        delay(wait, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();

                bool published;
                try
                {
                    published = exactVersionExists();
                }
                catch (Exception lookupError) when (!cancellationToken.IsCancellationRequested && IsLookupFailure(lookupError))
                {
                    logger.ReleaseStatus(ReleaseStatusKind.Failure, "PowerShell Gallery",
                        "Exact-version lookup failed · run Publish again to verify the upload before retrying.");
                    logger.Verbose(lookupError.Message);
                    throw new ReleasePreflightException(
                        "The Gallery upload outcome could not be verified.", "Run Publish again to verify the exact version.", error);
                }
                if (published)
                {
                    if (verifyPublishedPackage?.Invoke() != true)
                        throw UnverifiedPublishedVersion(error);

                    logger.ReleaseStatus(ReleaseStatusKind.Success, "PowerShell Gallery",
                        "Published package matches the prepared payload · continuing the release.");
                    return null;
                }
                if (terminalAttempt)
                    throw;

                logger.ReleaseStatus(ReleaseStatusKind.Info, "PowerShell Gallery",
                    $"Exact version is absent · retrying upload ({attempt + 2}/{Backoff.Length + 1}).");
            }
        }
    }

    internal static ReleasePreflightException UnverifiedPublishedVersion(Exception? cause = null)
        => new("The Gallery version's package could not be confirmed.",
            "Verify the published package separately. Use a new version for any further publication from this release.", cause);

    private static bool IsLookupFailure(Exception error)
        => error is HttpRequestException or OperationCanceledException or System.IO.IOException or
            System.IO.InvalidDataException or System.Xml.XmlException;
}
