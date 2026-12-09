using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebApiDocsTask
{
    internal static string[] ValidateApiDocsPreflight(
        ApiDocsType apiType,
        string? sourceRoot,
        string? sourceUrl,
        IReadOnlyList<WebApiDocsSourceUrlMapping> sourceUrlMappings,
        string? navPath,
        string? navSurfaceName,
        string? navContextPath,
        string? powerShellExamplesPath,
        IReadOnlyList<string>? relatedContentManifestPaths)
    {
        var warnings = new List<string>();

        var hasMappings = sourceUrlMappings is { Count: > 0 };
        var hasSourceRoot = !string.IsNullOrWhiteSpace(sourceRoot);
        var hasSourceUrl = !string.IsNullOrWhiteSpace(sourceUrl);
        if (hasMappings && !hasSourceRoot && !hasSourceUrl)
        {
            warnings.Add("[PFWEB.APIDOCS.SOURCE] API docs source preflight: sourceUrlMappings are configured but both sourceRoot and sourceUrl are empty; source links will be disabled.");
        }

        if (hasSourceRoot)
        {
            var fullSourceRoot = Path.GetFullPath(sourceRoot!);
            if (!Directory.Exists(fullSourceRoot))
            {
                warnings.Add($"[PFWEB.APIDOCS.SOURCE] API docs source preflight: sourceRoot path does not exist: {fullSourceRoot}");
            }
        }

        if (hasSourceUrl && !ContainsAnyPathToken(sourceUrl!))
        {
            warnings.Add("[PFWEB.APIDOCS.SOURCE] API docs source preflight: sourceUrl does not include a path token ({path}, {pathNoRoot}, or {pathNoPrefix}).");
        }

        if (hasSourceRoot &&
            hasSourceUrl &&
            !hasMappings &&
            sourceUrl!.IndexOf("{pathNoRoot}", StringComparison.OrdinalIgnoreCase) < 0 &&
            sourceUrl!.IndexOf("{root}", StringComparison.OrdinalIgnoreCase) < 0)
        {
            var fullSourceRoot = Path.GetFullPath(sourceRoot!);
            if (Directory.Exists(fullSourceRoot) &&
                TryExtractGitHubRepoName(sourceUrl, out var repoName) &&
                !string.IsNullOrWhiteSpace(repoName))
            {
                var sourceRootName = new DirectoryInfo(fullSourceRoot).Name;
                var nestedRepoRoot = Path.Combine(fullSourceRoot, repoName);
                if (!string.Equals(sourceRootName, repoName, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(nestedRepoRoot) &&
                    !LooksLikeGitRepositoryRoot(fullSourceRoot))
                {
                    warnings.Add(
                        $"[PFWEB.APIDOCS.SOURCE] API docs source preflight: sourceRoot '{fullSourceRoot}' looks one level above repo '{repoName}'. " +
                        "Use the repo folder as sourceRoot, or switch sourceUrl to {root}/sourceUrlMappings for mixed-repo layouts.");
                }
            }
        }

        if (hasMappings)
        {
            var seenPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mapping in sourceUrlMappings)
            {
                if (mapping is null)
                    continue;
                var prefix = (mapping.PathPrefix ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(prefix))
                    continue;

                if (!seenPrefixes.Add(prefix))
                {
                    warnings.Add($"[PFWEB.APIDOCS.SOURCE] API docs source preflight: duplicate sourceUrlMappings pathPrefix '{prefix}'.");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(navSurfaceName) && string.IsNullOrWhiteSpace(navPath))
        {
            warnings.Add("[PFWEB.APIDOCS.NAV] API docs nav preflight: navSurface is set but nav/navJson is empty; navSurface cannot be resolved.");
        }

        if (!string.IsNullOrWhiteSpace(navPath))
        {
            var fullNavPath = Path.GetFullPath(navPath);
            if (!File.Exists(fullNavPath))
            {
                warnings.Add($"[PFWEB.APIDOCS.NAV] API docs nav preflight: nav/navJson file was not found: {fullNavPath}");
            }
        }

        if (!string.IsNullOrWhiteSpace(navContextPath))
        {
            var trimmed = navContextPath.Trim();
            if (!trimmed.StartsWith("/", StringComparison.Ordinal) &&
                !trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"[PFWEB.APIDOCS.NAV] API docs nav preflight: navContextPath '{navContextPath}' should be root-relative (for example '/api/').");
            }
        }

        if (apiType == ApiDocsType.PowerShell && !string.IsNullOrWhiteSpace(powerShellExamplesPath))
        {
            var fullExamplesPath = Path.GetFullPath(powerShellExamplesPath);
            if (!Directory.Exists(fullExamplesPath) && !File.Exists(fullExamplesPath))
            {
                warnings.Add($"[PFWEB.APIDOCS.POWERSHELL] API docs PowerShell preflight: psExamplesPath was not found: {fullExamplesPath}");
            }
        }

        if (relatedContentManifestPaths is { Count: > 0 })
        {
            foreach (var manifestPath in relatedContentManifestPaths.Where(static path => !string.IsNullOrWhiteSpace(path)))
            {
                var fullManifestPath = Path.GetFullPath(manifestPath);
                if (!File.Exists(fullManifestPath))
                {
                    warnings.Add($"[PFWEB.APIDOCS.RELATED] API docs related content preflight: manifest was not found: {fullManifestPath}");
                }
            }
        }

        return warnings.ToArray();
    }

    private static string[] ResolveRelatedContentManifestPaths(
        string baseDir,
        string? relatedContentManifest,
        string[]? relatedContentManifestArray)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(relatedContentManifest))
            paths.AddRange(CliPatternHelper.SplitPatterns(relatedContentManifest));

        if (relatedContentManifestArray is { Length: > 0 })
        {
            foreach (var entry in relatedContentManifestArray)
            {
                if (string.IsNullOrWhiteSpace(entry))
                    continue;

                paths.AddRange(CliPatternHelper.SplitPatterns(entry));
            }
        }

        return paths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(path => ResolvePath(baseDir, path) ?? path)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool ContainsAnyPathToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        return value.IndexOf("{path}", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("{pathNoRoot}", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("{pathNoPrefix}", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool TryExtractGitHubRepoName(string pattern, out string repoName)
    {
        repoName = string.Empty;
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var candidate = pattern
            .Replace("{path}", "sample/path.cs", StringComparison.OrdinalIgnoreCase)
            .Replace("{pathNoRoot}", "sample/path.cs", StringComparison.OrdinalIgnoreCase)
            .Replace("{pathNoPrefix}", "sample/path.cs", StringComparison.OrdinalIgnoreCase)
            .Replace("{root}", "SampleRepo", StringComparison.OrdinalIgnoreCase)
            .Replace("{line}", "1", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length < 2)
            return false;

        repoName = segments[1];
        return !string.IsNullOrWhiteSpace(repoName);
    }

    private static bool LooksLikeGitRepositoryRoot(string path)
    {
        var gitPath = Path.Combine(path, ".git");
        return Directory.Exists(gitPath) || File.Exists(gitPath);
    }
}
