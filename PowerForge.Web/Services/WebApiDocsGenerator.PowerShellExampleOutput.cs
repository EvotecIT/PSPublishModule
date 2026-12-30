using System.Text.RegularExpressions;

namespace PowerForge.Web;

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    private const long MaxPowerShellExampleOutputBytes = 64 * 1024;
    private static readonly Regex TerminalControlRegex = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    /// <summary>Reads what an example prints, as plain text without colour codes.</summary>
    private static ApiExampleMediaModel? BuildPowerShellExampleOutput(
        PowerShellExampleMediaItem item,
        string file,
        string where,
        List<string> warnings)
    {
        var source = item.Src?.Trim() ?? string.Empty;
        var path = TryResolvePowerShellMediaPath(source, file);
        if (path is null || !File.Exists(path))
        {
            warnings.Add($"{where} takes output from '{source}', which must be an existing text file inside the folder of {PowerShellExampleMediaFileName}.");
            return null;
        }

        try
        {
            if (new FileInfo(path).Length > MaxPowerShellExampleOutputBytes)
            {
                warnings.Add($"{where} takes output from '{source}', which is larger than {MaxPowerShellExampleOutputBytes / 1024} KB. Keep the part that shows the result.");
                return null;
            }

            var text = TerminalControlRegex.Replace(File.ReadAllText(path), string.Empty)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Trim('\n')
                .TrimEnd();
            if (text.Length == 0)
            {
                warnings.Add($"{where} takes output from '{source}', which is empty.");
                return null;
            }

            return new ApiExampleMediaModel
            {
                Type = "output",
                Text = text,
                Title = item.Title?.Trim(),
                Caption = item.Caption?.Trim(),
                SourcePath = file,
                AssetPath = path
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"{where} takes output from '{source}', which could not be read ({ex.Message}).");
            return null;
        }
    }

    /// <summary>Output belongs right after the example's code, before its remarks.</summary>
    private static int FindPowerShellExampleOutputPosition(ApiTypeModel type, int end)
    {
        for (var index = end - 1; index >= 0; index--)
        {
            var kind = type.Examples[index].Kind;
            if (kind.Equals("code", StringComparison.OrdinalIgnoreCase))
                return index + 1;
            if (kind.Equals("heading", StringComparison.OrdinalIgnoreCase))
                break;
        }

        return end;
    }

    private static void AppendExampleOutput(
        HtmlFragmentBuilder html,
        ApiExampleMediaModel media,
        string baseUrl,
        IReadOnlyDictionary<string, string> slugMap)
    {
        var label = System.Web.HttpUtility.HtmlEncode(string.IsNullOrWhiteSpace(media.Title) ? "Output" : media.Title);
        // The text can be wider than the page, so it takes focus and scrolls with the keyboard.
        html.Line("<figure class=\"example-media example-media-output\" data-example-media-type=\"output\">");
        using (html.Indent())
        {
            html.Line($"<div class=\"example-output__label\">{label}</div>");
            html.Line($"<pre class=\"example-output\" tabindex=\"0\" role=\"region\" aria-label=\"{label}\"><samp>{System.Web.HttpUtility.HtmlEncode(media.Text)}</samp></pre>");
            if (!string.IsNullOrWhiteSpace(media.Caption))
                html.Line($"<figcaption class=\"example-media-caption\">{RenderLinkedText(media.Caption, baseUrl, slugMap)}</figcaption>");
        }
        html.Line("</figure>");
    }
}
