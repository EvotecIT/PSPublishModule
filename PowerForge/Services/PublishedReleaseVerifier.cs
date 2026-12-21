using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>Verifies an uploaded release without building, signing, or publishing.</summary>
public static class PublishedReleaseVerifier
{
    /// <summary>Default time allowed for registry validation and indexing.</summary>
    public static TimeSpan DefaultTimeout => TimeSpan.FromMinutes(30);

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
        PublishedReleaseVerificationReport report, PublishVerificationHostService host, TimeSpan timeout, TimeSpan interval, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout);
        using var concurrency = new SemaphoreSlim(6);
        var pending = report.Checks.Where(check => check.Result?.Status != PublishVerificationStatus.Verified).ToArray();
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
                        RetryNotBeforeUtc = check.Result?.RetryNotBeforeUtc
                    };
                }
            }
        }

        async Task VerifyCheckAsync(PublishedReleaseVerificationCheck check)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { await PollAsync(check).ConfigureAwait(false); }
            finally { check.VerificationDuration = clock.Elapsed; }
        }

        async Task PollAsync(PublishedReleaseVerificationCheck check)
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
                    check.Result = await host.VerifyPublicReleaseAsync(check.Target, budget.Token).ConfigureAwait(false);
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
