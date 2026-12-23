using PowerForge.Web;

namespace PowerForge.Tests;

public sealed class WebSiteAuditHeadingOrderTests
{
    [Theory]
    // Headers and footers that belong to content take part in the outline.
    [InlineData("<main><h1>A</h1><article><header><h2>B</h2></header><h3>C</h3></article></main>", null)]
    [InlineData("<h1>A</h1><section><header><h2>B</h2></header><h3>C</h3></section>", null)]
    [InlineData("<main><header><h1>A</h1></header><h3>C</h3></main>", "h1 -> h3")]
    [InlineData("<div role='main'><header><h1>A</h1></header><h3>C</h3></div>", "h1 -> h3")]
    [InlineData("<main><h1>A</h1><article><header><h3>B</h3></header></article></main>", "h1 -> h3")]
    [InlineData("<main><article><h1>A</h1><footer><h3>B</h3></footer></article></main>", "h1 -> h3")]
    // Site-wide headers and footers do not, whatever they contain.
    [InlineData("<header><h1>Site</h1></header><h3>A</h3><h4>B</h4>", null)]
    [InlineData("<h1>A</h1><footer><section><header><h4>Links</h4></header></section></footer>", null)]
    // Navigation and asides stay excluded inside content.
    [InlineData("<main><h1>A</h1><aside><header><h4>B</h4></header></aside><nav><h4>C</h4></nav></main>", null)]
    public void Audit_HeadingOrderSeparatesContentHeadersFromSiteHeaders(string body, string? expectedSkip)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-audit-heading-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            File.WriteAllText(Path.Combine(root, "index.html"),
                $"<!doctype html><html><head><title>Home</title></head><body>{body}</body></html>");

            var result = WebSiteAuditor.Audit(new WebAuditOptions
            {
                SiteRoot = root,
                CheckLinks = false,
                CheckAssets = false
            });

            var issues = result.Issues
                .Where(issue => issue.Category.Equals("heading-order", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (expectedSkip is null)
                Assert.Empty(issues);
            else
                Assert.Contains(expectedSkip, Assert.Single(issues).Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
