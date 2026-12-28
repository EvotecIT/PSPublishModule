using PowerForge.Web;

namespace PowerForge.Tests;

public class WebSiteBuilderNestedBundleTests
{
    [Fact]
    public void Build_KeepsTheLastPageInOrderForSharedOutputFiles()
    {
        var root = Directory.CreateTempSubdirectory("pf-web-nested-bundles-").FullName;
        try
        {
            // The section also owns every file below it, so each image belongs to two pages rendered in parallel.
            var docs = Directory.CreateDirectory(Path.Combine(root, "content", "docs")).FullName;
            File.WriteAllText(Path.Combine(docs, "_index.md"), "---\ntitle: Docs\n---\n\nDocs.\n");
            // The section also has resources at the paths of two pages, one rendered before it and one after it.
            var pages = Directory.CreateDirectory(Path.Combine(root, "content", "pages")).FullName;
            File.WriteAllText(Path.Combine(docs, "early.md"), "---\ntitle: Early\nslug: early\n---\n\nRendered page.\n");
            File.WriteAllText(Path.Combine(pages, "late.md"), "---\ntitle: Late\nslug: late\n---\n\nRendered page.\n");
            foreach (var name in new[] { "early", "late" })
            {
                Directory.CreateDirectory(Path.Combine(docs, name));
                File.WriteAllText(Path.Combine(docs, name, "index.html"), "raw resource");
            }

            var image = new byte[4 * 1024 * 1024];
            Random.Shared.NextBytes(image);
            for (var i = 0; i < 12; i++)
            {
                var child = Directory.CreateDirectory(Path.Combine(docs, $"child{i}")).FullName;
                File.WriteAllText(Path.Combine(child, "index.md"), $"---\ntitle: Child {i}\n---\n\nChild.\n");
                File.WriteAllBytes(Path.Combine(child, "image.png"), image);
            }

            var configPath = Path.Combine(root, "site.json");
            File.WriteAllText(configPath, "{}");
            var spec = new SiteSpec
            {
                Name = "Nested Bundle Test",
                BaseUrl = "https://example.test",
                ContentRoot = "content",
                Collections =
                [
                    new CollectionSpec { Name = "docs", Input = "content/docs", Output = "/docs" },
                    new CollectionSpec { Name = "pages", Input = "content/pages", Output = "/docs" }
                ]
            };

            var output = Path.Combine(root, "_site");
            WebSiteBuilder.Build(spec, WebSitePlanner.Plan(spec, configPath), output);

            for (var i = 0; i < 12; i++)
                Assert.Equal(image, File.ReadAllBytes(Path.Combine(output, "docs", $"child{i}", "image.png")));
            Assert.Equal("raw resource", File.ReadAllText(Path.Combine(output, "docs", "early", "index.html")));
            Assert.Contains("Rendered page.", File.ReadAllText(Path.Combine(output, "docs", "late", "index.html")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
