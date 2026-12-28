using System;
using System.IO;
using System.Text.RegularExpressions;
using HtmlForgeX;
using Xunit;

using PowerForge;
using PSPublishModule;

namespace PowerForge.Tests;

public class HtmlExporterMarkdownTests
{
    [Fact]
    public void PrepareMarkdown_Applies_Requested_Heading_Rules()
    {
        var module = new ModuleInfoModel
        {
            HeadingRules = DocumentationHeadingRules.H1AndH2
        };

        var prepared = Prepare(module, """
        # Title
        Text
        ## Section
        More
        ```powershell
        # Not a heading
        ```
        """);

        Assert.Contains("# Title\n\n---\n\nText", prepared, StringComparison.Ordinal);
        Assert.Contains("## Section\n\n---\n\nMore", prepared, StringComparison.Ordinal);
        Assert.Contains("```powershell\n# Not a heading\n```", prepared, StringComparison.Ordinal);

        module.HeadingRules = DocumentationHeadingRules.H1;
        prepared = Prepare(module, """
        # Title
        Text
        ## Section
        More
        """);

        Assert.Contains("# Title\n\n---\n\nText", prepared, StringComparison.Ordinal);
        Assert.DoesNotContain("## Section\n\n---\n\nMore", prepared, StringComparison.Ordinal);

        module.HeadingRules = DocumentationHeadingRules.None;
        prepared = HtmlExporter.PrepareMarkdownForTesting(module, "# Title\nText");
        Assert.Equal("# Title\nText", prepared);
    }

