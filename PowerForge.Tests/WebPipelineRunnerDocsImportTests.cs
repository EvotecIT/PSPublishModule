using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed class WebPipelineRunnerDocsImportTests
{
    [Fact]
    public void RunPipeline_PublishesListedGuidesWithSiteLinksImagesAndMenu()
    {
        using var site = new Site();
        site.Write("source/Docs/First-Run.md", """
            # First run

            Install it, then read [the filters](Guide.md#filters--limits) or the [roadmap](Roadmap.md#next).

            ![Result](Images/result.png)

            See [the command](../Module/Docs/Get-Thing.md), the [sample](../Examples/run.ps1), the [examples](../Examples/)
            and [below](#check-it). Outside links [stay](https://example.com/Guide.md).

            ```text
            [Code](Guide.md)
            ```

            ## Check it

            Done.
            """);
        site.Write("source/Docs/Images/result.png", "png");
        site.Write("source/Docs/Guide.md", """
            # Guide

            Everything in one place.

            ## Read

            Reading is simple. It takes one command.

            ### Details

            See [limits](#filters--limits).

            ## Filters & limits

            Filters narrow it down.
            """);
        site.Write("source/Docs/Roadmap.md", "# Roadmap\n\n## Next\n");
        site.Write("source/Docs/New.md", "# New\n");

        var message = site.Run("""
            "exclude": ["Roadmap.md"],
            "links": { "Module/Docs/*.md": "/api/{name}/" },
            "groups": [{ "title": "Start", "pages": [{ "file": "First-Run.md" }, { "file": "Guide.md", "split": true }] }]
            """);

        var first = site.Read("content/docs/demo/first-run.md");
        Assert.Contains("title: \"First run\"", first, StringComparison.Ordinal);
        Assert.DoesNotContain("# First run", first, StringComparison.Ordinal);
        Assert.Contains("[the filters](/docs/demo/guide/filters-limits/)", first, StringComparison.Ordinal);
        Assert.Contains("[roadmap](https://github.com/example/demo/blob/v1.0.0/Docs/Roadmap.md#next)", first, StringComparison.Ordinal);
        Assert.Contains("![Result](/docs-assets/demo/Docs/Images/result.png)", first, StringComparison.Ordinal);
        Assert.Contains("[the command](/api/get-thing/)", first, StringComparison.Ordinal);
        Assert.Contains("[sample](https://github.com/example/demo/blob/v1.0.0/Examples/run.ps1)", first, StringComparison.Ordinal);
        Assert.Contains("[examples](https://github.com/example/demo/tree/v1.0.0/Examples)", first, StringComparison.Ordinal);
        Assert.Contains("[below](/docs/demo/first-run/#check-it)", first, StringComparison.Ordinal);
        Assert.Contains("[stay](https://example.com/Guide.md)", first, StringComparison.Ordinal);
        Assert.Contains("[Code](Guide.md)", first, StringComparison.Ordinal);
        Assert.Equal("png", site.Read("static/docs-assets/demo/Docs/Images/result.png"));

        Assert.Contains("[Read](/docs/demo/guide/read/)", site.Read("content/docs/demo/guide/index.md"), StringComparison.Ordinal);
        var section = site.Read("content/docs/demo/guide/read.md");
        Assert.Contains("description: \"Reading is simple.\"", section, StringComparison.Ordinal);
        Assert.Contains("\n## Details\n", section, StringComparison.Ordinal);
        Assert.Contains("[limits](/docs/demo/guide/filters-limits/)", section, StringComparison.Ordinal);

        Assert.Contains("[Guide](/docs/demo/guide/)", site.Read("content/docs/demo/index.md"), StringComparison.Ordinal);
        Assert.Contains("\"url\": \"/docs/demo/guide/read/\"", site.Read("data/docs-sets/demo.json"), StringComparison.Ordinal);
        Assert.False(File.Exists(site.Path("content/docs/demo/roadmap.md")));
        Assert.Contains("Docs/New.md is neither published nor excluded", message, StringComparison.Ordinal);
    }

    [Fact]
    public void RunPipeline_GivesTheSearchIndexEveryWordOnce()
    {
        using var site = new Site();
        site.Write("source/Docs/A.md", """
            # Accounts

            Find [the lockouts](https://example.com/elsewhere) of a day.

            ## Event 4740

            A lockout names its computer. Run `Get-Thing -Type Lockouts`.
            """);
        site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]");

        var line = site.Read("content/docs/demo/a.md").Split('\n').Single(static row => row.StartsWith("meta.search_terms:", StringComparison.Ordinal));
        var terms = line[(line.IndexOf('"') + 1)..line.LastIndexOf('"')].Split(' ');
        Assert.Equal(["event", "4740", "get-thing"], terms[..3]);
        Assert.Equal(terms.Length, terms.Distinct().Count());
        Assert.Contains("lockouts", terms);
        Assert.Contains("computer", terms);
        Assert.DoesNotContain("elsewhere", terms);
    }

    [Fact]
    public void RunPipeline_ReplacesOwnPagesButNeverAFolderItDidNotWrite()
    {
        using var site = new Site();
        site.Write("source/Docs/A.md", "# A\n\nText.\n");
        site.Write("source/Docs/B.md", "# B\n\nText.\n");
        site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }, { \"file\": \"B.md\" }] }]");
        site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]");
        Assert.False(File.Exists(site.Path("content/docs/demo/b.md")));

        Directory.Delete(site.Path("content/docs/demo"), recursive: true);
        site.Write("content/docs/demo/written-by-hand.md", "keep");
        Assert.ThrowsAny<Exception>(() => site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]"));
        Assert.Equal("keep", site.Read("content/docs/demo/written-by-hand.md"));
    }

    [Fact]
    public void RunPipeline_FindsEveryPageAndHeadingALinkMeans()
    {
        using var site = new Site();
        site.Write("source/Docs/A.md", """
            Before the title.

            # A

            See [limits](B.md?view=1#limits), [a branch](https://github.com/example/demo/blob/release/v1/Docs/B.md#limits) and [setup](#安装).

            ## 安装

            Text.
            """);
        site.Write("source/Docs/B.md", """
            # B

            ## Read

            It has [limits][l] and ![a picture][p].

            ## Limits

            None.

            [l]: #limits
            [p]: Images/p.svg
            """);
        site.Write("source/Docs/Images/p.svg", "svg");
        site.Write("source/Docs/advanced/New.md", "# New\n");

        var message = site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }, { \"file\": \"B.md\", \"split\": true }] }]");

        var a = site.Read("content/docs/demo/a.md");
        Assert.Contains("Before the title.", a, StringComparison.Ordinal);
        Assert.Contains("[limits](/docs/demo/b/limits/?view=1)", a, StringComparison.Ordinal);
        Assert.Contains("[a branch](/docs/demo/b/limits/)", a, StringComparison.Ordinal);
        Assert.Contains("[setup](/docs/demo/a/#安装)", a, StringComparison.Ordinal);
        var read = site.Read("content/docs/demo/b/read.md");
        Assert.Contains("[l]: /docs/demo/b/limits/", read, StringComparison.Ordinal);
        Assert.Contains("[p]: /docs-assets/demo/Docs/Images/p.svg", read, StringComparison.Ordinal);
        Assert.Contains("Docs/advanced/New.md is neither published nor excluded", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://someone:secret@github.com/example/demo.git")]
    [InlineData("git@github.com:example/demo.git")]
    [InlineData("ssh://git@github.com/example/demo.git")]
    public void RunPipeline_PublishesOnlyTheWebAddressOfTheRepository(string repository)
    {
        using var site = new Site(repository, destination: null);
        site.Write("projects/demo/Docs/A.md", "# A\n\nText.\n");
        site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]");
        Assert.Contains("meta.source_url: \"https://github.com/example/demo/blob/v1.0.0/Docs/A.md\"", site.Read("content/docs/demo/a.md"), StringComparison.Ordinal);
        Assert.Contains("\"https://github.com/example/demo\"", site.Read("data/docs-sets/demo.json"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("![Preview](notes.html)", "as an image")]
    [InlineData("![Preview][p] and [Download][p]\n\n[p]: p.svg", "its own definition")]
    public void RunPipeline_RefusesAnImageItCannotPublishRight(string markdown, string reason)
    {
        using var site = new Site();
        site.Write("source/Docs/A.md", "# A\n\n" + markdown + "\n");
        site.Write("source/Docs/notes.html", "notes");
        site.Write("source/Docs/p.svg", "svg");
        var error = Assert.ThrowsAny<Exception>(() => site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]"));
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RunPipeline_DoesNotFollowASymbolicLinkOutOfTheRepository()
    {
        using var site = new Site();
        site.Write("elsewhere/A.md", "# A\n\nPrivate.\n");
        try
        {
            site.Write("source/Docs/B.md", "# B\n");
            File.CreateSymbolicLink(site.Path("source/Docs/A.md"), site.Path("elsewhere/A.md"));
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
            return; // Windows lets only administrators and developer mode create links.
        }
        var error = Assert.ThrowsAny<Exception>(() => site.Run("\"groups\": [{ \"title\": \"All\", \"pages\": [{ \"file\": \"A.md\" }] }]"));
        Assert.Contains("symbolic link", error.Message, StringComparison.Ordinal);
    }

    private sealed class Site : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("pf-web-docs-import-").FullName;

        internal Site(string repository = "example/demo", string? destination = "./source")
        {
            var folder = destination is null ? string.Empty : $", \"Destination\": \"{destination}\"";
            Write("site.json", $$"""
                { "Name": "Test", "BaseUrl": "https://example.com", "ContentRoot": "content",
                  "Sources": [{ "Slug": "demo", "Repo": "{{repository}}", "Ref": "v1.0.0"{{folder}} }] }
                """);
            Write("pipeline.json", """
                { "steps": [{ "task": "docs-import", "config": "./site.json", "manifests": "./libraries/*/docs.json" }] }
                """);
        }

        internal string Path(string relative) => System.IO.Path.Combine(_root, relative);

        internal string Read(string relative) => File.ReadAllText(Path(relative)).Replace("\r\n", "\n", StringComparison.Ordinal);

        internal void Write(string relative, string text)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path(relative))!);
            File.WriteAllText(Path(relative), text);
        }

        internal string Run(string manifest)
        {
            Write("libraries/demo/docs.json", $"{{ \"id\": \"demo\", \"source\": \"demo\", \"title\": \"Demo documentation\", {manifest} }}");
            var result = WebPipelineRunner.RunPipeline(Path("pipeline.json"), logger: null);
            var message = result.Steps.Single().Message ?? string.Empty;
            return result.Success ? message : throw new InvalidOperationException(message);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
