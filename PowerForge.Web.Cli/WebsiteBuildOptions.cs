using static PowerForge.Web.Cli.WebCliHelpers;

namespace PowerForge.Web.Cli;

/// <summary>Resolved choices of one <c>website-build</c> run.</summary>
internal sealed class WebsiteBuildOptions
{
    private static readonly string[] ValueOptions =
    {
        "--website-root", "--pipeline-config", "--site-root", "--port", "--only", "--skip"
    };

    private static readonly string[] SwitchOptions =
    {
        "--serve", "--watch", "--dev", "--fast", "--no-dev", "--no-fast", "--ci"
    };

    public required string PipelinePath { get; init; }
    public required string SiteRoot { get; init; }
    public bool Serve { get; init; }
    public bool Watch { get; init; }
    public bool Fast { get; init; }
    public string? Mode { get; init; }
    public string[]? OnlyTasks { get; init; }
    public string[]? SkipTasks { get; init; }
    public int Port { get; init; }

    public string ModeLabel => Mode ?? (Fast ? "fast" : "default");

    /// <summary>
    /// Reads the arguments. Serving uses the development mode unless it is turned off or the run is a CI run,
    /// and an explicit development mode wins over CI.
    /// </summary>
    internal static WebsiteBuildOptions Parse(string[] args, Func<string, string?> readEnvironment)
    {
        RejectUnknownOptions(args);

        var websiteRoot = Path.GetFullPath(TryGetOptionValue(args, "--website-root") ?? ".");
        var serve = HasOption(args, "--serve");
        var ci = HasOption(args, "--ci") ||
                 new[] { "CI", "GITHUB_ACTIONS", "TF_BUILD" }.Any(name =>
                     string.Equals(readEnvironment(name), "true", StringComparison.OrdinalIgnoreCase));
        var dev = HasOption(args, "--dev") || (serve && !ci && !HasOption(args, "--no-dev"));
        var fast = dev || HasOption(args, "--fast") || (serve && !ci && !HasOption(args, "--no-fast"));

        var only = ReadOptionList(args, "--only");
        var skip = ReadOptionList(args, "--skip");
        if (dev)
            WebPipelineRunner.AddDevelopmentDefaults(only, skip);

        var port = 8080;
        var portText = TryGetOptionValue(args, "--port");
        if (portText is not null && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
            throw new ArgumentException($"--port must be a number from 1 to 65535, not '{portText}'.");

        return new WebsiteBuildOptions
        {
            PipelinePath = Path.GetFullPath(TryGetOptionValue(args, "--pipeline-config") ?? "pipeline.json", websiteRoot),
            SiteRoot = Path.GetFullPath(TryGetOptionValue(args, "--site-root") ?? "_site", websiteRoot),
            Serve = serve,
            Watch = HasOption(args, "--watch"),
            Fast = fast,
            Mode = dev ? "dev" : ci ? "ci" : null,
            OnlyTasks = only.Count > 0 ? only.ToArray() : null,
            SkipTasks = skip.Count > 0 ? skip.ToArray() : null,
            Port = port
        };
    }

    private static void RejectUnknownOptions(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (SwitchOptions.Contains(args[index], StringComparer.OrdinalIgnoreCase))
                continue;
            if (!ValueOptions.Contains(args[index], StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"website-build does not know '{args[index]}'. It accepts: {string.Join(", ", SwitchOptions.Concat(ValueOptions))}.");
            if (++index >= args.Length)
                throw new ArgumentException($"{args[index - 1]} needs a value.");
        }
    }
}
