using System.IO.Compression;
using System.Net;
using System.Xml.Linq;

namespace PowerForge;

/// <summary>
/// Restores exact public NuGet package bytes before a verified GitHub release recovery.
/// </summary>
internal sealed partial class PublishedNuGetAssetRecoveryService
{
    private readonly ILogger _logger;
    private readonly NuGetV3PackageDownloader? _downloader;
    private readonly TimeSpan _indexingTimeout;
    private readonly TimeSpan _retryDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly int _serviceIndexRequestTimeoutSeconds;
    private readonly int _downloadRequestTimeoutSeconds;

    internal PublishedNuGetAssetRecoveryService(
        ILogger logger,
        NuGetV3PackageDownloader? downloader = null,
        TimeSpan? indexingTimeout = null,
        TimeSpan? retryDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        int serviceIndexRequestTimeoutSeconds = 30,
        int downloadRequestTimeoutSeconds = 10 * 60)
    {
        if (serviceIndexRequestTimeoutSeconds < 1)
            throw new ArgumentOutOfRangeException(nameof(serviceIndexRequestTimeoutSeconds));
        if (downloadRequestTimeoutSeconds < 1)
            throw new ArgumentOutOfRangeException(nameof(downloadRequestTimeoutSeconds));

        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _downloader = downloader;
        _indexingTimeout = indexingTimeout ?? PublishedReleaseVerifier.DefaultTimeout;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
        _serviceIndexRequestTimeoutSeconds = serviceIndexRequestTimeoutSeconds;
        _downloadRequestTimeoutSeconds = downloadRequestTimeoutSeconds;
        _delay = delay ?? Task.Delay;
    }

