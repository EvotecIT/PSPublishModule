using System.Diagnostics;

namespace PowerForge;

/// <summary>Timings for one remote NuGet publication. Durations across simultaneous uploads can overlap.</summary>
public sealed class NuGetPublicationMetrics
{
    private readonly object _sync = new();
    private int _active;
    internal string[]? VerificationFileNames { get; set; }

    /// <summary>Maximum number of workers allowed to upload.</summary>
    public int Limit { get; internal set; }
    /// <summary>Largest number of simultaneous transport calls, excluding preparation and retry sleeps.</summary>
    public int PeakUploads { get; private set; }
    /// <summary>Time from scheduling through draining the last worker.</summary>
    public TimeSpan Elapsed { get; internal set; }
    /// <summary>Time spent executing publication checks on the owner thread.</summary>
    public TimeSpan Validation { get; internal set; }
    /// <summary>Time spent checking the source checkout.</summary>
    public TimeSpan SourceValidation { get; internal set; }
    /// <summary>Time spent checking staged inputs and private package copies.</summary>
    public TimeSpan ArtifactValidation { get; internal set; }
    /// <summary>Time waiting for registry readback and verification, when requested.</summary>
    public TimeSpan? RegistryVerification { get; internal set; }
    /// <summary>Sum of unused worker-slot time while eligible packages awaited dispatch.</summary>
    public TimeSpan IdleReadySlots { get; internal set; }
    /// <summary>One entry per selected package, including blocked dependents.</summary>
    public List<NuGetUploadTiming> Packages { get; } = new();

    internal void Started()
    {
        lock (_sync) PeakUploads = Math.Max(PeakUploads, ++_active);
    }

    internal void Finished()
    {
        lock (_sync) _active--;
    }

    internal void Measure(Action action, bool source)
    {
        var clock = Stopwatch.StartNew();
        try { action(); }
        finally
        {
            var duration = clock.Elapsed;
            lock (_sync)
            {
                if (source) SourceValidation += duration;
                else ArtifactValidation += duration;
            }
        }
    }
}

/// <summary>Upload timings exclude credentials, local paths and response bodies.</summary>
public sealed class NuGetUploadTiming
{
    private readonly NuGetPublicationMetrics _metrics;
    internal NuGetUploadTiming(NuGetPublicationMetrics metrics, string packageId, long bytes)
    {
        _metrics = metrics;
        PackageId = packageId;
        Bytes = bytes;
    }

    /// <summary>NuGet package identifier.</summary>
    public string PackageId { get; }
    /// <summary>Primary package size in bytes.</summary>
    public long Bytes { get; }
    /// <summary>Time waiting for selected prerequisites.</summary>
    public TimeSpan DependencyWait { get; internal set; }
    /// <summary>Time ready but waiting for a worker slot.</summary>
    public TimeSpan QueueWait { get; internal set; }
    /// <summary>Time waiting for owner approval, including retry validation.</summary>
    public TimeSpan AdmissionWait { get; internal set; }
    /// <summary>Time in transport calls across attempts.</summary>
    public TimeSpan Upload { get; private set; }
    /// <summary>Number of transport calls, including any retries.</summary>
    public int Attempts { get; private set; }
    /// <summary>Actual retry sends, excluding separate symbol pushes.</summary>
    public int Retries { get; private set; }
    /// <summary>Primary payload bytes per second across transport calls.</summary>
    public double BytesPerSecond => Upload.TotalSeconds > 0 ? Bytes / Upload.TotalSeconds : 0;
    /// <summary>Final scheduler outcome.</summary>
    public string Outcome { get; internal set; } = "Pending";

    internal async Task<T> Transport<T>(Func<Task<T>> send, bool retry = false)
    {
        _metrics.Started();
        Attempts++;
        if (retry) Retries++;
        var clock = Stopwatch.StartNew();
        try { return await send().ConfigureAwait(false); }
        finally
        {
            Upload += clock.Elapsed;
            _metrics.Finished();
        }
    }
}
