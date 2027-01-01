using PowerForge.Web;
using static PowerForge.Web.Cli.WebCliHelpers;

namespace PowerForge.Web.Cli;

internal static partial class WebCliCommandHandlers
{
    /// <summary>Builds a website the way its own build script does, and can serve it and rebuild on changes.</summary>
    private static int HandleWebsiteBuild(string[] subArgs, bool outputJson, WebConsoleLogger logger)
    {
        if (outputJson)
            return Fail("website-build does not support JSON output. Use the pipeline command instead.", outputJson, logger, "web.website-build");

        WebsiteBuildOptions options;
        try
        {
            options = WebsiteBuildOptions.Parse(subArgs, Environment.GetEnvironmentVariable);
        }
        catch (ArgumentException ex)
        {
            logger.Error(ex.Message);
            return 2;
        }

        if (!File.Exists(options.PipelinePath))
        {
            logger.Error($"Pipeline configuration not found: {options.PipelinePath}");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        return RunWebsiteBuild(options, logger, cancellation);
    }

    internal static int RunWebsiteBuild(WebsiteBuildOptions options, WebConsoleLogger logger, CancellationTokenSource cancellation)
    {
        logger.Info($"Pipeline mode: {options.ModeLabel}");
        if (options.Watch)
            return StopOnCtrlC(cancellation, () => WatchWebsite(options, logger, cancellation));

        var result = WebPipelineRunner.RunPipeline(
            options.PipelinePath,
            logger,
            forceProfile: true,
            fast: options.Fast,
            mode: options.Mode,
            onlyTasks: options.OnlyTasks,
            skipTasks: options.SkipTasks);
        WritePipelineResult(result, logger);
        if (!result.Success || !CheckWebsiteOutput(options, result, logger))
            return 1;

        // Until here Ctrl+C ends the process, so a long build can be stopped.
        if (options.Serve)
        {
            return StopOnCtrlC(cancellation, () =>
            {
                ServeWebsite(options, logger, cancellation.Token);
                return 0;
            });
        }

        logger.Success($"Website build finished: {options.SiteRoot}");
        return 0;
    }

    private static int StopOnCtrlC(CancellationTokenSource cancellation, Func<int> run)
    {
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return run();
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static void ServeWebsite(WebsiteBuildOptions options, WebConsoleLogger logger, CancellationToken token)
        => WebStaticServer.ServeWithPortFallback(options.SiteRoot, "localhost", options.Port, token, message => logger.Info(message));

    /// <summary>Rebuilds on changes. The server starts once, after the first build that produced a complete site.</summary>
    private static int WatchWebsite(
        WebsiteBuildOptions options,
        WebConsoleLogger logger,
        CancellationTokenSource cancellation)
    {
        Task? server = null;
        var succeeded = false;
        logger.Info("Watch mode enabled (Ctrl+C to stop).");
        WebPipelineRunner.WatchPipelineLoop(
            options.PipelinePath,
            logger,
            cancellation.Token,
            forceProfile: true,
            fast: options.Fast,
            mode: options.Mode,
            onlyTasks: options.OnlyTasks,
            skipTasks: options.SkipTasks,
            onRunCompleted: result =>
            {
                succeeded = result.Success && CheckWebsiteOutput(options, result, logger);
                if (!succeeded || !options.Serve || server is not null)
                    return;

                // A server that cannot start must end the watch instead of leaving it running without a page.
                server = Task.Factory.StartNew(
                    () =>
                    {
                        try
                        {
                            ServeWebsite(options, logger, cancellation.Token);
                        }
                        finally
                        {
                            cancellation.Cancel();
                        }
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            });

        if (server is not null)
        {
            try
            {
                server.GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.Error($"Development server failed: {ex.Message}");
                return 1;
            }
        }

        return succeeded ? 0 : 1;
    }

    // Only a run that builds the site is expected to leave one behind; "--only" may select earlier steps.
    private static bool CheckWebsiteOutput(WebsiteBuildOptions options, WebPipelineResult result, WebConsoleLogger logger)
    {
        var builtSite = result.Steps.Any(step => !step.Skipped && string.Equals(step.Task, "build", StringComparison.OrdinalIgnoreCase));
        if (!builtSite && !options.Serve)
            return true;

        var notFoundPage = Path.Combine(options.SiteRoot, "404.html");
        if (File.Exists(notFoundPage))
            return true;

        logger.Error($"The generated site has no 404 page: {notFoundPage}");
        return false;
    }
}
