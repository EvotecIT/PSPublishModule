using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NuGet.Versioning;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectCatalogTask
{
    private static void GenerateProjectPages(
        IReadOnlyList<ProjectCatalogEntry> projects,
        string contentRoot,
        bool forceOverwriteExisting,
        bool includeUnlistedInIndex,
        out int written,
        out int skipped)
    {
        written = 0;
        skipped = 0;

        if (string.IsNullOrWhiteSpace(contentRoot))
            return;
        Directory.CreateDirectory(contentRoot);

        foreach (var project in projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;

            var outputPath = Path.Combine(contentRoot, slug + ".md");
            if (!HasProjectPage(project))
            {
                // A private product only has a product page; its old project route redirects there through an alias.
                if (File.Exists(outputPath) && CanOverwriteGenerated(outputPath, forceOverwriteExisting: false))
                    File.Delete(outputPath);
                continue;
            }

            if (!CanOverwriteGenerated(outputPath, forceOverwriteExisting))
            {
                skipped++;
                continue;
            }

            var lines = new List<string>
            {
                "---",
                $"title: {YamlQuote(string.IsNullOrWhiteSpace(project.Name) ? slug : project.Name)}",
                $"description: {YamlQuote(string.IsNullOrWhiteSpace(project.Description) ? $"{slug} project page." : project.Description)}",
                $"slug: {YamlQuote(slug)}",
                $"layout: {ResolveProjectPageLayout(project)}"
            };

            if (project.Aliases is { Length: > 0 })
            {
                var aliases = HasSeparateProductPage(project)
                    ? SplitProductAliases(project, slug).ProjectAliases
                    : project.Aliases
                        .Where(static alias => !string.IsNullOrWhiteSpace(alias))
                        .Select(static alias => alias!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                if (aliases.Length > 0)
                {
                    lines.Add("aliases:");
                    foreach (var alias in aliases)
                        lines.Add($"  - {YamlQuote(alias)}");
                }
            }

            var mode = NormalizeProjectMode(project.Mode, "hub-full");
            var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
            var status = NormalizeProjectStatus(project.Status, "active");
            var listed = project.Listed ?? !status.Equals("archived", StringComparison.OrdinalIgnoreCase);
            var hubPath = ResolveProjectHubPath(project, slug);
            lines.Add($"meta.project_mode: {YamlQuote(mode)}");
            if (!string.IsNullOrWhiteSpace(project.Kind) || project.Product is not null)
                lines.Add($"meta.project_kind: {YamlQuote(NormalizeProjectKind(project.Kind, project.Product is null ? "project" : "product"))}");
            lines.Add($"meta.project_content_mode: {YamlQuote(contentMode)}");
            lines.Add($"meta.project_status: {YamlQuote(status)}");
            lines.Add($"meta.project_listed: {listed.ToString().ToLowerInvariant()}");
            lines.Add($"meta.project_hub_path: {YamlQuote(hubPath)}");
            lines.Add($"meta.project_base_slug: {YamlQuote(slug)}");
            lines.Add("meta.project_section: \"overview\"");
            if (HasSeparateProductPage(project))
                lines.Add($"meta.project_product_path: {YamlQuote(project.Product!.Path)}");
            if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                lines.Add($"meta.project_external_url: {YamlQuote(project.ExternalUrl)}");
            if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
                lines.Add($"meta.project_github_repo: {YamlQuote(project.GitHubRepo)}");
            if (!string.IsNullOrWhiteSpace(project.Version))
                lines.Add($"meta.project_version: {YamlQuote(project.Version)}");
            if (!string.IsNullOrWhiteSpace(project.ManifestGeneratedAt))
                lines.Add($"meta.project_manifest_generated_at: {YamlQuote(project.ManifestGeneratedAt)}");
            if (!string.IsNullOrWhiteSpace(project.ManifestCommit))
                lines.Add($"meta.project_manifest_commit: {YamlQuote(project.ManifestCommit)}");
            var projectFingerprint = ComputeProjectSitemapFingerprint(project, "overview");
            lines.Add($"meta.project_sitemap_fingerprint: {YamlQuote(projectFingerprint)}");
            var projectLastModified = ResolveProjectSitemapLastModified(project, outputPath, projectFingerprint);
            if (!string.IsNullOrWhiteSpace(projectLastModified))
                lines.Add($"sitemap.lastmod: {YamlQuote(projectLastModified)}");
            // With a separate product page, the product presentation and its social image belong there.
            AppendProjectFrontMatterExtensions(lines, project, includeProductPresentation: !HasSeparateProductPage(project));
            lines.Add("meta.generated_by: powerforge.project-catalog");
            lines.Add("---");
            lines.Add(string.Empty);
            lines.Add(string.IsNullOrWhiteSpace(project.Description) ? $"{project.Name ?? slug} project page." : project.Description!);
            lines.Add(string.Empty);
            if (!string.IsNullOrWhiteSpace(project.Version))
            {
                lines.Add($"- Latest known version: {project.Version}");
                lines.Add(string.Empty);
            }

            if (status.Equals("archived", StringComparison.OrdinalIgnoreCase))
            {
                lines.Add("This project is archived and kept for historical reference.");
                lines.Add(string.Empty);
            }
            else if (status.Equals("deprecated", StringComparison.OrdinalIgnoreCase))
            {
                lines.Add("This project is deprecated. Prefer newer replacements where available.");
                lines.Add(string.Empty);
            }
            else if (status.Equals("experimental", StringComparison.OrdinalIgnoreCase))
            {
                lines.Add("This project is experimental and may change frequently.");
                lines.Add(string.Empty);
            }

            if (contentMode.Equals("external", StringComparison.OrdinalIgnoreCase))
            {
                var external = GetAbsoluteHttpUrlOrFallback(
                    project.ExternalUrl,
                    TryGetProjectDictionaryValue(project.Links, "website"));
                var docsLink = GetProjectDocsLink(project);
                var apiLink = GetProjectApiLink(project);
                var examplesLink = GetProjectExamplesLink(project);
                var changelogLink = GetAbsoluteHttpUrlOrFallback(TryGetProjectDictionaryValue(project.Links, "changelog"));

                if (!string.IsNullOrWhiteSpace(external))
                {
                    lines.Add($"This project has a dedicated website: [{external}]({external})");
                    lines.Add(string.Empty);
                }
                else
                {
                    lines.Add("This project is marked as dedicated-external but no `externalUrl` is configured.");
                    lines.Add(string.Empty);
                }
                if (!string.IsNullOrWhiteSpace(docsLink))
                    lines.Add($"- Docs: [{docsLink}]({docsLink})");
                if (!string.IsNullOrWhiteSpace(apiLink))
                    lines.Add($"- API: [{apiLink}]({apiLink})");
                if (!string.IsNullOrWhiteSpace(examplesLink))
                    lines.Add($"- Examples: [{examplesLink}]({examplesLink})");
                if (!string.IsNullOrWhiteSpace(changelogLink))
                    lines.Add($"- Changelog: [{changelogLink}]({changelogLink})");
                if (!string.IsNullOrWhiteSpace(external))
                    lines.Add($"- Website: [{external}]({external})");
                lines.Add(string.Empty);
            }
            else
            {
                var docsLink = GetProjectDocsLink(project);
                var apiLink = GetProjectApiLink(project);
                var examplesLink = GetProjectExamplesLink(project);

                if (!string.IsNullOrWhiteSpace(docsLink))
                    lines.Add($"- Docs: {docsLink}");
                if (!string.IsNullOrWhiteSpace(apiLink))
                    lines.Add($"- API: {apiLink}");
                if (!string.IsNullOrWhiteSpace(examplesLink))
                    lines.Add($"- Examples: {examplesLink}");
                if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    lines.Add($"- External website: [{project.ExternalUrl}]({project.ExternalUrl})");
                lines.Add(string.Empty);
            }

            if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
            {
                var repoUrl = $"https://github.com/{project.GitHubRepo}";
                lines.Add($"- Source: [{project.GitHubRepo}]({repoUrl})");
            }

            while (lines.Count > 0 && string.IsNullOrEmpty(lines[^1]))
                lines.RemoveAt(lines.Count - 1);

            WriteMarkdown(outputPath, lines);
            written++;
        }

        var indexPath = Path.Combine(contentRoot, "_index.md");
        if (CanOverwriteGenerated(indexPath, forceOverwriteExisting))
        {
            var indexLines = new List<string>
            {
                "---",
                "title: \"Project Catalog\"",
                "description: \"All projects in the Evotec ecosystem.\"",
                "slug: \"index\"",
                "layout: project-catalog",
                "meta.generated_by: powerforge.project-catalog",
                "---",
                string.Empty,
                "Canonical project routes are `/projects/<slug>/`.",
                string.Empty,
                "| Project | Mode | Status | Primary Link | Source |",
                "| --- | --- | --- | --- | --- |"
            };

            var indexProjects = projects
                .Where(project =>
                {
                    if (includeUnlistedInIndex)
                        return true;
                    var status = NormalizeProjectStatus(project.Status, "active");
                    var listed = project.Listed ?? !status.Equals("archived", StringComparison.OrdinalIgnoreCase);
                    return listed;
                })
                .OrderBy(project => project.Name ?? project.Slug ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var project in indexProjects)
            {
                var slug = NormalizeSlug(project.Slug);
                if (string.IsNullOrWhiteSpace(slug))
                    continue;
                var name = string.IsNullOrWhiteSpace(project.Name) ? slug : project.Name!;
                var mode = NormalizeProjectMode(project.Mode, "hub-full");
                var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
                var status = NormalizeProjectStatus(project.Status, "active");
                var hubPath = ResolveProjectHubPath(project, slug);
                var primaryLink = $"[{hubPath}]({hubPath})";
                var source = string.IsNullOrWhiteSpace(project.GitHubRepo)
                    ? "-"
                    : $"[{project.GitHubRepo}](https://github.com/{project.GitHubRepo})";
                indexLines.Add($"| {name} | {mode} | {status} | {primaryLink} | {source} |");
            }

            WriteMarkdown(indexPath, indexLines);
            written++;
        }
        else
        {
            skipped++;
        }
    }

    private static string? ResolveCurrentProjectVersion(ProjectCatalogEntry project)
    {
        var candidates = new[]
        {
            NormalizeOptionalString(project.Metrics?.NuGet?.Version),
            NormalizeOptionalString(project.Metrics?.PowerShellGallery?.Version)
        };

        string? latestText = null;
        NuGetVersion? latestVersion = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null || !NuGetVersion.TryParse(candidate, out var parsed))
                continue;

            if (latestVersion is null || parsed.CompareTo(latestVersion) > 0)
            {
                latestText = candidate;
                latestVersion = parsed;
            }
        }

        return latestText ?? NormalizeOptionalString(project.Version);
    }

    private static void GenerateProjectSectionPages(
        IReadOnlyList<ProjectCatalogEntry> projects,
        string contentRoot,
        bool forceOverwriteExisting,
        out int written,
        out int skipped,
        out int deleted)
    {
        written = 0;
        skipped = 0;
        deleted = 0;
        if (string.IsNullOrWhiteSpace(contentRoot))
            return;
        Directory.CreateDirectory(contentRoot);
        var expectedSectionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;

            var mode = NormalizeProjectMode(project.Mode, "hub-full");
            var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
            var status = NormalizeProjectStatus(project.Status, "active");
            var listed = project.Listed ?? !status.Equals("archived", StringComparison.OrdinalIgnoreCase);
            var name = string.IsNullOrWhiteSpace(project.Name) ? slug : project.Name!;
            var description = string.IsNullOrWhiteSpace(project.Description) ? $"{name} project page." : project.Description!;
            var hubPath = ResolveProjectHubPath(project, slug);
            var sections = new List<string>();
            if (!HasProjectPage(project))
                continue;
            if (HasProjectDocsSection(project))
                sections.Add("docs");
            if (HasProjectApiSection(project))
                sections.Add("api");
            if (HasProjectExamplesSection(project))
                sections.Add("examples");

            foreach (var section in sections)
            {
                var outputPath = Path.Combine(contentRoot, $"{slug}.{section}.md");
                expectedSectionPaths.Add(Path.GetFullPath(outputPath));
                if (!CanOverwriteGenerated(outputPath, forceOverwriteExisting))
                {
                    skipped++;
                    continue;
                }

                var sectionTitle = section switch
                {
                    "docs" => $"{name} Docs",
                    "api" => $"{name} API",
                    "examples" => $"{name} Examples",
                    _ => $"{name} {section}"
                };
                var sectionDescription = section switch
                {
                    "docs" => $"Documentation routes and references for {name}.",
                    "api" => $"API routes and references for {name}.",
                    "examples" => $"Examples and usage guides for {name}.",
                    _ => $"{name} project section."
                };

                var lines = new List<string>
                {
                    "---",
                    $"title: {YamlQuote(sectionTitle)}",
                    $"description: {YamlQuote(sectionDescription)}",
                    $"slug: {YamlQuote($"{slug}/{section}")}",
                    "layout: project",
                    $"meta.project_mode: {YamlQuote(mode)}",
                    $"meta.project_content_mode: {YamlQuote(contentMode)}",
                    $"meta.project_status: {YamlQuote(status)}",
                    $"meta.project_listed: {listed.ToString().ToLowerInvariant()}",
                    $"meta.project_hub_path: {YamlQuote(hubPath)}",
                    $"meta.project_base_slug: {YamlQuote(slug)}",
                    $"meta.project_section: {YamlQuote(section)}",
                    "meta.generated_by: powerforge.project-catalog"
                };
                if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
                    lines.Add($"meta.project_github_repo: {YamlQuote(project.GitHubRepo)}");
                if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                    lines.Add($"meta.project_external_url: {YamlQuote(project.ExternalUrl)}");
                var projectFingerprint = ComputeProjectSitemapFingerprint(project, section);
                lines.Add($"meta.project_sitemap_fingerprint: {YamlQuote(projectFingerprint)}");
                var projectLastModified = ResolveProjectSitemapLastModified(project, outputPath, projectFingerprint);
                if (!string.IsNullOrWhiteSpace(projectLastModified))
                    lines.Add($"sitemap.lastmod: {YamlQuote(projectLastModified)}");
                AppendProjectFrontMatterExtensions(lines, project, includeProductPresentation: false);
                var externalCanonical = contentMode.Equals("external", StringComparison.OrdinalIgnoreCase)
                    ? GetProjectExternalSectionCanonicalLink(project, section)
                    : null;
                if (!string.IsNullOrWhiteSpace(externalCanonical))
                {
                    lines.Add($"canonical: {YamlQuote(externalCanonical)}");
                    lines.Add("robots: \"noindex,follow\"");
                }
                lines.Add("---");
                lines.Add(string.Empty);
                lines.Add(description);
                lines.Add(string.Empty);

                if (section.Equals("docs", StringComparison.OrdinalIgnoreCase))
                {
                    var docsLink = GetProjectDocsLink(project);
                    var apiLink = GetProjectApiLink(project);
                    var examplesLink = GetProjectExamplesLink(project);

                    if (!string.IsNullOrWhiteSpace(docsLink))
                        lines.Add($"Documentation is available at [{docsLink}]({docsLink}).");
                    else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                        lines.Add("This project is hosted externally. Documentation is published on the project website.");
                    else
                        lines.Add("Documentation for this project is being prepared.");
                    lines.Add(string.Empty);
                    lines.Add($"- Overview: [{hubPath}]({hubPath})");
                    if (!string.IsNullOrWhiteSpace(apiLink))
                        lines.Add($"- API: [{apiLink}]({apiLink})");
                    if (!string.IsNullOrWhiteSpace(examplesLink))
                        lines.Add($"- Examples: [{examplesLink}]({examplesLink})");
                }
                else if (section.Equals("api", StringComparison.OrdinalIgnoreCase))
                {
                    var docsLink = GetProjectDocsLink(project);
                    var examplesLink = GetProjectExamplesLink(project);

                    var hasApi = false;
                    var psApi = TryGetProjectDictionaryValue(project.Links, "apiPowerShell");
                    if (!string.IsNullOrWhiteSpace(psApi))
                    {
                        lines.Add($"- PowerShell API: [{psApi}]({psApi})");
                        hasApi = true;
                    }
                    var dotnetApi = TryGetProjectDictionaryValue(project.Links, "apiDotNet");
                    if (!string.IsNullOrWhiteSpace(dotnetApi))
                    {
                        lines.Add($"- .NET API: [{dotnetApi}]({dotnetApi})");
                        hasApi = true;
                    }
                    if (!hasApi)
                    {
                        if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                            lines.Add("API references are provided on the dedicated external website.");
                        else
                            lines.Add("API references for this project are being prepared.");
                    }
                    lines.Add(string.Empty);
                    lines.Add($"- Overview: [{hubPath}]({hubPath})");
                    if (!string.IsNullOrWhiteSpace(docsLink))
                        lines.Add($"- Docs: [{docsLink}]({docsLink})");
                    if (!string.IsNullOrWhiteSpace(examplesLink))
                        lines.Add($"- Examples: [{examplesLink}]({examplesLink})");
                }
                else
                {
                    var docsLink = GetProjectDocsLink(project);
                    var apiLink = GetProjectApiLink(project);
                    var examplesLink = GetProjectExamplesLink(project);

                    if (!string.IsNullOrWhiteSpace(examplesLink))
                        lines.Add($"Examples are available at [{examplesLink}]({examplesLink}).");
                    else if (!string.IsNullOrWhiteSpace(project.ExternalUrl))
                        lines.Add("Examples are provided on the dedicated external website.");
                    else
                        lines.Add("Examples for this project are being prepared.");
                    lines.Add(string.Empty);
                    lines.Add($"- Overview: [{hubPath}]({hubPath})");
                    if (!string.IsNullOrWhiteSpace(docsLink))
                        lines.Add($"- Docs: [{docsLink}]({docsLink})");
                    if (!string.IsNullOrWhiteSpace(apiLink))
                        lines.Add($"- API: [{apiLink}]({apiLink})");
                }

                if (!string.IsNullOrWhiteSpace(project.GitHubRepo))
                {
                    lines.Add(string.Empty);
                    lines.Add($"- Source: [{project.GitHubRepo}](https://github.com/{project.GitHubRepo})");
                }

                WriteMarkdown(outputPath, lines);
                written++;
            }
        }

        deleted = CleanupStaleProjectSectionPages(contentRoot, expectedSectionPaths, forceOverwriteExisting);
    }

    private static int CleanupStaleProjectSectionPages(string contentRoot, HashSet<string> expectedSectionPaths, bool forceOverwriteExisting)
    {
        if (string.IsNullOrWhiteSpace(contentRoot) || !Directory.Exists(contentRoot))
            return 0;

        var deleted = 0;
        foreach (var filePath in Directory.EnumerateFiles(contentRoot, "*.md", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(filePath);
            if (!(fileName.EndsWith(".docs.md", StringComparison.OrdinalIgnoreCase) ||
                  fileName.EndsWith(".api.md", StringComparison.OrdinalIgnoreCase) ||
                  fileName.EndsWith(".examples.md", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var normalizedPath = Path.GetFullPath(filePath);
            if (expectedSectionPaths.Contains(normalizedPath))
                continue;
            if (!CanOverwriteGenerated(filePath, forceOverwriteExisting))
                continue;

            try
            {
                File.Delete(filePath);
                deleted++;
            }
            catch
            {
                // Keep generation resilient when stale cleanup cannot remove a file.
            }
        }

        return deleted;
    }

    private static int WriteProjectExternalRedirectCsv(IReadOnlyList<ProjectCatalogEntry> projects, string redirectCsvPath)
    {
        if (string.IsNullOrWhiteSpace(redirectCsvPath))
            return 0;

        var rows = new List<string>
        {
            "legacy_url,target_url,status,source_type,source_id,notes"
        };

        foreach (var project in projects)
        {
            var slug = NormalizeSlug(project.Slug);
            if (string.IsNullOrWhiteSpace(slug))
                continue;

            var mode = NormalizeProjectMode(project.Mode, "hub-full");
            var contentMode = NormalizeProjectContentMode(project.ContentMode, mode);
            if (!contentMode.Equals("external", StringComparison.OrdinalIgnoreCase))
                continue;

            AppendProjectExternalRedirectRow(rows, slug, "docs", GetAbsoluteHttpUrlOrFallback(GetProjectDocsLink(project)));
            AppendProjectExternalRedirectRow(rows, slug, "api", GetAbsoluteHttpUrlOrFallback(
                TryGetProjectDictionaryValue(project.Links, "apiPowerShell"),
                TryGetProjectDictionaryValue(project.Links, "apiDotNet")));
            AppendProjectExternalRedirectRow(rows, slug, "examples", GetAbsoluteHttpUrlOrFallback(GetProjectExamplesLink(project)));
            AppendProjectExternalRedirectRow(rows, slug, "changelog", GetAbsoluteHttpUrlOrFallback(TryGetProjectDictionaryValue(project.Links, "changelog")));
        }

        var directory = Path.GetDirectoryName(redirectCsvPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(redirectCsvPath, string.Join("\r\n", rows) + "\r\n");
        return Math.Max(0, rows.Count - 1);
    }

    private static void AppendProjectExternalRedirectRow(List<string> rows, string slug, string section, string? targetUrl)
    {
        if (rows is null || string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(section) || string.IsNullOrWhiteSpace(targetUrl))
            return;

        static string CsvEscape(string value)
        {
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        var legacyUrl = $"/projects/{slug}/{section}/";
        var notes = $"generated external project route for {slug}/{section}";
        rows.Add(string.Join(",",
            CsvEscape(legacyUrl),
            CsvEscape(targetUrl),
            "301",
            "project-catalog",
            CsvEscape(slug),
            CsvEscape(notes)));
    }
}
