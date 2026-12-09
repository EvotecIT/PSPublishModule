using System;
using System.Text.Json;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebChangelogTask
{
    internal static void ExecuteChangelog(JsonElement step, string baseDir, WebPipelineStepResult stepResult)
    {
        var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
        var sourceText = GetString(step, "source");
        var changelog = ResolvePath(baseDir, GetString(step, "changelog") ?? GetString(step, "changelogPath") ?? GetString(step, "changelog-path"));
        var repo = GetString(step, "repo");
        var repoUrl = GetString(step, "repoUrl") ?? GetString(step, "repo-url");
        var token = GetString(step, "token");
        var maxValue = GetInt(step, "max") ?? 0;
        var title = GetString(step, "title");
        if (string.IsNullOrWhiteSpace(outPath))
            throw new InvalidOperationException("changelog requires out.");

        var source = WebChangelogSource.Auto;
        if (!string.IsNullOrWhiteSpace(sourceText) &&
            Enum.TryParse<WebChangelogSource>(sourceText, true, out var parsedSource))
            source = parsedSource;

        var options = new WebChangelogOptions
        {
            Source = source,
            ChangelogPath = changelog,
            OutputPath = outPath,
            Repo = repo,
            RepoUrl = repoUrl,
            Token = token,
            Title = title,
            MaxReleases = maxValue <= 0 ? null : maxValue
        };

        var res = WebChangelogGenerator.Generate(options);
        var note = res.Source != WebChangelogSource.Auto ? $" ({res.Source.ToString().ToLowerInvariant()})" : string.Empty;
        if (res.Warnings.Length > 0)
        {
            var firstWarning = res.Warnings[0];
            if (!string.IsNullOrWhiteSpace(firstWarning))
            {
                var trimmed = firstWarning.Length > 120
                    ? $"{firstWarning.Substring(0, 117)}..."
                    : firstWarning;
                note += $" (warn: {trimmed})";
            }
        }

        stepResult.Success = true;
        stepResult.Message = $"Changelog {res.ReleaseCount} releases{note}";
    }
}
