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
    private static void AppendProjectFrontMatterExtensions(
        List<string> lines,
        ProjectCatalogEntry project,
        bool includeProductPresentation)
    {
        if (includeProductPresentation)
            AppendProductFrontMatterExtensions(lines, project);

        if (project.Links is { Count: > 0 })
        {
            WriteMetaString(lines, "meta.project_link_docs", TryGetDictionaryValue(project.Links, "docs"));
            WriteMetaString(lines, "meta.project_link_blog", TryGetDictionaryValue(project.Links, "blog"));
            WriteMetaString(lines, "meta.project_link_api_dotnet", TryGetDictionaryValue(project.Links, "apiDotNet"));
            WriteMetaString(lines, "meta.project_link_api_powershell", TryGetDictionaryValue(project.Links, "apiPowerShell"));
            WriteMetaString(lines, "meta.project_link_examples", TryGetDictionaryValue(project.Links, "examples"));
            WriteMetaString(lines, "meta.project_link_changelog", TryGetDictionaryValue(project.Links, "changelog"));
            WriteMetaString(lines, "meta.project_link_releases", TryGetDictionaryValue(project.Links, "releases"));
            WriteMetaString(lines, "meta.project_link_source", TryGetDictionaryValue(project.Links, "source"));
            WriteMetaString(lines, "meta.project_link_website", TryGetDictionaryValue(project.Links, "website"));
            WriteMetaString(lines, "meta.project_link_nuget", TryGetDictionaryValue(project.Links, "nuget"));
            WriteMetaString(lines, "meta.project_link_psgallery", TryGetDictionaryValue(project.Links, "powerShellGallery"));
            WriteMetaString(lines, "meta.project_link_private_gallery", TryGetDictionaryValue(project.Links, "privateGallery"));
            WriteMetaString(lines, "meta.project_link_private_feed", TryGetDictionaryValue(project.Links, "privateFeed"));
            WriteMetaString(lines, "meta.project_link_app_store", TryGetDictionaryValue(project.Links, "appStore"));
            WriteMetaString(lines, "meta.project_link_support", TryGetDictionaryValue(project.Links, "support"));
            WriteMetaString(lines, "meta.project_link_privacy", TryGetDictionaryValue(project.Links, "privacy"));
        }

        if (project.Surfaces is { Count: > 0 })
        {
            WriteMetaBoolean(lines, "meta.project_surface_docs", TryGetDictionaryBool(project.Surfaces, "docs"));
            WriteMetaBoolean(lines, "meta.project_surface_api_dotnet", TryGetDictionaryBool(project.Surfaces, "apiDotNet"));
            WriteMetaBoolean(lines, "meta.project_surface_api_powershell", TryGetDictionaryBool(project.Surfaces, "apiPowerShell"));
            WriteMetaBoolean(lines, "meta.project_surface_examples", TryGetDictionaryBool(project.Surfaces, "examples"));
            WriteMetaBoolean(lines, "meta.project_surface_changelog", TryGetDictionaryBool(project.Surfaces, "changelog"));
            WriteMetaBoolean(lines, "meta.project_surface_releases", TryGetDictionaryBool(project.Surfaces, "releases"));
            WriteMetaBoolean(lines, "meta.project_surface_downloads", TryGetDictionaryBool(project.Surfaces, "downloads"));
        }

        if (project.Artifacts is not null)
        {
            WriteMetaString(lines, "meta.project_artifact_docs", project.Artifacts.Docs);
            WriteMetaString(lines, "meta.project_artifact_api", project.Artifacts.Api);
            WriteMetaString(lines, "meta.project_artifact_examples", project.Artifacts.Examples);
        }

        AppendPrivateGalleryFrontMatterExtensions(lines, project);

        if (project.Metrics is null)
            return;

        if (project.Metrics.GitHub is not null)
        {
            WriteMetaString(lines, "meta.project_github_repository", project.Metrics.GitHub.Repository);
            WriteMetaString(lines, "meta.project_github_url", project.Metrics.GitHub.Url);
            WriteMetaString(lines, "meta.project_github_language", project.Metrics.GitHub.Language);
            WriteMetaInteger(lines, "meta.project_github_stars", project.Metrics.GitHub.Stars);
            WriteMetaInteger(lines, "meta.project_github_forks", project.Metrics.GitHub.Forks);
            WriteMetaInteger(lines, "meta.project_github_watchers", project.Metrics.GitHub.Watchers);
            WriteMetaInteger(lines, "meta.project_github_open_issues", project.Metrics.GitHub.OpenIssues);
            WriteMetaBoolean(lines, "meta.project_github_archived", project.Metrics.GitHub.Archived);
            WriteMetaString(lines, "meta.project_github_last_pushed_at", project.Metrics.GitHub.LastPushedAt);
            WriteMetaString(lines, "meta.project_github_last_pushed_at_display", FormatDateForDisplay(project.Metrics.GitHub.LastPushedAt));
        }

        if (project.Metrics.NuGet is not null)
        {
            WriteMetaString(lines, "meta.project_nuget_id", project.Metrics.NuGet.Id);
            WriteMetaString(lines, "meta.project_nuget_version", project.Metrics.NuGet.Version);
            WriteMetaInteger(lines, "meta.project_nuget_downloads", project.Metrics.NuGet.TotalDownloads);
            WriteMetaString(lines, "meta.project_nuget_package_url", project.Metrics.NuGet.PackageUrl);
            WriteMetaString(lines, "meta.project_nuget_project_url", project.Metrics.NuGet.ProjectUrl);
        }

        if (project.Metrics.PowerShellGallery is not null)
        {
            WriteMetaString(lines, "meta.project_psgallery_id", project.Metrics.PowerShellGallery.Id);
            WriteMetaString(lines, "meta.project_psgallery_version", project.Metrics.PowerShellGallery.Version);
            WriteMetaInteger(lines, "meta.project_psgallery_downloads", project.Metrics.PowerShellGallery.TotalDownloads);
            WriteMetaString(lines, "meta.project_psgallery_url", project.Metrics.PowerShellGallery.GalleryUrl);
            WriteMetaString(lines, "meta.project_psgallery_project_url", project.Metrics.PowerShellGallery.ProjectUrl);
        }

        if (project.Metrics.Downloads is not null)
        {
            WriteMetaInteger(lines, "meta.project_downloads_total", project.Metrics.Downloads.Total);
            WriteMetaInteger(lines, "meta.project_downloads_nuget", project.Metrics.Downloads.NuGet);
            WriteMetaInteger(lines, "meta.project_downloads_psgallery", project.Metrics.Downloads.PowerShellGallery);
        }

        if (project.Metrics.Release is not null)
        {
            WriteMetaString(lines, "meta.project_release_latest_tag", project.Metrics.Release.LatestTag);
            WriteMetaString(lines, "meta.project_release_latest_name", project.Metrics.Release.LatestName);
            WriteMetaString(lines, "meta.project_release_latest_url", project.Metrics.Release.LatestUrl);
            WriteMetaString(lines, "meta.project_release_latest_published_at", project.Metrics.Release.LatestPublishedAt);
            WriteMetaString(lines, "meta.project_release_latest_published_at_display", FormatDateForDisplay(project.Metrics.Release.LatestPublishedAt));
            WriteMetaBoolean(lines, "meta.project_release_is_prerelease", project.Metrics.Release.IsPrerelease);
            WriteMetaBoolean(lines, "meta.project_release_is_draft", project.Metrics.Release.IsDraft);
        }
    }

    private static void AppendPrivateGalleryFrontMatterExtensions(List<string> lines, ProjectCatalogEntry project)
    {
        if (project.ExtensionData is null ||
            !project.ExtensionData.TryGetValue("privateGallery", out var privateGallery) ||
            privateGallery.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        WriteMetaString(lines, "meta.project_private_gallery_provider", ReadJsonString(privateGallery, "provider"));
        WriteMetaString(lines, "meta.project_private_gallery_organization", ReadJsonString(privateGallery, "organization"));
        WriteMetaString(lines, "meta.project_private_gallery_project", ReadJsonString(privateGallery, "project"));
        WriteMetaString(lines, "meta.project_private_gallery_feed", ReadJsonString(privateGallery, "feed"));
        WriteMetaString(lines, "meta.project_private_gallery_repository", ReadJsonString(privateGallery, "repositoryName", "repository"));
        WriteMetaString(lines, "meta.project_private_gallery_package_id", ReadJsonString(privateGallery, "packageId"));
        WriteMetaString(lines, "meta.project_private_gallery_package_url", ReadJsonString(privateGallery, "packageUrl"));
        WriteMetaString(lines, "meta.project_private_gallery_latest_version", ReadJsonString(privateGallery, "latestVersion"));
        WriteMetaString(lines, "meta.project_private_gallery_install_command", ReadJsonString(privateGallery, "installCommand"));
        WriteMetaString(lines, "meta.project_private_gallery_update_command", ReadJsonString(privateGallery, "updateCommand"));
        WriteMetaInteger(lines, "meta.project_private_gallery_versions", ReadJsonLong(privateGallery, "versionCount") ?? 0);
        WriteMetaInteger(lines, "meta.project_private_gallery_commands", ReadJsonLong(privateGallery, "commandCount") ?? 0);
        WriteMetaInteger(lines, "meta.project_private_gallery_documents", ReadJsonLong(privateGallery, "documentCount") ?? 0);
        WriteMetaInteger(lines, "meta.project_private_gallery_dependencies", ReadJsonLong(privateGallery, "dependencyCount") ?? 0);
    }

    private static string? FormatDateForDisplay(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(value, out var parsed))
            return parsed.ToString("yyyy-MM-dd");
        return value.Trim();
    }

    private static string? ResolveProjectSitemapLastModified(ProjectCatalogEntry project, string outputPath, string fingerprint)
    {
        var activityLastModified = ResolveProjectActivityLastModified(project);
        var previous = ReadPreviousProjectSitemapState(outputPath);
        if (previous is not null &&
            string.Equals(previous.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) &&
            previous.LastModified.HasValue)
        {
            return previous.LastModified.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        if (previous?.Fingerprint is not null &&
            !string.Equals(previous.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            var contentChangedAt = DateTimeOffset.UtcNow;
            if (activityLastModified.HasValue && activityLastModified.Value > contentChangedAt)
                contentChangedAt = activityLastModified.Value;
            return contentChangedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        return activityLastModified?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset? ResolveProjectActivityLastModified(ProjectCatalogEntry project)
    {
        DateTimeOffset? latest = null;

        Add(project.Metrics?.GitHub?.LastPushedAt);
        Add(project.Metrics?.Release?.LatestPublishedAt);

        return latest;

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                return;

            var utc = parsed;
            if (latest is null || utc > latest.Value)
                latest = utc;
        }
    }

    private static string ComputeProjectSitemapFingerprint(ProjectCatalogEntry project, string section)
    {
        var payload = new
        {
            Section = NormalizeOptionalString(section),
            Slug = NormalizeOptionalString(project.Slug),
            Name = NormalizeOptionalString(project.Name),
            Kind = NormalizeOptionalString(project.Kind),
            Mode = NormalizeOptionalString(project.Mode),
            ContentMode = NormalizeOptionalString(project.ContentMode),
            HubPath = NormalizeOptionalString(project.HubPath),
            GitHubRepo = NormalizeOptionalString(project.GitHubRepo),
            Description = NormalizeOptionalString(project.Description),
            Status = NormalizeOptionalString(project.Status),
            Listed = project.Listed,
            ExternalUrl = NormalizeOptionalString(project.ExternalUrl),
            Version = NormalizeOptionalString(project.Version),
            ManifestCommit = NormalizeOptionalString(project.ManifestCommit),
            Aliases = NormalizeStringArray(project.Aliases),
            PackageAliases = project.PackageAliases is null
                ? null
                : new
                {
                    NuGet = NormalizeStringArray(project.PackageAliases.NuGet),
                    PowerShellGallery = NormalizeStringArray(project.PackageAliases.PowerShellGallery)
                },
            Brand = project.Brand,
            Product = project.Product,
            Links = NormalizeStringDictionary(project.Links),
            Surfaces = NormalizeBoolDictionary(project.Surfaces),
            Artifacts = project.Artifacts is null
                ? null
                : new
                {
                    Docs = NormalizeOptionalString(project.Artifacts.Docs),
                    Api = NormalizeOptionalString(project.Artifacts.Api),
                    Examples = NormalizeOptionalString(project.Artifacts.Examples)
                },
            Metrics = project.Metrics is null
                ? null
                : new
                {
                    GitHub = project.Metrics.GitHub is null
                        ? null
                        : new
                        {
                            Repository = NormalizeOptionalString(project.Metrics.GitHub.Repository),
                            Url = NormalizeOptionalString(project.Metrics.GitHub.Url),
                            Language = NormalizeOptionalString(project.Metrics.GitHub.Language),
                            Archived = project.Metrics.GitHub.Archived,
                            LastPushedAt = NormalizeOptionalString(project.Metrics.GitHub.LastPushedAt)
                        },
                    NuGet = project.Metrics.NuGet is null
                        ? null
                        : new
                        {
                            Id = NormalizeOptionalString(project.Metrics.NuGet.Id),
                            Version = NormalizeOptionalString(project.Metrics.NuGet.Version),
                            PackageUrl = NormalizeOptionalString(project.Metrics.NuGet.PackageUrl),
                            ProjectUrl = NormalizeOptionalString(project.Metrics.NuGet.ProjectUrl)
                        },
                    PowerShellGallery = project.Metrics.PowerShellGallery is null
                        ? null
                        : new
                        {
                            Id = NormalizeOptionalString(project.Metrics.PowerShellGallery.Id),
                            Version = NormalizeOptionalString(project.Metrics.PowerShellGallery.Version),
                            GalleryUrl = NormalizeOptionalString(project.Metrics.PowerShellGallery.GalleryUrl),
                            ProjectUrl = NormalizeOptionalString(project.Metrics.PowerShellGallery.ProjectUrl)
                        },
                    Release = project.Metrics.Release is null
                        ? null
                        : new
                        {
                            LatestTag = NormalizeOptionalString(project.Metrics.Release.LatestTag),
                            LatestName = NormalizeOptionalString(project.Metrics.Release.LatestName),
                            LatestUrl = NormalizeOptionalString(project.Metrics.Release.LatestUrl),
                            LatestPublishedAt = NormalizeOptionalString(project.Metrics.Release.LatestPublishedAt),
                            IsPrerelease = project.Metrics.Release.IsPrerelease,
                            IsDraft = project.Metrics.Release.IsDraft
                        }
                }
        };
        var json = JsonSerializer.Serialize(payload, ProjectSitemapFingerprintJsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static string[] NormalizeStringArray(string[]? values) =>
        values is null
            ? Array.Empty<string>()
            : values
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value.Trim())
                .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private static SortedDictionary<string, string?>? NormalizeStringDictionary(Dictionary<string, string?>? values)
    {
        if (values is null || values.Count == 0)
            return null;

        var normalized = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;
            normalized[pair.Key.Trim()] = NormalizeOptionalString(pair.Value);
        }

        return normalized.Count == 0 ? null : normalized;
    }

    private static SortedDictionary<string, bool>? NormalizeBoolDictionary(Dictionary<string, bool>? values)
    {
        if (values is null || values.Count == 0)
            return null;

        var normalized = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                continue;
            normalized[pair.Key.Trim()] = pair.Value;
        }

        return normalized.Count == 0 ? null : normalized;
    }

    private static ProjectSitemapState? ReadPreviousProjectSitemapState(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        string? fingerprint = null;
        DateTimeOffset? lastModified = null;

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Equals("---", StringComparison.Ordinal) && fingerprint is not null)
                break;

            if (TryReadFrontMatterString(trimmed, "meta.project_sitemap_fingerprint:", out var parsedFingerprint))
            {
                fingerprint = parsedFingerprint;
                continue;
            }

            if (TryReadFrontMatterString(trimmed, "sitemap.lastmod:", out var parsedLastModified) &&
                DateTimeOffset.TryParse(parsedLastModified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                lastModified = parsed;
            }
        }

        return fingerprint is null && !lastModified.HasValue
            ? null
            : new ProjectSitemapState(fingerprint, lastModified);
    }

    private static bool TryReadFrontMatterString(string line, string key, out string? value)
    {
        value = null;
        if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            return false;

        value = line[key.Length..].Trim();
        if ((value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal)) ||
            (value.StartsWith("'", StringComparison.Ordinal) && value.EndsWith("'", StringComparison.Ordinal)))
        {
            value = value[1..^1];
        }

        return !string.IsNullOrWhiteSpace(value);
    }

    private static string? TryGetDictionaryValue(Dictionary<string, string?> dictionary, string key)
    {
        if (dictionary.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            return NormalizeOptionalString(value);
        return null;
    }

    private static bool? TryGetDictionaryBool(Dictionary<string, bool> dictionary, string key)
    {
        if (dictionary.TryGetValue(key, out var value))
            return value;
        return null;
    }

    private static void WriteMetaString(List<string> lines, string key, string? value)
    {
        value = NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return;
        lines.Add($"{key}: {YamlQuote(value)}");
    }

    private static void WriteMetaInteger(List<string> lines, string key, long value)
    {
        if (value <= 0)
            return;
        lines.Add($"{key}: {value}");
    }

    private static void WriteMetaBoolean(List<string> lines, string key, bool? value)
    {
        if (!value.HasValue)
            return;
        lines.Add($"{key}: {value.Value.ToString().ToLowerInvariant()}");
    }

    private static bool CanOverwriteGenerated(string filePath, bool forceOverwriteExisting)
    {
        if (!File.Exists(filePath))
            return true;
        if (forceOverwriteExisting)
            return true;

        try
        {
            // Read the whole front matter: product pages carry long presentation metadata before the marker.
            var lines = File.ReadLines(filePath).Take(2000).ToList();
            var frontMatterEnd = lines.Count > 0 && lines[0].TrimStart('﻿').Trim() == "---"
                ? lines.FindIndex(1, static line => line.Trim() == "---")
                : -1;
            var head = string.Join('\n', frontMatterEnd > 0 ? lines.Take(frontMatterEnd + 1) : lines.Take(80));
            return GeneratedProjectMarkers.Any(marker =>
                head.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteMarkdown(string path, IEnumerable<string> lines)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n");
    }

    internal static string NormalizeSlug(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim().ToLowerInvariant();
    }

    internal static string NormalizeProjectMode(string? value, string fallback)
    {
        value = NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        return value.ToLowerInvariant();
    }

    internal static string NormalizeProjectContentMode(string? value, string? modeFallback)
    {
        value = NormalizeOptionalString(value);
        if (!string.IsNullOrWhiteSpace(value))
            return value.ToLowerInvariant();

        var mode = NormalizeProjectMode(modeFallback, "hub-full");
        return mode.Equals("dedicated-external", StringComparison.OrdinalIgnoreCase)
            ? "external"
            : "hybrid";
    }

    internal static string? NormalizeOptionalString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return null;

        var withoutQuotes = trimmed.Trim('"', '\'').Trim();
        if (withoutQuotes.Length == 0)
            return null;

        return trimmed;
    }

    private static string NormalizeProjectStatus(string? value, string fallback)
    {
        value = NormalizeOptionalString(value);
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        return value.ToLowerInvariant();
    }

    private static string? GetProjectExternalSectionCanonicalLink(ProjectCatalogEntry project, string section)
    {
        return section.ToLowerInvariant() switch
        {
            "docs" => GetAbsoluteHttpUrlOrFallback(GetProjectDocsLink(project)),
            "api" => GetAbsoluteHttpUrlOrFallback(
                TryGetProjectDictionaryValue(project.Links, "apiPowerShell"),
                TryGetProjectDictionaryValue(project.Links, "apiDotNet")),
            "examples" => GetAbsoluteHttpUrlOrFallback(GetProjectExamplesLink(project)),
            _ => null
        };
    }

    private static string? GetAbsoluteHttpUrlOrFallback(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            var normalized = NormalizeOptionalString(candidate);
            if (string.IsNullOrWhiteSpace(normalized))
                continue;

            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                return normalized;
            }
        }

        return null;
    }

    internal static string YamlQuote(string? value)
    {
        var text = value ?? string.Empty;
        return "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
