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
    private static List<ProjectDocsCatalogItem> ReadProjectDocsCatalog(string catalogPath, bool onlyLocalLinks)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
        if (!document.RootElement.TryGetProperty("projects", out var projectsElement) || projectsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"project-docs-sync catalog payload is missing 'projects' array: {catalogPath}");

        var projects = new List<ProjectDocsCatalogItem>();
        foreach (var projectElement in projectsElement.EnumerateArray())
        {
            var slug = GetString(projectElement, "slug");
            var mode = GetString(projectElement, "mode");
            var contentMode = GetString(projectElement, "contentMode");
            var hubPath = GetString(projectElement, "hubPath");
            var hasDocsSurface = false;
            var hasApiDotNetSurface = false;
            var hasApiPowerShellSurface = false;
            var hasExamplesSurface = false;
            string? docsLink = null;
            string? apiDotNetLink = null;
            string? apiPowerShellLink = null;
            string? examplesLink = null;
            string? sourceLink = null;
            string? artifactDocs = null;
            string? artifactApi = null;
            string? artifactExamples = null;
            string? powerShellGalleryPackageId = null;
            string? powerShellGalleryPackageVersion = null;

            if (projectElement.TryGetProperty("surfaces", out var surfacesElement) &&
                surfacesElement.ValueKind == JsonValueKind.Object)
            {
                hasDocsSurface = GetBool(surfacesElement, "docs") ?? false;
                hasApiDotNetSurface = GetBool(surfacesElement, "apiDotNet") ?? false;
                hasApiPowerShellSurface = GetBool(surfacesElement, "apiPowerShell") ?? false;
                hasExamplesSurface = GetBool(surfacesElement, "examples") ?? false;
            }

            if (projectElement.TryGetProperty("links", out var linksElement) &&
                linksElement.ValueKind == JsonValueKind.Object)
            {
                docsLink = GetString(linksElement, "docs");
                apiDotNetLink = GetString(linksElement, "apiDotNet");
                apiPowerShellLink = GetString(linksElement, "apiPowerShell");
                examplesLink = GetString(linksElement, "examples");
                sourceLink = GetString(linksElement, "source");
            }

            if (projectElement.TryGetProperty("artifacts", out var artifactsElement) &&
                artifactsElement.ValueKind == JsonValueKind.Object)
            {
                artifactDocs = GetString(artifactsElement, "docs");
                artifactApi = GetString(artifactsElement, "api");
                artifactExamples = GetString(artifactsElement, "examples");
            }

            if (projectElement.TryGetProperty("metrics", out var metricsElement) &&
                metricsElement.ValueKind == JsonValueKind.Object &&
                metricsElement.TryGetProperty("powerShellGallery", out var galleryElement) &&
                galleryElement.ValueKind == JsonValueKind.Object)
            {
                powerShellGalleryPackageId = GetString(galleryElement, "id");
                powerShellGalleryPackageVersion = GetString(galleryElement, "version");
            }

            var normalizedContentMode = NormalizeCatalogContentMode(contentMode, mode);
            if (normalizedContentMode.Equals("external", StringComparison.OrdinalIgnoreCase))
            {
                hasDocsSurface = false;
                hasApiDotNetSurface = false;
                hasApiPowerShellSurface = false;
                hasExamplesSurface = false;
            }

            if (onlyLocalLinks)
            {
                if (hasDocsSurface &&
                    !IsLocalSurfaceLink(docsLink) &&
                    !IsLocalProjectArtifactPath(artifactDocs) &&
                    !IsZipArtifactSource(artifactDocs))
                    hasDocsSurface = false;

                if (hasApiDotNetSurface &&
                    !IsLocalSurfaceLink(apiDotNetLink) &&
                    !IsLocalProjectArtifactPath(artifactApi) &&
                    !IsZipArtifactSource(artifactApi))
                    hasApiDotNetSurface = false;

                if (hasApiPowerShellSurface &&
                    !IsLocalSurfaceLink(apiPowerShellLink) &&
                    !IsLocalProjectArtifactPath(artifactApi) &&
                    !IsZipArtifactSource(artifactApi) &&
                    !HasPowerShellGalleryPackage(powerShellGalleryPackageId, powerShellGalleryPackageVersion))
                    hasApiPowerShellSurface = false;

                if (hasExamplesSurface &&
                    !IsLocalSurfaceLink(examplesLink) &&
                    !IsLocalProjectArtifactPath(artifactExamples) &&
                    !IsZipArtifactSource(artifactExamples))
                    hasExamplesSurface = false;
            }

            projects.Add(new ProjectDocsCatalogItem
            {
                Slug = slug ?? string.Empty,
                Version = GetString(projectElement, "version"),
                HubPath = hubPath,
                ContentMode = normalizedContentMode,
                HasDocsSurface = hasDocsSurface,
                HasApiDotNetSurface = hasApiDotNetSurface,
                HasApiPowerShellSurface = hasApiPowerShellSurface,
                HasExamplesSurface = hasExamplesSurface,
                DocsLink = docsLink,
                ApiDotNetLink = apiDotNetLink,
                ApiPowerShellLink = apiPowerShellLink,
                ExamplesLink = examplesLink,
                GitHubRepoUrl = sourceLink,
                ArtifactDocs = artifactDocs,
                ArtifactApi = artifactApi,
                ArtifactExamples = artifactExamples,
                PowerShellGalleryPackageId = powerShellGalleryPackageId,
                PowerShellGalleryPackageVersion = powerShellGalleryPackageVersion
            });
        }

        return projects;
    }

    private static bool IsLocalSurfaceLink(string? link)
    {
        if (string.IsNullOrWhiteSpace(link))
            return true;

        var trimmed = link.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
            return false;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out _))
            return false;

        return true;
    }

    private static string NormalizeCatalogContentMode(string? contentMode, string? mode)
    {
        if (!string.IsNullOrWhiteSpace(contentMode))
            return contentMode.Trim().ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(mode) &&
            mode.Trim().Equals("dedicated-external", StringComparison.OrdinalIgnoreCase))
        {
            return "external";
        }

        return "hybrid";
    }

    private static string NormalizeProjectDocsHubPath(string? hubPath, string slug)
    {
        var normalized = string.IsNullOrWhiteSpace(hubPath)
            ? $"/projects/{slug}/"
            : hubPath.Trim().Replace('\\', '/');
        if (!normalized.StartsWith("/", StringComparison.Ordinal))
            normalized = "/" + normalized;
        if (!normalized.EndsWith("/", StringComparison.Ordinal))
            normalized += "/";
        return normalized;
    }

    private sealed class ProjectDocsCatalogItem
    {
        public string Slug { get; init; } = string.Empty;
        public string? Version { get; init; }
        public string? HubPath { get; init; }
        public string ContentMode { get; init; } = "hybrid";
        public bool HasDocsSurface { get; init; }
        public bool HasApiDotNetSurface { get; init; }
        public bool HasApiPowerShellSurface { get; init; }
        public bool HasExamplesSurface { get; init; }
        public bool HasApiSurface => HasApiDotNetSurface || HasApiPowerShellSurface;
        public string? DocsLink { get; init; }
        public string? ApiDotNetLink { get; init; }
        public string? ApiPowerShellLink { get; init; }
        public string? ExamplesLink { get; init; }
        public string? GitHubRepoUrl { get; init; }
        public string? ArtifactDocs { get; init; }
        public string? ArtifactApi { get; init; }
        public string? ArtifactExamples { get; init; }
        public string? PowerShellGalleryPackageId { get; init; }
        public string? PowerShellGalleryPackageVersion { get; init; }
    }

    private enum ProjectDocsSurfaceType
    {
        Docs,
        Api,
        Examples
    }

    private sealed class ProjectArtifactHydrationStats
    {
        public int DocsHydrated { get; set; }
        public int ApiHydrated { get; set; }
        public int ExamplesHydrated { get; set; }
        public int Downloads { get; set; }
        public int CacheHits { get; set; }
        public int Failures { get; set; }
    }
}
