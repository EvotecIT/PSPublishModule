using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectDocsSyncTask
{
    private static void UpdateProjectSurfaceAvailabilityMetadata(
        IReadOnlyList<ProjectDocsCatalogItem> projects,
        string projectsContentRoot,
        string docsRoot,
        string apiRoot,
        string examplesRoot,
        IReadOnlyDictionary<string, string> examplesArtifactSources)
    {
        if (projects is null || projects.Count == 0)
            return;
        if (string.IsNullOrWhiteSpace(projectsContentRoot) || !Directory.Exists(projectsContentRoot))
            return;

        foreach (var project in projects)
        {
            if (string.IsNullOrWhiteSpace(project.Slug))
                continue;

            var slug = project.Slug.Trim().ToLowerInvariant();
            var docsAvailable = HasProjectMarkdownSurfaceContent(docsRoot, slug);
            var apiAvailable = HasProjectArtifactSurfaceContent(apiRoot, slug);
            var examplesAvailable = HasProjectMarkdownSurfaceContent(examplesRoot, slug);

            examplesArtifactSources.TryGetValue(slug, out var examplesArtifactSource);

            UpdateProjectLocalSurfaceFlags(Path.Combine(projectsContentRoot, slug + ".md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
            UpdateProjectLocalSurfaceFlags(Path.Combine(projectsContentRoot, slug + ".docs.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
            UpdateProjectLocalSurfaceFlags(Path.Combine(projectsContentRoot, slug + ".api.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
            UpdateProjectLocalSurfaceFlags(Path.Combine(projectsContentRoot, slug + ".examples.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);

            var nestedSectionsRoot = Path.Combine(projectsContentRoot, slug);
            UpdateProjectLocalSurfaceFlags(Path.Combine(nestedSectionsRoot, "docs.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
            UpdateProjectLocalSurfaceFlags(Path.Combine(nestedSectionsRoot, "api.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
            UpdateProjectLocalSurfaceFlags(Path.Combine(nestedSectionsRoot, "examples.md"), docsAvailable, apiAvailable, examplesAvailable, examplesArtifactSource);
        }
    }

    private static bool HasProjectMarkdownSurfaceContent(string root, string slug)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(slug))
            return false;
        if (!Directory.Exists(root))
            return false;

        var projectRoot = Path.Combine(root, slug);
        if (!Directory.Exists(projectRoot))
            return false;

        return Directory.EnumerateFiles(projectRoot, "*.md", SearchOption.AllDirectories).Any();
    }

    private static bool HasProjectArtifactSurfaceContent(string root, string slug)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(slug))
            return false;
        if (!Directory.Exists(root))
            return false;

        var projectRoot = Path.Combine(root, slug);
        if (!Directory.Exists(projectRoot))
            return false;

        return Directory.EnumerateFiles(projectRoot, "*", SearchOption.AllDirectories)
            .Any(static path => !string.IsNullOrWhiteSpace(Path.GetFileName(path)));
    }

    private static void StampProjectDocsMetadata(string targetDocsRoot, string slug, string projectName, string? projectHubPath)
    {
        if (string.IsNullOrWhiteSpace(targetDocsRoot) || !Directory.Exists(targetDocsRoot) || string.IsNullOrWhiteSpace(slug))
            return;

        var normalizedSlug = slug.Trim().ToLowerInvariant();
        var hubPath = NormalizeProjectDocsHubPath(projectHubPath, normalizedSlug);
        var docsPath = hubPath + "docs/";

        foreach (var markdownPath in Directory.EnumerateFiles(targetDocsRoot, "*", SearchOption.AllDirectories).Where(static path => IsMarkdownExtension(Path.GetExtension(path))))
        {
            var content = File.ReadAllText(markdownPath);
            var changed = false;
            var hasFrontMatter = TryGetFrontMatterLines(content, out var allLines);
            if (!hasFrontMatter)
            {
                var normalizedContent = content.TrimStart('\uFEFF');
                allLines = new List<string>
                {
                    "---",
                    $"title: {WebProjectCatalogTask.YamlQuote(GetMarkdownHeadingTitle(normalizedContent) ?? HumanizeExampleTitle(Path.GetFileNameWithoutExtension(markdownPath)))}",
                    "layout: docs",
                    "---",
                    string.Empty
                };
                allLines.AddRange(normalizedContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'));
                changed = true;
            }

            var closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            if (closingIndex <= 0)
                continue;

            if (!TryGetFrontMatterValue(allLines, closingIndex, "layout", out var layoutValue) || string.IsNullOrWhiteSpace(layoutValue))
            {
                changed |= UpsertFrontMatterString(allLines, closingIndex, "layout", "docs");
                closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            }

            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.generated_by", "powerforge.project-docs-sync");
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_base_slug", normalizedSlug);
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_name", projectName);
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_section", "docs");
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_hub_path", hubPath);
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_link_docs", docsPath);

            if (!changed)
                continue;

            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            File.WriteAllText(markdownPath, string.Join(newline, allLines), Encoding.UTF8);
        }
    }

    private static string? GetMarkdownHeadingTitle(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("# ", StringComparison.Ordinal))
                continue;

            var title = trimmed.TrimStart('#').Trim();
            if (!string.IsNullOrWhiteSpace(title))
                return title;
        }

        return null;
    }

    private static string GetProjectDisplayName(string? sourceRepoUrl, string slug)
    {
        if (!string.IsNullOrWhiteSpace(sourceRepoUrl) &&
            Uri.TryCreate(sourceRepoUrl.Trim(), UriKind.Absolute, out var uri))
        {
            var repoSegment = uri.Segments.LastOrDefault();
            if (!string.IsNullOrWhiteSpace(repoSegment))
            {
                var repoName = repoSegment.Trim('/').Trim();
                if (repoName.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                    repoName = repoName[..^4];

                if (!string.IsNullOrWhiteSpace(repoName))
                    return repoName;
            }
        }

        var normalizedSlug = string.IsNullOrWhiteSpace(slug) ? "Project" : slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(normalizedSlug);
    }

    private static bool HasYamlFrontMatter(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var normalized = content.TrimStart('\uFEFF');
        return normalized.StartsWith("---", StringComparison.Ordinal);
    }

    private static bool IsMarkdownExtension(string? extension)
    {
        return string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase);
    }

    private static void UpdateProjectLocalSurfaceFlags(
        string markdownPath,
        bool docsAvailable,
        bool apiAvailable,
        bool examplesAvailable,
        string? examplesArtifactSource = null)
    {
        if (string.IsNullOrWhiteSpace(markdownPath) || !File.Exists(markdownPath))
            return;

        var content = File.ReadAllText(markdownPath);
        if (!TryGetFrontMatterLines(content, out var allLines))
            return;

        var closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
        if (closingIndex <= 0)
            return;

        var changed = false;
        changed |= UpsertFrontMatterBoolean(allLines, closingIndex, "meta.project_local_docs_available", docsAvailable);
        closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
        changed |= UpsertFrontMatterBoolean(allLines, closingIndex, "meta.project_local_api_available", apiAvailable);
        closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
        changed |= UpsertFrontMatterBoolean(allLines, closingIndex, "meta.project_local_examples_available", examplesAvailable);
        closingIndex = FindFrontMatterClosingMarkerIndex(allLines);

        var hasExamplesLink =
            TryGetFrontMatterValue(allLines, closingIndex, "meta.project_link_examples", out var projectExamplesLink) &&
            !string.IsNullOrWhiteSpace(projectExamplesLink);
        var isExamplesSection =
            TryGetFrontMatterValue(allLines, closingIndex, "meta.project_section", out var projectSection) &&
            string.Equals(projectSection, "examples", StringComparison.OrdinalIgnoreCase);

        if (examplesAvailable && (hasExamplesLink || isExamplesSection))
        {
            changed |= UpsertFrontMatterBoolean(allLines, closingIndex, "meta.project_surface_examples", true);
            closingIndex = FindFrontMatterClosingMarkerIndex(allLines);

            if (!hasExamplesLink &&
                TryGetFrontMatterValue(allLines, closingIndex, "meta.project_hub_path", out var projectHubPath) &&
                !string.IsNullOrWhiteSpace(projectHubPath))
            {
                var normalizedHubPath = projectHubPath.Trim();
                if (!normalizedHubPath.EndsWith("/", StringComparison.Ordinal))
                    normalizedHubPath += "/";

                changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_link_examples", normalizedHubPath + "examples/");
                closingIndex = FindFrontMatterClosingMarkerIndex(allLines);
            }

            if (!string.IsNullOrWhiteSpace(examplesArtifactSource))
                changed |= UpsertFrontMatterString(allLines, closingIndex, "meta.project_artifact_examples", examplesArtifactSource);
        }

        if (!changed)
            return;

        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        File.WriteAllText(markdownPath, string.Join(newline, allLines), Encoding.UTF8);
    }

    private static string? TryGetMatchedSourceCandidate(
        string sourcesRoot,
        string slug,
        string resolvedSourcePath,
        IReadOnlyList<string> sourceCandidates)
    {
        if (string.IsNullOrWhiteSpace(sourcesRoot) ||
            string.IsNullOrWhiteSpace(slug) ||
            string.IsNullOrWhiteSpace(resolvedSourcePath) ||
            sourceCandidates is null ||
            sourceCandidates.Count == 0)
        {
            return null;
        }

        var resolvedFullPath = Path.GetFullPath(resolvedSourcePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var candidate in sourceCandidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            var candidatePath = Path.GetFullPath(Path.Combine(sourcesRoot, slug, candidate))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(candidatePath, resolvedFullPath, StringComparison.OrdinalIgnoreCase))
                return candidate.Replace('\\', '/');
        }

        return null;
    }

    private static bool UpsertFrontMatterBoolean(List<string> allLines, int closingMarkerIndex, string key, bool value)
    {
        if (allLines is null || allLines.Count == 0 || closingMarkerIndex <= 0)
            return false;

        var expected = $"{key}: {(value ? "true" : "false")}";
        for (var i = 1; i < closingMarkerIndex; i++)
        {
            var currentLine = allLines[i];
            if (!currentLine.TrimStart().StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(currentLine.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                return false;

            allLines[i] = expected;
            return true;
        }

        allLines.Insert(closingMarkerIndex, expected);
        return true;
    }

    private static bool UpsertFrontMatterString(List<string> allLines, int closingMarkerIndex, string key, string value)
    {
        if (allLines is null || allLines.Count == 0 || closingMarkerIndex <= 0 || string.IsNullOrWhiteSpace(value))
            return false;

        var expected = $"{key}: \"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        for (var i = 1; i < closingMarkerIndex; i++)
        {
            var currentLine = allLines[i];
            if (!currentLine.TrimStart().StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(currentLine.Trim(), expected, StringComparison.Ordinal))
                return false;

            // Match keys case-insensitively but rewrite the canonical generated casing.
            allLines[i] = expected;
            return true;
        }

        allLines.Insert(closingMarkerIndex, expected);
        return true;
    }

    private static bool TryGetFrontMatterValue(IReadOnlyList<string> allLines, int closingMarkerIndex, string key, out string? value)
    {
        value = null;
        if (allLines is null || allLines.Count == 0 || closingMarkerIndex <= 0)
            return false;

        for (var i = 1; i < closingMarkerIndex; i++)
        {
            var currentLine = allLines[i];
            if (!currentLine.TrimStart().StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
                continue;

            var separatorIndex = currentLine.IndexOf(':');
            if (separatorIndex < 0 || separatorIndex + 1 >= currentLine.Length)
                return false;

            value = currentLine[(separatorIndex + 1)..].Trim().Trim('"');
            return true;
        }

        return false;
    }

    private static int FindFrontMatterClosingMarkerIndex(IReadOnlyList<string> lines)
    {
        if (lines is null || lines.Count < 3)
            return -1;

        if (!string.Equals(lines[0].Trim(), "---", StringComparison.Ordinal))
            return -1;

        for (var i = 1; i < lines.Count; i++)
        {
            if (lines[i].Trim() == "---")
                return i;
        }

        return -1;
    }

    private static bool TryGetFrontMatterLines(string content, out List<string> allLines)
    {
        allLines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (allLines.Count < 3)
            return false;
        if (!string.Equals(allLines[0].Trim(), "---", StringComparison.Ordinal))
            return false;

        return FindFrontMatterClosingMarkerIndex(allLines) > 0;
    }

    private static string EscapeYamlString(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
