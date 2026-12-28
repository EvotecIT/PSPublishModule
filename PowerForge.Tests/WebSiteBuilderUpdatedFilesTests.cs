using PowerForge.Web;

namespace PowerForge.Tests;

public class WebSiteBuilderUpdatedFilesTests
{
    [Fact]
    public void Build_ReportsFilesWrittenByEarlierFailedBuilds()
    {
        var root = Directory.CreateTempSubdirectory("pf-web-updated-files-").FullName;
        try
        {
            var pages = Directory.CreateDirectory(Path.Combine(root, "content", "pages")).FullName;
            var configPath = Path.Combine(root, "site.json");
            File.WriteAllText(configPath, "{}");
            var output = Path.Combine(root, "_site");
            var spec = new SiteSpec
            {
                Name = "Updated Files Test",
                BaseUrl = "https://example.test",
                ContentRoot = "content",
                Collections = [new CollectionSpec { Name = "pages", Input = "content/pages", Output = "/" }]
            };

            void WritePage(string name, string body) =>
                File.WriteAllText(Path.Combine(pages, name + ".md"), $"---\ntitle: {name}\nslug: {name}\n---\n\n{body}\n");
            string[] Build() => WebSiteBuilder.Build(spec, WebSitePlanner.Plan(spec, configPath), output).UpdatedFiles;

            WritePage("a", "First.");
            WritePage("b", "First.");
            WritePage("c", "First.");
            Build();

            // A file in place of the folder of the last page stops the build after the first page is written.
            Directory.Delete(Path.Combine(output, "c"), recursive: true);
            File.WriteAllText(Path.Combine(output, "c"), string.Empty);
            WritePage("a", "Second.");
            Assert.ThrowsAny<IOException>(Build);
            Assert.Contains("Second.", File.ReadAllText(Path.Combine(output, "a", "index.html")));
            Assert.ThrowsAny<IOException>(Build);

            File.Delete(Path.Combine(output, "c"));
            var updated = Build();
            Assert.Contains("a/index.html", updated);
            Assert.Contains("c/index.html", updated);
            Assert.DoesNotContain("b/index.html", updated);

            Assert.DoesNotContain("a/index.html", Build());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Build_ReportsMarkdownCopiesWrittenBeforeAnotherOneFailed()
    {
        var root = Directory.CreateTempSubdirectory("pf-web-updated-files-").FullName;
        try
        {
            var pages = Directory.CreateDirectory(Path.Combine(root, "content", "pages")).FullName;
            var configPath = Path.Combine(root, "site.json");
            File.WriteAllText(configPath, "{}");
            foreach (var name in new[] { "a", "b" })
                File.WriteAllText(Path.Combine(pages, name + ".md"), $"---\ntitle: {name}\nslug: {name}\n---\n\nText.\n");
            var output = Path.Combine(root, "_site");
            var spec = new SiteSpec
            {
                Name = "Updated Files Test",
                BaseUrl = "https://example.test",
                ContentRoot = "content",
                Collections = [new CollectionSpec { Name = "pages", Input = "content/pages", Output = "/" }],
                AgentReadiness = new AgentReadinessSpec
                {
                    Enabled = true,
                    MarkdownArtifacts = new AgentMarkdownArtifactsSpec { Enabled = true }
                }
            };
            string[] Build() => WebSiteBuilder.Build(spec, WebSitePlanner.Plan(spec, configPath), output).UpdatedFiles;

            // A folder in place of the second copy stops the build after the first copy is written.
            var blocked = Directory.CreateDirectory(Path.Combine(output, "b", "index.md")).FullName;
            Assert.ThrowsAny<Exception>(Build);
            Assert.True(File.Exists(Path.Combine(output, "a", "index.md")));

            Directory.Delete(blocked);
            Assert.Contains("a/index.md", Build());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PendingUpdates_KeepNamesWithLineBreaksAndSurviveACutOffEntry()
    {
        var folder = Directory.CreateTempSubdirectory("pf-web-pending-updates-").FullName;
        try
        {
            using (var log = new WebPendingUpdateLog(folder))
                log.Add("line\nbreak.txt");
            // A build that is killed can leave the start of a path at the end of the file.
            File.AppendAllText(Path.Combine(folder, "pending-updates.txt"), "\0cut-o");
            using (var log = new WebPendingUpdateLog(folder))
                log.Add("next.txt");

            using var reopened = new WebPendingUpdateLog(folder);
            Assert.Equal(["line\nbreak.txt", "cut-o", "next.txt"], reopened.Unreported);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
