using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class DotNetNuGetClient
{
    private async Task<ProcessRunResult> RunPushAsync(ProcessRunRequest command, PushExecutionContext context,
        bool suppressSymbols, CancellationToken cancellationToken)
    {
        var path = context.PackagePath;
        // A combined push can fail after the primary was accepted. Never replay that pair.
        if (!string.Equals(context.Source.TrimEnd('/'), "https://api.nuget.org/v3/index.json", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
            (!suppressSymbols && File.Exists(Path.ChangeExtension(path, ".snupkg"))))
            return await _processRunner.RunAsync(command, cancellationToken).ConfigureAwait(false);

        var fingerprint = Fingerprint(path);
        var result = await _processRunner.RunAsync(command, cancellationToken).ConfigureAwait(false);
        // Only retry an explicit rejected request. A timeout can mean the server accepted the upload.
        if (result.ExitCode == 0 || result.TimedOut ||
            !Regex.IsMatch(result.StdOut + "\n" + result.StdErr,
                @"(?im)^\s*(?:error:\s*)?Response status code does not indicate success:\s*413\b"))
            return result;

        Logger?.Warn($"NuGet.org returned HTTP 413 for {Path.GetFileName(path)}. Checking the package before one retry in 5 seconds.");
        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        if (!File.Exists(path) || !fingerprint.SequenceEqual(Fingerprint(path)) ||
            (!suppressSymbols && File.Exists(Path.ChangeExtension(path, ".snupkg"))))
            return result;
        return await _processRunner.RunAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] Fingerprint(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return sha.ComputeHash(stream);
    }
}
