using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ConsoleMonster.Export;
using ConsoleMonster.Sessions;

namespace PowerForge.Web;

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    private const string RecordingPlayerFileName = "powerforge-recording-player";
    private static readonly Regex HtmlTagRegex = new("<[^>]*>", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    /// <summary>
    /// Converts the terminal recordings beside the examples into data for the ConsoleMonster player, and draws the
    /// final screen of those without a poster. A recording that cannot be read keeps its link.
    /// </summary>
    private static void PrepareTerminalRecordings(
        string outputPath,
        WebApiDocsOptions options,
        IReadOnlyList<ApiTypeModel> types,
        List<string> warnings)
    {
        var recordings = types
            .SelectMany(static type => type.Examples)
            .Select(static example => example.Media)
            .OfType<ApiExampleMediaModel>()
            .Where(static media => media.Type == "terminal" &&
                GetUrlExtension(media.AssetPath) is ".cast" or ".asciinema")
            .ToArray();
        foreach (var media in recordings)
        {
            var staged = TryResolveApiOutputPath(outputPath, media.Url, options.BaseUrl);
            if (staged is null || !File.Exists(staged))
                continue;

            try
            {
                var recording = SessionRecording.Read(staged);
                var title = new[] { media.Alt, media.Title, recording.Title }.FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text)) ?? "Terminal recording";
                var data = recording.ToPlayerData(new RecordingExportOptions { Title = title });
                File.WriteAllText(staged + ".json", data, new UTF8Encoding(false));
                media.RecordingStart = FindPlayerTimes(data).FirstText;
                if (string.IsNullOrWhiteSpace(media.PosterUrl))
                {
                    File.WriteAllText(staged + ".svg", BuildRecordingStill(recording, title!), new UTF8Encoding(false));
                    media.FinalScreenUrl = media.Url + ".svg";
                }
                media.RecordingUrl = media.Url + ".json";
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"API docs PowerShell coverage: the recording '{Path.GetFileName(media.AssetPath)}' cannot be played on the page and is only linked ({ex.Message})");
            }
        }

        if (!recordings.Any(static media => media.RecordingUrl is not null))
            return;
        File.WriteAllText(Path.Combine(outputPath, RecordingPlayerFileName + ".js"), ConsoleExporter.PlayerScript, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(outputPath, RecordingPlayerFileName + ".css"), ConsoleExporter.PlayerStyles, new UTF8Encoding(false));
    }

    /// <summary>The final screen, or the fullest one when the app cleared the screen as it ended.</summary>
    private static string BuildRecordingStill(SessionRecording recording, string title)
    {
        if (!string.IsNullOrWhiteSpace(recording.FinalFrame().ToPlainText()))
            return recording.ToFinalSvg(new ExportOptions { Title = title });

        const int samples = 40;
        var end = FindPlayerTimes(recording.ToPlayerData(new RecordingExportOptions { Pace = RecordingPace.Source, IdleLimit = TimeSpan.Zero })).End;
        var fullest = Enumerable.Range(0, samples)
            .Select(step => recording.FrameAt(TimeSpan.FromMilliseconds(end * step / samples)))
            .Select(static frame => (Frame: frame, Text: frame.ToPlainText().Count(static ch => !char.IsWhiteSpace(ch))))
            .Aggregate(static (best, next) => next.Text >= best.Text ? next : best);
        return ConsoleExporter.ToSvg(fullest.Frame, new ExportOptions { Title = title, Theme = ExportTheme.Dark });
    }

    /// <summary>When the player reaches the first screen with something on it, and its end. A full-screen app begins on an empty screen.</summary>
    private static (double FirstText, double End) FindPlayerTimes(string playerData)
    {
        using var data = JsonDocument.Parse(playerData);
        var hasText = data.RootElement.GetProperty("rows").EnumerateArray()
            .Select(static row => !string.IsNullOrWhiteSpace(System.Web.HttpUtility.HtmlDecode(HtmlTagRegex.Replace(row.GetString() ?? string.Empty, string.Empty))))
            .ToArray();
        var first = data.RootElement.GetProperty("frames").EnumerateArray()
            .Where(frame => frame[1].EnumerateArray().Any(row => hasText[row.GetInt32()]))
            .Select(static frame => frame[0].GetDouble())
            .FirstOrDefault();
        return (first, data.RootElement.GetProperty("duration").GetDouble());
    }

    /// <summary>The player's files, only for a page that shows a recording.</summary>
    private static (string Css, string Script) BuildRecordingPlayerAssets(ApiTypeModel type, string baseUrl)
    {
        if (!type.Examples.Any(static example => example.Media?.RecordingUrl is not null))
            return (string.Empty, string.Empty);
        var url = System.Web.HttpUtility.HtmlAttributeEncode($"{NormalizeApiRoute(baseUrl).TrimEnd('/')}/{RecordingPlayerFileName}");
        return ($"<link rel=\"stylesheet\" href=\"{url}.css\" />", $"<script src=\"{url}.js\" defer></script>");
    }
}
