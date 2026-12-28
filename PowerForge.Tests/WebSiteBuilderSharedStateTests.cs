using System.Text.Json;
using PowerForge.Web;

namespace PowerForge.Tests;

public class WebSiteBuilderSharedStateTests
{
    [Fact]
    public void Build_GivesCardsWithDifferentLabelsTheirOwnFiles()
    {
        if (!WebSocialCardGenerator.IsPngRenderingAvailable())
            return;

        WithSite("{{ content }}", (root, spec, build) =>
        {
            foreach (var label in new[] { "one", "two" })
                File.WriteAllText(Path.Combine(root, "content", "docs", label + ".md"),
                    $"---\ntitle: Same\nslug: {label}\ncanonical: https://example.test/same/\nmeta.social_card_route: /{label}\n---\n\nSame.\n");
            spec.Social = new SocialSpec { Enabled = true, AutoGenerateCards = true, GeneratedCardCollections = ["docs"] };

            var output = build();
            Assert.Equal(2, Directory.GetFiles(Path.Combine(output, "assets", "social", "generated"), "same-*.png").Length);
        });
    }

    [Fact]
    public void Build_KeepsTemplateChangesToItemsOutOfOtherOutputs()
    {
        WithSite("{{ if items.size > 1 }}{{ items[0] = items[1] }}{{ end }}{{ content }}", (root, spec, build) =>
        {
            File.WriteAllText(Path.Combine(root, "content", "docs", "_index.md"), "---\ntitle: Docs\n---\n\nDocs.\n");
            foreach (var name in new[] { "one", "two" })
                File.WriteAllText(Path.Combine(root, "content", "docs", name + ".md"), $"---\ntitle: {name}\nslug: {name}\n---\n\nPage.\n");
            spec.Collections[0].Outputs = ["html", "json"];

            var json = File.ReadAllText(Path.Combine(build(), "docs", "index.json"));
            using var document = JsonDocument.Parse(json);
            Assert.Contains("\"one\"", document.RootElement.GetRawText());
            Assert.Contains("\"two\"", document.RootElement.GetRawText());
        });
    }

    private static void WithSite(string layout, Action<string, SiteSpec, Func<string>> test)
    {
        var root = Directory.CreateTempSubdirectory("pf-web-shared-state-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "content", "docs"));
            Directory.CreateDirectory(Path.Combine(root, "themes", "t", "layouts"));
            File.WriteAllText(Path.Combine(root, "themes", "t", "layouts", "base.html"), "<html><head>{{ opengraph_html }}</head><body>" + layout + "</body></html>");
            File.WriteAllText(Path.Combine(root, "themes", "t", "theme.json"), """{ "name": "t", "engine": "scriban", "defaultLayout": "base" }""");
            var configPath = Path.Combine(root, "site.json");
            File.WriteAllText(configPath, "{}");
            var spec = new SiteSpec
            {
                Name = "Shared State Test",
                BaseUrl = "https://example.test",
                ContentRoot = "content",
                DefaultTheme = "t",
                ThemesRoot = "themes",
                Collections = [new CollectionSpec { Name = "docs", Input = "content/docs", Output = "/docs" }]
            };

            test(root, spec, () =>
            {
                var output = Path.Combine(root, "_site");
                WebSiteBuilder.Build(spec, WebSitePlanner.Plan(spec, configPath), output);
                return output;
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