    [Fact]
    public void Export_UsesOfficeImoMarkdownProvider_ForAlternateFences()
    {
        var html = Export(Document("README", """
            ## Getting started
            ~~~ps1
            # Install ugit from the PowerShell Gallery
            Install-Module ugit -Scope CurrentUser
            ~~~
            """));

        Assert.DoesNotContain("~~~", html, StringComparison.Ordinal);
        Assert.Matches("<pre[^>]*><code[^>]*># Install ugit from the PowerShell Gallery\\s+Install-Module ugit -Scope CurrentUser", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Export_Does_Not_Trust_Raw_Html_From_Documentation_Sources(bool print)
    {
        var module = Module("SafeDocs");
        module.Online = true;
        var app = HtmlExporter.BuildApp(module, new[]
        {
            Document("README", """
                <details>
                <summary>More</summary>
                <script>alert('unsafe')</script>
                </details>

                <img src="missing.png" onerror="alert('unsafe')">

                <iframe src="https://example.org/unsafe"></iframe>

                <style>body { display: none }</style>

                Inline <b onclick="alert('unsafe')">markup</b> and [a link](javascript:alert('unsafe')).
                """, source: "Remote")
        });

        var html = print ? app.ToHtml(RenderOutput.Print) : app.ToHtml();

        Assert.Contains("More", html, StringComparison.Ordinal);
        Assert.Contains("markup", html, StringComparison.Ordinal);
        Assert.DoesNotContain("alert('unsafe')", html, StringComparison.Ordinal);
        Assert.DoesNotContain("alert(&#39;unsafe&#39;)\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("body { display: none }", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_LeavesLargeTablesOutOfThePageUntilTheirPageOpens()
    {
        var rows = string.Join("\n", Enumerable.Range(1, 2000).Select(row => $"| Name {row} | Value {row} |"));
        var app = HtmlExporter.BuildApp(Module(), new[]
        {
            Document("README", "Readme text"),
            Document("Large.md", "| Name | Value |\n| --- | --- |\n" + rows, kind: "DOC")
        });

        var html = app.ToHtml();

        Assert.Contains("Readme text", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td>Name 2000</td>", html, StringComparison.Ordinal);
        Assert.Contains("data-hfx-page-body", html, StringComparison.Ordinal);
        Assert.Contains("Name 2000", app.ToHtml(RenderOutput.Print), StringComparison.Ordinal);
    }

    [Fact]
    public void Export_RendersMarkdownWithoutLoadingAnythingFromTheWeb()
    {
        var html = Export(Document("README", """
            # Themed Markdown

            ## Setup

            Use `Install-Module` for setup.

            ![Status](https://example.org/badge.svg)
            """));

        Assert.Matches("<h2[^>]*>Themed Markdown</h2>", html);
        Assert.Matches("<h3[^>]*>Setup</h3>", html);
        Assert.Matches("<code[^>]*>Install-Module</code>", html);
        Assert.DoesNotMatch("<(?:script|img|iframe)[^>]*\\ssrc=\"https?:", html);
        Assert.DoesNotMatch("<link[^>]*\\shref=\"https?:", html);
    }

    [Theory]
    [InlineData("Local", true)]
    [InlineData("Remote", false)]
    public void Export_ReadsPicturesOnlyFromBesideLocalDocuments(string source, bool embedded)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(folder, "guide.md");
            File.WriteAllText(path, "guide");
            File.WriteAllBytes(Path.Combine(folder, "picture.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            var document = Document("guide.md", "![Picture](picture.png)", source: source);
            document.Path = path;

            var html = HtmlExporter.BuildApp(Module(), new[] { document }).ToHtml(RenderOutput.Print);

            Assert.Equal(embedded, html.Contains("data:image/png;base64,iVBOR", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.org/repository/docs/")]
    public void Export_NeverReadsLocalPicturesForRepositoryDocuments(string? baseUri)
    {
        var name = Guid.NewGuid().ToString("N") + ".png";
        var picture = Path.Combine(Directory.GetCurrentDirectory(), name);
        File.WriteAllBytes(picture, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        try
        {
            var address = new Uri(picture).AbsoluteUri;
            var document = Document("README", $"""
                Repository words

                ![inline]({name}) ![dot](./{name}) ![reference][p] ![absolute](<{picture}>) ![slashes](<{picture.Replace('\\', '/')}>) ![file]({address})

                <img src="{name}" alt="raw"> <img src="{address}" alt="raw file">

                [p]: {name}
                """, source: "Remote");
            document.Path = "README.md";
            document.BaseUri = baseUri;

            var module = Module();
            module.Online = true;
            var app = HtmlExporter.BuildApp(module, new[] { document });
            var print = app.ToHtml(RenderOutput.Print);

            Assert.DoesNotContain("data:image/png;base64,iVBOR", app.ToHtml(), StringComparison.Ordinal);
            Assert.Contains("Repository words", print, StringComparison.Ordinal);
            Assert.DoesNotContain("data:image/png;base64,iVBOR", print, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(picture);
        }
    }

    [Fact]
    public void Export_GroupsDocumentsBySourceInTheNavigation()
    {
        var app = HtmlExporter.BuildApp(Module(), new[]
        {
            Document("one.md", "# One", kind: "DOC"),
            Document("three.md", "# Three", kind: "DOC", source: "Remote"),
            Document("two.md", "# Two", kind: "DOC")
        });

        Assert.Equal(new[] { "Overview", "Documentation (local): one.md, two.md", "Documentation (repository): three.md" }, Navigation(app));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Export_PutsCommandsAfterReadmeAndLicenseLast(bool hasReadme)
    {
        var module = Module();
        module.SkipCommands = false;
        var items = new List<DocumentItem>
        {
            Document("LICENSE", "License text"),
            new() { Title = "Links", Kind = "FILE", Content = "# Links\n- https://example.org" },
            new() { Title = "about_ugit", Kind = "ABOUT", Source = "Local", Content = "About text" }
        };
        if (hasReadme)
            items.Add(Document("README.md", "Readme text"));

        var app = HtmlExporter.BuildApp(module, items, commandHelp: new[] { new DocumentationCommandHelpItem { Command = "Get-Demo", Structured = true, Help = "# Get-Demo" } });

        Assert.Equal(new[] { hasReadme ? "README" : "Overview", "Commands: Get-Demo", "Links", "About: about_ugit", "LICENSE" }, Navigation(app));
    }

    [Fact]
    public void Export_ShowsTheCommandNameOnceAndSectionNamesInSentenceCase()
    {
        var module = Module();
        module.SkipCommands = false;
        var help = new[]
        {
            new DocumentationCommandHelpItem
            {
                Command = "Get-Demo",
                Structured = true,
                Help = "---\nexternal help file: demo\nschema: 2.0.0\n---\n# Get-Demo\n## SYNOPSIS\nGets NOTES.\n## RELATED LINKS\n### EXAMPLE 1\n```powershell\n@'\n## SYNOPSIS\n'@\n```\n## NOTES\nText"
            }
        };

        var html = HtmlExporter.BuildApp(module, Array.Empty<DocumentItem>(), commandHelp: help).ToHtml(RenderOutput.Print);

        Assert.Single(Regex.Matches(html, "Get-Demo</h[1-6]>"));
        foreach (var heading in new[] { "Synopsis", "Related links", "Example 1", "Notes" })
            Assert.Matches($"<h[1-6][^>]*>{heading}</h[1-6]>", html);
        Assert.Contains("## SYNOPSIS", html, StringComparison.Ordinal);
        Assert.Contains("Gets NOTES.", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_WithFileThatIsBothReadmeAndLicense_RendersItOnce()
        => Assert.Equal(2, Export(Document("LICENSE-README.md", "Only once")).Split("Only once").Length);

    [Fact]
    public void Export_ShowsAModuleThatIsBothADirectAndANestedDependency()
    {
        var module = Module();
        module.SkipDependencies = false;
        module.Dependencies.Add(new DocumentationModuleDependency { Name = "Direct.Module", Version = "2.0.0", Children = { new DocumentationModuleDependency { Name = "Shared.Module", Version = "1.5.0" } } });
        module.Dependencies.Add(new DocumentationModuleDependency { Name = "Shared.Module", Version = "1.5.0" });

        var app = HtmlExporter.BuildApp(module, Array.Empty<DocumentItem>());
        Assert.Equal(new[] { "Overview", "Dependencies: Declared, Diagram" }, Navigation(app));

        var html = app.ToHtml(RenderOutput.Print);
        Assert.Contains("Direct.Module", html, StringComparison.Ordinal);
        Assert.Contains("Nested", html, StringComparison.Ordinal);
        Assert.Equal(new[] { "1 Direct.Module > 2 Shared.Module (Dashed)", "0 ugit > 1 Direct.Module (Auto)", "0 ugit > 1 Shared.Module (Auto)" }.Order(StringComparer.Ordinal), DiagramEdges(html));
    }

    [Fact]
    public void RenderHelpMarkdown_Uses_Lists_For_Inputs_And_Outputs()
    {
        var model = new CommandHelpModel
        {
            Name = "Get-Demo",
            Synopsis = "Gets demo data."
        };
        model.Inputs.Add(new TypeHelp
        {
            TypeName = "System.String",
            Description = "Pipeline input value."
        });
        model.Outputs.Add(new TypeHelp
        {
            TypeName = "Demo.Result",
            Description = "Structured output value."
        });

        var markdown = HtmlExporter.RenderHelpMarkdownForTesting(model);

        Assert.Contains("## Inputs", markdown, StringComparison.Ordinal);
        Assert.Contains("- `System.String` - Pipeline input value.", markdown, StringComparison.Ordinal);
        Assert.Contains("## Outputs", markdown, StringComparison.Ordinal);
        Assert.Contains("- `Demo.Result` - Structured output value.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Type | Description |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderHelpMarkdown_Uses_Valid_CodeSpan_For_Generic_Type_Names()
    {
        var model = new CommandHelpModel
        {
            Name = "Get-Demo",
            Synopsis = "Gets demo data."
        };
        model.Outputs.Add(new TypeHelp
        {
            TypeName = "System.Collections.Generic.List`1[System.String]"
        });

        var markdown = HtmlExporter.RenderHelpMarkdownForTesting(model);

        Assert.Contains("- ``System.Collections.Generic.List`1[System.String]``", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_Renders_Structured_Releases_With_Release_Cards()
    {
        var exporter = new HtmlExporter();
        var module = new ModuleInfoModel
        {
            Name = "ugit",
            Version = "1.0.0",
            SkipCommands = true,
            SkipDependencies = true
        };

        var items = new[]
        {
            new DocumentItem
            {
                Title = "Releases",
                Kind = "RELEASES",
                Releases = new()
                {
                    new RepoRelease
                    {
                        Name = "ugit 0.4.5.1",
                        Tag = "v0.4.5.1",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.4.5.1",
                        PublishedAt = new DateTimeOffset(2024, 12, 7, 0, 0, 0, TimeSpan.Zero),
                        Body = "- Fixed duplicate commit issue",
                        IsPrerelease = false
                    },
                    new RepoRelease
                    {
                        Name = "ugit 0.4.6-preview1",
                        Tag = "v0.4.6-preview1",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.4.6-preview1",
                        PublishedAt = new DateTimeOffset(2025, 1, 3, 0, 0, 0, TimeSpan.Zero),
                        Body = "- Preview notes",
                        IsPrerelease = true
                    }
                }
            }
        };

        items[0].Releases![0].Assets.Add(new RepoReleaseAsset
        {
            Name = "ugit.zip",
            DownloadUrl = "https://github.com/StartAutomating/ugit/releases/download/v0.4.5.1/ugit.zip",
            Size = 1024,
            ContentType = "application/zip"
        });

        var outputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");

        try
        {
            exporter.Export(module, items, outputPath, open: false);

            var html = File.ReadAllText(outputPath);
            Assert.Contains("Release overview", html, StringComparison.Ordinal);
            Assert.Contains("Latest Stable", html, StringComparison.Ordinal);
            Assert.Contains("Latest Preview", html, StringComparison.Ordinal);
            Assert.Contains("ugit 0.4.5.1", html, StringComparison.Ordinal);
            Assert.Contains("Fixed duplicate commit issue", html, StringComparison.Ordinal);
            Assert.Contains("Release downloads", html, StringComparison.Ordinal);
            Assert.Contains("ugit.zip", html, StringComparison.Ordinal);
            Assert.Contains("https://github.com/StartAutomating/ugit/releases/tag/v0.4.5.1", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Fact]
    public void Export_Sorts_Releases_By_Version_When_Published_Dates_Are_Missing()
    {
        var exporter = new HtmlExporter();
        var module = new ModuleInfoModel
        {
            Name = "ugit",
            Version = "1.0.0",
            SkipCommands = true,
            SkipDependencies = true
        };

        var items = new[]
        {
            new DocumentItem
            {
                Title = "Releases",
                Kind = "RELEASES",
                Releases = new()
                {
                    new RepoRelease
                    {
                        Name = "ugit 0.4.9",
                        Tag = "v0.4.9",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.4.9",
                        Body = "- Stable release",
                        IsPrerelease = false
                    },
                    new RepoRelease
                    {
                        Name = "ugit 0.4.10",
                        Tag = "v0.4.10",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.4.10",
                        Body = "- Newer stable release",
                        IsPrerelease = false
                    },
                    new RepoRelease
                    {
                        Name = "ugit 0.4.10-preview1",
                        Tag = "v0.4.10-preview1",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.4.10-preview1",
                        Body = "- Preview release",
                        IsPrerelease = true
                    }
                }
            }
        };

        var outputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");

        try
        {
            exporter.Export(module, items, outputPath, open: false);

            var html = File.ReadAllText(outputPath);
            Assert.Contains("Latest release", html, StringComparison.Ordinal);
            Assert.Contains("Latest stable", html, StringComparison.Ordinal);
            Assert.Contains("Latest preview", html, StringComparison.Ordinal);

            var latestReleaseIndex = html.IndexOf("ugit 0.4.10", StringComparison.Ordinal);
            var olderReleaseIndex = html.IndexOf("ugit 0.4.9", StringComparison.Ordinal);
            Assert.True(latestReleaseIndex >= 0, "Expected latest stable release label to be rendered.");
            Assert.True(olderReleaseIndex >= 0, "Expected older stable release label to be rendered.");
            Assert.True(latestReleaseIndex < olderReleaseIndex, "Expected version-aware ordering to place 0.4.10 ahead of 0.4.9 when publish dates are missing.");
            Assert.Contains("Latest Stable", html, StringComparison.Ordinal);
            Assert.Contains("Latest Preview", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Fact]
    public void Export_Renders_Release_Body_Issue_Links()
    {
        var exporter = new HtmlExporter();
        var module = new ModuleInfoModel
        {
            Name = "ugit",
            Version = "1.0.0",
            SkipCommands = true,
            SkipDependencies = true
        };

        var items = new[]
        {
            new DocumentItem
            {
                Title = "Releases",
                Kind = "RELEASES",
                Releases = new()
                {
                    new RepoRelease
                    {
                        Name = "ugit 0.1.5",
                        Tag = "v0.1.5",
                        Url = "https://github.com/StartAutomating/ugit/releases/tag/v0.1.5",
                        Body = """
                        * Adding git.log .Checkout() and Revert() ([#27](https://github.com/StartAutomating/ugit/issues/27), [#28](https://github.com/StartAutomating/ugit/issues/28))
                        * Use-Git: Support for progress bars ([#18](https://github.com/StartAutomating/ugit/issues/18)). Warning when repo not found ([#21](https://github.com/StartAutomating/ugit/issues/21))
                        """,
                        IsPrerelease = false
                    }
                }
            }
        };

        var outputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");

        try
        {
            exporter.Export(module, items, outputPath, open: false);

            var html = File.ReadAllText(outputPath);
            Assert.Contains("href=\"https://github.com/StartAutomating/ugit/issues/27\"", html, StringComparison.Ordinal);
            Assert.Contains("href=\"https://github.com/StartAutomating/ugit/issues/28\"", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    [Fact]
    public void Export_Renders_Format_Type_Content_As_Text_Code()
    {
        var exporter = new HtmlExporter();
        var module = new ModuleInfoModel
        {
            Name = "ugit",
            Version = "1.0.0",
            SkipCommands = true,
            SkipDependencies = true
        };

        var items = new[]
        {
            new DocumentItem
            {
                Title = "ugit.format.ps1xml",
                Kind = "FORMAT",
                Source = "Local",
                Content = """
                ```xml
                <Configuration>
                  <ViewDefinitions />
                </Configuration>
                ```
                """
            }
        };

        var outputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");

        try
        {
            exporter.Export(module, items, outputPath, open: false);

            var html = File.ReadAllText(outputPath);
            Assert.DoesNotContain("```", html, StringComparison.Ordinal);
            Assert.Contains("&lt;ViewDefinitions /&gt;", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    private static ModuleInfoModel Module(string name = "ugit")
        => new() { Name = name, Version = "1.0.0", SkipCommands = true, SkipDependencies = true };

    private static DocumentItem Document(string name, string content, string kind = "FILE", string source = "Local")
        => new() { Title = name, FileName = name, Kind = kind, Source = source, Content = content };

    private static string Export(params DocumentItem[] items)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");
        try
        {
            new HtmlExporter().Export(Module(), items, path, open: false);
            return File.ReadAllText(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Every arrow in the dependency diagram, by the level and name of its two boxes. Fails when an arrow has no box at one end.
    private static string[] DiagramEdges(string html)
    {
        var levels = Regex.Matches(html, "data-cfx-source-id=\"(?<id>module-\\d+)\" data-cfx-role=\"topology-node\"[^>]*data-cfx-meta-layer=\"(?<level>\\d+)\"")
            .ToDictionary(match => match.Groups["id"].Value, match => match.Groups["level"].Value);
        var names = Regex.Matches(html, "data-cfx-source-id=\"(?<id>module-\\d+)-label\"[^>]*>(?<label>.*?)</g>", RegexOptions.Singleline)
            .ToDictionary(match => match.Groups["id"].Value, match => levels[match.Groups["id"].Value] + " " + Regex.Replace(match.Groups["label"].Value, "<[^>]+>", " ").Trim().Split(' ')[0]);
        return Regex.Matches(html, "data-edge-id=\"(?<from>module-\\d+)-(?<to>module-\\d+)\"[^>]*data-edge-line-style=\"(?<line>\\w+)\"")
            .Select(match => $"{names[match.Groups["from"].Value]} > {names[match.Groups["to"].Value]} ({match.Groups["line"].Value})")
            .Distinct().OrderBy(edge => edge, StringComparer.Ordinal).ToArray();
    }

    // One entry per page, or per group with its pages, in the order the reader sees them.
    private static string[] Navigation(App app) => app.Items.Select(item => item is NavigationGroup group
        ? group.Label + ": " + string.Join(", ", group.Items.OfType<AppPage>().Select(page => page.Title))
        : ((AppPage)item).Title).ToArray();

    // The source file, and so its literals, may have been checked out with Windows line endings.
    private static string Prepare(ModuleInfoModel module, string markdown)
        => HtmlExporter.PrepareMarkdownForTesting(module, markdown).ReplaceLineEndings("\n");
}
