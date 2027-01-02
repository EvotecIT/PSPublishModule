using PowerForge;
using PowerForge.Cli;

internal static partial class Program
{
    private const string AppleReleaseUsage =
        "Usage: powerforge apple-release <Status|Doctor|Version|Archive|Rehearse|Upload|UploadExisting|Prepare|Screenshots|TestFlight|Advance|Ship|SubmitTestFlightReview|SubmitAppReview|Release|Cleanup> " +
        "[--config <release.json>] [--plan] [--validate] [--confirm-apple-action] " +
        "[--apple-version <marketing-version-or-X-pattern>] [--apple-source-commit <sha>] [--apple-expected-plan-sha256 <sha256>] " +
        "[--apple-adopt-existing-build] [--apple-continue] [--apple-replace-review <version:build:submissionId>] [--confirm-apple-replacement] " +
        "[--apple-testflight-target <Name[,Name...]>] [--apple-app-store-target <Name[,Name...]>] [--apple-sync-screenshots] [--apple-submit-beta-review] " +
        "[--apple-resume|--no-apple-resume] [--apple-wait|--no-apple-wait] " +
        "[--apple-timeout-seconds <seconds>] [--apple-poll-seconds <seconds>] " +
        "[--target <Name[,Name...]>] [--summary|--brief] [--output json]. " +
        "Local evidence: powerforge apple-release evidence --config <release.json> --source-commit <sha> --output json. Run history: powerforge apple-release runs --config <release.json> --apple-source-commit <sha> --output json";

    private static int CommandAppleRelease(string[] filteredArgs, CliOptions cli, ILogger logger)
    {
        var argv = filteredArgs.Skip(1).ToArray();
        var outputJson = IsJsonOutput(argv);
        if (argv.Length == 0 ||
            argv.Any(static value =>
                value.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("--help", StringComparison.OrdinalIgnoreCase)))
        {
            if (outputJson)
            {
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion,
                    Command = "apple-release",
                    Success = true,
                    ExitCode = 0,
                    Result = System.Text.Json.JsonSerializer.SerializeToElement(new { usage = AppleReleaseUsage })
                });
            }
            else
            {
                Console.WriteLine(AppleReleaseUsage);
            }

            return argv.Length == 0 ? 2 : 0;
        }

        var action = argv[0];
        if (action.StartsWith("-", StringComparison.Ordinal))
            return WriteReleaseError(outputJson, "apple-release", 2, $"Missing Apple release action. {AppleReleaseUsage}", logger);
        if (action.Equals("evidence", StringComparison.OrdinalIgnoreCase))
            return CommandAppleReleaseEvidence(argv.Skip(1).ToArray(), outputJson, logger);

        try
        {
            if (action.Equals("runs", StringComparison.OrdinalIgnoreCase))
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var index = 1; index < argv.Length; index += 2)
                {
                    if (index + 1 == argv.Length || argv[index] is not ("--config" or "--apple-source-commit" or "--output") ||
                        values.ContainsKey(argv[index]))
                        throw new ArgumentException("Expected one config, source commit and JSON output.");
                    values.Add(argv[index], argv[index + 1]);
                }
                if (!outputJson || !values.TryGetValue("--config", out var path) ||
                    !values.TryGetValue("--apple-source-commit", out var source))
                    throw new ArgumentException("Use apple-release runs --config <path> --apple-source-commit <sha> --output json.");
                var runs = AppleReleaseCoordinator.ReadShipRuns(path, source);
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion, Command = "apple-release", Success = true,
                    Result = CliJson.SerializeToElement(runs, CliJson.Context.AppleShipRunStatusArray)
                });
                return 0;
            }
            ValidateAppleReleaseArguments(argv.Skip(1).ToArray());
            if (!outputJson && argv.Contains("--brief", StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("--brief requires --output json.");
            var parsedAction = ParseAppleReleaseAction(action);
            if (parsedAction == PowerForgeAppleReleaseAction.Configured)
            {
                throw new ArgumentException(
                    "The dedicated apple-release command requires an explicit named action. " +
                    "Use the general release command only when intentionally running the legacy Configured workflow.");
            }

            var releaseArgs = new[] { "release", "--apple-action", parsedAction.ToString() }
                .Concat(argv.Skip(1))
                .ToArray();
            return CommandRelease(releaseArgs, cli, logger, commandName: "apple-release");
        }
        catch (Exception exception)
        {
            return WriteReleaseError(outputJson, "apple-release", 2, exception.Message, logger);
        }
    }

    private static void ValidateAppleReleaseArguments(string[] argv)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--apple-continue",
            "--confirm-apple-replacement",
            "--plan",
            "--dry-run",
            "--validate",
            "--confirm-apple-action",
            "--apple-adopt-existing-build",
            "--apple-resume",
            "--no-apple-resume",
            "--apple-wait",
            "--no-apple-wait",
            "--summary",
            "--brief",
            "--apple-resolve-target-identities",
            "--apple-sync-screenshots",
            "--apple-submit-beta-review"
        };
        var options = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--config",
            "--target",
            "--apple-timeout-seconds",
            "--apple-poll-seconds",
            "--apple-replace-review",
            "--apple-version",
            "--apple-source-commit",
            "--apple-expected-plan-sha256",
            "--apple-testflight-target",
            "--apple-app-store-target",
            "--output"
        };

        for (var index = 0; index < argv.Length; index++)
        {
            var argument = argv[index];
            if (flags.Contains(argument))
                continue;
            if (!options.Contains(argument))
                throw new ArgumentException($"Unknown apple-release option '{argument}'.");
            if (++index >= argv.Length || argv[index].StartsWith("-", StringComparison.Ordinal))
                throw new ArgumentException($"Missing value for apple-release option '{argument}'.");
        }
    }
}
