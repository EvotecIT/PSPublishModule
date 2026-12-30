using System.Diagnostics;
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
            { "Media": [
              { "Command": "Get-Demo", "Example": 1, "Src": "media/list.png", "Alt": "Two demos in a table", "Caption": "Output of Get-Demo." },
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
    [InlineData("""{ "command": "Get-Demo", "src": "missing.txt" }""", "must be an existing text file")]
    [InlineData("""{ "command": "Get-Demo", "src": "https://example.org/out.txt" }""", "must be an existing text file")]
    [InlineData("""{ "command": "Get-Demo", "src": "https://example.org/a.mp4", "srcDark": "media/list.png" }""", "only images have a dark version")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/list.png", "srcDark": "media/none.png", "alt": "x" }""", "which does not exist")]
    [InlineData("""{ "command": "Get-Demo", "example": 9, "src": "media/list.png", "alt": "x" }""", "points at example '9'")]
    [InlineData("""{ "command": "Get-Demo", "example": 0, "src": "media/list.png", "alt": "x" }""", "points at example '0'")]
    [InlineData("""{ "command": "Get-Demo", "example": "Renamed", "src": "media/list.png", "alt": "x" }""", "points at example 'Renamed'")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/list.png" }""", "needs 'Alt' text")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/gone.png", "alt": "x" }""", "does not exist")]
    [InlineData("""{ "command": "Get-Demo", "src": "../secret.png", "alt": "x" }""", "must be inside the folder")]
    [InlineData("""{ "command": "Get-Demo", "src": "media/tool.exe" }""", "has the media type")]
    [InlineData("""{ "command": "Get-Demo", "type": "story", "src": "media/list.png", "alt": "x" }""", "is a story")]
    [InlineData("""{ "command": "Get-Demo", "src": "https://example.org/clip.mp4", "poster": "media/gone.png" }""", "does not exist")]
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

    [Fact]
    public void ExampleMedia_ThroughADirectoryLink_IsNotPublished()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "private.html"), "private");
        var link = Path.Combine(Examples, "media");
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no elevation, unlike a symbolic link.
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, outside })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, outside);
        }

        try
        {
            WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Src": "media/private.html" } ] }""");
            var result = Generate();

            Assert.Contains(result.Warnings, static item => item.Contains("must not go through a symbolic link", StringComparison.Ordinal));
            Assert.Empty(Directory.GetFiles(Output, "private*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void ExampleMedia_MissingFromOneModuleCopy_ComesFromTheOther()
    {
        const string media = """{ "Media": [ { "Command": "Get-Demo", "Src": "media/list.png", "Alt": "Demos" } ] }""";
        WriteMedia(media);
        WriteModuleFile(Path.Combine("Examples", "Copy", "examples.media.json"), media);
        WritePicture("Copy/media/list.png", 32, 18);

        var result = Generate();

        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("examples.media.json", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(ReadPage("get-demo"), "data-example-media-type="));
    }

    [Fact]
    public void ExampleMedia_StaysAboveTheLabelOfTheNextGeneratedExample()
    {
        WritePicture("media/list.png", 32, 18);
        WriteMedia("""{ "Media": [ { "Command": "Set-Demo", "Example": 1, "Src": "media/list.png", "Alt": "Demos" } ] }""");

        Generate(fallbackExamples: true);

        var order = Regex.Matches(Section(ReadPage("set-demo"), "examples"), "<p>|<pre|data-example-media-type").Select(static match => match.Value).ToArray();
        Assert.Equal(new[] { "<p>", "<pre", "data-example-media-type", "<p>", "<pre" }, order.Take(5));
    }

    [Fact]
    public void AboutTopic_KeepsHeadingsCodeAndLinkTargets()
    {
        WriteModuleFile(Path.Combine("en-US", "about_Other.md"), "# about_Other\n\nAnother topic.\n\n## Import/Export\n\nText.\n\n## Import/Export\n\nMore.\n");
        WriteModuleFile(Path.Combine("en-US", "about_Demo.md"), """
            # about_Demo

            ## Short Description

            Demo.

            ## Long Description

            [Jump](#usage), [languages](#c), [moves](#importexport), [elsewhere](about_Other.md#importexport-1), [repeated](#importexport-1), [manual](https://example.org/manual/about_Other.md#notes), [bad](javascript:alert(1)).

            ### Usage

            Text.

            ## C#

                Get-Demo -Name Foo

            ## Import/Export

            ```text
            PS output
            >> literal marker
            ```

            ```powershell
            PS> Get-Demo |
            >> Set-Demo
            ```

            ## Import/Export

            Again.

            ## See Also

            [Its second part](about_Other.md#importexport-1)
            """);

        Generate();
        var html = ReadPage("about-demo");

        Assert.Contains("<h2>C#</h2>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"import-export\"", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"#import-export\">moves</a>", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"#import-export-2\">repeated</a>", html, StringComparison.Ordinal);
        Assert.Contains("/about-other/#import-export-2\">elsewhere</a>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"import-export-2\"", ReadPage("about-other"), StringComparison.Ordinal);
        Assert.Contains("/about-other/#import-export-2\">Its second part</a>", Section(html, "see-also"), StringComparison.Ordinal);
        Assert.Contains("PS output\n&gt;&gt; literal marker</code>", html, StringComparison.Ordinal);
        Assert.Contains("Get-Demo |\nSet-Demo</code>", html, StringComparison.Ordinal);
        Assert.Contains("Get-Demo -Name Foo</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<h3 id=\"usage-2\">Usage</h3>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"#usage-2\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://example.org/manual/about_Other.md#notes\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AboutTopic_KeepsCapitalCodeAndRelativeSeeAlsoLinks()
    {
        WriteModuleFile(Path.Combine("en-US", "about_Demo.md"), """
            # about_Demo

            Demo.

            ## Examples

                GET-DATE

            ## Usage

            Text.

            ## See Also

            - [Guide](../guide/)
            - [How to use it](#usage)
            - [First](https://example.org/report?id=A)
            - [First](https://example.org/report?id=a)
            """);

        Generate();
        var html = ReadPage("about-demo");
        var links = Section(html, "see-also");

        Assert.Contains("GET-DATE</code></pre>", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"../guide/\">Guide</a>", links, StringComparison.Ordinal);
        Assert.Contains("<a href=\"#usage-2\">How to use it</a>", links, StringComparison.Ordinal);
        Assert.Contains("report?id=A\"", links, StringComparison.Ordinal);
        Assert.Contains("report?id=a\"", links, StringComparison.Ordinal);
    }

    [Fact]
    public void ExampleMedia_AddressesThatDifferOnlyByCase_AreSeparate()
    {
        WriteMedia("""
            { "Media": [
              { "Command": "Get-Demo", "Src": "https://example.org/Shot.png", "Alt": "Upper" },
              { "Command": "get-demo", "Src": "https://example.org/shot.png", "Alt": "Lower" },
              { "Command": "get-demo", "Src": "https://example.org/Shot.png", "Alt": "Again" }
            ] }
            """);

        Generate();

        Assert.Equal(new[] { "Upper", "Lower" },
            Regex.Matches(Section(ReadPage("get-demo"), "examples"), "alt=\"([^\"]+)").Select(static match => match.Groups[1].Value));
    }

    [Fact]
    public void ExampleOutput_FollowsTheCodeAsPlainText()
    {
        WriteModuleFile("Examples/out.txt", "\r\nName  State\r\n\u001b[32mfirst\u001b[0m <ok>\r\n\r\n");
        WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Example": 1, "Src": "out.txt" } ] }""");

        var result = Generate();

        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("examples.media.json", StringComparison.Ordinal));
        var examples = Section(ReadPage("get-demo"), "examples");
        Assert.Contains("<samp>Name  State\nfirst &lt;ok&gt;</samp>", examples, StringComparison.Ordinal);
        Assert.True(examples.IndexOf("Get-Demo</code>", StringComparison.Ordinal) < examples.IndexOf("<samp>", StringComparison.Ordinal));
        Assert.True(examples.IndexOf("<samp>", StringComparison.Ordinal) < examples.IndexOf("First remark.", StringComparison.Ordinal));
        Assert.Contains("\"text\": \"Name  State\\n", File.ReadAllText(Path.Combine(Output, "types", "get-demo.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void ExampleImage_WithADarkVersion_ShowsBothToTheTheme()
    {
        WritePicture("light.png", 320, 180);
        WritePicture("dark.png", 300, 170);
        WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Src": "light.png", "SrcDark": "dark.png", "Alt": "Demos" } ] }""");

        Generate();

        var examples = Section(ReadPage("get-demo"), "examples");
        Assert.Matches("<img class=\"example-media-light\" src=\"[^\"]*/light-[^\"]+\" alt=\"Demos\"[^>]* width=\"320\" height=\"180\"", examples);
        Assert.Matches("<img class=\"example-media-dark\" src=\"[^\"]*/dark-[^\"]+\" alt=\"Demos\"[^>]* width=\"300\" height=\"170\"", examples);
    }

    [Fact]
    public void TerminalRecording_PlaysOnlyOnItsPageAndKeepsAStillPictureAndLink()
    {
        // A full-screen app: empty at first, content, then cleared when it ends.
        WriteModuleFile("Examples/run.cast", """
            {"version":2,"width":20,"height":4,"title":"Demo run"}
            [0,"o","\u001b[?25l"]
            [1,"o","first line\r\nsecond line"]
            [3,"o","\u001b[2J\u001b[H"]
            """);
        WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Src": "run.cast", "Alt": "A demo run" } ] }""");

        var result = Generate();

        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("run.cast", StringComparison.Ordinal));
        var page = ReadPage("get-demo");
        var host = Regex.Match(page, "<div class=\"example-media-recording\" data-cm-recording=\"(?<data>[^\"]+)\" data-cm-start=\"(?<start>[0-9.]+)\"><img src=\"(?<still>[^\"]+)\" alt=\"A demo run\"");
        Assert.True(host.Success, page);
        Assert.InRange(double.Parse(host.Groups["start"].Value, System.Globalization.CultureInfo.InvariantCulture), 900, 1200);
        string Published(string group) => File.ReadAllText(Path.Combine(Output, host.Groups[group].Value[(BaseUrl.Length + 1)..]));
        using var data = JsonDocument.Parse(Published("data"));
        Assert.Equal("consolemonster-player", data.RootElement.GetProperty("format").GetString());
        Assert.Contains("secondline", Regex.Replace(Published("still"), "<[^>]*>|\\s", string.Empty), StringComparison.Ordinal);
        Assert.Matches("<a class=\"example-media-link\" href=\"[^\"]+\\.cast\"", page);
        Assert.DoesNotContain("autoplay", Section(page, "examples"), StringComparison.Ordinal);

        const string player = "<script src=\"" + BaseUrl + "/powerforge-recording-player.js\" defer></script>";
        Assert.Contains(player, page, StringComparison.Ordinal);
        Assert.DoesNotContain(player, ReadPage("set-demo"), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Output, "powerforge-recording-player.js")));
    }

    [Fact]
    public void TerminalRecording_WithABlankTitle_Plays()
    {
        WriteModuleFile("Examples/run.cast", "{\"version\":2,\"width\":20,\"height\":4,\"title\":\"\"}\n[0,\"o\",\"done\"]\n");
        WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Src": "run.cast" } ] }""");

        Generate();

        Assert.Contains("data-cm-recording=", ReadPage("get-demo"), StringComparison.Ordinal);
    }

    [Fact]
    public void TerminalRecording_ThatCannotBeRead_IsReportedAndLinked()
    {
        WriteModuleFile("Examples/run.cast", """{"version":1}""");
        WriteMedia("""{ "Media": [ { "Command": "Get-Demo", "Src": "run.cast" } ] }""");

        var result = Generate();

        Assert.Single(result.Warnings, static warning => warning.Contains("'run.cast' cannot be played", StringComparison.Ordinal));
        var page = ReadPage("get-demo");
        Assert.Contains("class=\"example-media-link\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-cm-recording", page, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Output, "powerforge-recording-player.js")));
    }

    [Fact]
    public void ParameterSets_MarkWhatBelongsToEachOfSeveral()
    {
        Generate();

        var page = ReadPage("set-demo");
        Assert.Equal(new[] { "0", "1" }, Regex.Matches(page, "data-parameter-set=\"([^\"]+)\"").Select(static match => match.Groups[1].Value));
        Assert.Contains("<dt id=\"parameter-name\" data-parameter-sets=\"0\">", page, StringComparison.Ordinal);
        Assert.Contains("<dt id=\"parameter-path\" data-parameter-sets=\"1\">", page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-parameter-sets=", Section(ReadPage("get-demo"), "parameters"), StringComparison.Ordinal);
    }

    [Fact]
    public void ExampleMedia_CountsImportedExamplesAfterATitleWithoutCode()
    {
        WritePicture("media/list.png", 32, 18);
        WriteModuleFile(Path.Combine("Examples", "New-Demo.ps1"), "New-Demo -Name One\n");
        WriteMedia("""
            { "Media": [
              { "Command": "New-Demo", "Example": 1, "Src": "media/list.png", "Alt": "By number" },
              { "Command": "New-Demo", "Example": "1", "Src": "media/list.png", "Alt": "By title" },
              { "Command": "New-Demo", "Example": 3, "Src": "media/list.png", "Alt": "Imported" }
            ] }
            """);

        var result = Generate(fallbackExamples: true);

        Assert.DoesNotContain(result.Warnings, static warning => warning.Contains("examples.media.json", StringComparison.Ordinal));
        var order = Regex.Matches(Section(ReadPage("new-demo"), "examples"), "<h3 class=\"example-title\">([^<]+)|<pre()|alt=\"([^\"]+)")
            .Select(static match => match.Groups[1].Value + match.Groups[3].Value);
        Assert.Equal(new[] { "Overview", "By number", "1", "By title", "", "Imported" }, order);
    }

    [Fact]
    public void AboutTopic_InTheSimpleTemplate_LinksToFilesAndKeepsSeeAlso()
    {
        WriteModuleFile(Path.Combine("en-US", "about_Other.md"), "# about_Other\n\nAnother topic.\n\n## See Also\n\nGet-Demo\n");
        WriteModuleFile(Path.Combine("en-US", "about_Demo.md"), "# about_Demo\n\nDemo.\n\nSee [the other topic](about_Other.md).\n");

        Generate(template: "simple");

        Assert.Contains("href=\"about-other.html\"", File.ReadAllText(Path.Combine(Output, "types", "about-demo.html")), StringComparison.Ordinal);
        Assert.Contains("<li><a href=\"get-demo.html\">Get-Demo</a></li>", File.ReadAllText(Path.Combine(Output, "types", "about-other.html")), StringComparison.Ordinal);
    }

    [Fact]
    public void RelatedLinks_AreLiteralLabelsAndSafeAddresses()
    {
        WriteModuleFile(Path.Combine("en-US", "about_other.md"), "# about_other\n\nAnother topic.\n");
        Generate(relatedLinks: """
            <maml:navigationLink><maml:linkText>[[href:javascript%3Aalert%281%29|Click]]</maml:linkText><maml:uri /></maml:navigationLink>
            <maml:navigationLink><maml:linkText>[[draft]]</maml:linkText><maml:uri /></maml:navigationLink>
            <maml:navigationLink><maml:linkText>The about_other guide</maml:linkText><maml:uri>https://example.org/guide/about_other</maml:uri></maml:navigationLink>
            """);

        var links = Regex.Matches(Section(ReadPage("get-demo"), "see-also"), "<li>(.*?)</li>").Select(static match => match.Groups[1].Value);

        Assert.Equal(new[]
        {
            "[[href:javascript%3Aalert%281%29|Click]]",
            "[[draft]]",
            "<a href=\"https://example.org/guide/about_other\" target=\"_blank\" rel=\"noopener\">The about_other guide</a>"
        }, links);
    }

    [Fact]
    public void InlineLinks_KeepOnlySafeSchemes_AndLeaveTheirAddressAlone()
    {
        WriteModuleFile(Path.Combine("en-US", "about_other.md"), "# about_other\n\nAnother topic.\n");
        Generate(description: "[[href:java%09script%3Aalert%281%29|Click]] [[href:https%3A%2F%2Fexample.org%2Fabout_other|guide]] [[href:guide%2Fa%3Ab|local]] about_other");

        var html = ReadPage("get-demo");

        Assert.DoesNotContain("script:alert", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Click <a href=\"https://example.org/about_other\" target=\"_blank\" rel=\"noopener\">guide</a> <a href=\"guide/a:b\">local</a> ", html, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"{BaseUrl}/about-other/\">about_other</a>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://docs.example/api", "https://docs.example/api/set-demo/", true)]
    [InlineData("https://docs.example/api", "https://other.example/api/set-demo/", false)]
    [InlineData("/api", "/api/set-demo/#examples", true)]
    [InlineData("/api", "/api/set-demo/?view=1", true)]
    public void RelatedLinks_MatchPagesByPath(string baseUrl, string address, bool isLocal)
    {
        Generate(baseUrl: baseUrl, relatedLinks: $"<maml:navigationLink><maml:linkText /><maml:uri>{address}</maml:uri></maml:navigationLink>");

        var section = Section(ReadPage("get-demo"), "see-also");

        Assert.Equal(isLocal, section.Contains($"<a href=\"{baseUrl}/set-demo/\">Set-Demo</a>", StringComparison.Ordinal));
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

    private WebApiDocsResult Generate(
        string relatedLinks = "",
        string baseUrl = BaseUrl,
        string template = "docs",
        string description = "",
        bool fallbackExamples = false)
    {
        static string Command(string name, string examples = "", string links = "", string summary = "", string syntax = "") => $"""
            <command:command>
              <command:details><command:name>{name}</command:name><maml:description><maml:para>Runs {name}. {summary}</maml:para></maml:description></command:details>
              <command:syntax>{syntax}</command:syntax>
              <command:examples>{examples}</command:examples>
              <command:relatedLinks>{links}</command:relatedLinks>
            </command:command>
            """;
        const string untitledCode = """
            <command:example><maml:title>Overview</maml:title><dev:remarks><maml:para>No code yet.</maml:para></dev:remarks></command:example>
            <command:example><maml:title>1</maml:title><dev:remarks><maml:para>No code either.</maml:para></dev:remarks></command:example>
            """;
        static string Syntax(string parameter) => $"""
            <command:syntaxItem><command:name>Set-Demo</command:name><command:parameter required="true" position="named"><maml:name>{parameter}</maml:name><command:parameterValue required="true">string</command:parameterValue></command:parameter></command:syntaxItem>
            """;
        const string examples = """
            <command:example><maml:title>List demos</maml:title><dev:code>Get-Demo</dev:code><dev:remarks><maml:para>First remark.</maml:para></dev:remarks></command:example>
            <command:example><maml:title>Save a report</maml:title><dev:code>Get-Demo -Report out.html</dev:code><dev:remarks><maml:para>Second remark.</maml:para></dev:remarks></command:example>
            """;
        WriteModuleFile(Path.Combine("en-US", "Demo-help.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <helpItems schema="maml" xmlns="http://msh" xmlns:maml="http://schemas.microsoft.com/maml/2004/10" xmlns:command="http://schemas.microsoft.com/maml/dev/command/2004/10" xmlns:dev="http://schemas.microsoft.com/maml/dev/2004/10">
            {Command("Get-Demo", examples, relatedLinks, description)}
            {Command("Set-Demo", syntax: string.Concat(new[] { "Name", "Path" }.Select(Syntax)))}
            {Command("New-Demo", untitledCode)}
            </helpItems>
            """);
        return WebApiDocsGenerator.Generate(new WebApiDocsOptions
        {
            Type = ApiDocsType.PowerShell,
            HelpPath = Path.Combine(_root, "module", "en-US", "Demo-help.xml"),
            OutputPath = Output,
            Title = "Demo commands",
            BaseUrl = baseUrl,
            Template = template,
            Format = "both",
            GeneratePowerShellFallbackExamples = fallbackExamples
        });
    }

    private string ReadPage(string slug)
        => File.ReadAllText(Path.Combine(Output, slug, "index.html")).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Section(string html, string id)
        => Regex.Match(html, $"<section[^>]* id=\"{id}\">.*?</section>", RegexOptions.Singleline).Value;
}
