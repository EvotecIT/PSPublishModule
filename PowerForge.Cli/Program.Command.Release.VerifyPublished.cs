using PowerForge;
using PowerForge.Cli;

internal static partial class Program
{
    private const string VerifyPublishedReleaseUsage =
        "Usage: powerforge release verify-published --report <path> [--timeout-seconds <seconds>] [--output json]";

    private static int CommandVerifyPublishedRelease(string[] args, ILogger logger)
    {
        const string command = "release verify-published";
        bool outputJson = IsJsonOutput(args);
        if (args.Any(static arg => arg is "--help" or "-h"))
        {
            if (outputJson)
                WriteJson(new CliJsonEnvelope { SchemaVersion = OutputSchemaVersion, Command = command, Success = true,
                    Result = System.Text.Json.JsonSerializer.SerializeToElement(new { usage = VerifyPublishedReleaseUsage }) });
            else
                Console.WriteLine(VerifyPublishedReleaseUsage);
            return 0;
        }

        var path = TryGetOptionValue(args, "--report");
        if (string.IsNullOrWhiteSpace(path))
            return WriteReleaseError(outputJson, command, 2, "Specify the saved publication report with --report.", logger);

        var timeout = PublishedReleaseVerifier.DefaultTimeout;
        if (args.Contains("--timeout-seconds"))
        {
            if (!int.TryParse(TryGetOptionValue(args, "--timeout-seconds"), out int seconds) || seconds is < 1 or > 86400)
                return WriteReleaseError(outputJson, command, 2, "--timeout-seconds must be between 1 and 86400.", logger);
            timeout = TimeSpan.FromSeconds(seconds);
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var report = PublishedReleaseVerifier.ReadReport(path!);
            PublishedReleaseVerifier.VerifyAsync(report, timeout, cancellation.Token).GetAwaiter().GetResult();
            PublishedReleaseVerifier.WriteReport(path!, report);
            bool complete = report.Checks.Length > 0 && report.Checks.All(static check => check.Result?.Status == PublishVerificationStatus.Verified);
            int exitCode = complete ? 0 : 1;
            if (outputJson)
            {
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion,
                    Command = command,
                    Success = complete,
                    ExitCode = exitCode,
                    Result = CliJson.SerializeToElement(report, CliJson.Context.PublishedReleaseVerificationReport)
                });
            }
            else
            {
                foreach (var check in report.Checks)
                    logger.Info($"[{check.Result?.Status}] {check.Target.TargetName}: {check.Result?.Summary}");
                if (!complete)
                    logger.Warn($"Verification is incomplete. The report can be retried: {path}");
            }
            return exitCode;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return WriteReleaseError(outputJson, command, 130, "Verification cancelled. The report can be retried.", logger);
        }
        catch (Exception ex)
        {
            return WriteReleaseError(outputJson, command, 1, ex.Message, logger);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }
}
