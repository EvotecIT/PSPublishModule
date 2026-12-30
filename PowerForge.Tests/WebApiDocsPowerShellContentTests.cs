using System.Text.Json;
using System.Text.RegularExpressions;
using ImageMagick;
using PowerForge.Web;

namespace PowerForge.Tests;

/// <summary>About topics, related links and example media, checked on the generated pages.</summary>
public sealed class WebApiDocsPowerShellContentTests : IDisposable
{
    private const string BaseUrl = "/powershell/commands";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pf-web-apidocs-content-" + Guid.NewGuid().ToString("N"));
    private string Output => Path.Combine(_root, "_site");
    private string Examples => Path.Combine(_root, "module", "Examples");

    public WebApiDocsPowerShellContentTests()
        => Directory.CreateDirectory(Examples);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    public static TheoryData<string, string> AboutSources => new()
    {
        {
            "about_Demo.md",
            """
            ---
            topic: about_Demo
            schema: 1.0.0
            ---
            # about_Demo

            ## Short Description

            Choose a demo output.

            ## Long Description

            Use Get-Demo first. `Set-Demo` changes it; see [the other topic](about_Other.md).

            OUTPUT PATHS

            Paths resolve against the location.

            ## Examples

            ```powershell
            Get-Demo | ForEach-Object {
                $_.Name
            }
            ```

            ## See Also

            Get-Demo
            Set-Demo
            about_Other
            """
        },
        {
            "about_Demo.help.txt",
            """
            TOPIC
                about_Demo

            SHORT DESCRIPTION
                Choose a demo output.

            LONG DESCRIPTION
                Use Get-Demo first. `Set-Demo` changes it; see about_Other.

                OUTPUT PATHS

                Paths resolve against the location.

            EXAMPLES
                Get-Demo | ForEach-Object {
                    $_.Name
                }

            SEE ALSO
                Get-Demo
                Set-Demo
                about_Other
            """
        }
    };

