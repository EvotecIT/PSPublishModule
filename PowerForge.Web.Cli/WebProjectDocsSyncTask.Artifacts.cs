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
using static PowerForge.Web.Cli.WebProjectSourcePaths;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectDocsSyncTask
{
    private static void HydrateProjectArtifactSources(
        IReadOnlyList<ProjectDocsCatalogItem> projects,
        string sourcesRoot,
        IReadOnlyList<string> docsSourceCandidates,
        IReadOnlyList<string> apiSourceCandidates,
        IReadOnlyList<string> examplesSourceCandidates,
        bool syncApi,
        bool failOnMissingApiSource,
        bool syncExamples,
        string artifactWorkRoot,
        int timeoutSeconds,
        string? artifactToken,
        string powerShellGalleryPackageBaseUrl,
        Dictionary<string, string> artifactCache,
        ProjectArtifactHydrationStats stats)
    {
        Directory.CreateDirectory(sourcesRoot);
        Directory.CreateDirectory(artifactWorkRoot);

        foreach (var project in projects)
        {
            if (string.IsNullOrWhiteSpace(project.Slug))
                continue;

            var slug = project.Slug.Trim().ToLowerInvariant();
            if (project.HasDocsSurface)
            {
                var projectDocsSourceCandidates = GetProjectSourceCandidates(project.ArtifactDocs, docsSourceCandidates);
                HydrateProjectArtifactSurface(
                    project,
                    ProjectDocsSurfaceType.Docs,
                    requireArtifact: false,
                    slug,
                    sourcesRoot,
                    projectDocsSourceCandidates,
                    artifactWorkRoot,
                    timeoutSeconds,
                    artifactToken,
                    powerShellGalleryPackageBaseUrl,
                    artifactCache,
                    stats);
            }

            if (syncApi && project.HasApiSurface)
            {
                var projectApiSourceCandidates = GetProjectSourceCandidates(project.ArtifactApi, apiSourceCandidates);
                HydrateProjectArtifactSurface(
                    project,
                    ProjectDocsSurfaceType.Api,
                    requireArtifact: failOnMissingApiSource,
                    slug,
                    sourcesRoot,
                    projectApiSourceCandidates,
                    artifactWorkRoot,
                    timeoutSeconds,
                    artifactToken,
                    powerShellGalleryPackageBaseUrl,
                    artifactCache,
                    stats);
            }

            if (syncExamples && project.HasExamplesSurface)
            {
                var projectExamplesSourceCandidates = GetProjectSourceCandidates(project.ArtifactExamples, examplesSourceCandidates);
                HydrateProjectArtifactSurface(
                    project,
                    ProjectDocsSurfaceType.Examples,
                    requireArtifact: false,
                    slug,
                    sourcesRoot,
                    projectExamplesSourceCandidates,
                    artifactWorkRoot,
                    timeoutSeconds,
                    artifactToken,
                    powerShellGalleryPackageBaseUrl,
                    artifactCache,
                    stats);
            }
        }
    }

    private static void HydrateProjectArtifactSurface(
        ProjectDocsCatalogItem project,
        ProjectDocsSurfaceType surface,
        bool requireArtifact,
        string slug,
        string sourcesRoot,
        IReadOnlyList<string> sourceCandidates,
        string artifactWorkRoot,
        int timeoutSeconds,
        string? artifactToken,
        string powerShellGalleryPackageBaseUrl,
        Dictionary<string, string> artifactCache,
        ProjectArtifactHydrationStats stats)
    {
        var artifactSource = TryGetProjectArtifactSource(
            project,
            surface,
            powerShellGalleryPackageBaseUrl,
            out var isPowerShellGalleryPackage);
        if (!IsZipArtifactSource(artifactSource) && !isPowerShellGalleryPackage)
            return;

        if (isPowerShellGalleryPackage &&
            Directory.Exists(ResolveExistingProjectSourcePath(sourcesRoot, slug, sourceCandidates)))
        {
            return;
        }

        if (!TryExtractArtifactZip(
                artifactSource!,
                artifactWorkRoot,
                timeoutSeconds,
                isPowerShellGalleryPackage ? null : artifactToken,
                artifactCache,
                stats,
                out var extractedRoot))
        {
            if (requireArtifact)
                throw new InvalidOperationException($"Required API artifact could not be hydrated for '{slug}'.");
            return;
        }

        var extractedSurfaceRoot = ResolveExistingPathUnderExtractedArtifact(extractedRoot!, slug, sourceCandidates);
        if (string.IsNullOrWhiteSpace(extractedSurfaceRoot))
        {
            stats.Failures++;
            if (requireArtifact)
                throw new InvalidOperationException($"Required API artifact has no API directory for '{slug}'.");
            return;
        }

        var candidateTarget = sourceCandidates.Count > 0 ? sourceCandidates[0] : "Docs";
        var targetRoot = BuildProjectSourcePath(sourcesRoot, slug, candidateTarget);
        if (Directory.Exists(targetRoot))
            Directory.Delete(targetRoot, recursive: true);
        CopyDirectory(extractedSurfaceRoot, targetRoot);

        if (surface == ProjectDocsSurfaceType.Docs)
            stats.DocsHydrated++;
        else if (surface == ProjectDocsSurfaceType.Api)
            stats.ApiHydrated++;
        else
            stats.ExamplesHydrated++;
    }

    private static string? TryGetProjectArtifactSource(
        ProjectDocsCatalogItem project,
        ProjectDocsSurfaceType surface,
        string powerShellGalleryPackageBaseUrl,
        out bool isPowerShellGalleryPackage)
    {
        isPowerShellGalleryPackage = false;
        string? directArtifact = surface switch
        {
            ProjectDocsSurfaceType.Docs => project.ArtifactDocs,
            ProjectDocsSurfaceType.Api => project.ArtifactApi,
            ProjectDocsSurfaceType.Examples => project.ArtifactExamples,
            _ => null
        };

        var resolvedArtifact = ExpandProjectArtifactVersion(directArtifact, project.Version);
        if (IsZipArtifactSource(resolvedArtifact))
            return resolvedArtifact;

        var linkedArtifact = surface switch
        {
            ProjectDocsSurfaceType.Docs => project.DocsLink,
            ProjectDocsSurfaceType.Api => !string.IsNullOrWhiteSpace(project.ApiPowerShellLink) ? project.ApiPowerShellLink : project.ApiDotNetLink,
            ProjectDocsSurfaceType.Examples => project.ExamplesLink,
            _ => null
        };

        var resolvedLink = ExpandProjectArtifactVersion(linkedArtifact, project.Version);
        if (IsZipArtifactSource(resolvedLink))
            return resolvedLink;

        if (surface == ProjectDocsSurfaceType.Api &&
            project.HasApiPowerShellSurface &&
            TryBuildPowerShellGalleryPackageUrl(project, powerShellGalleryPackageBaseUrl, out var packageUrl))
        {
            isPowerShellGalleryPackage = true;
            return packageUrl;
        }

        return resolvedLink;
    }

    private static string? ExpandProjectArtifactVersion(string? source, string? version)
    {
        if (string.IsNullOrWhiteSpace(source) || !source.Contains("{version}", StringComparison.Ordinal))
            return source;
        if (string.IsNullOrWhiteSpace(version) ||
            !System.Text.RegularExpressions.Regex.IsMatch(version, @"^[0-9]+\.[0-9]+\.[0-9]+$"))
            throw new InvalidOperationException("Versioned project artifact URL requires a published three-part project version.");
        return source.Replace("{version}", version, StringComparison.Ordinal);
    }

    private static bool IsZipArtifactSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;

        var value = source.Trim();
        if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return true;

        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return value.Contains(".zip", StringComparison.OrdinalIgnoreCase) ||
                   value.Contains("/zip/", StringComparison.OrdinalIgnoreCase) ||
                   value.Contains("archive", StringComparison.OrdinalIgnoreCase);
        }

        return value.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLocalProjectArtifactPath(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;

        var value = source.Trim();
        if (IsZipArtifactSource(value) ||
            Path.IsPathRooted(value) ||
            value.StartsWith("/", StringComparison.Ordinal) ||
            value.StartsWith("\\", StringComparison.Ordinal) ||
            Uri.TryCreate(value, UriKind.Absolute, out _))
            return false;

        return !value
            .Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.Equals("..", StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> GetProjectSourceCandidates(
        string? declaredArtifactPath,
        IReadOnlyList<string> configuredCandidates)
    {
        if (!IsLocalProjectArtifactPath(declaredArtifactPath))
            return configuredCandidates;

        var localArtifactPath = declaredArtifactPath!.Trim();
        if (configuredCandidates.Contains(localArtifactPath, StringComparer.Ordinal))
            return configuredCandidates;

        var candidates = new List<string>(configuredCandidates.Count + 1) { localArtifactPath };
        candidates.AddRange(configuredCandidates);
        return candidates;
    }

    private static bool TryExtractArtifactZip(
        string source,
        string artifactWorkRoot,
        int timeoutSeconds,
        string? artifactToken,
        Dictionary<string, string> artifactCache,
        ProjectArtifactHydrationStats stats,
        out string? extractedRoot)
    {
        extractedRoot = null;
        if (string.IsNullOrWhiteSpace(source))
            return false;

        var normalizedSource = source.Trim();
        if (normalizedSource.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(normalizedSource, UriKind.Absolute, out var fileUri))
                normalizedSource = fileUri.LocalPath;
        }

        if (!normalizedSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !normalizedSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalizedSource = Path.GetFullPath(normalizedSource);
            if (!File.Exists(normalizedSource))
                return false;
        }

        if (artifactCache.TryGetValue(normalizedSource, out var cachedExtractRoot) && Directory.Exists(cachedExtractRoot))
        {
            extractedRoot = cachedExtractRoot;
            stats.CacheHits++;
            return true;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedSource))).ToLowerInvariant();
        var downloadsRoot = Path.Combine(artifactWorkRoot, "downloads");
        var extractedBase = Path.Combine(artifactWorkRoot, "extracted");
        Directory.CreateDirectory(downloadsRoot);
        Directory.CreateDirectory(extractedBase);

        var zipPath = Path.Combine(downloadsRoot, hash + ".zip");
        var extractPath = Path.Combine(extractedBase, hash);
        var markerPath = Path.Combine(extractPath, ".extracted.ok");

        if (Directory.Exists(extractPath) && File.Exists(markerPath))
        {
            artifactCache[normalizedSource] = extractPath;
            extractedRoot = extractPath;
            stats.CacheHits++;
            return true;
        }

        try
        {
            if (normalizedSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                normalizedSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerForge.Web.Cli/project-docs-sync");
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                if (!string.IsNullOrWhiteSpace(artifactToken))
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", artifactToken);

                using var response = client.GetAsync(normalizedSource).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    stats.Failures++;
                    return false;
                }

                using var responseStream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                using var output = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                responseStream.CopyTo(output);
                stats.Downloads++;
            }
            else
            {
                File.Copy(normalizedSource, zipPath, overwrite: true);
            }

            if (Directory.Exists(extractPath))
                Directory.Delete(extractPath, recursive: true);
            Directory.CreateDirectory(extractPath);
            ZipFile.ExtractToDirectory(zipPath, extractPath);
            File.WriteAllText(markerPath, DateTimeOffset.UtcNow.ToString("O"));

            artifactCache[normalizedSource] = extractPath;
            extractedRoot = extractPath;
            return true;
        }
        catch
        {
            stats.Failures++;
            return false;
        }
    }

    private static string? ResolveExistingPathUnderExtractedArtifact(string extractedRoot, string slug, IReadOnlyList<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(extractedRoot) || !Directory.Exists(extractedRoot))
            return null;

        var roots = new List<string> { extractedRoot };
        var topDirectories = Directory.GetDirectories(extractedRoot);
        if (topDirectories.Length == 1)
            roots.Add(topDirectories[0]);

        foreach (var candidate in candidates)
        {
            var normalized = candidate.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            foreach (var root in roots)
            {
                var direct = Path.GetFullPath(Path.Combine(root, normalized));
                if (Directory.Exists(direct))
                    return direct;

                var withSlug = Path.GetFullPath(Path.Combine(root, slug, normalized));
                if (Directory.Exists(withSlug))
                    return withSlug;
            }
        }

        return null;
    }
}
