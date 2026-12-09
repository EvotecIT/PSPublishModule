using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PowerForge.Web.Cli;
using Xunit;

public class WebPipelineRunnerProjectCatalogTests
{
    [Fact]
    public void RunPipeline_ProjectCatalog_DisabledReleaseSurfaceClearsStaleRepositoryRelease()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-release-surface-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "data", "projects"));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "shared",
                      "name": "Shared",
                      "githubRepo": "EvotecIT/Shared",
                      "version": "4.0.0",
                      "links": { "source": "https://github.com/EvotecIT/Shared", "releases": "https://github.com/EvotecIT/Shared/releases" },
                      "surfaces": { "Releases": false },
                      "metrics": { "release": { "latestTag": "OtherProduct-v2.0.0", "latestUrl": "https://github.com/EvotecIT/Shared/releases/tag/OtherProduct-v2.0.0" } }
                    }
                  ]
                }
                """);
            File.WriteAllText(Path.Combine(root, "data", "projects", "curation.csv"),
                "slug,surfaces.releases\nshared,false\n");
            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "curationCsv": "./data/projects/curation.csv",
                      "importManifests": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": true,
                      "githubApiBaseUrl": "__API_BASE__",
                      "releaseTimeoutSeconds": 1,
                      "generatePages": false,
                      "generateSections": false,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """.Replace("__API_BASE__", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", StringComparison.Ordinal));

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);
            Assert.True(result.Success);
            Assert.False(listener.Pending());
            using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
            var project = document.RootElement.GetProperty("projects")[0];
            Assert.All(project.GetProperty("surfaces").EnumerateObject(), surface =>
            {
                if (surface.Name.Equals("releases", StringComparison.OrdinalIgnoreCase))
                    Assert.False(surface.Value.GetBoolean());
            });
            Assert.False(project.GetProperty("links").TryGetProperty("releases", out _));
            Assert.Equal(JsonValueKind.Null, project.GetProperty("metrics").GetProperty("release").ValueKind);
        }
        finally
        {
            listener.Stop();
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void SplitCsvLine_ParsesQuotedEmptyCells()
    {
        var splitMethod = typeof(WebProjectCatalogTask)
            .GetMethod("SplitCsvLine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(splitMethod);

        var cells = Assert.IsType<string[]>(splitMethod!.Invoke(null, new object?[] { "\"eventviewerx\",\"\",\"PSEventViewer\"" }));

        Assert.Equal(new[] { "eventviewerx", string.Empty, "PSEventViewer" }, cells);
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_AllowsDedicatedExternalSurfaceWhenExternalUrlCanBackfillLinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-surface-warn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "intelligencex",
                      "name": "IntelligenceX",
                      "mode": "dedicated-external",
                      "hubPath": "/projects/intelligencex/",
                      "githubRepo": "EvotecIT/IntelligenceX",
                      "externalUrl": "https://intelligencex.example.com/",
                      "links": {
                        "source": "https://github.com/EvotecIT/IntelligenceX"
                      },
                      "surfaces": {
                        "apiPowerShell": true
                      }
                    }
                  ]
                }
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "summaryPath": "./summary.json",
                      "importManifests": false,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": false,
                      "generateSections": false,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            Assert.Single(result.Steps);
            Assert.True(result.Steps[0].Success);
            Assert.Contains("project-catalog ok", result.Steps[0].Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_AllowsHubFullSurfacesAndUsesLatestPublishedPackageVersionAcrossFeeds()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-hub-full-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "pspublishmodule",
                      "name": "PSPublishModule",
                      "mode": "hub-full",
                      "hubPath": "projects\\pspublishmodule",
                      "githubRepo": "EvotecIT/PSPublishModule",
                      "version": "2.0.0",
                      "status": "active",
                      "listed": false,
                      "surfaces": {
                        "docs": true,
                        "apiDotNet": true,
                        "apiPowerShell": true,
                        "changelog": true,
                        "releases": true
                      },
                      "metrics": {
                        "nuget": {
                          "id": "PSPublishModule",
                          "version": "1.7.0"
                        },
                        "powerShellGallery": {
                          "id": "PSPublishModule",
                          "version": "1.8.0"
                        }
                      }
                    }
                  ]
                }
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "summaryPath": "./summary.json",
                      "importManifests": false,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": true,
                      "generateSections": false,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            Assert.Single(result.Steps);
            Assert.True(result.Steps[0].Success);
            Assert.Contains("project-catalog ok", result.Steps[0].Message, StringComparison.OrdinalIgnoreCase);
            var page = File.ReadAllText(Path.Combine(root, "content", "projects", "pspublishmodule.md"));
            Assert.Contains("meta.project_hub_path: \"/projects/pspublishmodule/\"", page, StringComparison.Ordinal);
            Assert.Contains("meta.project_version: \"1.8.0\"", page, StringComparison.Ordinal);
            Assert.Contains("- Latest known version: 1.8.0", page, StringComparison.Ordinal);
            Assert.DoesNotContain("hosted as part of the main hub", page, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_DerivesCanonicalLinksAndDisplayDates_ForHubProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-derived-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "pswritehtml",
                      "name": "PSWriteHTML",
                      "mode": "hub-full",
                      "githubRepo": "EvotecIT/PSWriteHTML",
                      "description": "PSWriteHTML module",
                      "metrics": {
                        "github": {
                          "repository": "EvotecIT/PSWriteHTML",
                          "url": "https://github.com/EvotecIT/PSWriteHTML",
                          "language": "PowerShell",
                          "stars": 987,
                          "forks": 113,
                          "watchers": 987,
                          "openIssues": 69,
                          "archived": false,
                          "lastPushedAt": "2026-02-14T21:19:34+00:00"
                        },
                        "powerShellGallery": {
                          "id": "PSWriteHTML",
                          "version": "1.40.0",
                          "totalDownloads": 7374604,
                          "galleryUrl": "https://www.powershellgallery.com/packages/PSWriteHTML/1.40.0"
                        },
                        "release": {
                          "latestTag": "v1.40.0",
                          "latestName": "v1.40.0",
                          "latestUrl": "https://github.com/EvotecIT/PSWriteHTML/releases/tag/v1.40.0",
                          "latestPublishedAt": "2025-12-14T19:44:49+00:00",
                          "isPrerelease": false,
                          "isDraft": false
                        }
                      }
                    }
                  ]
                }
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "contentRoot": "./content/projects",
                      "summaryPath": "./summary.json",
                      "importManifests": false,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": true,
                      "generateSections": false,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            Assert.Single(result.Steps);
            Assert.True(result.Steps[0].Success);

            var catalogText = File.ReadAllText(catalogPath);
            Assert.Contains("\"hubPath\": \"/projects/pswritehtml/\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"docs\": \"/projects/pswritehtml/docs/\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"apiPowerShell\": \"/projects/pswritehtml/api/\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"source\": \"https://github.com/EvotecIT/PSWriteHTML\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"powerShellGallery\": \"https://www.powershellgallery.com/packages/PSWriteHTML/1.40.0\"", catalogText, StringComparison.OrdinalIgnoreCase);

            var projectPagePath = Path.Combine(root, "content", "projects", "pswritehtml.md");
            Assert.True(File.Exists(projectPagePath));
            var projectPage = File.ReadAllText(projectPagePath);
            Assert.Contains("meta.project_link_psgallery: \"https://www.powershellgallery.com/packages/PSWriteHTML/1.40.0\"", projectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_github_last_pushed_at_display: \"2026-02-14\"", projectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_release_latest_published_at_display: \"2025-12-14\"", projectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_sitemap_fingerprint:", projectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("sitemap.lastmod: \"2026-02-14T21:19:34.0000000+00:00\"", projectPage, StringComparison.OrdinalIgnoreCase);
            var firstLastModified = ReadFrontMatterValue(projectPage, "sitemap.lastmod:");
            Assert.False(string.IsNullOrWhiteSpace(firstLastModified));

            File.WriteAllText(catalogPath, catalogText
                .Replace("\"stars\": 987", "\"stars\": 988", StringComparison.Ordinal)
                .Replace("\"totalDownloads\": 7374604", "\"totalDownloads\": 7374605", StringComparison.Ordinal));

            var counterOnlyResult = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(counterOnlyResult.Success);
            var counterOnlyProjectPage = File.ReadAllText(projectPagePath);
            Assert.Contains("meta.project_github_stars: 988", counterOnlyProjectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_psgallery_downloads: 7374605", counterOnlyProjectPage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(firstLastModified, ReadFrontMatterValue(counterOnlyProjectPage, "sitemap.lastmod:"));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_NormalizesQuoteOnlyMetadataValues()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-quote-normalize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "pswritehtml",
                      "name": "PSWriteHTML",
                      "githubRepo": "EvotecIT/PSWriteHTML",
                      "mode": "\"",
                      "externalUrl": "\"",
                      "links": {
                        "docs": "\"",
                        "apiPowerShell": "\"",
                        "examples": "\"",
                        "source": "https://github.com/EvotecIT/PSWriteHTML"
                      },
                      "surfaces": {
                        "docs": true,
                        "apiPowerShell": true,
                        "examples": true
                      }
                    }
                  ]
                }
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "contentRoot": "./content/projects",
                      "summaryPath": "./summary.json",
                      "importManifests": false,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": true,
                      "generateSections": true,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            var catalogText = File.ReadAllText(catalogPath);
            Assert.Contains("\"mode\": \"hub-full\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"docs\": \"/projects/pswritehtml/docs/\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"externalUrl\": \"\\\"\"", catalogText, StringComparison.OrdinalIgnoreCase);

            var docsPagePath = Path.Combine(root, "content", "projects", "pswritehtml.docs.md");
            Assert.True(File.Exists(docsPagePath));
            var docsPage = File.ReadAllText(docsPagePath);
            Assert.DoesNotContain("meta.project_mode: \"\\\"\"", docsPage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("meta.project_external_url: \"\\\"\"", docsPage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("meta.project_link_docs: \"\\\"\"", docsPage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_link_docs: \"/projects/pswritehtml/docs/\"", docsPage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_ImportsHybridContentModeExamplesAndArtifacts()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-hybrid-artifacts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": []
                }
                """);

            var sourceManifestPath = Path.Combine(root, "projects-sources", "alpha", "WebsiteArtifacts");
            Directory.CreateDirectory(sourceManifestPath);
            File.WriteAllText(Path.Combine(sourceManifestPath, "project-manifest.json"),
                """
                {
                  "slug": "alpha",
                  "name": "Alpha",
                  "mode": "hub-full",
                  "contentMode": "hybrid",
                  "description": "Alpha project",
                  "surfaces": {
                    "docs": true,
                    "apiPowerShell": true,
                    "examples": true
                  },
                  "links": {
                    "docs": "/docs/alpha/",
                    "apiPowerShell": "/api/alpha/",
                    "examples": "/examples/alpha/",
                    "source": "https://github.com/EvotecIT/Alpha"
                  },
                  "artifacts": {
                    "docs": "https://example.invalid/alpha-docs.zip",
                    "api": "https://example.invalid/alpha-api.zip",
                    "examples": "https://example.invalid/alpha-examples.zip"
                  }
                }
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "sourcesRoot": "./projects-sources",
                      "contentRoot": "./content/projects",
                      "summaryPath": "./summary.json",
                      "importManifests": true,
                      "allowCreateProjects": true,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": true,
                      "generateSections": true,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            Assert.Single(result.Steps);
            Assert.True(result.Steps[0].Success);

            var catalogText = File.ReadAllText(catalogPath);
            Assert.Contains("\"contentMode\": \"hybrid\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"examples\": true", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"examples\": \"/projects/alpha/examples/\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"artifacts\":", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"docs\": \"https://example.invalid/alpha-docs.zip\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"manifestPath\": \"projects-sources/alpha/WebsiteArtifacts/project-manifest.json\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(root.Replace("\\", "/", StringComparison.Ordinal), catalogText, StringComparison.OrdinalIgnoreCase);

            var overviewPath = Path.Combine(root, "content", "projects", "alpha.md");
            var examplesSectionPath = Path.Combine(root, "content", "projects", "alpha.examples.md");
            Assert.True(File.Exists(overviewPath));
            Assert.True(File.Exists(examplesSectionPath));

            var overview = File.ReadAllText(overviewPath);
            Assert.Contains("meta.project_content_mode: \"hybrid\"", overview, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(
                1,
                overview.Split("meta.project_content_mode:", StringSplitOptions.None).Length - 1);
            Assert.Contains("meta.project_surface_examples: true", overview, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("meta.project_artifact_examples: \"https://example.invalid/alpha-examples.zip\"", overview, StringComparison.OrdinalIgnoreCase);

            var examplesSection = File.ReadAllText(examplesSectionPath);
            Assert.Equal(
                1,
                examplesSection.Split("meta.project_content_mode:", StringSplitOptions.None).Length - 1);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_PreservesApiDocsFromManifestAndCuration()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-apidocs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": []
                }
                """);

            var alphaManifestPath = Path.Combine(root, "projects-sources", "alpha", "WebsiteArtifacts");
            Directory.CreateDirectory(alphaManifestPath);
            File.WriteAllText(Path.Combine(alphaManifestPath, "project-manifest.json"),
                """
                {
                  "slug": "alpha",
                  "name": "Alpha",
                  "mode": "hub-full",
                  "description": "Alpha project",
                  "surfaces": {
                    "apiPowerShell": true
                  },
                  "apiDocs": {
                    "quickStartTypes": "Invoke-Alpha",
                    "relatedContentManifest": "./data/projects/alpha-api-guides.json"
                  }
                }
                """);

            var betaManifestPath = Path.Combine(root, "projects-sources", "beta", "WebsiteArtifacts");
            Directory.CreateDirectory(betaManifestPath);
            File.WriteAllText(Path.Combine(betaManifestPath, "project-manifest.json"),
                """
                {
                  "slug": "beta",
                  "name": "Beta",
                  "mode": "hub-full",
                  "description": "Beta project",
                  "surfaces": {
                    "apiPowerShell": true
                  }
                }
                """);

            var gammaManifestPath = Path.Combine(root, "projects-sources", "gamma", "WebsiteArtifacts");
            Directory.CreateDirectory(gammaManifestPath);
            File.WriteAllText(Path.Combine(gammaManifestPath, "project-manifest.json"),
                """
                {
                  "slug": "gamma",
                  "name": "Gamma",
                  "mode": "hub-full",
                  "description": "Gamma project",
                  "aliases": ["/projects/gamma-legacy/"]
                }
                """);

            var curationPath = Path.Combine(root, "data", "projects", "curation.csv");
            File.WriteAllText(curationPath,
                """
                "slug","aliases","packageAliases.nuget","packageAliases.powerShellGallery","apiDocs.quickStartTypes","apiDocs.relatedContentManifest"
                "beta","[""/projects/beta-legacy/?ids=one,two"",""/projects/beta-classic/?mode=a;b#details""]","[""Beta.Core"",""Beta.Extensions""]","[""Beta"",""BetaLegacy""]","Invoke-Beta","./data/projects/beta-api-guides.json"
                "gamma","[malformed","","","",""
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "sourcesRoot": "./projects-sources",
                      "contentRoot": "./content/projects",
                      "summaryPath": "./summary.json",
                      "curation": "./data/projects/curation.csv",
                      "importManifests": true,
                      "allowCreateProjects": true,
                      "applyCuration": true,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": false,
                      "generateSections": false,
                      "validate": false
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            var catalogText = File.ReadAllText(catalogPath);
            Assert.Contains("\"apiDocs\":", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"quickStartTypes\": \"Invoke-Alpha\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"relatedContentManifest\": \"./data/projects/alpha-api-guides.json\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"quickStartTypes\": \"Invoke-Beta\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"relatedContentManifest\": \"./data/projects/beta-api-guides.json\"", catalogText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"/projects/beta-legacy/?ids=one,two\"", catalogText, StringComparison.Ordinal);
            Assert.Contains("\"/projects/beta-classic/?mode=a;b#details\"", catalogText, StringComparison.Ordinal);
            Assert.Contains("\"packageAliases\":", catalogText, StringComparison.Ordinal);
            Assert.Contains("\"Beta.Extensions\"", catalogText, StringComparison.Ordinal);
            Assert.Contains("\"BetaLegacy\"", catalogText, StringComparison.Ordinal);
            Assert.Contains("\"/projects/gamma-legacy/\"", catalogText, StringComparison.Ordinal);
            Assert.DoesNotContain("\"aliases\": []", catalogText, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RunPipeline_ProjectCatalog_RemovesStaleGeneratedSectionPages()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-pipeline-project-catalog-stale-sections-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var catalogPath = Path.Combine(root, "data", "projects", "catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            File.WriteAllText(catalogPath,
                """
                {
                  "projects": [
                    {
                      "slug": "alpha",
                      "name": "Alpha",
                      "mode": "hub-full",
                      "githubRepo": "EvotecIT/Alpha",
                      "surfaces": {
                        "docs": true,
                        "apiPowerShell": true
                      }
                    }
                  ]
                }
                """);

            var contentRoot = Path.Combine(root, "content", "projects");
            Directory.CreateDirectory(contentRoot);
            var staleExamplesPath = Path.Combine(contentRoot, "alpha.examples.md");
            File.WriteAllText(staleExamplesPath,
                """
                ---
                title: "Alpha Examples"
                meta.generated_by: powerforge.project-catalog
                ---

                stale
                """);

            var pipelinePath = Path.Combine(root, "pipeline.json");
            File.WriteAllText(pipelinePath,
                """
                {
                  "steps": [
                    {
                      "task": "project-catalog",
                      "catalog": "./data/projects/catalog.json",
                      "contentRoot": "./content/projects",
                      "summaryPath": "./summary.json",
                      "importManifests": false,
                      "applyCuration": false,
                      "mergeTelemetry": false,
                      "mergeReleaseTelemetry": false,
                      "generatePages": false,
                      "generateSections": true,
                      "validate": true,
                      "failOnWarnings": true
                    }
                  ]
                }
                """);

            var result = WebPipelineRunner.RunPipeline(pipelinePath, logger: null);

            Assert.True(result.Success);
            Assert.Single(result.Steps);
            Assert.True(result.Steps[0].Success);
            Assert.False(File.Exists(staleExamplesPath));
            Assert.True(File.Exists(Path.Combine(contentRoot, "alpha.docs.md")));
            Assert.True(File.Exists(Path.Combine(contentRoot, "alpha.api.md")));
            Assert.Contains("staleSectionsDeleted=1", result.Steps[0].Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch
        {
            // ignore cleanup failures in tests
        }
    }

    private static string? ReadFrontMatterValue(string markdown, string key)
    {
        foreach (var rawLine in markdown.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                continue;

            var value = line[key.Length..].Trim();
            if ((value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal)) ||
                (value.StartsWith("'", StringComparison.Ordinal) && value.EndsWith("'", StringComparison.Ordinal)))
            {
                value = value[1..^1];
            }

            return value;
        }

        return null;
    }
}
