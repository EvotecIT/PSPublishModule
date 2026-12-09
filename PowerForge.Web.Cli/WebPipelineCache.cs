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
    private const long MaxStateFileSizeBytes = 10 * 1024 * 1024;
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

    private static bool IsCacheableTask(string task)
    {
        if (string.IsNullOrWhiteSpace(task))
            return false;

        // Tasks with external side-effects should not be cached.
        if (task.Equals("cloudflare", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("engine-lock", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("enginelock", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("github-artifacts-prune", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("github-artifacts", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("private-gallery-index", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("private-gallery", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("indexnow", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("exec", StringComparison.OrdinalIgnoreCase))
            return false;
        // Explicit source paths live in a separate configuration; always observe their current bytes.
        if (task.Equals("docs-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        // MSBuild owns transitive source/resource freshness and output validation.
        // A pipeline fingerprint of project paths cannot replace that graph.
        if (task.Equals("dotnet-build", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("dotnet-publish", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("visual-story", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("visualstory", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("hook", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("html-transform", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("data-transform", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("git-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("sources-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-media-sync", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-sync-media", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("sync-wordpress-media", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-import-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-snapshot-import", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("import-wordpress-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-export-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("wordpress-snapshot-export", StringComparison.OrdinalIgnoreCase))
            return false;
        if (task.Equals("export-wordpress-snapshot", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    internal static bool IsCacheableStep(string task, JsonElement step)
    {
        if (!IsCacheableTask(task))
            return false;
        if (task.Equals("build", StringComparison.OrdinalIgnoreCase) &&
            (GetBool(step, "syncSources") ?? GetBool(step, "sync-sources") ?? false))
            return false;
        // Publication eligibility changes with the clock even when every input byte is unchanged.
        if (task.Equals("sitemap", StringComparison.OrdinalIgnoreCase) && WebPipelineRunner.IsSitemapNewsEnabled(step))
            return false;
        if (task.Equals("apidocs", StringComparison.OrdinalIgnoreCase) &&
            step.GetRawText().Contains("{revision}", StringComparison.OrdinalIgnoreCase))
            return false;

        if (task.Equals("release-hub", StringComparison.OrdinalIgnoreCase))
        {
            // Only explicit file input is deterministic. Auto and GitHub can fetch
            // newer releases without any local file changing.
            return string.Equals(GetString(step, "source"), "file", StringComparison.OrdinalIgnoreCase);
        }

        // A configured audit can check live owned domains even with unchanged local inputs.
        if ((task.Equals("audit", StringComparison.OrdinalIgnoreCase) || task.Equals("doctor", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(GetString(step, "config")))
            return false;

        if (task.Equals("audit", StringComparison.OrdinalIgnoreCase) &&
            (GetBool(step, "checkAgentContentSecurity") ?? GetBool(step, "check-agent-content-security") ?? false))
        {
            // Owner catalogs have freshness windows and registry/DNS evidence is live.
            // A cache hit must never bypass those security checks.
            return false;
        }

        if (task.Equals("agent-ready", StringComparison.OrdinalIgnoreCase) ||
            task.Equals("agentready", StringComparison.OrdinalIgnoreCase))
        {
            var operation = (GetString(step, "operation") ?? "prepare").Trim();
            return operation.Equals("prepare", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    internal static WebPipelineRunner.WebPipelineCacheState LoadPipelineCache(string cachePath, WebConsoleLogger? logger)
    {
        try
        {
            if (!File.Exists(cachePath))
                return new WebPipelineRunner.WebPipelineCacheState();

            var fileInfo = new FileInfo(cachePath);
            if (fileInfo.Length > MaxStateFileSizeBytes)
            {
                logger?.Warn($"Pipeline cache file too large ({fileInfo.Length} bytes), ignoring cache.");
                return new WebPipelineRunner.WebPipelineCacheState();
            }

            using var stream = File.OpenRead(cachePath);
            var state = JsonSerializer.Deserialize<WebPipelineRunner.WebPipelineCacheState>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return state ?? new WebPipelineRunner.WebPipelineCacheState();
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline cache load failed: {ex.Message}");
            return new WebPipelineRunner.WebPipelineCacheState();
        }
    }

    internal static void SavePipelineCache(string cachePath, WebPipelineRunner.WebPipelineCacheState state, WebConsoleLogger? logger)
    {
        try
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(state, PowerForgeJson.Report);
            WritePipelineTextAtomically(cachePath, json);
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline cache save failed: {ex.Message}");
        }
    }

    internal static void WritePipelineProfile(string profilePath, WebPipelineResult result, WebConsoleLogger? logger)
    {
        try
        {
            var directory = Path.GetDirectoryName(profilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(result, WebCliJson.Context.WebPipelineResult);
            WritePipelineTextAtomically(profilePath, json);
        }
        catch (Exception ex)
        {
            logger?.Warn($"Pipeline profile write failed: {ex.Message}");
        }
    }

    internal static void WritePipelineTextAtomically(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("Pipeline output path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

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

    internal static string[] GetExpectedStepOutputs(string task, JsonElement step, string baseDir, string lastBuildOutPath)
    {
        switch (task)
        {
            case "build":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "nav-export":
            {
                var configuredOut = GetString(step, "out") ?? GetString(step, "output");
                try
                {
                    if (!string.IsNullOrWhiteSpace(configuredOut))
                        return ResolveOutputCandidates(baseDir, configuredOut);
                    var config = ResolvePath(baseDir, GetString(step, "config"));
                    if (string.IsNullOrWhiteSpace(config))
                        return Array.Empty<string>();
                    var (spec, specPath) = WebSiteSpecLoader.LoadWithPath(config, WebCliJson.Options);
                    var plan = WebSitePlanner.Plan(spec, specPath, WebCliJson.Options);
                    return new[] { WebCliHelpers.GetDefaultNavExportOutputPath(spec, plan.RootPath) };
                }
                catch
                {
                    // Invalid configuration is reported by task execution.
                    return Array.Empty<string>();
                }
            }
            case "apidocs":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output")));

                var inputs = GetArrayOfObjects(step, "inputs") ?? GetArrayOfObjects(step, "entries");
                if (inputs is { Length: > 0 })
                {
                    foreach (var input in inputs)
                        outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(input, "out") ?? GetString(input, "output")));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-apidocs":
            case "project-apidoc":
            case "project-api-docs":
            {
                var outputs = new List<string>();
                var siteRoot = ResolvePath(baseDir,
                    GetString(step, "siteRoot") ??
                    GetString(step, "site-root") ??
                    GetString(step, "siteOut") ??
                    GetString(step, "site-out"));
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "outRoot") ??
                    GetString(step, "out-root") ??
                    GetString(step, "projectsOut") ??
                    GetString(step, "projects-out"));
                if (!string.IsNullOrWhiteSpace(outRoot))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, outRoot));
                }
                else if (!string.IsNullOrWhiteSpace(siteRoot))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, Path.Combine(siteRoot, "projects")));
                }

                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/project-apidocs-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "dotnet-publish":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "overlay":
                return ResolveOutputCandidates(baseDir, GetString(step, "destination") ?? GetString(step, "dest"));
            case "route-fallbacks":
            case "routefallbacks":
            case "templated-routes":
                return GetExpectedRouteFallbackOutputs(baseDir, step);
            case "html-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "data-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "model-transform":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest")));
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "git-sync":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "destination") ?? GetString(step, "dest") ?? GetString(step, "path")));

                var repos = GetArrayOfObjects(step, "repos") ?? GetArrayOfObjects(step, "repositories");
                if (repos is { Length: > 0 })
                {
                    foreach (var repo in repos)
                        outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(repo, "destination") ?? GetString(repo, "dest") ?? GetString(repo, "path")));
                }

                var manifestPath = WebPipelineRunner.ResolveGitSyncManifestPath(step, baseDir);
                if (!string.IsNullOrWhiteSpace(manifestPath))
                    outputs.Add(manifestPath);
                var lockMode = WebPipelineRunner.NormalizeGitLockMode(GetString(step, "lockMode") ?? GetString(step, "lock-mode"));
                var lockPath = WebPipelineRunner.ResolveGitSyncLockPath(step, baseDir, lockMode);
                if (!string.IsNullOrWhiteSpace(lockPath))
                    outputs.Add(lockPath);

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "hosting":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot))
                    return Array.Empty<string>();

                var outputs = new List<string> { Path.GetFullPath(siteRoot) };
                string[] targets;
                try
                {
                    targets = WebPipelineRunner.ResolveHostingTargets(step);
                }
                catch
                {
                    targets = WebPipelineRunner.HostingTargetsAll;
                }

                foreach (var target in targets)
                {
                    var file = WebPipelineRunner.ResolveHostingFileName(target);
                    if (string.IsNullOrWhiteSpace(file))
                        continue;
                    outputs.Add(Path.GetFullPath(Path.Combine(siteRoot, file)));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "changelog":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "release-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "version-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "compat-matrix":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "markdownOut") ??
                    GetString(step, "markdown-out") ??
                    GetString(step, "markdownOutput") ??
                    GetString(step, "markdown-output")));
                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "xref-merge":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "package-hub":
                return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
            case "portal-docs-index":
            case "portal-docs":
            case "company-portal-docs":
            {
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputDirectory") ??
                    GetString(step, "output-directory") ??
                    "./data/portal");
                return string.IsNullOrWhiteSpace(outRoot)
                    ? Array.Empty<string>()
                    : new[]
                    {
                        Path.Combine(outRoot, "docs.json"),
                        Path.Combine(outRoot, "search.json")
                    };
            }
            case "portal-module-pages":
            case "private-gallery-pages":
            case "company-portal-module-pages":
            {
                var outRoot = ResolvePath(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputDirectory") ??
                    GetString(step, "output-directory") ??
                    "./content/generated/modules");
                return string.IsNullOrWhiteSpace(outRoot)
                    ? Array.Empty<string>()
                    : new[] { outRoot };
            }
            case "llms":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot))
                    return Array.Empty<string>();
                return new[]
                {
                    Path.Combine(siteRoot, "llms.txt"),
                    Path.Combine(siteRoot, "llms.json"),
                    Path.Combine(siteRoot, "llms-full.txt")
                };
            }
            case "sitemap":
            {
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (string.IsNullOrWhiteSpace(siteRoot)) siteRoot = lastBuildOutPath;
                var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                if (string.IsNullOrWhiteSpace(outPath) && !string.IsNullOrWhiteSpace(siteRoot))
                    outPath = Path.Combine(siteRoot, "sitemap.xml");
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir, outPath));
                var xmlOutputs = new List<string>(outputs);

                var htmlEnabled = GetBool(step, "html") ?? false;
                var htmlOutput = ResolvePath(baseDir,
                    GetString(step, "htmlOutput") ??
                    GetString(step, "htmlOut") ??
                    GetString(step, "html-out"));
                if (htmlEnabled || !string.IsNullOrWhiteSpace(htmlOutput))
                {
                    if (string.IsNullOrWhiteSpace(htmlOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        htmlOutput = Path.Combine(siteRoot, "sitemap", "index.html");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, htmlOutput));
                }

                var jsonEnabled = GetBool(step, "json") ?? htmlEnabled;
                var jsonOutput = ResolvePath(baseDir,
                    GetString(step, "jsonOutput") ??
                    GetString(step, "jsonOut") ??
                    GetString(step, "json-output") ??
                    GetString(step, "json-out"));
                if (jsonEnabled || !string.IsNullOrWhiteSpace(jsonOutput))
                {
                    if (string.IsNullOrWhiteSpace(jsonOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        jsonOutput = Path.Combine(siteRoot, "sitemap", "index.json");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, jsonOutput));
                }

                var newsOutput = ResolvePath(baseDir,
                    GetString(step, "newsOutput") ??
                    GetString(step, "newsOut") ??
                    GetString(step, "news-output") ??
                    GetString(step, "news-out"));
                var newsEnabled = WebPipelineRunner.IsSitemapNewsEnabled(step);
                if (newsEnabled)
                {
                    if (string.IsNullOrWhiteSpace(newsOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        newsOutput = Path.Combine(siteRoot, "sitemap-news.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, newsOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, newsOutput));
                }

                var imageOutput = ResolvePath(baseDir,
                    GetString(step, "imageOutput") ??
                    GetString(step, "imageOut") ??
                    GetString(step, "image-output") ??
                    GetString(step, "image-out"));
                var imageEnabled = !string.IsNullOrWhiteSpace(imageOutput) ||
                                   (GetArrayOfStrings(step, "imagePaths")?.Length ?? 0) > 0 ||
                                   (GetArrayOfStrings(step, "image-paths")?.Length ?? 0) > 0;
                if (imageEnabled)
                {
                    if (string.IsNullOrWhiteSpace(imageOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        imageOutput = Path.Combine(siteRoot, "sitemap-images.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, imageOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, imageOutput));
                }

                var videoOutput = ResolvePath(baseDir,
                    GetString(step, "videoOutput") ??
                    GetString(step, "videoOut") ??
                    GetString(step, "video-output") ??
                    GetString(step, "video-out"));
                var videoEnabled = !string.IsNullOrWhiteSpace(videoOutput) ||
                                   (GetArrayOfStrings(step, "videoPaths")?.Length ?? 0) > 0 ||
                                   (GetArrayOfStrings(step, "video-paths")?.Length ?? 0) > 0;
                if (videoEnabled)
                {
                    if (string.IsNullOrWhiteSpace(videoOutput) && !string.IsNullOrWhiteSpace(siteRoot))
                        videoOutput = Path.Combine(siteRoot, "sitemap-videos.xml");
                    outputs.AddRange(ResolveOutputCandidates(baseDir, videoOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, videoOutput));
                }

                var indexOutput = ResolvePath(baseDir,
                    GetString(step, "sitemapIndex") ??
                    GetString(step, "sitemap-index") ??
                    GetString(step, "indexOut") ??
                    GetString(step, "index-out"));
                if (!string.IsNullOrWhiteSpace(indexOutput))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, indexOutput));
                    xmlOutputs.AddRange(ResolveOutputCandidates(baseDir, indexOutput));
                }
                var baseUrl = GetString(step, "baseUrl") ?? GetString(step, "base-url");
                try
                {
                    var config = ResolvePath(baseDir, GetString(step, "config"));
                    if (string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(config) && File.Exists(config))
                        baseUrl = WebPipelineRunner.ResolveSitemapBaseUrl(WebSiteSpecLoader.LoadWithPath(config).Spec,
                            GetString(step, "language") ?? GetString(step, "lang"));
                    foreach (var xml in xmlOutputs.Where(File.Exists))
                        outputs.AddRange(WebLocalSitemapReader.Read(xml, baseUrl, siteRoot, allowMissing: true).InputPaths);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or System.Xml.XmlException or JsonException)
                {
                    // Changed/corrupt endpoints invalidate the stored output stamp; execution reports input errors.
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "agent-ready":
            case "agentready":
                return GetExpectedAgentReadyPrepareOutputs(step, baseDir, lastBuildOutPath);
            case "optimize":
            {
                var outputs = new List<string>();
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                var hashManifest = GetString(step, "hashManifest") ?? GetString(step, "hash-manifest");
                var cacheHeaders = GetBool(step, "cacheHeaders") ?? GetBool(step, "headers") ?? false;
                var cacheHeadersOut = GetString(step, "cacheHeadersOut") ?? GetString(step, "headersOut") ?? GetString(step, "headers-out");

                if (!string.IsNullOrWhiteSpace(siteRoot))
                {
                    if (!string.IsNullOrWhiteSpace(reportPath))
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, reportPath));
                    if (!string.IsNullOrWhiteSpace(hashManifest))
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, hashManifest));
                    if (cacheHeaders)
                    {
                        var headersPath = string.IsNullOrWhiteSpace(cacheHeadersOut) ? "_headers" : cacheHeadersOut;
                        outputs.AddRange(ResolveOutputCandidates(siteRoot, headersPath));
                    }
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "audit":
            {
                var outputs = new List<string>();
                var summaryEnabled = GetBool(step, "summary") ?? false;
                var summaryPath = GetString(step, "summaryPath");
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                if (summaryEnabled || !string.IsNullOrWhiteSpace(summaryPath))
                {
                    if (string.IsNullOrWhiteSpace(summaryPath))
                        summaryPath = "audit-summary.json";
                    if (!string.IsNullOrWhiteSpace(siteRoot) && !Path.IsPathRooted(summaryPath))
                        summaryPath = Path.Combine(siteRoot, summaryPath);
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));
                }

                var sarifEnabled = GetBool(step, "sarif") ?? false;
                var sarifPath = GetString(step, "sarifPath") ?? GetString(step, "sarif-path");
                if (sarifEnabled || !string.IsNullOrWhiteSpace(sarifPath))
                {
                    if (string.IsNullOrWhiteSpace(sarifPath))
                        sarifPath = "audit.sarif.json";
                    if (!string.IsNullOrWhiteSpace(siteRoot) && !Path.IsPathRooted(sarifPath))
                        sarifPath = Path.Combine(siteRoot, sarifPath);
                    outputs.AddRange(ResolveOutputCandidates(baseDir, sarifPath));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "seo-doctor":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                var baselineGenerate = GetBool(step, "baselineGenerate") ?? false;
                var baselineUpdate = GetBool(step, "baselineUpdate") ?? false;
                if (baselineGenerate || baselineUpdate)
                {
                    var baselinePath = GetString(step, "baselinePath") ?? GetString(step, "baseline");
                    if (string.IsNullOrWhiteSpace(baselinePath))
                        baselinePath = ".powerforge/seo-baseline.json";
                    outputs.AddRange(ResolveOutputCandidates(baseDir, baselinePath));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "indexnow":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "engine-lock":
            case "enginelock":
            {
                var outputs = new List<string>();
                var operation = (GetString(step, "operation") ??
                                 GetString(step, "action") ??
                                 GetString(step, "lockMode") ??
                                 GetString(step, "lock-mode") ??
                                 "verify").Trim();

                if (operation.Equals("update", StringComparison.OrdinalIgnoreCase))
                {
                    var lockPath = GetString(step, "path") ??
                                   GetString(step, "lockPath") ??
                                   GetString(step, "lock-path") ??
                                   GetString(step, "lock") ??
                                   Path.Combine(".powerforge", "engine-lock.json");
                    if (!string.IsNullOrWhiteSpace(lockPath))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, lockPath));
                }

                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "github-artifacts-prune":
            case "github-artifacts":
            {
                var outputs = new List<string>();
                var reportPath = GetString(step, "reportPath") ?? GetString(step, "report-path");
                if (!string.IsNullOrWhiteSpace(reportPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, reportPath));

                var summaryPath = GetString(step, "summaryPath") ?? GetString(step, "summary-path");
                if (!string.IsNullOrWhiteSpace(summaryPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "doctor":
            {
                var outputs = new List<string>();
                var configPath = ResolvePath(baseDir, GetString(step, "config"));
                var outPath = ResolvePath(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
                var runBuild = GetBool(step, "build");
                var noBuild = GetBool(step, "noBuild") ?? false;
                var executeBuild = runBuild ?? !noBuild;
                if (string.IsNullOrWhiteSpace(outPath) && !string.IsNullOrWhiteSpace(configPath))
                    outPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "_site");
                var effectiveSiteRoot = string.IsNullOrWhiteSpace(siteRoot) ? outPath : siteRoot;

                if (executeBuild && !string.IsNullOrWhiteSpace(outPath))
                    outputs.AddRange(ResolveOutputCandidates(baseDir, outPath));

                var runAudit = GetBool(step, "audit");
                var noAudit = GetBool(step, "noAudit") ?? false;
                var executeAudit = runAudit ?? !noAudit;
                if (executeAudit && !string.IsNullOrWhiteSpace(effectiveSiteRoot))
                {
                    var summaryEnabled = GetBool(step, "summary") ?? false;
                    var summaryPath = GetString(step, "summaryPath");
                    if (summaryEnabled || !string.IsNullOrWhiteSpace(summaryPath))
                    {
                        if (string.IsNullOrWhiteSpace(summaryPath))
                            summaryPath = "audit-summary.json";
                        if (!Path.IsPathRooted(summaryPath))
                            summaryPath = Path.Combine(effectiveSiteRoot, summaryPath);
                        outputs.AddRange(ResolveOutputCandidates(baseDir, summaryPath));
                    }

                    var sarifEnabled = GetBool(step, "sarif") ?? false;
                    var sarifPath = GetString(step, "sarifPath") ?? GetString(step, "sarif-path");
                    if (sarifEnabled || !string.IsNullOrWhiteSpace(sarifPath))
                    {
                        if (string.IsNullOrWhiteSpace(sarifPath))
                            sarifPath = "audit.sarif.json";
                        if (!Path.IsPathRooted(sarifPath))
                            sarifPath = Path.Combine(effectiveSiteRoot, sarifPath);
                        outputs.AddRange(ResolveOutputCandidates(baseDir, sarifPath));
                    }
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "ecosystem-stats":
            case "ecosystemstats":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    "./data/ecosystem/stats.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "publishPath") ??
                    GetString(step, "publish-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));
                if ((GetBool(step, "baselineGenerate") ?? GetBool(step, "baseline-generate") ?? false) ||
                    (GetBool(step, "baselineUpdate") ?? GetBool(step, "baseline-update") ?? false))
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "baselinePath") ??
                        GetString(step, "baseline-path") ??
                        GetString(step, "baseline") ??
                        ".powerforge/link-baseline.json"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "search-index-export":
            case "search-index":
            case "search-export":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    "./_site/search-index.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/generate-search-index-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-docs-sync":
            case "sync-project-docs":
            case "project-docs":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "contentRoot") ??
                    GetString(step, "content-root") ??
                    "./content/docs"));
                var syncApi = GetBool(step, "syncApi") ?? GetBool(step, "sync-api") ?? false;
                if (syncApi)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "apiRoot") ??
                        GetString(step, "api-root") ??
                        "./data/apidocs"));
                }
                var syncExamples = GetBool(step, "syncExamples") ?? GetBool(step, "sync-examples") ?? true;
                if (syncExamples)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "examplesRoot") ??
                        GetString(step, "examples-root") ??
                        "./content/examples"));
                }
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/sync-project-docs-last-run.json"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "project-catalog":
            case "projectcatalog":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "catalog") ??
                    GetString(step, "catalogPath") ??
                    GetString(step, "catalog-path") ??
                    "./data/projects/catalog.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "publishPath") ??
                    GetString(step, "publish-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                var generatePages = GetBool(step, "generatePages") ?? GetBool(step, "generate-pages") ?? true;
                var generateSections = GetBool(step, "generateSections") ?? GetBool(step, "generate-sections") ?? true;
                if (generatePages || generateSections)
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir,
                        GetString(step, "contentRoot") ??
                        GetString(step, "content-root") ??
                        "./content/projects"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "apache-redirects":
            case "apache-redirect":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest") ??
                    "./deploy/apache/wordpress-redirects.conf"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-validate":
            case "link-validate":
            case "links":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-export-apache":
            case "link-export-apache":
            case "links-export":
            {
                var configuredApacheOut = GetConfiguredLinkOutputPath(step, baseDir, static links => links.ApacheOut);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "apacheOut") ??
                    GetString(step, "apache-out") ??
                    configuredApacheOut ??
                    "./deploy/apache/link-service-redirects.conf"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "duplicateReportPath") ??
                    GetString(step, "duplicate-report-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "shortlinkMapOut") ??
                    GetString(step, "shortlink-map-out") ??
                    GetString(step, "shortlinkMapOutputPath") ??
                    GetString(step, "shortlink-map-output-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-import-wordpress":
            case "link-import-wordpress":
            case "links-import-pretty-links":
            case "links-import":
            {
                var configuredShortlinks = GetConfiguredLinkOutputPath(step, baseDir, static links => links.Shortlinks);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "shortlinks") ??
                    GetString(step, "shortlinksPath") ??
                    GetString(step, "shortlinks-path") ??
                    configuredShortlinks));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-report-404":
            case "link-report-404":
            case "links-report":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "reportPath") ??
                    GetString(step, "report-path") ??
                    "./Build/link-reports/404-suggestions.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-promote-404":
            case "link-promote-404":
            case "links-promote":
            {
                var configuredRedirects = GetConfiguredLinkOutputPath(step, baseDir, static links => links.Redirects);
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "redirects") ??
                    GetString(step, "redirectsPath") ??
                    GetString(step, "redirects-path") ??
                    configuredRedirects));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "links-ignore-404":
            case "link-ignore-404":
            case "links-ignore":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "ignored404") ??
                    GetString(step, "ignored-404") ??
                    GetString(step, "ignored404Path") ??
                    GetString(step, "ignored-404-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "reviewCsv") ??
                    GetString(step, "review-csv") ??
                    GetString(step, "reviewCsvPath") ??
                    GetString(step, "review-csv-path") ??
                    GetString(step, "csvReport") ??
                    GetString(step, "csv-report")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-normalize":
            case "wordpress-normalize-content":
            case "normalize-wordpress-content":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/normalize-wordpress-last-run.json"));

                var targets = GetArrayOfStrings(step, "targets") ??
                              GetArrayOfStrings(step, "paths");
                if (targets is { Length: > 0 })
                {
                    foreach (var target in targets.Where(static value => !string.IsNullOrWhiteSpace(value)))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, target));
                }
                else
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));
                }

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-media-sync":
            case "wordpress-sync-media":
            case "sync-wordpress-media":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/sync-wordpress-media-last-run.json"));

                var targets = GetArrayOfStrings(step, "targets") ??
                              GetArrayOfStrings(step, "paths");
                if (targets is { Length: > 0 })
                {
                    foreach (var target in targets.Where(static value => !string.IsNullOrWhiteSpace(value)))
                        outputs.AddRange(ResolveOutputCandidates(baseDir, target));
                }
                else
                {
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                    outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));
                }

                outputs.AddRange(ResolveOutputCandidates(baseDir, "./static/wp-content/uploads"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-import-snapshot":
            case "wordpress-snapshot-import":
            case "import-wordpress-snapshot":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path") ??
                    "./Build/import-wordpress-last-run.json"));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "redirectCsvPath") ??
                    GetString(step, "redirect-csv-path") ??
                    "./data/redirects/legacy-wordpress-generated.csv"));
                outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/blog"));
                outputs.AddRange(ResolveOutputCandidates(baseDir, "./content/pages"));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            case "wordpress-export-snapshot":
            case "wordpress-snapshot-export":
            case "export-wordpress-snapshot":
            {
                var outputs = new List<string>();
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "out") ??
                    GetString(step, "output") ??
                    GetString(step, "outputPath") ??
                    GetString(step, "output-path") ??
                    GetString(step, "destination") ??
                    GetString(step, "dest") ??
                    GetString(step, "path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "manifestPath") ??
                    GetString(step, "manifest-path")));
                outputs.AddRange(ResolveOutputCandidates(baseDir,
                    GetString(step, "summaryPath") ??
                    GetString(step, "summary-path")));

                return outputs
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            default:
                try
                {
                    // Preserve output integrity for new file-producing tasks that
                    // declare an explicit conventional output path.
                    return ResolveOutputCandidates(baseDir, GetString(step, "out") ?? GetString(step, "output"));
                }
                catch
                {
                    // Execution owns the error for an invalid output path.
                    return Array.Empty<string>();
                }
        }
    }

    private static string? GetConfiguredLinkOutputPath(
        JsonElement step,
        string baseDir,
        Func<LinkServiceSpec, string?> selectPath)
    {
        try
        {
            var loaded = WebPipelineRunner.LoadLinksSpec(step, baseDir);
            if (loaded.Spec is null)
                return null;
            return ResolvePath(loaded.BaseDir ?? baseDir, selectPath(loaded.Spec));
        }
        catch
        {
            // Expected-output discovery must not bypass the task's normal
            // failure result for a missing or malformed links configuration.
            return null;
        }
    }

    private static string[] GetExpectedAgentReadyPrepareOutputs(JsonElement step, string baseDir, string lastBuildOutPath)
    {
        var operation = (GetString(step, "operation") ?? "prepare").Trim();
        if (!operation.Equals("prepare", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();

        var siteRoot = ResolvePath(baseDir,
            GetString(step, "siteRoot") ??
            GetString(step, "site-root") ??
            GetString(step, "out") ??
            GetString(step, "output"));
        if (string.IsNullOrWhiteSpace(siteRoot) && !string.IsNullOrWhiteSpace(lastBuildOutPath))
            siteRoot = lastBuildOutPath;
        if (string.IsNullOrWhiteSpace(siteRoot))
            return Array.Empty<string>();

        var spec = ResolveAgentReadinessSpecForCache(step, baseDir);
        if (!spec.Enabled)
            return Array.Empty<string>();

        var outputs = new List<string>();
        if (spec.Robots)
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, "robots.txt"));

        if (spec.ApiCatalog?.Enabled == true && AgentReadyApiCatalogWillWrite(siteRoot, spec.ApiCatalog))
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.ApiCatalog.OutputPath) ? ".well-known/api-catalog" : spec.ApiCatalog.OutputPath!));

        if (spec.AgentSkills?.Enabled == true)
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.AgentSkills.IndexPath) ? ".well-known/agent-skills/index.json" : spec.AgentSkills.IndexPath!));

        if (spec.AgentsJson?.Enabled == true)
        {
            var agentsPaths = new[]
            {
                string.IsNullOrWhiteSpace(spec.AgentsJson.OutputPath) ? "agents.json" : spec.AgentsJson.OutputPath!,
                string.IsNullOrWhiteSpace(spec.AgentsJson.WellKnownOutputPath) ? ".well-known/agents.json" : spec.AgentsJson.WellKnownOutputPath!
            };

            foreach (var path in agentsPaths.Where(static value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase))
                outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, path));
        }

        if (spec.A2AAgentCard?.Enabled == true)
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.A2AAgentCard.OutputPath) ? ".well-known/agent-card.json" : spec.A2AAgentCard.OutputPath!));

        if (spec.McpServerCard?.Enabled == true && !string.IsNullOrWhiteSpace(spec.McpServerCard.Endpoint))
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.McpServerCard.OutputPath) ? ".well-known/mcp/server-card.json" : spec.McpServerCard.OutputPath!));

        if (spec.WebMcp && spec.WebMcpTools?.Any(static tool =>
                string.Equals(tool.Kind?.Trim(), "site-search", StringComparison.OrdinalIgnoreCase)) == true)
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, WebSiteBuilder.WebMcpSiteSearchAssetRoute));

        if (spec.MarkdownArtifacts?.Enabled == true)
        {
            var extension = string.IsNullOrWhiteSpace(spec.MarkdownArtifacts.Extension) ? ".md" : spec.MarkdownArtifacts.Extension!.Trim();
            if (!extension.StartsWith(".", StringComparison.Ordinal))
                extension = "." + extension;

            outputs.AddRange(Directory.Exists(siteRoot)
                ? Directory.EnumerateFiles(siteRoot, "*.html", SearchOption.AllDirectories)
                    .Where(path => !Path.GetFileName(path).EndsWith(".head.html", StringComparison.OrdinalIgnoreCase))
                    .Where(path => !Path.GetFileName(path).EndsWith(".scripts.html", StringComparison.OrdinalIgnoreCase))
                    .Where(path =>
                    {
                        var relative = Path.GetRelativePath(siteRoot, path).Replace('\\', '/');
                        return !relative.StartsWith("api-fragments/", StringComparison.OrdinalIgnoreCase) &&
                               !relative.Contains("/api-fragments/", StringComparison.OrdinalIgnoreCase);
                    })
                    .Select(path => Path.ChangeExtension(path, extension))
                : new[] { ResolveAgentReadySiteOutputPath(siteRoot, "index" + extension) });
        }

        if (ShouldExpectAgentReadyHeaders(siteRoot, spec))
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.HeadersPath) ? "_headers" : spec.HeadersPath!));

        if (spec.Apache?.Enabled == true)
            outputs.Add(ResolveAgentReadySiteOutputPath(siteRoot, string.IsNullOrWhiteSpace(spec.Apache.OutputPath) ? ".htaccess" : spec.Apache.OutputPath!));

        return outputs
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static AgentReadinessSpec ResolveAgentReadinessSpecForCache(JsonElement step, string baseDir)
    {
        var configPath = ResolvePath(baseDir, GetString(step, "config"));
        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            var loaded = WebSiteSpecLoader.LoadWithPath(configPath, WebCliJson.Options);
            return NormalizeAgentReadinessSpecForCache(loaded.Spec.AgentReadiness);
        }

        return NormalizeAgentReadinessSpecForCache(null);
    }

    private static AgentReadinessSpec NormalizeAgentReadinessSpecForCache(AgentReadinessSpec? spec)
    {
        if (spec is null)
        {
            return new AgentReadinessSpec
            {
                Enabled = true,
                SecurityHeaders = new AgentSecurityHeadersSpec(),
                ContentSignals = new AgentContentSignalsSpec(),
                ApiCatalog = new AgentApiCatalogSpec(),
                AgentSkills = new AgentSkillsDiscoverySpec(),
                AgentsJson = new AgentDiscoveryDocumentSpec()
            };
        }

        var resolved = new AgentReadinessSpec
        {
            Enabled = spec.Enabled,
            HeadersPath = spec.HeadersPath,
            LinkHeaders = spec.LinkHeaders,
            SecurityHeaders = spec.SecurityHeaders,
            Robots = spec.Robots,
            ContentSignals = spec.ContentSignals,
            BotRules = spec.BotRules,
            ApiCatalog = spec.ApiCatalog,
            AgentSkills = spec.AgentSkills,
            AgentsJson = spec.AgentsJson,
            A2AAgentCard = spec.A2AAgentCard,
            McpServerCard = spec.McpServerCard,
            OpenApi = spec.OpenApi,
            WebMcp = spec.WebMcp,
            WebMcpTools = spec.WebMcpTools,
            MarkdownArtifacts = spec.MarkdownArtifacts,
            MarkdownNegotiation = spec.MarkdownNegotiation,
            Apache = spec.Apache
        };

        if (resolved.Enabled)
        {
            resolved.SecurityHeaders ??= new AgentSecurityHeadersSpec();
            resolved.ContentSignals ??= new AgentContentSignalsSpec();
            resolved.ApiCatalog ??= new AgentApiCatalogSpec();
            resolved.AgentSkills ??= new AgentSkillsDiscoverySpec();
            resolved.AgentsJson ??= new AgentDiscoveryDocumentSpec();
        }

        return resolved;
    }

    private static bool AgentReadyApiCatalogWillWrite(string siteRoot, AgentApiCatalogSpec spec)
    {
        if (spec.Entries?.Any(static entry => !string.IsNullOrWhiteSpace(entry.Anchor)) == true)
            return true;

        return File.Exists(Path.Combine(siteRoot, "api", "index.json"));
    }

    private static bool ShouldExpectAgentReadyHeaders(string siteRoot, AgentReadinessSpec spec)
        => spec.SecurityHeaders?.Enabled == true ||
           (spec.LinkHeaders && File.Exists(Path.Combine(siteRoot, "llms.txt"))) ||
           (spec.LinkHeaders && AgentReadyOpenApiRouteExists(siteRoot, spec.OpenApi)) ||
           spec.ApiCatalog?.Enabled == true ||
           spec.AgentSkills?.Enabled == true ||
           spec.AgentsJson?.Enabled == true ||
           spec.A2AAgentCard?.Enabled == true ||
           spec.McpServerCard?.Enabled == true ||
           spec.MarkdownArtifacts?.Enabled == true;

    private static bool AgentReadyOpenApiRouteExists(string siteRoot, AgentOpenApiSpec? spec)
    {
        if (spec?.Enabled != true)
            return false;

        if (!string.IsNullOrWhiteSpace(spec.Path) &&
            !Uri.TryCreate(spec.Path, UriKind.Absolute, out _))
        {
            return File.Exists(ResolveAgentReadySiteOutputPath(siteRoot, spec.Path!));
        }

        foreach (var candidate in new[] { "/openapi.json", "/api/openapi.json", "/swagger.json", "/api/swagger.json", "/.well-known/openapi.json" })
        {
            if (File.Exists(ResolveAgentReadySiteOutputPath(siteRoot, candidate)))
                return true;
        }

        return false;
    }

    private static string ResolveAgentReadySiteOutputPath(string siteRoot, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path is required.", nameof(path));

        var root = Path.GetFullPath(siteRoot.Trim().Trim('"'));
        var normalized = path.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var resolved = Path.GetFullPath(Path.Combine(root, normalized));
        if (!PathContainment.IsWithin(root, resolved, comparison: WebPipelineRunner.FileSystemPathComparison))
        {
            throw new ArgumentException($"Path '{path}' resolves outside the site root.", nameof(path));
        }

        return resolved;
    }

    private static string[] GetExpectedRouteFallbackOutputs(string baseDir, JsonElement step)
    {
        var outputs = new List<string>();
        var siteRoot = ResolvePath(baseDir, GetString(step, "siteRoot") ?? GetString(step, "site-root"));
        if (!string.IsNullOrWhiteSpace(siteRoot))
            outputs.AddRange(ResolveOutputCandidates(baseDir, siteRoot));
        outputs.AddRange(ResolveOutputCandidates(baseDir, GetString(step, "reportPath") ?? GetString(step, "report-path")));

        if (string.IsNullOrWhiteSpace(siteRoot))
            return outputs
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var normalizedSiteRoot = PathNormalization.GetFullDirectoryPrefix(siteRoot);
        var rootOutput = GetString(step, "rootOutput") ??
                         GetString(step, "root-output") ??
                         GetString(step, "indexOutput") ??
                         GetString(step, "index-output");
        if (!string.IsNullOrWhiteSpace(rootOutput))
        {
            var rootRelativePath = WebPipelineRunner.NormalizeRouteFallbackRelativePath(rootOutput);
            outputs.Add(GetRouteFallbackOutputFullPath(siteRoot, normalizedSiteRoot, rootRelativePath));
        }

        var destinationTemplate = GetString(step, "destinationTemplate") ??
                                  GetString(step, "destination-template") ??
                                  GetString(step, "pathTemplate") ??
                                  GetString(step, "path-template");
        var itemsPath = ResolvePath(baseDir,
            GetString(step, "items") ??
            GetString(step, "itemsPath") ??
            GetString(step, "items-path") ??
            GetString(step, "manifest") ??
            GetString(step, "data"));
        var itemsProperty = GetString(step, "itemsProperty") ??
                            GetString(step, "items-property") ??
                            GetString(step, "itemsKey") ??
                            GetString(step, "items-key");

        if (!string.IsNullOrWhiteSpace(destinationTemplate) &&
            !string.IsNullOrWhiteSpace(itemsPath) &&
            File.Exists(itemsPath))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(itemsPath));
                var items = WebPipelineRunner.ResolveRouteFallbackItems(document.RootElement, itemsProperty);
                foreach (var item in items)
                {
                    var values = WebPipelineRunner.BuildRouteFallbackValueMap(item);
                    var relativePath = WebPipelineRunner.NormalizeRouteFallbackRelativePath(
                        WebPipelineRunner.ExpandRouteFallbackTemplate(destinationTemplate, values, "destinationTemplate"));
                    outputs.Add(GetRouteFallbackOutputFullPath(siteRoot, normalizedSiteRoot, relativePath));
                }
            }
            catch
            {
                // Fall back to the coarse outputs so the task itself can report the real validation error.
            }
        }

        return outputs
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string GetRouteFallbackOutputFullPath(string siteRoot, string normalizedSiteRoot, string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(siteRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathContainment.IsWithin(normalizedSiteRoot, fullPath, PathRootMatch.ExcludeRoot, WebPipelineRunner.FileSystemPathComparison))
            throw new InvalidOperationException($"route-fallbacks output path must stay under siteRoot: {relativePath}");
        return fullPath;
    }

    private static string[] ResolveOutputCandidates(string baseDir, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();
        if (IsExternalUri(value))
            return Array.Empty<string>();
        var resolved = ResolvePath(baseDir, value);
        if (string.IsNullOrWhiteSpace(resolved))
            return Array.Empty<string>();
        return new[] { Path.GetFullPath(resolved) };
    }

    internal static bool AreExpectedOutputsPresent(string[] outputs)
    {
        if (outputs.Length == 0)
            return true;

        foreach (var output in outputs)
        {
            if (File.Exists(output))
                continue;
            if (Directory.Exists(output))
                continue;
            return false;
        }

        return true;
    }
}
