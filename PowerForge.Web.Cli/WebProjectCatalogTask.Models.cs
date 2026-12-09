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
    internal sealed class ProjectCatalogDocument
    {
        [JsonPropertyName("generatedOn")]
        public string? GeneratedOn { get; set; }

        [JsonPropertyName("source")]
        public string? Source { get; set; }

        [JsonPropertyName("top")]
        public int? Top { get; set; }

        [JsonPropertyName("projects")]
        public List<ProjectCatalogEntry> Projects { get; set; } = new();

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    internal sealed record ProjectSitemapState(string? Fingerprint, DateTimeOffset? LastModified);

    internal sealed class ProjectCatalogEntry
    {
        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("kind")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Kind { get; set; }

        [JsonPropertyName("mode")]
        public string? Mode { get; set; }

        [JsonPropertyName("contentMode")]
        public string? ContentMode { get; set; }

        [JsonPropertyName("hubPath")]
        public string? HubPath { get; set; }

        [JsonPropertyName("githubRepo")]
        public string? GitHubRepo { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("listed")]
        public bool? Listed { get; set; }

        [JsonPropertyName("externalUrl")]
        public string? ExternalUrl { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("manifestGeneratedAt")]
        public string? ManifestGeneratedAt { get; set; }

        [JsonPropertyName("manifestCommit")]
        public string? ManifestCommit { get; set; }

        [JsonPropertyName("manifestPath")]
        public string? ManifestPath { get; set; }

        [JsonPropertyName("aliases")]
        public string[]? Aliases { get; set; }

        [JsonPropertyName("packageAliases")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProjectCatalogPackageAliases? PackageAliases { get; set; }

        [JsonPropertyName("links")]
        public Dictionary<string, string?>? Links { get; set; }

        [JsonPropertyName("surfaces")]
        public Dictionary<string, bool>? Surfaces { get; set; }

        [JsonPropertyName("artifacts")]
        public ProjectCatalogArtifacts? Artifacts { get; set; }

        [JsonPropertyName("brand")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProjectBrandData? Brand { get; set; }

        [JsonPropertyName("product")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ProductPresentationData? Product { get; set; }

        [JsonPropertyName("metrics")]
        public ProjectCatalogMetrics? Metrics { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    internal sealed class ProjectCatalogPackageAliases
    {
        [JsonPropertyName("nuget")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? NuGet { get; set; }

        [JsonPropertyName("powerShellGallery")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? PowerShellGallery { get; set; }
    }

    internal sealed class ProjectCatalogMetrics
    {
        [JsonPropertyName("github")]
        public ProjectCatalogGitHubMetrics? GitHub { get; set; }

        [JsonPropertyName("nuget")]
        public ProjectCatalogNuGetMetrics? NuGet { get; set; }

        [JsonPropertyName("powerShellGallery")]
        public ProjectCatalogPowerShellGalleryMetrics? PowerShellGallery { get; set; }

        [JsonPropertyName("release")]
        public ProjectCatalogReleaseMetrics? Release { get; set; }

        [JsonPropertyName("downloads")]
        public ProjectCatalogDownloadsMetrics? Downloads { get; set; }
    }

    internal sealed class ProjectCatalogArtifacts
    {
        [JsonPropertyName("docs")]
        public string? Docs { get; set; }

        [JsonPropertyName("api")]
        public string? Api { get; set; }

        [JsonPropertyName("examples")]
        public string? Examples { get; set; }
    }

    internal sealed class ProjectCatalogGitHubMetrics
    {
        [JsonPropertyName("repository")]
        public string? Repository { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("language")]
        public string? Language { get; set; }

        [JsonPropertyName("stars")]
        public int Stars { get; set; }

        [JsonPropertyName("forks")]
        public int Forks { get; set; }

        [JsonPropertyName("watchers")]
        public int Watchers { get; set; }

        [JsonPropertyName("openIssues")]
        public int OpenIssues { get; set; }

        [JsonPropertyName("archived")]
        public bool Archived { get; set; }

        [JsonPropertyName("lastPushedAt")]
        public string? LastPushedAt { get; set; }
    }

    internal sealed class ProjectCatalogNuGetMetrics
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("totalDownloads")]
        public long TotalDownloads { get; set; }

        [JsonPropertyName("packageUrl")]
        public string? PackageUrl { get; set; }

        [JsonPropertyName("packageCount")]
        public int PackageCount { get; set; }

        [JsonPropertyName("projectUrl")]
        public string? ProjectUrl { get; set; }
    }

    internal sealed class ProjectCatalogPowerShellGalleryMetrics
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("totalDownloads")]
        public long TotalDownloads { get; set; }

        [JsonPropertyName("galleryUrl")]
        public string? GalleryUrl { get; set; }

        [JsonPropertyName("projectUrl")]
        public string? ProjectUrl { get; set; }
    }

    internal sealed class ProjectCatalogDownloadsMetrics
    {
        [JsonPropertyName("total")]
        public long Total { get; set; }

        [JsonPropertyName("nuget")]
        public long NuGet { get; set; }

        [JsonPropertyName("powerShellGallery")]
        public long PowerShellGallery { get; set; }
    }

    internal sealed class ProjectCatalogReleaseMetrics
    {
        [JsonPropertyName("latestTag")]
        public string? LatestTag { get; set; }

        [JsonPropertyName("latestName")]
        public string? LatestName { get; set; }

        [JsonPropertyName("latestUrl")]
        public string? LatestUrl { get; set; }

        [JsonPropertyName("latestPublishedAt")]
        public string? LatestPublishedAt { get; set; }

        [JsonPropertyName("isPrerelease")]
        public bool IsPrerelease { get; set; }

        [JsonPropertyName("isDraft")]
        public bool IsDraft { get; set; }
    }

    internal sealed class ProjectManifestData
    {
        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("mode")]
        public string? Mode { get; set; }

        [JsonPropertyName("contentMode")]
        public string? ContentMode { get; set; }

        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("listed")]
        public bool? Listed { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("generatedAt")]
        public string? GeneratedAt { get; set; }

        [JsonPropertyName("commit")]
        public string? Commit { get; set; }

        [JsonPropertyName("aliases")]
        public List<string?>? Aliases { get; set; }

        [JsonPropertyName("links")]
        public Dictionary<string, string?>? Links { get; set; }

        [JsonPropertyName("surfaces")]
        public Dictionary<string, bool>? Surfaces { get; set; }

        [JsonPropertyName("artifacts")]
        public ProjectCatalogArtifacts? Artifacts { get; set; }

        [JsonPropertyName("brand")]
        public ProjectBrandData? Brand { get; set; }

        [JsonPropertyName("product")]
        public ProductPresentationData? Product { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    internal sealed class ProjectCatalogFinding
    {
        [JsonPropertyName("level")]
        public string Level { get; set; } = "warning";

        [JsonPropertyName("code")]
        public string Code { get; set; } = string.Empty;

        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        public static ProjectCatalogFinding Error(string code, string? slug, string message)
            => new() { Level = "error", Code = code, Slug = slug, Message = message };

        public static ProjectCatalogFinding Warning(string code, string? slug, string message)
            => new() { Level = "warning", Code = code, Slug = slug, Message = message };
    }
}
