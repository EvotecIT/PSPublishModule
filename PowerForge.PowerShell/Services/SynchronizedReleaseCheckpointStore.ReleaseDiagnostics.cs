using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    private const int OperationErrorLimit = 2000;
    private static readonly Regex EscapeSequence = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant);
    private static readonly Regex SecretAssignment = new(
        @"(?ix)(?<label>\b(?:authorization|x-nuget-apikey|api[_\s-]*key|access[_\s-]*token|password|credential|secret|token)\b[""']?\s*[:=]\s*|\b(?:Bearer|Basic)\s+)(?:""[^""\r\n]*""|'[^'\r\n]*'|(?:Bearer|Basic)\s+\S+|[^\s,;]+)",
        RegexOptions.CultureInvariant);

    internal sealed class CoordinatedOperationFailure
    {
        public string Destination { get; set; } = string.Empty;
        public int AttemptCount { get; set; }
        public DateTimeOffset FailedUtc { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    internal static bool HasValidOperationDiagnostics(SynchronizedReleaseCheckpoint checkpoint)
        => checkpoint.OperationAttempts is not null && checkpoint.OperationFailures is not null &&
           checkpoint.RepositoryUploadPayloads is not null && checkpoint.RepositoryUploadPayloads.All(entry =>
               (entry.Value is null || entry.Value is { Length: 64 } && entry.Value.All(Uri.IsHexDigit)) &&
               checkpoint.AttemptedOperations.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)) &&
           checkpoint.OperationAttempts.All(entry => entry.Value > 0 &&
               checkpoint.AttemptedOperations.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)) &&
           checkpoint.OperationFailures.All(entry => entry.Value is { AttemptCount: > 0 } failure &&
               failure.FailedUtc != default && failure.Message is { Length: > 0 and <= OperationErrorLimit } &&
               failure.Destination is "NuGet" or "GitHub" or "PowerShell Gallery" or "Changelog" &&
               checkpoint.OperationAttempts.TryGetValue(entry.Key, out int count) && failure.AttemptCount <= count);

    private static bool CanAdvanceOperationDiagnostics(SynchronizedReleaseCheckpoint previous, SynchronizedReleaseCheckpoint candidate)
        => HasValidOperationDiagnostics(previous) && HasValidOperationDiagnostics(candidate) &&
           previous.RepositoryUploadPayloads.All(entry =>
               candidate.RepositoryUploadPayloads.TryGetValue(entry.Key, out string? hash) &&
               string.Equals(entry.Value, hash, StringComparison.OrdinalIgnoreCase)) &&
           previous.OperationAttempts.All(entry =>
               candidate.OperationAttempts.TryGetValue(entry.Key, out int count) && count >= entry.Value) &&
           previous.OperationFailures.All(entry => candidate.OperationFailures.TryGetValue(entry.Key, out var failure) &&
               failure.AttemptCount >= entry.Value.AttemptCount && failure.Destination == entry.Value.Destination);

    internal static string? RecordCoordinatedOperationFailure(
        ILogger logger,
        ModulePipelineRunState state, string operationKey, string destination, Exception error, params string?[] secrets)
    {
        if (state.SynchronizedReleaseCheckpoint is not { } checkpoint ||
            !state.CoordinatedOperationsAttemptedThisRun.Contains(operationKey) ||
            !checkpoint.OperationAttempts.TryGetValue(operationKey, out int attempt))
            return null;

        var detail = error is RepositoryPublishDiagnosticException upload ? upload.PublishDetail ?? error.Message : error.Message;
        string message = SanitizeReleaseDiagnostic(detail, secrets);
        if (checkpoint.OperationFailures.TryGetValue(operationKey, out var previous) &&
            previous.AttemptCount == attempt)
            return message;

        checkpoint.OperationFailures[operationKey] = new CoordinatedOperationFailure
        {
            Destination = destination,
            AttemptCount = attempt,
            FailedUtc = DateTimeOffset.UtcNow,
            Message = message
        };
        try
        {
            SaveSynchronizedReleaseCheckpoint(state);
        }
        catch (Exception persistenceError) when (persistenceError is IOException or UnauthorizedAccessException)
        {
            AppendCoordinatedReleaseLog(logger, state, "The release checkpoint could not save the latest publication failure.");
        }
        AppendCoordinatedReleaseLog(logger, state, $"{destination} · attempt {attempt} failed · {message}");
        state.RecordedOperationFailure = error;
        return message;
    }

    internal static string SanitizeReleaseDiagnostic(string? message, IEnumerable<string?>? secrets = null)
    {
        string safe = new RepositoryDiagnosticRedactor((secrets ?? Array.Empty<string?>()).ToArray()).Text(message);
        safe = SecretAssignment.Replace(EscapeSequence.Replace(safe, ""), match => match.Groups["label"].Value + "<redacted>");
        safe = Regex.Replace(safe, @"[\p{C}\s]+", " ").Trim();
        if (safe.Length == 0)
            return "The operation failed without error text.";
        return safe.Length <= OperationErrorLimit ? safe : safe.Substring(0, OperationErrorLimit - 3) + "...";
    }

    private static string? ReadReleaseDiagnosticSecret(Func<string?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static string?[] ModuleDiagnosticSecrets(ModulePipelinePlan plan, PublishConfiguration publish)
        => new[] { publish.ApiKey, publish.Repository?.Credential?.Secret,
            ReadReleaseDiagnosticSecret(() => ModulePublisher.ResolvePublishApiKey(publish, plan.ProjectRoot)) };

    internal static string?[] ReadPackageDiagnosticSecrets(Func<string?[]> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return Array.Empty<string?>();
        }
    }

    internal static string?[] PackageDiagnosticSecrets(ProjectBuildConfiguration configuration, string configDirectory)
        => new[]
        {
            configuration.PublishApiKey,
            configuration.GitHubAccessToken,
            ReadReleaseDiagnosticSecret(() => ProjectBuildConfigurationLoader.ResolveSecret(
                configuration.PublishApiKey, configuration.PublishApiKeyFilePath, configuration.PublishApiKeyEnvName, configDirectory)),
            ReadReleaseDiagnosticSecret(() => ProjectBuildConfigurationLoader.ResolveSecret(
                configuration.GitHubAccessToken, configuration.GitHubAccessTokenFilePath, configuration.GitHubAccessTokenEnvName, configDirectory)),
            Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
            Environment.GetEnvironmentVariable("GH_TOKEN")
        };

    internal static void ReportCoordinatedReleaseStatus(ILogger logger, ModulePipelineRunState state, ReleaseStatusKind kind, string destination, string detail)
    {
        AppendCoordinatedReleaseLog(logger, state, $"{destination} · {detail}");
        logger.ReleaseStatus(kind, destination, detail);
    }

    internal static void AppendCoordinatedReleaseLog(ILogger logger, ModulePipelineRunState state, string detail)
    {
        if (state.CoordinatedReleaseLogPath is not { } path)
            return;
        try
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The coordinated release log path is linked.");
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)} {SanitizeReleaseDiagnostic(detail)}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Verbose($"Could not append the release log: {ex.Message}");
        }
    }
}
