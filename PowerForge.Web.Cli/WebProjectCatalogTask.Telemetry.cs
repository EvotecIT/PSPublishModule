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
    internal static int MergeProjectTelemetry(
        IReadOnlyList<ProjectCatalogEntry> projects,
        string statsPath,
        JsonSerializerOptions serializerOptions)
    {
        if (projects.Count == 0 || string.IsNullOrWhiteSpace(statsPath) || !File.Exists(statsPath))
            return 0;

        WebEcosystemStatsDocument? stats;
        try
        {
            stats = JsonSerializer.Deserialize<WebEcosystemStatsDocument>(File.ReadAllText(statsPath), serializerOptions);
        }
        catch
        {
            return 0;
        }

        if (stats is null)
            return 0;

        WebEcosystemStatsGenerator.NormalizePublicProjectLinks(stats);
        var githubByFullName = new Dictionary<string, WebEcosystemGitHubRepository>(StringComparer.OrdinalIgnoreCase);
        var githubByRepoName = new Dictionary<string, WebEcosystemGitHubRepository>(StringComparer.OrdinalIgnoreCase);
        var ambiguousGitHubRepoNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (stats.GitHub?.Repositories is { Count: > 0 })
        {
            void IndexRepositoryName(string? name, WebEcosystemGitHubRepository repository)
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                if (githubByRepoName.TryGetValue(name, out var existing))
                {
                    if (!string.Equals(existing.FullName, repository.FullName, StringComparison.OrdinalIgnoreCase))
                        ambiguousGitHubRepoNames.Add(name);
                    return;
                }

                githubByRepoName[name] = repository;
            }

            foreach (var repository in stats.GitHub.Repositories)
            {
                if (!string.IsNullOrWhiteSpace(repository.FullName) && !githubByFullName.ContainsKey(repository.FullName))
                    githubByFullName[repository.FullName] = repository;

                var shortName = ExtractRepositoryName(repository.FullName);
                IndexRepositoryName(shortName, repository);
                IndexRepositoryName(repository.Name, repository);
            }
        }

        var nugetById = new Dictionary<string, WebEcosystemNuGetPackage>(StringComparer.OrdinalIgnoreCase);
        var nugetByCompactId = new Dictionary<string, WebEcosystemNuGetPackage>(StringComparer.OrdinalIgnoreCase);
        var ambiguousNuGetCompactIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nugetByGitHubProject = new Dictionary<string, List<WebEcosystemNuGetPackage>>(StringComparer.OrdinalIgnoreCase);
        var nugetByGitHubProjectName = new Dictionary<string, List<WebEcosystemNuGetPackage>>(StringComparer.OrdinalIgnoreCase);
        var nugetGitHubProjectByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ambiguousNuGetGitHubProjectNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (stats.NuGet?.Items is { Count: > 0 })
        {
            foreach (var package in stats.NuGet.Items)
            {
                if (!string.IsNullOrWhiteSpace(package.Id) && !nugetById.ContainsKey(package.Id))
                    nugetById[package.Id] = package;

                var compact = CompactToken(package.Id);
                if (!string.IsNullOrWhiteSpace(compact))
                {
                    if (nugetByCompactId.TryGetValue(compact, out var compactPackage))
                    {
                        if (!string.Equals(compactPackage.Id, package.Id, StringComparison.OrdinalIgnoreCase))
                            ambiguousNuGetCompactIds.Add(compact);
                    }
                    else
                    {
                        nugetByCompactId[compact] = package;
                    }
                }

                var repositoryKey = package.ProjectRepositoryKey;
                var repositoryNameKey = package.ProjectRepositoryNameKey;
                if (!string.IsNullOrWhiteSpace(package.ProjectUrl) &&
                    TryExtractGitHubRepo(package.ProjectUrl!, out var packageRepo))
                {
                    repositoryKey = WebEcosystemStatsGenerator.GetPackageRepositoryKey(packageRepo);
                    repositoryNameKey = WebEcosystemStatsGenerator.GetPackageRepositoryKey(ExtractRepositoryName(packageRepo));
                }
                if (!string.IsNullOrWhiteSpace(repositoryKey))
                {
                    if (!nugetByGitHubProject.TryGetValue(repositoryKey, out var projectPackages))
                    {
                        projectPackages = new List<WebEcosystemNuGetPackage>();
                        nugetByGitHubProject[repositoryKey] = projectPackages;
                    }

                    projectPackages.Add(package);
                    if (!string.IsNullOrWhiteSpace(repositoryNameKey))
                    {
                        if (nugetGitHubProjectByName.TryGetValue(repositoryNameKey, out var knownPackageRepo) &&
                            !string.Equals(knownPackageRepo, repositoryKey, StringComparison.OrdinalIgnoreCase))
                        {
                            ambiguousNuGetGitHubProjectNames.Add(repositoryNameKey);
                        }
                        else
                        {
                            nugetGitHubProjectByName[repositoryNameKey] = repositoryKey;
                        }

                        if (!nugetByGitHubProjectName.TryGetValue(repositoryNameKey, out var projectNamePackages))
                        {
                            projectNamePackages = new List<WebEcosystemNuGetPackage>();
                            nugetByGitHubProjectName[repositoryNameKey] = projectNamePackages;
                        }

                        projectNamePackages.Add(package);
                    }
                }
            }
        }

        var psgalleryById = new Dictionary<string, WebEcosystemPowerShellGalleryModule>(StringComparer.OrdinalIgnoreCase);
        var psgalleryByCompactId = new Dictionary<string, WebEcosystemPowerShellGalleryModule>(StringComparer.OrdinalIgnoreCase);
        var ambiguousPowerShellGalleryCompactIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (stats.PowerShellGallery?.Modules is { Count: > 0 })
        {
            foreach (var module in stats.PowerShellGallery.Modules)
            {
                if (!string.IsNullOrWhiteSpace(module.Id) && !psgalleryById.ContainsKey(module.Id))
                    psgalleryById[module.Id] = module;

                var compact = CompactToken(module.Id);
                if (!string.IsNullOrWhiteSpace(compact))
                {
                    if (psgalleryByCompactId.TryGetValue(compact, out var compactModule))
                    {
                        if (!string.Equals(compactModule.Id, module.Id, StringComparison.OrdinalIgnoreCase))
                            ambiguousPowerShellGalleryCompactIds.Add(compact);
                    }
                    else
                    {
                        psgalleryByCompactId[compact] = module;
                    }
                }
            }
        }

        var merged = 0;
        foreach (var project in projects)
        {
            var candidates = BuildProjectIdentifierCandidates(project);
            var nuGetCandidates = BuildProjectIdentifierCandidates(project, includeProjectAliases: false);
            var nuGetPackageAliasCandidates = BuildPackageAliasIdentifierCandidates(project.PackageAliases?.NuGet);
            var powerShellGalleryCandidates = BuildProjectIdentifierCandidates(project, includeProjectAliases: false);
            var powerShellGalleryPackageAliasCandidates = BuildPackageAliasIdentifierCandidates(project.PackageAliases?.PowerShellGallery);

            WebEcosystemGitHubRepository? github = null;
            if (!string.IsNullOrWhiteSpace(project.GitHubRepo) && githubByFullName.TryGetValue(project.GitHubRepo, out var byFullName))
            {
                github = byFullName;
            }
            else
            {
                foreach (var candidate in candidates)
                {
                    if (!ambiguousGitHubRepoNames.Contains(candidate) &&
                        githubByRepoName.TryGetValue(candidate, out var repository))
                    {
                        github = repository;
                        break;
                    }
                }
            }

            WebEcosystemNuGetPackage? nuget = null;
            foreach (var candidate in nuGetCandidates)
            {
                if (nugetById.TryGetValue(candidate, out var package))
                {
                    nuget = package;
                    break;
                }
            }

            if (nuget is null)
            {
                foreach (var candidate in nuGetPackageAliasCandidates)
                {
                    if (nugetById.TryGetValue(candidate, out var package))
                    {
                        nuget = package;
                        break;
                    }
                }
            }

            if (nuget is null)
            {
                foreach (var candidate in nuGetCandidates)
                {
                    var compact = CompactToken(candidate);
                    if (!string.IsNullOrWhiteSpace(compact) &&
                        !ambiguousNuGetCompactIds.Contains(compact) &&
                        nugetByCompactId.TryGetValue(compact, out var package))
                    {
                        nuget = package;
                        break;
                    }
                }
            }

            var nugetPackages = new List<WebEcosystemNuGetPackage>();
            if (nuget is not null)
                nugetPackages.Add(nuget);
            if (!string.IsNullOrWhiteSpace(project.GitHubRepo) &&
                nugetByGitHubProject.TryGetValue(WebEcosystemStatsGenerator.GetPackageRepositoryKey(project.GitHubRepo), out var projectNuGetPackages))
            {
                foreach (var package in projectNuGetPackages)
                {
                    if (!nugetPackages.Any(existing => string.Equals(existing.Id, package.Id, StringComparison.OrdinalIgnoreCase)))
                        nugetPackages.Add(package);
                }
            }
            foreach (var candidate in nuGetPackageAliasCandidates)
            {
                if (nugetById.TryGetValue(candidate, out var aliasPackage) &&
                    !nugetPackages.Any(existing => string.Equals(existing.Id, aliasPackage.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    nugetPackages.Add(aliasPackage);
                }

                var aliasRepositoryKey = WebEcosystemStatsGenerator.GetPackageRepositoryKey(candidate);
                if (ambiguousNuGetGitHubProjectNames.Contains(aliasRepositoryKey) ||
                    !nugetByGitHubProjectName.TryGetValue(aliasRepositoryKey, out var aliasProjectPackages))
                    continue;

                foreach (var package in aliasProjectPackages)
                {
                    if (!nugetPackages.Any(existing => string.Equals(existing.Id, package.Id, StringComparison.OrdinalIgnoreCase)))
                        nugetPackages.Add(package);
                }
            }

            if (nugetPackages.Count > 0)
            {
                nuget ??= nugetPackages
                    .OrderByDescending(static package => package.TotalDownloads)
                    .ThenBy(static package => package.Id, StringComparer.OrdinalIgnoreCase)
                    .First();
            }

            WebEcosystemPowerShellGalleryModule? module = null;
            foreach (var candidate in powerShellGalleryCandidates)
            {
                if (psgalleryById.TryGetValue(candidate, out var found))
                {
                    module = found;
                    break;
                }
            }

            if (module is null)
            {
                foreach (var candidate in powerShellGalleryPackageAliasCandidates)
                {
                    if (psgalleryById.TryGetValue(candidate, out var found))
                    {
                        module = found;
                        break;
                    }
                }
            }

            if (module is null)
            {
                foreach (var candidate in powerShellGalleryCandidates)
                {
                    var compact = CompactToken(candidate);
                    if (!string.IsNullOrWhiteSpace(compact) &&
                        !ambiguousPowerShellGalleryCompactIds.Contains(compact) &&
                        psgalleryByCompactId.TryGetValue(compact, out var found))
                    {
                        module = found;
                        break;
                    }
                }
            }

            var powerShellGalleryModules = new List<WebEcosystemPowerShellGalleryModule>();
            if (module is not null)
                powerShellGalleryModules.Add(module);
            foreach (var candidate in powerShellGalleryPackageAliasCandidates)
            {
                if (!psgalleryById.TryGetValue(candidate, out var aliasModule))
                    continue;

                if (!powerShellGalleryModules.Any(existing => string.Equals(existing.Id, aliasModule.Id, StringComparison.OrdinalIgnoreCase)))
                    powerShellGalleryModules.Add(aliasModule);
            }

            var hasAnyMetrics = github is not null || nuget is not null || module is not null;
            var existingMetrics = project.Metrics;
            var normalizedLinks = false;
            if (existingMetrics?.NuGet?.ProjectUrl is { } nugetProjectUrl &&
                WebEcosystemStatsGenerator.NormalizePublicProjectLink(nugetProjectUrl, stats.GitHub) is null)
            {
                existingMetrics.NuGet.ProjectUrl = null;
                normalizedLinks = true;
            }
            if (existingMetrics?.PowerShellGallery?.ProjectUrl is { } moduleProjectUrl &&
                WebEcosystemStatsGenerator.NormalizePublicProjectLink(moduleProjectUrl, stats.GitHub) is null)
            {
                existingMetrics.PowerShellGallery.ProjectUrl = null;
                normalizedLinks = true;
            }
            if (!hasAnyMetrics)
            {
                if (normalizedLinks) merged++;
                continue;
            }

            var mergedGitHub = github is null
                ? existingMetrics?.GitHub
                : new ProjectCatalogGitHubMetrics
                {
                    Repository = github.FullName,
                    Url = github.Url,
                    Language = github.Language,
                    Stars = github.Stars,
                    Forks = github.Forks,
                    Watchers = github.Watchers,
                    OpenIssues = github.OpenIssues,
                    Archived = github.Archived,
                    LastPushedAt = github.PushedAt?.ToString("O")
                };
            var mergedNuGet = nuget is null
                ? existingMetrics?.NuGet
                : new ProjectCatalogNuGetMetrics
                {
                    Id = nuget.Id,
                    Version = nuget.Version,
                    TotalDownloads = nugetPackages.Count > 1
                        ? nugetPackages.Sum(static package => Math.Max(0, package.TotalDownloads))
                        : nuget.TotalDownloads,
                    PackageUrl = string.IsNullOrWhiteSpace(nuget.PackageUrl)
                        ? BuildNuGetPackageUrl(nuget.Id)
                        : nuget.PackageUrl,
                    PackageCount = Math.Max(1, nugetPackages.Count),
                    ProjectUrl = nuget.ProjectUrl
                };
            var mergedPowerShellGallery = module is null
                ? existingMetrics?.PowerShellGallery
                : new ProjectCatalogPowerShellGalleryMetrics
                {
                    Id = module.Id,
                    Version = module.Version,
                    TotalDownloads = powerShellGalleryModules.Count > 1
                        ? powerShellGalleryModules.Sum(static galleryModule => Math.Max(0, galleryModule.DownloadCount))
                        : module.DownloadCount,
                    GalleryUrl = module.GalleryUrl,
                    ProjectUrl = module.ProjectUrl
                };

            project.Metrics = new ProjectCatalogMetrics
            {
                GitHub = mergedGitHub,
                NuGet = mergedNuGet,
                PowerShellGallery = mergedPowerShellGallery,
                Release = existingMetrics?.Release
            };

            var totalDownloads = 0L;
            if (project.Metrics.NuGet is not null)
                totalDownloads += Math.Max(0, project.Metrics.NuGet.TotalDownloads);
            if (project.Metrics.PowerShellGallery is not null)
                totalDownloads += Math.Max(0, project.Metrics.PowerShellGallery.TotalDownloads);
            project.Metrics.Downloads = new ProjectCatalogDownloadsMetrics
            {
                Total = totalDownloads,
                NuGet = project.Metrics.NuGet?.TotalDownloads ?? 0,
                PowerShellGallery = project.Metrics.PowerShellGallery?.TotalDownloads ?? 0
            };

            merged++;
        }

        return merged;
    }

    private static int MergeProjectReleaseTelemetry(
        IReadOnlyList<ProjectCatalogEntry> projects,
        string? githubToken,
        string? githubApiBaseUrl,
        int timeoutSeconds)
    {
        if (projects.Count == 0)
            return 0;

        var apiBaseUrl = string.IsNullOrWhiteSpace(githubApiBaseUrl)
            ? "https://api.github.com"
            : githubApiBaseUrl.Trim().TrimEnd('/');

        var releaseByRepo = new Dictionary<string, ProjectCatalogReleaseMetrics?>(StringComparer.OrdinalIgnoreCase);
        var merged = 0;

        using var client = CreateGitHubApiClient(githubToken, timeoutSeconds);
        foreach (var project in projects)
        {
            if (string.IsNullOrWhiteSpace(project.GitHubRepo))
                continue;
            if (TryGetProjectSurfaceValue(project.Surfaces, "releases") is false)
                continue;

            var repository = project.GitHubRepo.Trim();
            if (!releaseByRepo.TryGetValue(repository, out var release))
            {
                release = TryGetLatestGitHubRelease(client, apiBaseUrl, repository);
                releaseByRepo[repository] = release;
            }

            if (release is null)
                continue;

            project.Metrics ??= new ProjectCatalogMetrics();
            project.Metrics.Release = release;
            merged++;
        }

        return merged;
    }

    private static HttpClient CreateGitHubApiClient(string? githubToken, int timeoutSeconds)
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds <= 0 ? 20 : timeoutSeconds, 5, 120))
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PowerForge.Web.Cli", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        if (!string.IsNullOrWhiteSpace(githubToken))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", githubToken.Trim());

        return client;
    }

    private static ProjectCatalogReleaseMetrics? TryGetLatestGitHubRelease(HttpClient client, string apiBaseUrl, string repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
            return null;

        var ownerRepo = repository.Trim().Trim('/');
        var parts = ownerRepo.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return null;

        var releaseUrl = $"{apiBaseUrl}/repos/{parts[0]}/{parts[1]}/releases/latest";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, releaseUrl);
            using var response = client.Send(request);

            // Common no-release and auth/rate-limit statuses should not fail the step.
            if ((int)response.StatusCode == 404 || (int)response.StatusCode == 401 || (int)response.StatusCode == 403)
                return null;
            if (!response.IsSuccessStatusCode)
                return null;

            using var stream = response.Content.ReadAsStream();
            using var json = JsonDocument.Parse(stream);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var tag = ReadJsonString(json.RootElement, "tag_name", "tag");
            var name = ReadJsonString(json.RootElement, "name");
            var url = ReadJsonString(json.RootElement, "html_url", "url");
            var publishedAt = ReadJsonDate(json.RootElement, "published_at", "created_at");
            var isPrerelease = ReadJsonBool(json.RootElement, "prerelease");
            var isDraft = ReadJsonBool(json.RootElement, "draft");

            if (string.IsNullOrWhiteSpace(tag) && string.IsNullOrWhiteSpace(name))
                return null;

            return new ProjectCatalogReleaseMetrics
            {
                LatestTag = string.IsNullOrWhiteSpace(tag) ? name : tag,
                LatestName = name,
                LatestUrl = url,
                LatestPublishedAt = publishedAt,
                IsPrerelease = isPrerelease ?? false,
                IsDraft = isDraft ?? false
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadJsonString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
                continue;

            var value = property.GetString();
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return null;
    }

    private static bool? ReadJsonBool(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
                continue;

            if (property.ValueKind == JsonValueKind.True)
                return true;
            if (property.ValueKind == JsonValueKind.False)
                return false;
        }

        return null;
    }

    private static long? ReadJsonLong(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
                continue;

            if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
                return number;

            if (property.ValueKind == JsonValueKind.String &&
                long.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }
        }

        return null;
    }

    private static string? ReadJsonDate(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
                continue;

            var value = property.GetString();
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (DateTimeOffset.TryParse(value, out var parsed))
                return parsed.ToString("O");

            return value.Trim();
        }

        return null;
    }

    private static string ExtractRepositoryName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return string.Empty;

        var token = fullName.Trim();
        var slashIndex = token.LastIndexOf('/');
        if (slashIndex >= 0 && slashIndex + 1 < token.Length)
            return token[(slashIndex + 1)..];
        return token;
    }

    private static string BuildNuGetPackageUrl(string? packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return string.Empty;

        return $"https://www.nuget.org/packages/{Uri.EscapeDataString(packageId.Trim())}";
    }

    private static string CompactToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string[] BuildProjectIdentifierCandidates(
        ProjectCatalogEntry project,
        bool includeProjectAliases = true)
    {
        var literalCandidates = new List<string?>
        {
            project.Slug,
            project.Name,
            project.GitHubRepo,
            ExtractRepositoryName(project.GitHubRepo)
        };
        if (includeProjectAliases)
            literalCandidates.AddRange(BuildProjectAliasIdentifierCandidates(project, includeSeparatorVariants: false));
        return BuildIdentifierCandidateSequence(literalCandidates, includeSeparatorVariants: true);
    }

    private static string[] BuildPackageAliasIdentifierCandidates(IEnumerable<string?>? aliases) =>
        aliases is null
            ? Array.Empty<string>()
            : BuildIdentifierCandidateSequence(aliases, includeSeparatorVariants: false);

    private static string[] BuildProjectAliasIdentifierCandidates(
        ProjectCatalogEntry project,
        bool includeSeparatorVariants)
    {
        var literalCandidates = new List<string?>();

        if (project.Aliases is { Length: > 0 })
        {
            foreach (var alias in project.Aliases)
            {
                if (string.IsNullOrWhiteSpace(alias))
                    continue;

                var aliasToken = alias.Trim();
                var isRouteAlias = false;
                // On Linux and macOS a site path also parses as an absolute file URI, with its query in the path.
                var isSitePath = aliasToken.StartsWith('/') && !aliasToken.StartsWith("//", StringComparison.Ordinal);
                if (!isSitePath && Uri.TryCreate(aliasToken, UriKind.Absolute, out var absoluteAlias))
                {
                    aliasToken = absoluteAlias.AbsolutePath;
                    isRouteAlias = true;
                }
                else
                {
                    var delimiterIndex = aliasToken.IndexOfAny(new[] { '?', '#' });
                    if (delimiterIndex >= 0)
                        aliasToken = aliasToken[..delimiterIndex];
                    isRouteAlias = aliasToken.Contains('/', StringComparison.Ordinal);
                }

                if (isRouteAlias)
                {
                    var segments = aliasToken.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length > 0)
                    {
                        var identitySegment = segments[^1];
                        identitySegment = DecodeAliasPathSegment(identitySegment);
                        if (segments.Length > 1 && IsLegacyDefaultDocument(identitySegment))
                            identitySegment = DecodeAliasPathSegment(segments[^2]);
                        literalCandidates.Add(RemoveLegacyRouteFileSuffix(identitySegment));
                    }
                }
                else
                {
                    literalCandidates.Add(RemoveLegacyRouteFileSuffix(DecodeAliasPathSegment(aliasToken)));
                }
            }
        }
        return BuildIdentifierCandidateSequence(literalCandidates, includeSeparatorVariants);
    }

    private static string[] BuildIdentifierCandidateSequence(
        IEnumerable<string?> values,
        bool includeSeparatorVariants)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var literals = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var token = value.Trim();
            if (!string.IsNullOrWhiteSpace(token) && seen.Add(token))
                literals.Add(token);
        }

        if (!includeSeparatorVariants)
            return literals.ToArray();

        var candidates = new List<string>(literals);
        foreach (var literal in literals)
        {
            var dotVariant = literal.Replace("-", ".", StringComparison.Ordinal);
            if (!string.Equals(dotVariant, literal, StringComparison.Ordinal) && seen.Add(dotVariant))
                candidates.Add(dotVariant);
            var dashVariant = literal.Replace(".", "-", StringComparison.Ordinal);
            if (!string.Equals(dashVariant, literal, StringComparison.Ordinal) && seen.Add(dashVariant))
                candidates.Add(dashVariant);
        }
        return candidates.ToArray();
    }

    private static string DecodeAliasPathSegment(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private static bool IsLegacyDefaultDocument(string value)
    {
        return value.Equals("index.html", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("index.htm", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("default.html", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("default.htm", StringComparison.OrdinalIgnoreCase);
    }

    private static string RemoveLegacyRouteFileSuffix(string value)
    {
        if (value.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            return value[..^5];
        if (value.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            return value[..^4];
        return value;
    }
}
