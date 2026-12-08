using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace PowerForge;

internal sealed class WingetSubmissionService
{
    private const string DefaultTokenEnvName = "WINGET_CREATE_GITHUB_TOKEN";

    private readonly ILogger _logger;
    private readonly IProcessRunner _processRunner;
    private readonly HttpClient _httpClient;
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(30) };

    public WingetSubmissionService(ILogger? logger = null, IProcessRunner? processRunner = null, HttpClient? httpClient = null)
    {
        _logger = logger ?? new NullLogger();
        _processRunner = processRunner ?? new ProcessRunner();
        _httpClient = httpClient ?? SharedClient;
    }

    public PowerForgeWingetSubmissionPlan Plan(
        PowerForgeReleaseWingetOptions winget,
        IReadOnlyList<PowerForgeWingetManifestArtifact> manifests,
        string configDirectory,
        IPowerForgeWingetSubmissionRequest request)
        => CreatePlan(winget, manifests, configDirectory, request, out _);

    /// <summary>Checks GitHub authentication using the exact token retained in the submission plan, without submitting.</summary>
    public async Task<PowerForgeWingetSubmissionPlan> PlanAuthenticatedAsync(
        PowerForgeReleaseWingetOptions winget, IReadOnlyList<PowerForgeWingetManifestArtifact> manifests,
        string configDirectory, IPowerForgeWingetSubmissionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = CreatePlan(winget, manifests, configDirectory, request, out var token);
        if (!plan.Enabled) return plan;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Automated WinGet authentication requires a publishing token; interactive authentication cannot be preflighted.");
        using var message = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
        try { message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
        catch (FormatException) { throw new InvalidOperationException("WinGet publishing token has an invalid format."); }
        message.Headers.UserAgent.ParseAdd("PowerForge-Catalog/1.0");
        message.Headers.Accept.ParseAdd("application/vnd.github+json");
        message.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"WinGet publishing-token authentication failed (GitHub HTTP {(int)response.StatusCode}). No submission was started.");
        return plan;
    }

    private PowerForgeWingetSubmissionPlan CreatePlan(
        PowerForgeReleaseWingetOptions winget, IReadOnlyList<PowerForgeWingetManifestArtifact> manifests,
        string configDirectory, IPowerForgeWingetSubmissionRequest request, out string? token)
    {
        if (winget is null)
            throw new ArgumentNullException(nameof(winget));
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        var submission = winget.Submission ?? new PowerForgeReleaseWingetSubmissionOptions();
        var enabled = request.SubmitWinget ?? (winget.Submit || submission.Enabled == true);
        var mode = request.WingetSubmitMode ?? submission.Mode;
        var toolPath = ChooseString(request.WingetSubmitToolPath, submission.ToolPath, "wingetcreate");
        var workingDirectory = ResolveWorkingDirectory(configDirectory);
        var timeoutSeconds = request.WingetSubmitTimeoutSeconds ?? submission.TimeoutSeconds;
        if (timeoutSeconds <= 0)
            throw new InvalidOperationException("Winget submission timeout must be greater than zero seconds.");

        token = null;
        var allowInteractive = request.WingetSubmitAllowInteractiveAuthentication ?? submission.AllowInteractiveAuthentication;
        if (enabled)
        {
            token = ResolveToken(submission, request, configDirectory);
            if (string.IsNullOrWhiteSpace(token) && !allowInteractive)
            {
                throw new InvalidOperationException(
                    $"Winget submission requires a GitHub token. Set Winget.Submission.TokenEnvName (default {DefaultTokenEnvName}), TokenFilePath, Token, or enable AllowInteractiveAuthentication.");
            }
        }

        var usesToken = enabled && !string.IsNullOrWhiteSpace(token);
        var usesInteractiveAuthentication = enabled && !usesToken && allowInteractive;
        var resolvedToken = token;
        var entries = enabled
            ? manifests.Select(manifest => BuildEntry(winget, submission, request, manifest, mode, resolvedToken)).ToArray()
            : Array.Empty<PowerForgeWingetSubmissionEntryPlan>();

        if (enabled && entries.Length == 0)
            throw new InvalidOperationException("Winget submission was enabled, but no generated Winget manifests were available to submit.");

        return new PowerForgeWingetSubmissionPlan
        {
            Enabled = enabled,
            Mode = mode,
            ToolPath = toolPath,
            WorkingDirectory = workingDirectory,
            TimeoutSeconds = timeoutSeconds,
            UsesToken = usesToken,
            UsesInteractiveAuthentication = usesInteractiveAuthentication,
            NoOpen = request.WingetSubmitNoOpen ?? submission.NoOpen,
            Entries = entries
        };
    }

    public PowerForgeWingetSubmissionResult Run(PowerForgeWingetSubmissionPlan plan)
    {
        if (plan is null)
            throw new ArgumentNullException(nameof(plan));

        var results = new List<PowerForgeWingetSubmissionEntryResult>();
        if (!plan.Enabled)
        {
            return new PowerForgeWingetSubmissionResult
            {
                Succeeded = true,
                Entries = Array.Empty<PowerForgeWingetSubmissionEntryResult>()
            };
        }

        foreach (var entry in plan.Entries)
        {
            _logger.Info($"Submitting Winget manifest for {entry.PackageIdentifier} {entry.PackageVersion}.");
            var process = _processRunner.RunAsync(new ProcessRunRequest(
                plan.ToolPath,
                plan.WorkingDirectory,
                entry.Arguments,
                TimeSpan.FromSeconds(plan.TimeoutSeconds),
                captureOutput: !plan.UsesInteractiveAuthentication,
                captureError: !plan.UsesInteractiveAuthentication)).GetAwaiter().GetResult();

            var entryResult = new PowerForgeWingetSubmissionEntryResult
            {
                PackageIdentifier = entry.PackageIdentifier,
                PackageVersion = entry.PackageVersion,
                ManifestPath = entry.ManifestPath,
                RedactedArguments = entry.RedactedArguments,
                ExitCode = process.ExitCode,
                Succeeded = process.Succeeded,
                TimedOut = process.TimedOut,
                StdOut = process.StdOut,
                StdErr = process.StdErr
            };
            results.Add(entryResult);

            if (!entryResult.Succeeded)
            {
                var error = string.IsNullOrWhiteSpace(process.StdErr)
                    ? $"wingetcreate exited with code {process.ExitCode}."
                    : process.StdErr.Trim();
                return new PowerForgeWingetSubmissionResult
                {
                    Succeeded = false,
                    ErrorMessage = $"Winget submission failed for '{entry.PackageIdentifier}'. {error}",
                    Entries = results.ToArray()
                };
            }
        }

        return new PowerForgeWingetSubmissionResult
        {
            Succeeded = true,
            Entries = results.ToArray()
        };
    }

    /// <summary>Runs the installed WinGet schema validator before a catalog submission.</summary>
    public void ValidateManifestDirectory(string directory)
    {
        var result = _processRunner.RunAsync(new ProcessRunRequest("winget", directory,
            new[] { "validate", "--manifest", directory }, TimeSpan.FromMinutes(2), captureOutput: true, captureError: true)).GetAwaiter().GetResult();
        if (!result.Succeeded)
            throw new InvalidOperationException("WinGet manifest validation failed. Run winget validate on the prepared directory for details.");
    }

    private static PowerForgeWingetSubmissionEntryPlan BuildEntry(
        PowerForgeReleaseWingetOptions winget,
        PowerForgeReleaseWingetSubmissionOptions submission,
        IPowerForgeWingetSubmissionRequest request,
        PowerForgeWingetManifestArtifact manifest,
        PowerForgeWingetSubmissionMode mode,
        string? token)
    {
        if (string.IsNullOrWhiteSpace(manifest.PackageIdentifier))
            throw new InvalidOperationException("Winget submission manifest is missing PackageIdentifier.");
        if (string.IsNullOrWhiteSpace(manifest.PackageVersion))
            throw new InvalidOperationException($"Winget submission manifest '{manifest.PackageIdentifier}' is missing PackageVersion.");
        if (string.IsNullOrWhiteSpace(manifest.ManifestPath) || !File.Exists(manifest.ManifestPath))
            throw new FileNotFoundException($"Winget manifest does not exist on disk: {manifest.ManifestPath}");
        if (!string.IsNullOrWhiteSpace(manifest.ManifestDirectory) && !Directory.Exists(manifest.ManifestDirectory))
            throw new DirectoryNotFoundException($"Winget manifest directory does not exist: {manifest.ManifestDirectory}");

        var args = new List<string>();
        var redacted = new List<string>();
        switch (mode)
        {
            case PowerForgeWingetSubmissionMode.Update:
                BuildUpdateArguments(manifest, args, redacted);
                break;
            default:
                args.Add("submit");
                redacted.Add("submit");
                args.Add(manifest.ManifestDirectory ?? manifest.ManifestPath);
                redacted.Add(manifest.ManifestDirectory ?? manifest.ManifestPath);
                break;
        }

        AddCommonSubmissionArguments(submission, request, manifest, args, redacted, token);
        return new PowerForgeWingetSubmissionEntryPlan
        {
            PackageIdentifier = manifest.PackageIdentifier,
            PackageVersion = manifest.PackageVersion,
            ManifestPath = manifest.ManifestPath,
            InstallerUrls = manifest.InstallerUrls.ToArray(),
            Arguments = args.ToArray(),
            RedactedArguments = redacted.ToArray()
        };
    }

    private static void BuildUpdateArguments(
        PowerForgeWingetManifestArtifact manifest,
        List<string> args,
        List<string> redacted)
    {
        if (manifest.InstallerUrls.Length == 0)
            throw new InvalidOperationException($"Winget update submission for '{manifest.PackageIdentifier}' requires at least one installer URL.");

        args.Add("update");
        redacted.Add("update");
        args.Add(manifest.PackageIdentifier);
        redacted.Add(manifest.PackageIdentifier);
        args.Add("--urls");
        redacted.Add("--urls");
        foreach (var url in manifest.InstallerUrls)
        {
            args.Add(url);
            redacted.Add(url);
        }

        args.Add("--version");
        redacted.Add("--version");
        args.Add(manifest.PackageVersion);
        redacted.Add(manifest.PackageVersion);
        args.Add("--submit");
        redacted.Add("--submit");
    }

    private static void AddCommonSubmissionArguments(
        PowerForgeReleaseWingetSubmissionOptions submission,
        IPowerForgeWingetSubmissionRequest request,
        PowerForgeWingetManifestArtifact manifest,
        List<string> args,
        List<string> redacted,
        string? token)
    {
        var prTitle = ChooseString(request.WingetSubmitPrTitle, submission.PullRequestTitle, string.Empty);
        if (!string.IsNullOrWhiteSpace(prTitle))
        {
            args.Add("--prtitle");
            redacted.Add("--prtitle");
            args.Add(ApplyTemplate(prTitle, manifest));
            redacted.Add(ApplyTemplate(prTitle, manifest));
        }

        var replace = request.WingetSubmitReplace ?? submission.Replace;
        if (replace)
        {
            args.Add("--replace");
            redacted.Add("--replace");
            var replaceVersion = ChooseString(request.WingetSubmitReplaceVersion, submission.ReplaceVersion, string.Empty);
            if (!string.IsNullOrWhiteSpace(replaceVersion))
            {
                args.Add(replaceVersion);
                redacted.Add(replaceVersion);
            }
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            args.Add("--token");
            redacted.Add("--token");
            args.Add(token!);
            redacted.Add("***");
        }

        var noOpen = request.WingetSubmitNoOpen ?? submission.NoOpen;
        if (noOpen)
        {
            args.Add("--no-open");
            redacted.Add("--no-open");
        }
    }

    private static string? ResolveToken(
        PowerForgeReleaseWingetSubmissionOptions submission,
        IPowerForgeWingetSubmissionRequest request,
        string configDirectory)
    {
        if (!string.IsNullOrWhiteSpace(request.WingetSubmitToken))
            return request.WingetSubmitToken!.Trim();
        if (!string.IsNullOrWhiteSpace(submission.Token))
            return submission.Token!.Trim();

        var tokenFile = ChooseString(request.WingetSubmitTokenFilePath, submission.TokenFilePath, string.Empty);
        if (!string.IsNullOrWhiteSpace(tokenFile))
        {
            var fullPath = Path.IsPathRooted(tokenFile!)
                ? tokenFile!
                : Path.Combine(configDirectory, tokenFile!);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Winget submission token file was not found: {fullPath}");
            return File.ReadAllText(fullPath, Encoding.UTF8).Trim();
        }

        var tokenEnvName = ChooseString(request.WingetSubmitTokenEnvName, submission.TokenEnvName, DefaultTokenEnvName);
        return string.IsNullOrWhiteSpace(tokenEnvName)
            ? null
            : Environment.GetEnvironmentVariable(tokenEnvName!);
    }

    private static string ResolveWorkingDirectory(string configDirectory)
        => string.IsNullOrWhiteSpace(configDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(configDirectory);

    private static string ChooseString(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static string ApplyTemplate(string template, PowerForgeWingetManifestArtifact manifest)
        => template
            .Replace("{PackageIdentifier}", manifest.PackageIdentifier)
            .Replace("{PackageVersion}", manifest.PackageVersion);
}
