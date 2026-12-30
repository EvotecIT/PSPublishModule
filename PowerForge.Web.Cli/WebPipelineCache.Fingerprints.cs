using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebPipelineCache
{
    private static readonly HashSet<string> FingerprintPathKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "config", "siteRoot", "site-root", "project", "solution", "path",
        "repos", "repositories",
        "repoBaseUrl", "repo-base-url", "repositoryBaseUrl", "repository-base-url", "baseUrl", "base-url", "repoHost", "repo-host",
        "lockPath", "lock-path", "lock", "lockMode", "lock-mode",
        "retry", "retries", "retryCount", "retry-count", "retryDelayMs", "retry-delay-ms", "retryDelay", "retry-delay",
        "contextPath", "context-path", "context", "stdoutPath", "stdout-path", "stdout", "stderrPath", "stderr-path", "stderr",
        "projects", "projectFiles", "project-files",
        "module", "modules", "moduleFiles", "module-files",
        "out", "output", "source", "sourcesFile", "sources-file", "destination", "dest",
        "privateGallery", "private-gallery", "privateGalleryFeed", "private-gallery-feed", "gallery",
        "portalDocs", "portal-docs", "portalDocsIndex", "portal-docs-index", "docs",
        "map", "maps", "input", "inputs", "sources", "mapFiles", "map-files",
        "xml", "xmls", "xmlPaths", "help", "helpPath", "assembly", "assemblies", "assemblyPaths", "entries",
        "siteOut", "site-out", "outRoot", "out-root", "projectsOut", "projects-out",
        "changelog", "changelogPath", "changelog-path", "releasesPath", "releases-path",
        "discoverRoot", "discover-root",
        "apiIndex", "api-index", "apiIndexes", "api-indexes", "apiSitemap", "criticalCss", "hashManifest", "reportPath", "report-path",
        "summaryPath", "sarifPath", "baselinePath", "navCanonicalPath", "navProfiles", "reviewCsv", "reviewCsvPath", "csvReport",
        "summary-path", "sarif-path", "baseline-path", "nav-canonical-path", "nav-profiles", "review-csv", "review-csv-path", "csv-report",
        "targets", "paths", "roots",
        "template", "templatePath", "template-path",
        "templateRoot", "templateIndex", "templateType",
        "templateDocsIndex", "templateDocsType",
        "docsScript", "searchScript",
        "items", "itemsPath", "items-path", "manifest", "manifestPath", "manifest-path", "data",
        "coverageReport", "coverage-report", "coverageReportPath", "coverage-report-path",
        "xrefMap", "xref-map", "xrefMapPath", "xref-map-path",
        "psExamplesPath", "ps-examples-path", "powerShellExamplesPath", "powershell-examples-path",
        "psManifestPath", "ps-manifest-path", "powerShellManifestPath", "powershell-manifest-path",
        "psCommandMetadataPath", "ps-command-metadata-path", "powerShellCommandMetadataPath", "powershell-command-metadata-path",
        "catalog", "catalogPath", "catalog-path",
        "publicationCatalog", "publication-catalog", "agentPublicationCatalog", "agent-publication-catalog",
        "sourcesRoot", "sources-root", "contentRoot", "content-root",
        "apiRoot", "api-root", "examplesRoot", "examples-root",
        "sourceDocsPaths", "source-docs-paths", "sourceApiPaths", "source-api-paths",
        "sourceExamplesPaths", "source-examples-paths",
        "sourceDocsPath", "source-docs-path", "sourceApiPath", "source-api-path",
        "sourceExamplesPath", "source-examples-path",
        "artifactWorkRoot", "artifact-work-root",
        "publishPath", "publish-path", "curationCsv", "curation-csv",
        "statsPath", "stats-path",
        "sources", "sourcePaths", "source-paths", "redirectCsvPaths", "redirect-csv-paths",
        "redirects", "redirectsPath", "redirects-path", "shortlinks", "shortlinksPath", "shortlinks-path",
        "shortlinkSources", "shortlink-sources", "shortlinkOverlays", "shortlink-overlays",
        "csvSources", "csv-sources", "apacheOut", "apache-out",
        "csproj", "csprojFiles", "csproj-files", "psd1", "psd1Files", "psd1-files",
        "markdownOut", "markdown-out", "markdownOutput", "markdown-output",
        "headerHtml", "footerHtml", "quickstart", "extra", "discovery",
        "packageFiles", "package-files",
        "htmlOutput", "htmlTemplate",
        "entriesJson", "entriesFile", "entries-json", "entries-file",
        "jsonOutput", "jsonOut", "json-output", "json-out",
        "cachePath", "profilePath"
    };

    internal static string ComputeStepFingerprint(string baseDir, JsonElement step, string? salt = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(salt))
            parts.Add($"salt:{salt}");
        parts.Add(step.GetRawText());
        var paths = EnumerateFingerprintPaths(baseDir, step)
            .Distinct(WebCliHelpers.FileSystemPathComparer)
            .OrderBy(path => path, WebCliHelpers.FileSystemPathComparer);

        foreach (var path in paths)
        {
            parts.Add(BuildPathStamp(path));
        }

        var payload = string.Join('\n', parts);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static string? ComputeOutputStamp(string[] outputs)
    {
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var path in outputs
                         .Distinct(WebCliHelpers.FileSystemPathComparer)
                         .OrderBy(path => path, WebCliHelpers.FileSystemPathComparer))
            {
                if (File.Exists(path))
                {
                    AppendOutputFileStamp(hash, path);
                    continue;
                }

                if (!Directory.Exists(path))
                {
                    hash.AppendData(Encoding.UTF8.GetBytes($"m|{path}\n"));
                    continue;
                }

                hash.AppendData(Encoding.UTF8.GetBytes($"d|{path}\n"));
                // Integrity must account for every file in a large site.
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                             .OrderBy(file => file, WebCliHelpers.FileSystemPathComparer))
                {
                    AppendOutputFileStamp(hash, file);
                }
            }

            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            // An unreadable output cannot validate a cache hit.
            return null;
        }
    }

    private static void AppendOutputFileStamp(IncrementalHash hash, string path)
    {
        using var stream = File.OpenRead(path);
        var info = new FileInfo(path);
        hash.AppendData(Encoding.UTF8.GetBytes($"f|{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|"));
        hash.AppendData(SHA256.HashData(stream));
    }

    private static IEnumerable<string> EnumerateFingerprintPaths(string baseDir, JsonElement step, string? inheritedType = null)
    {
        if (step.ValueKind != JsonValueKind.Object)
            yield break;

        var effectiveType = GetString(step, "type") ?? inheritedType;

        if (GetString(step, "task") is null || string.Equals(GetString(step, "task"), "apidocs", StringComparison.OrdinalIgnoreCase))
        {
            var assemblies = (GetArrayOfStrings(step, "assemblies") ?? GetArrayOfStrings(step, "assemblyPaths") ?? Array.Empty<string>())
                .Append(GetString(step, "assembly"))
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(path => ResolvePath(baseDir, path))
                .OfType<string>()
                .Where(File.Exists)
                .Distinct(WebCliHelpers.FileSystemPathComparer);
            foreach (var assembly in assemblies)
                foreach (var input in WebApiDocumentationInputs.DiscoverCacheInputs(assembly)) yield return input;

            if (string.Equals(effectiveType, "PowerShell", StringComparison.OrdinalIgnoreCase))
            {
                var helpPath = ResolvePath(baseDir, GetString(step, "help") ?? GetString(step, "helpPath") ?? GetString(step, "help-path"));
                if (!string.IsNullOrWhiteSpace(helpPath))
                {
                    var manifestPath = ResolvePath(baseDir, GetString(step, "psManifestPath") ?? GetString(step, "ps-manifest-path") ??
                        GetString(step, "powerShellManifestPath") ?? GetString(step, "powershell-manifest-path"));
                    var metadataPath = ResolvePath(baseDir, GetString(step, "psCommandMetadataPath") ?? GetString(step, "ps-command-metadata-path") ??
                        GetString(step, "powerShellCommandMetadataPath") ?? GetString(step, "powershell-command-metadata-path"));
                    foreach (var input in WebApiDocsGenerator.DiscoverPowerShellIndexInputs(helpPath, manifestPath, metadataPath))
                        yield return input;
                    var examplesPath = ResolvePath(baseDir, GetString(step, "psExamplesPath") ?? GetString(step, "ps-examples-path") ??
                        GetString(step, "powerShellExamplesPath") ?? GetString(step, "powershell-examples-path"));
                    foreach (var input in WebApiDocsGenerator.DiscoverPowerShellExampleMediaInputs(helpPath, manifestPath, examplesPath))
                        yield return input;
                }
            }
        }

        var isLlmsSite = string.Equals(GetString(step, "task"), "llms", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(
                             GetString(step, "contentKind") ?? GetString(step, "content-kind"),
                             "Site",
                             StringComparison.OrdinalIgnoreCase);

        foreach (var property in step.EnumerateObject())
        {
            if (!FingerprintPathKeys.Contains(property.Name))
                continue;
            // Output locations are already represented by the step JSON and
            // checked for presence. Stamping generated content makes the first
            // cache entry stale immediately after the task runs.
            if (property.Name.Equals("out", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("output", StringComparison.OrdinalIgnoreCase))
                continue;
            if (isLlmsSite &&
                (string.Equals(property.Name, "packageFiles", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(property.Name, "package-files", StringComparison.OrdinalIgnoreCase)))
                continue;

            if (property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                if (string.IsNullOrWhiteSpace(value) || IsExternalUri(value))
                    continue;
                var resolved = ResolvePath(baseDir, value);
                if (!string.IsNullOrWhiteSpace(resolved))
                    yield return Path.GetFullPath(resolved);
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in property.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString();
                    if (string.IsNullOrWhiteSpace(value) || IsExternalUri(value))
                        continue;
                    var resolved = ResolvePath(baseDir, value);
                    if (!string.IsNullOrWhiteSpace(resolved))
                        yield return Path.GetFullPath(resolved);
                    continue;
                }

                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var nestedPath in EnumerateFingerprintPaths(baseDir, item, effectiveType))
                    yield return nestedPath;
            }
        }

        var task = GetString(step, "task") ?? string.Empty;
        if (task.Equals("build", StringComparison.OrdinalIgnoreCase))
        {
            var configPath = ResolvePath(baseDir, GetString(step, "config"));
            if (!string.IsNullOrWhiteSpace(configPath))
            {
                var outputPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                foreach (var input in WebSiteInputDiscovery.Discover(configPath, outputPath))
                    yield return input;
            }
        }
        if (IsLinkReadTask(task))
        {
            foreach (var path in GetLinkFingerprintPaths(step, baseDir))
            {
                yield return path;
            }
        }

        if (string.Equals(GetString(step, "task"), "audit", StringComparison.OrdinalIgnoreCase) &&
            (GetBool(step, "checkAgentContentSecurity") ?? GetBool(step, "check-agent-content-security") ?? false))
        {
            var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
            var agentFiles = GetArrayOfStrings(step, "agentContentFiles") ??
                             GetArrayOfStrings(step, "agent-content-files") ??
                             new[] { "llms.txt", "llms-full.txt", "llms.json" };
            if (!string.IsNullOrWhiteSpace(siteRoot))
            {
                foreach (var agentFile in agentFiles.Where(static path => !string.IsNullOrWhiteSpace(path)))
                    yield return Path.GetFullPath(Path.Combine(siteRoot, agentFile));
            }
        }

        if (!string.Equals(GetString(step, "task"), "llms", StringComparison.OrdinalIgnoreCase))
            yield break;

        var projectFiles = new List<string?>
        {
            GetString(step, "project")
        };
        if (!isLlmsSite)
        {
            projectFiles.AddRange(GetArrayOfStrings(step, "packageFiles") ?? Array.Empty<string>());
            projectFiles.AddRange(GetArrayOfStrings(step, "package-files") ?? Array.Empty<string>());
        }
        foreach (var projectFile in projectFiles.Where(static path => !string.IsNullOrWhiteSpace(path)))
        {
            var resolvedProject = ResolvePath(baseDir, projectFile);
            if (string.IsNullOrWhiteSpace(resolvedProject) || !File.Exists(resolvedProject))
                continue;
            foreach (var input in WebLlmsGenerator.DiscoverMsBuildMetadataInputs(resolvedProject))
                yield return input;
        }
    }

    private static bool IsLinkReadTask(string task)
    {
        return task.Equals("links-validate", StringComparison.OrdinalIgnoreCase) ||
               task.Equals("link-validate", StringComparison.OrdinalIgnoreCase) ||
               task.Equals("links", StringComparison.OrdinalIgnoreCase) ||
               task.Equals("links-export-apache", StringComparison.OrdinalIgnoreCase) ||
               task.Equals("link-export-apache", StringComparison.OrdinalIgnoreCase) ||
               task.Equals("links-export", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] GetLinkFingerprintPaths(JsonElement step, string baseDir)
    {
        try
        {
            var linkOptions = WebPipelineRunner.BuildLinkLoadOptions(step, baseDir);
            return new[] { linkOptions.RedirectsPath, linkOptions.ShortlinksPath }
                .Concat(linkOptions.ShortlinkPaths)
                .Concat(linkOptions.RedirectCsvPaths)
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(static path => Path.GetFullPath(path!))
                .Distinct(WebCliHelpers.FileSystemPathComparer)
                .ToArray();
        }
        catch
        {
            // Fingerprint discovery is best-effort. The task execution path owns
            // configuration errors and reports them as a failed pipeline result.
            return Array.Empty<string>();
        }
    }

    private static string BuildPathStamp(string path)
    {
        // An unreadable dependency must never produce a reusable fingerprint.
        return ComputeOutputStamp(new[] { path }) ?? $"unreadable:{Guid.NewGuid():N}";
    }

    private static bool IsExternalUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;
        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }
}