    internal string[] Restore(
        string serviceIndexUrl,
        string expectedVersion,
        IEnumerable<string> releaseAssetPaths,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serviceIndexUrl))
            throw new InvalidOperationException(
                "Verified GitHub recovery requires Packages.PublishSource to restore exact published NuGet bytes.");
        if (string.IsNullOrWhiteSpace(expectedVersion))
            throw new InvalidOperationException(
                "Verified GitHub recovery requires an exact release version to restore published NuGet bytes.");
        if (releaseAssetPaths is null)
            throw new ArgumentNullException(nameof(releaseAssetPaths));

        var normalizedAssetPaths = releaseAssetPaths
            .Where(path =>
                !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var symbolPackagePaths = normalizedAssetPaths
            .Where(path => string.Equals(
                Path.GetExtension(path),
                ".snupkg",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (symbolPackagePaths.Length > 0)
        {
            throw new InvalidOperationException(
                "Verified GitHub recovery cannot prove byte identity for published symbol packages. " +
                "Remove symbol assets from the release contract or resume from the original signed payload: " +
                string.Join(", ", symbolPackagePaths.Select(Path.GetFileName)));
        }

        var packagePaths = normalizedAssetPaths
            .Where(path => string.Equals(
                Path.GetExtension(path),
                ".nupkg",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var plans = new List<PackageRecoveryPlan>(packagePaths.Length);

        foreach (var packagePath in packagePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(packagePath))
                throw new FileNotFoundException(
                    $"The rebuilt NuGet asset required for recovery was not found: {packagePath}",
                    packagePath);

            var localIdentity = ReadIdentity(packagePath);
            ValidateIdentity(localIdentity, expectedVersion, packagePath, "rebuilt");
            var expectedReleaseZipName = $"{localIdentity.Id}.{expectedVersion}.zip";
            var releaseZipMatches = normalizedAssetPaths
                .Where(path => string.Equals(
                    Path.GetFileName(path),
                    expectedReleaseZipName,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (releaseZipMatches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Verified GitHub recovery found multiple release ZIPs for package '{localIdentity.Id}': " +
                    string.Join(", ", releaseZipMatches));
            }

            plans.Add(new PackageRecoveryPlan(
                packagePath,
                localIdentity,
                releaseZipMatches.SingleOrDefault()));
        }

        if (plans.Where(p => p.ReleaseZipPath != null)
            .GroupBy(p => p.ReleaseZipPath, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidOperationException("Multiple rebuilt packages claim the same release ZIP.");

        var rewrites = new List<RecoveryFileRewrite>(plans.Count * 2);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? readback = null;
        bool applied = false;
        try
        {
            DownloadBatchAsync(plans, serviceIndexUrl, expectedVersion, cancellationToken)
                .GetAwaiter().GetResult();
            readback = timer.Elapsed;
            foreach (var plan in plans)
                rewrites.Add(new RecoveryFileRewrite(plan.PackagePath, plan.PublishedPackagePath));

            var archives = plans.Where(p => p.ReleaseZipPath != null).ToArray();
            if (archives.Length > 0)
            {
                var rebuilt = plans.ToDictionary(p => p.PublishedPackagePath, p => p.PackagePath,
                    StringComparer.OrdinalIgnoreCase);
                var libraries = IndexLibraries(plans, cancellationToken);
                ReleaseBatch.Run(archives.Length, 2, cancellationToken, (i, token) =>
                {
                    var plan = archives[i];
                    RewriteReleaseZipFromPublishedPackages(libraries, plan.PublishedPackagePath,
                        rebuilt, plan.ReleaseZipPath!, plan.PublishedReleaseZipPath!, token);
                });
                foreach (var plan in archives)
                    rewrites.Add(new RecoveryFileRewrite(plan.ReleaseZipPath!, plan.PublishedReleaseZipPath!));
            }

            RecoveryFileReplacementTransaction.Apply(rewrites, cancellationToken);
            applied = true;
            timer.Stop();
            foreach (var plan in plans)
            {
                _logger.Info(
                    $"Restored exact published NuGet bytes for GitHub recovery: {plan.Identity.Id} {expectedVersion}");
                if (!string.IsNullOrWhiteSpace(plan.ReleaseZipPath))
                    _logger.Info($"Restored published package payload in release ZIP: {Path.GetFileName(plan.ReleaseZipPath)}");
            }

            return plans
                .SelectMany(static plan => new[] { plan.PackagePath, plan.ReleaseZipPath })
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(static path => path!)
                .ToArray();
        }
        finally
        {
            timer.Stop();
            foreach (var rewrite in rewrites)
            {
                TryDelete(rewrite.ReplacementPath);
                if (rewrite.DeleteBackupOnCleanup)
                    TryDelete(rewrite.BackupPath);
            }
            foreach (var plan in plans)
            {
                TryDelete(plan.PublishedPackagePath);
                TryDelete(plan.PublishedReleaseZipPath);
            }
            var elapsed = timer.Elapsed;
            var local = readback.HasValue ? OperationDisplay.FormatDuration(elapsed - readback.Value) : "not started";
            _logger.Info($"NuGet recovery {(applied ? "completed" : "interrupted")} for {plans.Count} packages. " +
                $"Registry download and validation {OperationDisplay.FormatDuration(readback ?? elapsed)}, " +
                $"local archive and replacement {local}.");
        }
    }

    private async Task DownloadBatchAsync(
        List<PackageRecoveryPlan> plans, string serviceIndexUrl, string expectedVersion, CancellationToken token)
    {
        if (plans.Count == 0) return;

        // Resolve once before fan-out and share the connection pool for this release only.
        using var handler = _downloader is null ? new System.Net.Http.HttpClientHandler { UseCookies = false } : null;
        var downloader = _downloader ?? new NuGetV3PackageDownloader(handler);
        var options = new PrivateGalleryIndexOptions { RequestTimeoutSeconds = _serviceIndexRequestTimeoutSeconds };
        await downloader.ResolvePackageBaseAddressCachedAsync(serviceIndexUrl, options, token).ConfigureAwait(false);

        // Only active transfers consume slots. A 404 must not block a different, ready package.
        using var slots = new SemaphoreSlim(4);
        using var siblings = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception? firstFailure = null;

        async Task RestoreIdentityAsync(IGrouping<string, PackageRecoveryPlan> copies)
        {
            try
            {
                var plan = copies.First();
                await DownloadPublishedPackageAsync(downloader, options, serviceIndexUrl, plan.Identity.Id, expectedVersion,
                    plan.PublishedPackagePath, slots, siblings.Token).ConfigureAwait(false);
                var identity = ReadIdentity(plan.PublishedPackagePath);
                ValidateIdentity(identity, expectedVersion, plan.PublishedPackagePath, "published");
                if (!string.Equals(identity.Id, plan.Identity.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Published NuGet recovery returned package '{identity.Id}', expected '{plan.Identity.Id}'.");

                // A release can carry multiple physical copies of one feed identity.
                foreach (var copy in copies.Skip(1))
                {
                    siblings.Token.ThrowIfCancellationRequested();
                    File.Copy(plan.PublishedPackagePath, copy.PublishedPackagePath);
                }
            }
            catch (Exception ex)
            {
                if (Interlocked.CompareExchange(ref firstFailure, ex, null) is null)
                    siblings.Cancel();
            }
        }

        // All plans were validated against this one version and feed. Drain writers before cleanup.
        await Task.WhenAll(plans.GroupBy(p => p.Identity.Id, StringComparer.OrdinalIgnoreCase)
            .Select(RestoreIdentityAsync)).ConfigureAwait(false);
        if (firstFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
        token.ThrowIfCancellationRequested();
    }

    private async Task DownloadPublishedPackageAsync(
        NuGetV3PackageDownloader downloader,
        PrivateGalleryIndexOptions options,
        string serviceIndexUrl,
        string packageId,
        string expectedVersion,
        string destinationPath,
        SemaphoreSlim slots,
        CancellationToken cancellationToken)
    {
        System.Diagnostics.Stopwatch? started = null;
        int refusals = 0;
        NuGetPackageDownloadException? last = null;
        InvalidOperationException Expired() => new(
            $"Published NuGet package {packageId} {expectedVersion} is still unreadable after {started!.Elapsed:c} " +
            $"(indexing budget {_indexingTimeout:c}, " +
            (last == null ? "no HTTP response" : $"last HTTP status {(int)last.StatusCode}") +
            $"). Keep the signed payload and resume verification without resending the package. {last?.Message}", last);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDelete(destinationPath);
            try
            {
                await slots.WaitAsync(budget.Token).ConfigureAwait(false);
                try
                {
                    if (last != null && started!.Elapsed >= _indexingTimeout) throw Expired();
                    if (started == null)
                    {
                        started = System.Diagnostics.Stopwatch.StartNew();
                        // A zero budget is a single probe without retries.
                        if (_indexingTimeout > TimeSpan.Zero) budget.CancelAfter(_indexingTimeout);
                    }
                    await downloader.DownloadPackageWithTimeoutAsync(
                        serviceIndexUrl, packageId, expectedVersion, destinationPath,
                        options,
                        _downloadRequestTimeoutSeconds, budget.Token).ConfigureAwait(false);
                }
                finally
                {
                    slots.Release();
                }
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
            {
                throw Expired();
            }
            catch (NuGetPackageDownloadException exception)
                when (IsRetryableIndexingStatus(exception.StatusCode))
            {
                var elapsed = started!.Elapsed;
                var remaining = _indexingTimeout - elapsed;
                last = exception;
                var delay = IndexingDelay(_retryDelay, refusals++, exception.RetryAfter);
                if (remaining <= TimeSpan.Zero) throw Expired();
                if (delay >= remaining && refusals == 1)
                {
                    delay = TimeSpan.FromTicks(remaining.Ticks / 2);
                    if (exception.RetryAfter is TimeSpan retry && retry > delay) delay = retry;
                }
                if (delay >= remaining) throw Expired();
                _logger.Info(
                    $"Published NuGet package {packageId} {expectedVersion} is not readable yet; waiting for registry indexing " +
                    $"(elapsed {elapsed:c}, budget {_indexingTimeout:c}, last HTTP status {(int)exception.StatusCode}).");
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static TimeSpan IndexingDelay(TimeSpan initial, int refusals, TimeSpan? retryAfter)
    {
        var delay = initial;
        for (int i = 0; i < Math.Min(3, refusals) && delay < TimeSpan.FromSeconds(30); i++)
            delay = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(30).Ticks, delay.Ticks * 2));
        return retryAfter is TimeSpan retry && retry > delay ? retry : delay;
    }

    private static bool IsRetryableIndexingStatus(HttpStatusCode statusCode)
        => statusCode == HttpStatusCode.NotFound ||
           statusCode == HttpStatusCode.RequestTimeout ||
           statusCode == (HttpStatusCode)429 ||
           (int)statusCode >= 500;

    private static NuGetPackageIdentity ReadIdentity(string packagePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var nuspec = archive.Entries.FirstOrDefault(entry =>
                entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (nuspec is null)
                throw new InvalidOperationException("The package does not contain a nuspec.");

            using var stream = nuspec.Open();
            var document = XDocument.Load(stream);
            var metadata = document.Root?.Elements().FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "metadata", StringComparison.OrdinalIgnoreCase));
            var id = metadata?.Elements().FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "id", StringComparison.OrdinalIgnoreCase))?.Value;
            var version = metadata?.Elements().FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "version", StringComparison.OrdinalIgnoreCase))?.Value;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException("The package nuspec does not contain an id and version.");

            return new NuGetPackageIdentity(id!.Trim(), version!.Trim());
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Unable to read NuGet package identity from '{packagePath}'.",
                exception);
        }
    }

    private static void ValidateIdentity(
        NuGetPackageIdentity identity,
        string expectedVersion,
        string packagePath,
        string source)
    {
        if (!string.Equals(identity.Version, expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The {source} NuGet asset '{packagePath}' has version '{identity.Version}', expected '{expectedVersion}'.");
        }
    }

    private sealed class NuGetPackageIdentity
    {
        internal NuGetPackageIdentity(string id, string version)
        {
            Id = id;
            Version = version;
        }

        internal string Id { get; }

        internal string Version { get; }
    }

    private sealed class PackageRecoveryPlan
    {
        internal PackageRecoveryPlan(
            string packagePath,
            NuGetPackageIdentity identity,
            string? releaseZipPath)
        {
            PackagePath = packagePath;
            Identity = identity;
            ReleaseZipPath = releaseZipPath;
            PublishedPackagePath = packagePath + ".published-" + Guid.NewGuid().ToString("N") + ".tmp";
            PublishedReleaseZipPath = string.IsNullOrWhiteSpace(releaseZipPath)
                ? null
                : releaseZipPath + ".published-" + Guid.NewGuid().ToString("N") + ".tmp";
        }

        internal string PackagePath { get; }

        internal NuGetPackageIdentity Identity { get; }

        internal string? ReleaseZipPath { get; }

        internal string PublishedPackagePath { get; }

        internal string? PublishedReleaseZipPath { get; }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Cleanup must not hide the recovery result.
        }
    }
}
