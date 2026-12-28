using System.Buffers.Binary;
using System.Security.Cryptography;
using PowerForge.Web;

namespace PowerForge.Tests;

public class WebSiteBuildCacheTests
{
    [Fact]
    public void Build_WithCache_ReusesOnlyIntactSocialCardsOfTheSameSize()
    {
        if (!WebSocialCardGenerator.IsPngRenderingAvailable())
            return;

        var root = Directory.CreateTempSubdirectory("pf-web-build-cache-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "content", "pages"));
            File.WriteAllText(Path.Combine(root, "content", "pages", "product.md"), "---\ntitle: Product\nslug: product\n---\n\nBody.\n");
            Directory.CreateDirectory(Path.Combine(root, "themes", "t", "layouts"));
            File.WriteAllText(Path.Combine(root, "themes", "t", "layouts", "home.html"), "<html><head>{{OPENGRAPH}}</head><body>{{CONTENT}}</body></html>");
            File.WriteAllText(Path.Combine(root, "themes", "t", "theme.json"), """{ "name": "t", "engine": "simple", "defaultLayout": "home" }""");
            var configPath = Path.Combine(root, "site.json");
            File.WriteAllText(configPath, "{}");
            var spec = new SiteSpec
            {
                Name = "Build Cache Test",
                BaseUrl = "https://example.test",
                ContentRoot = "content",
                DefaultTheme = "t",
                ThemesRoot = "themes",
                Cache = new BuildCacheSpec { Enabled = true },
                Collections = [new CollectionSpec { Name = "pages", Input = "content/pages", Output = "/" }],
                Social = new SocialSpec
                {
                    Enabled = true,
                    AutoGenerateCards = true,
                    GeneratedCardCollections = ["pages"],
                    GeneratedCardWidth = 1200,
                    GeneratedCardHeight = 630
                }
            };

            Assert.Equal(1200, ReadPngWidth(BuildCard(root, spec, configPath)));

            // A marker in the stored entry shows whether the next build used it.
            var entry = Assert.Single(Directory.GetFiles(Path.Combine(root, ".cache", "powerforge-web", "social-cards")));
            byte[] marker = [1, 2, 3];
            File.WriteAllBytes(entry, [.. SHA256.HashData(marker), .. marker]);
            Assert.Equal(marker, BuildCard(root, spec, configPath));

            // A damaged entry is rendered again.
            File.WriteAllBytes(entry, [.. SHA256.HashData(marker), 1, 2, 4]);
            Assert.Equal(1200, ReadPngWidth(BuildCard(root, spec, configPath)));

            // So is one that cannot be read.
            using (new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal(1200, ReadPngWidth(BuildCard(root, spec, configPath)));

            spec.Social.GeneratedCardWidth = 1000;
            Assert.Equal(1000, ReadPngWidth(BuildCard(root, spec, configPath)));

            // A file where the cache folder belongs stops the card from being stored, but not the build.
            Directory.Delete(Path.GetDirectoryName(entry)!, recursive: true);
            File.WriteAllText(Path.GetDirectoryName(entry)!, string.Empty);
            Assert.Equal(1000, ReadPngWidth(BuildCard(root, spec, configPath)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] BuildCard(string root, SiteSpec spec, string configPath)
    {
        var output = Path.Combine(root, "_site");
        if (Directory.Exists(output))
            Directory.Delete(output, recursive: true);

        WebSiteBuilder.Build(spec, WebSitePlanner.Plan(spec, configPath), output);
        return File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(output, "assets", "social", "generated"), "*.png")));
    }

    private static int ReadPngWidth(byte[] png) => BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
}
