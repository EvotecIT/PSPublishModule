using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>Verifies an uploaded release without building, signing, or publishing.</summary>
public static class PublishedReleaseVerifier
{
    /// <summary>Default time allowed for registry validation and indexing.</summary>
    public static TimeSpan DefaultTimeout => TimeSpan.FromMinutes(120);

    /// <summary>Checks completion against the evidence required by this target.</summary>
    public static bool IsVerified(PublishedReleaseVerificationCheck check)
        => check.Result?.Status == PublishVerificationStatus.Verified &&
           (check.Target.NuGetContentHash is null || check.Result.ContentVerified);

    /// <summary>Persists individual observations so interrupted verification can resume without publishing.</summary>
    public static async Task VerifyAndSaveAsync(PublishedReleaseVerificationReport report, string path,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var host = new PublishVerificationHostService();
        await VerifyAsync(report, host, timeout, TimeSpan.FromSeconds(30), cancellationToken, path).ConfigureAwait(false);
    }

    /// <summary>Reads a report previously written by the release publisher.</summary>
    public static PublishedReleaseVerificationReport ReadReport(string path)
    {
        var report = JsonSerializer.Deserialize(File.ReadAllText(path), PublishedReleaseVerificationJsonContext.Default.PublishedReleaseVerificationReport);
        if (report is null || report.SchemaVersion != 1 || string.IsNullOrWhiteSpace(report.ReleaseVersion) ||
            report.Checks is null || report.Checks.Any(check => check?.Target is null))
            throw new InvalidDataException("The file is not a supported published release verification report.");
        return report;
    }

    /// <summary>Saves the latest report for read-only verification retries.</summary>
    public static void WriteReport(string path, PublishedReleaseVerificationReport report)
    {
        var destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(report, PublishedReleaseVerificationJsonContext.Default.PublishedReleaseVerificationReport));
            if (File.Exists(destination))
                File.Replace(temp, destination, null);
            else
                File.Move(temp, destination);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Updates a report by checking unresolved destinations within the given time budget.</summary>
    public static async Task VerifyAsync(PublishedReleaseVerificationReport report, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var host = new PublishVerificationHostService();
        await VerifyAsync(report, host, timeout, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task VerifyAsync(
        PublishedReleaseVerificationReport report, PublishVerificationHostService host, TimeSpan timeout, TimeSpan interval, CancellationToken cancellationToken, string? checkpointPath = null)
    {
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        using var concurrency = new SemaphoreSlim(6);
        var sync = new object();
        var pending = report.Checks.Where(check => !IsVerified(check)).ToArray();
        foreach (var check in pending)
        {
            if (check.Result?.Status == PublishVerificationStatus.Verified)
            {
                check.Result.Status = PublishVerificationStatus.Pending;
                check.Result.Summary = "Package content verification is still required.";
            }
        }
        try
        {
            await Task.WhenAll(pending.Select(VerifyCheckAsync)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            foreach (var check in pending)
            {
                if (check.Result is null || check.Result.Retryable ||
                    check.Result.Status == PublishVerificationStatus.Pending)
                {
                    check.Result = new PublishVerificationResult
                    {
                        Status = PublishVerificationStatus.Pending,
                        Summary = check.Result?.Summary ?? "The verification window elapsed before the destination responded.",
                        Indexed = check.Result?.Indexed ?? false,
                        Downloaded = check.Result?.Downloaded ?? false,
                        RetryNotBeforeUtc = check.Result?.RetryNotBeforeUtc
                    };
                }
            }
        }

        finally
        {
            // All writers have drained, including on cancellation. Preserve partial progress.
            if (checkpointPath != null) WriteReport(checkpointPath, report);
        }

        async Task VerifyCheckAsync(PublishedReleaseVerificationCheck check)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { await PollAsync(check, clock).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                budget.Cancel();
                throw;
            }
            finally { lock (sync) check.VerificationDuration = clock.Elapsed; }
        }

        async Task PollAsync(PublishedReleaseVerificationCheck check, System.Diagnostics.Stopwatch clock)
        {
            var pollInterval = TimeSpan.Zero;
            while (true)
            {
                var untilRetry = (check.Result?.RetryNotBeforeUtc - DateTimeOffset.UtcNow) ?? TimeSpan.Zero;
                var delay = untilRetry > pollInterval ? untilRetry : pollInterval;
                // Let the budget cancel delays that cannot finish in this pass.
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay < timeout ? delay : Timeout.InfiniteTimeSpan, budget.Token).ConfigureAwait(false);

                await concurrency.WaitAsync(budget.Token).ConfigureAwait(false);
                try
                {
                    var observation = await host.VerifyPublicReleaseAsync(check.Target, budget.Token).ConfigureAwait(false);
                    lock (sync)
                    {
                        var previous = check.Result;
                        if (observation.Retryable) observation.Status = PublishVerificationStatus.Pending;
                        check.Result = observation;
                        check.VerificationDuration = clock.Elapsed;
                        if (checkpointPath != null && (previous?.Status != observation.Status || previous?.Indexed != observation.Indexed ||
                            previous?.RetryNotBeforeUtc != observation.RetryNotBeforeUtc))
                            WriteReport(checkpointPath, report);
                    }
                }
                finally
                {
                    concurrency.Release();
                }

                if (!check.Result.Retryable)
                    return;
                pollInterval = interval;
            }
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PublishedReleaseVerificationReport))]
internal sealed partial class PublishedReleaseVerificationJsonContext : JsonSerializerContext;