    [Theory]
    [MemberData(nameof(AboutSources))]
    public void AboutTopic_RendersSectionsFromMarkdownAndClassicHelp(string fileName, string content)
    {
        WriteModuleFile(Path.Combine("en-US", fileName), content);
        WriteModuleFile(Path.Combine("en-US", "about_Other.help.txt"), "TOPIC\n    about_Other\n\nSHORT DESCRIPTION\n    Another topic.\n");

        Generate();
        var html = ReadPage("about-demo");

        Assert.Contains("<p class=\"type-summary\">Choose a demo output.</p>", html, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "overview:Overview", "remarks:Description", "examples:Examples", "see-also:See Also" },
            Regex.Matches(html, "<li><a href=\"#([^\"]+)\">([^<]+)</a></li>").Select(match => match.Groups[1].Value + ":" + match.Groups[2].Value));
        Assert.Contains($"Use <a href=\"{BaseUrl}/get-demo/\">Get-Demo</a> first.", html, StringComparison.Ordinal);
        Assert.Contains($"<code><a href=\"{BaseUrl}/set-demo/\">Set-Demo</a></code>", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"{BaseUrl}/about-other/\"", Section(html, "remarks"), StringComparison.Ordinal);
        Assert.Contains("<h3 id=\"output-paths\">OUTPUT PATHS</h3>", html, StringComparison.Ordinal);
        Assert.Contains(
            "<pre class=\"language-powershell example-code-block\"><code class=\"language-powershell\">Get-Demo | ForEach-Object {\n    $_.Name\n}</code></pre>",
            html, StringComparison.Ordinal);
        foreach (var target in new[] { "get-demo", "set-demo", "about-other" })
            Assert.Contains($"<li><a href=\"{BaseUrl}/{target}/\">", Section(html, "see-also"), StringComparison.Ordinal);
        Assert.DoesNotContain("schema: 1.0.0", html, StringComparison.Ordinal);
        Assert.DoesNotContain("SHORT DESCRIPTION", html, StringComparison.OrdinalIgnoreCase);

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, "types", "about-demo.json")));
        Assert.Equal("Choose a demo output.", json.RootElement.GetProperty("summary").GetString());
        Assert.Equal(new[] { "Get-Demo", "Set-Demo", "about_Other" },
            json.RootElement.GetProperty("seeAlso").EnumerateArray().Select(static item => item.GetString()));
    }

    [Fact]
    public void AboutTopic_WithoutShortDescription_UsesItsOpeningParagraphOnce()
    {
        WriteModuleFile(Path.Combine("en-US", "about_Demo.md"), "# about_Demo\n\nOpening text.\n\nMore text.\n\n## Overview\n\n### Overview\n\nBody.\n");

        Generate();
        var html = ReadPage("about-demo");

        Assert.Contains("<p class=\"type-summary\">Opening text.</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Opening text.", Section(html, "remarks"), StringComparison.Ordinal);
        Assert.Contains("<p>More text.</p>", Section(html, "remarks"), StringComparison.Ordinal);
        var ids = Regex.Matches(html, "\\sid=\"([^\"]+)\"").Select(static match => match.Groups[1].Value).ToArray();
        Assert.Equal(ids.Distinct(StringComparer.OrdinalIgnoreCase), ids);
    }

    [Fact]
    public void RelatedLinks_OpenTheCommandPageHere_AndKeepOtherAddresses()
    {
        Generate(relatedLinks: """
            <maml:navigationLink><maml:linkText>Set-Demo</maml:linkText><maml:uri>https://example.org/old/set-demo</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText /><maml:uri>https://demo.example.org/powershell/commands/new-demo/</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText>Online Version:</maml:linkText><maml:uri>https://example.org/get-demo?view=1&amp;x=2</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText /><maml:uri>https://example.org/guide/</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText>Get-Other</maml:linkText><maml:uri /></maml:navigationLink>
            <maml:navigationLink><maml:linkText>Unsafe</maml:linkText><maml:uri>javascript:alert(1)</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText /><maml:uri>https://demo.example.org/powershell/commands/get-demo/</maml:uri></maml:navigationLink>
            <maml:navigationLink><maml:linkText /><maml:uri /></maml:navigationLink>
            """);
        var links = Regex.Matches(Section(ReadPage("get-demo"), "see-also"), "<li>(.*?)</li>").Select(static match => match.Groups[1].Value);

        Assert.Equal(new[]
        {
            $"<a href=\"{BaseUrl}/set-demo/\">Set-Demo</a>",
            $"<a href=\"{BaseUrl}/new-demo/\">New-Demo</a>",
            "<a href=\"https://example.org/get-demo?view=1&amp;x=2\" target=\"_blank\" rel=\"noopener\">Online Version</a>",
            "<a href=\"https://example.org/guide/\" target=\"_blank\" rel=\"noopener\">example.org/guide</a>",
            "Get-Other",
            "Unsafe"
        }, links);
        Assert.DoesNotContain("id=\"see-also\"", ReadPage("set-demo"), StringComparison.Ordinal);
    }

    [Fact]
    public void ExampleMedia_FollowsTheExampleItNames()
    {
        WritePicture("media/list.png", 320, 180);
        WritePicture("media/report.png", 640, 360);
        File.WriteAllText(Path.Combine(Examples, "media", "report.html"), "<!doctype html><title>Report</title>");
        File.WriteAllText(Path.Combine(Examples, "media", "run.cast"), "{\"version\":2}");
        File.WriteAllText(Path.Combine(Examples, "media", "clip.mp4"), "video");
        WriteMedia("""
            { "media": [
              { "command": "Get-Demo", "example": 1, "src": "media/list.png", "alt": "Two demos in a table", "caption": "Output of Get-Demo." },
              { "command": "Get-Demo", "example": "Save a report", "src": "media/report.html", "poster": "media/report.png", "title": "Open the report" },
              { "command": "get-demo", "example": 1, "src": "media/run.cast" },
              { "command": "Get-Demo", "src": "media/clip.mp4" },
            ] }
            """);

        var result = Generate();
        var examples = Section(ReadPage("get-demo"), "examples");

        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("examples.media.json", StringComparison.Ordinal));
        var order = Regex.Matches(examples, "<h3 class=\"example-title\">([^<]+)</h3>|<p>([^<]+)</p>|data-example-media-type=\"([^\"]+)\"")
            .Select(static match => match.Groups.Cast<Group>().Skip(1).First(static group => group.Success).Value);
        Assert.Equal(new[] { "List demos", "First remark.", "image", "terminal", "Save a report", "Second remark.", "report", "video" }, order);
        Assert.Matches("<img src=\"/powershell/commands/powershell-example-media/list-[0-9a-f]+\\.png\" alt=\"Two demos in a table\"[^>]* width=\"320\" height=\"180\"", examples);
        Assert.Matches("<a class=\"example-media-link\" href=\"/powershell/commands/powershell-example-media/report-[0-9a-f]+\\.html\" target=\"_blank\" rel=\"noopener\">Open the report</a>", examples);
        Assert.Equal(5, Directory.GetFiles(Path.Combine(Output, "powershell-example-media")).Length);
    }

    [Theory]
    [InlineData("""{ "command": "Get-Nothing", "src": "media/list.png", "alt": "x" }""", "names the command 'Get-Nothing'")]
    [InlineData("""{ "command": "Get-Demo", "example": 9, "src": "media/list.png", "alt": "x" }""", "points at example '9'")]
    [InlineData("""{ "command": "Get-Demo", "example": 0, "src": "media/list.png", "alt": "x" }""", "points at example '0'")]
    [InlineData("""{ "command": "Get-Demo", "example": "Renamed", "src": "media/list.png", "alt": "x" }""", "points at example 'Renamed'")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/list.png" }""", "needs 'alt' text")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/gone.png", "alt": "x" }""", "does not exist")]
    [InlineData("""{ "command": "Get-Demo", "src": "../secret.png", "alt": "x" }""", "must be inside the folder")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/tool.exe" }""", "has the media type")]
    [InlineData("""{ "command": "Get-Demo", "type": "story", "src": "media/list.png", "alt": "x" }""", "is a story")]
    [InlineData("""{ "command": """, "could not be read")]
    public void ExampleMedia_ThatCannotBeShown_IsReportedAndLeftOut(string entry, string expected)
    {
        WritePicture("media/list.png", 32, 18);
        File.WriteAllText(Path.Combine(_root, "module", "secret.png"), "outside");
        WriteMedia($$"""{ "media": [ {{entry}} ] }""");

        var result = Generate();

        var warning = Assert.Single(result.Warnings, static item => item.Contains("examples.media.json", StringComparison.Ordinal));
        Assert.StartsWith("[PFWEB.APIDOCS.POWERSHELL]", warning, StringComparison.Ordinal);
        Assert.Contains(expected, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("example-media", Section(ReadPage("get-demo"), "examples"), StringComparison.Ordinal);
    }

    private void WriteModuleFile(string relativePath, string content)
    {
        var path = Path.Combine(_root, "module", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void WriteMedia(string json) => WriteModuleFile(Path.Combine("Examples", "examples.media.json"), json);

    private void WritePicture(string relativePath, uint width, uint height)
    {
        var path = Path.Combine(Examples, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var picture = new MagickImage(MagickColors.SteelBlue, width, height);
        picture.Write(path);
    }

    private WebApiDocsResult Generate(string relatedLinks = "")
    {
        static string Command(string name, string examples = "", string links = "") => $"""
            <command:command>
              <command:details><command:name>{name}</command:name><maml:description><maml:para>Runs {name}.</maml:para></maml:description></command:details>
              <command:examples>{examples}</command:examples>
              <command:relatedLinks>{links}</command:relatedLinks>
            </command:command>
            """;
        const string examples = """
            <command:example><maml:title>List demos</maml:title><dev:code>Get-Demo</dev:code><dev:remarks><maml:para>First remark.</maml:para></dev:remarks></command:example>
            <command:example><maml:title>Save a report</maml:title><dev:code>Get-Demo -Report out.html</dev:code><dev:remarks><maml:para>Second remark.</maml:para></dev:remarks></command:example>
            """;
        WriteModuleFile(Path.Combine("en-US", "Demo-help.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <helpItems schema="maml" xmlns="http://msh" xmlns:maml="http://schemas.microsoft.com/maml/2004/10" xmlns:command="http://schemas.microsoft.com/maml/dev/command/2004/10" xmlns:dev="http://schemas.microsoft.com/maml/dev/2004/10">
            {Command("Get-Demo", examples, relatedLinks)}
            {Command("Set-Demo")}
            {Command("New-Demo")}
            </helpItems>
            """);
        return WebApiDocsGenerator.Generate(new WebApiDocsOptions
        {
            Type = ApiDocsType.PowerShell,
            HelpPath = Path.Combine(_root, "module", "en-US", "Demo-help.xml"),
            OutputPath = Output,
            Title = "Demo commands",
            BaseUrl = BaseUrl,
            Template = "docs",
            Format = "both",
            GeneratePowerShellFallbackExamples = false
        });
    }

    private string ReadPage(string slug)
        => File.ReadAllText(Path.Combine(Output, slug, "index.html")).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Section(string html, string id)
        => Regex.Match(html, $"<section[^>]* id=\"{id}\">.*?</section>", RegexOptions.Singleline).Value;
}
