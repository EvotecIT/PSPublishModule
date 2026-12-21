using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class DotNetNuGetClient
{
    internal NuGetUploadTiming? UploadTiming { get; set; }
    internal Func<Task>? BeforeFirstPushAsync { get; set; }
    internal Func<Task>? BeforeRetryAsync { get; set; }

    private async Task<ProcessRunResult> RunPushAsync(Func<ProcessRunRequest> createCommand, PushExecutionContext context,
        bool suppressSymbols, CancellationToken cancellationToken, StagedPair? staging)
    {
        async Task<ProcessRunResult> Send(bool retry = false)
        {
            // Even when digest reuse is disabled, deny Windows writes and deletes
            // from before verification until the child process exits.
            FileStream? first = null, second = null;
            try
            {
                if (staging != null && RuntimePlatform.IsWindows)
                {
                    first = File.OpenRead(staging.Package);
                    second = File.OpenRead(staging.Symbols);
                }
                staging?.Verify();
            }
            catch (Exception error)
            {
                second?.Dispose();
                first?.Dispose();
                if (!context.PackagePath.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase)
                    || error is not (InvalidOperationException or IOException or UnauthorizedAccessException)) throw;
                // Return the refused companion alongside the known primary duplicate.
                return new ProcessRunResult(1, "", error.Message, _dotNetExecutable, TimeSpan.Zero, false);
            }
            using var primary = first;
            using var symbols = second;
            var command = createCommand();
            Task<ProcessRunResult> Run() => _processRunner.RunAsync(command, cancellationToken);
            return await (UploadTiming is { } timing ? timing.Transport(Run, retry) : Run()).ConfigureAwait(false);
        }

        async Task<ProcessRunResult> FirstPush()
        {
            if (BeforeFirstPushAsync is { } admit) await admit().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await Send().ConfigureAwait(false);
        }
        var path = context.PackagePath;
        // A combined push can fail after the primary was accepted. Never replay that pair.
        if (!string.Equals(context.Source.TrimEnd('/'), "https://api.nuget.org/v3/index.json", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
            (!suppressSymbols && File.Exists(Path.ChangeExtension(path, ".snupkg"))))
            return await FirstPush().ConfigureAwait(false);

        var fingerprint = Fingerprint(path);
        var result = await FirstPush().ConfigureAwait(false);
        // Only retry an explicit rejected request. A timeout can mean the server accepted the upload.
        if (result.ExitCode == 0 || result.TimedOut ||
            !Regex.IsMatch(result.StdOut + "\n" + result.StdErr,
                @"(?im)^\s*(?:error:\s*)?Response status code does not indicate success:\s*413\b"))
            return result;

        Logger?.Warn($"NuGet.org returned HTTP 413 for {Path.GetFileName(path)}. Checking the package before one retry in 5 seconds.");
        var wait = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        var stopped = false;
        try
        {
            if (BeforeRetryAsync is { } validate) await validate().ConfigureAwait(false);
        }
        catch (DotNetRepositoryReleaseService.AdmissionStoppedException)
        {
            // A sibling failed. Retain the explicit rejection and elapsed wait.
            stopped = true;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var unchanged = !stopped && File.Exists(path) && fingerprint.SequenceEqual(Fingerprint(path)) &&
            (suppressSymbols || !File.Exists(Path.ChangeExtension(path, ".snupkg")));
        wait.Stop();
        var final = unchanged ? await Send(retry: true).ConfigureAwait(false) : result;
        var elapsed = result.Duration + wait.Elapsed + (unchanged ? final.Duration : TimeSpan.Zero);
        return new ProcessRunResult(final.ExitCode, final.StdOut, final.StdErr, final.Executable,
            elapsed, final.TimedOut, final.StandardOutputLimitExceeded, final.StandardErrorLimitExceeded, final.StartFailed);
    }

    private static byte[] Fingerprint(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return sha.ComputeHash(stream);
    }
}
