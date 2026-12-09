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
    private static string? FindProjectManifestPath(string projectSourcePath)
    {
        if (string.IsNullOrWhiteSpace(projectSourcePath) || !Directory.Exists(projectSourcePath))
            return null;

        var preferred = new[]
        {
            Path.Combine(projectSourcePath, "WebsiteArtifacts", "project-manifest.json"),
            Path.Combine(projectSourcePath, "Website", "project-manifest.json"),
            Path.Combine(projectSourcePath, ".powerforge", "project-manifest.json"),
            Path.Combine(projectSourcePath, "project-manifest.json")
        };

        foreach (var candidate in preferred)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return Directory.EnumerateFiles(projectSourcePath, "project-manifest.json", SearchOption.AllDirectories)
            .FirstOrDefault();
    }

    private static void MergeManifestIntoProject(ProjectCatalogEntry project, ProjectManifestData manifest, string manifestPath, string? baseDir)
    {
        if (!string.IsNullOrWhiteSpace(manifest.Name))
            project.Name = manifest.Name!.Trim();
        if (!string.IsNullOrWhiteSpace(manifest.Description))
            project.Description = manifest.Description!.Trim();
        if (!string.IsNullOrWhiteSpace(manifest.Mode))
            project.Mode = NormalizeProjectMode(manifest.Mode, project.Mode ?? "hub-full");
        if (!string.IsNullOrWhiteSpace(manifest.ContentMode))
            project.ContentMode = NormalizeProjectContentMode(manifest.ContentMode, project.Mode ?? "hub-full");
        if (!string.IsNullOrWhiteSpace(manifest.Kind))
            project.Kind = manifest.Kind!.Trim();
        if (manifest.Brand is not null)
            MergeManifestBrand(project, manifest.Brand);
        if (manifest.Product is not null)
            MergeManifestProduct(project, manifest.Product);
        if (manifest.Aliases is { Count: > 0 })
        {
            project.Aliases = manifest.Aliases
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        if (!string.IsNullOrWhiteSpace(manifest.Version))
            project.Version = manifest.Version!.Trim();
        if (!string.IsNullOrWhiteSpace(manifest.GeneratedAt))
            project.ManifestGeneratedAt = manifest.GeneratedAt!.Trim();
        if (!string.IsNullOrWhiteSpace(manifest.Commit))
            project.ManifestCommit = manifest.Commit!.Trim();

        if (manifest.Links is { Count: > 0 })
        {
            project.Links ??= new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in manifest.Links)
            {
                // An explicit null or empty value removes a link the project no longer has, instead of keeping the old one.
                if (string.IsNullOrWhiteSpace(pair.Value))
                {
                    project.Links.Remove(pair.Key);
                    if (pair.Key.Equals("website", StringComparison.OrdinalIgnoreCase))
                        project.ExternalUrl = null;
                    continue;
                }

                project.Links[pair.Key] = pair.Value;
            }

            if (project.Links.TryGetValue("website", out var website) && !string.IsNullOrWhiteSpace(website))
                project.ExternalUrl = website!.Trim();
            if (project.Links.TryGetValue("source", out var source) &&
                !string.IsNullOrWhiteSpace(source) &&
                TryExtractGitHubRepo(source!, out var repo))
            {
                project.GitHubRepo = repo;
            }
        }

        if (manifest.Surfaces is { Count: > 0 })
        {
            project.Surfaces ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in manifest.Surfaces)
                project.Surfaces[pair.Key] = pair.Value;
        }

        if (manifest.Artifacts is not null)
        {
            project.Artifacts ??= new ProjectCatalogArtifacts();
            if (!string.IsNullOrWhiteSpace(manifest.Artifacts.Docs))
                project.Artifacts.Docs = manifest.Artifacts.Docs.Trim();
            if (!string.IsNullOrWhiteSpace(manifest.Artifacts.Api))
                project.Artifacts.Api = manifest.Artifacts.Api.Trim();
            if (!string.IsNullOrWhiteSpace(manifest.Artifacts.Examples))
                project.Artifacts.Examples = manifest.Artifacts.Examples.Trim();
        }

        MergeManifestExtensionData(project, manifest.ExtensionData, "apiDocs", "api-docs");

        if (manifest.Listed.HasValue)
            project.Listed = manifest.Listed.Value;
        if (!string.IsNullOrWhiteSpace(manifest.Status))
            project.Status = manifest.Status!.Trim();

        project.ManifestPath = BuildPortableCatalogPath(manifestPath, baseDir);
        if (string.IsNullOrWhiteSpace(project.HubPath) && !string.IsNullOrWhiteSpace(project.Slug))
            project.HubPath = $"/projects/{NormalizeSlug(project.Slug)}/";
    }

    private static string BuildPortableCatalogPath(string path, string? baseDir)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var fullBaseDir = Path.GetFullPath(baseDir);
                if (PathContainment.IsWithin(fullBaseDir, fullPath, comparison: StringComparison.OrdinalIgnoreCase))
                    return Path.GetRelativePath(fullBaseDir, fullPath).Replace('\\', '/');
            }

            return Path.GetFileName(fullPath).Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException or SecurityException)
        {
            return path.Replace('\\', '/');
        }
    }

    private static void MergeManifestExtensionData(
        ProjectCatalogEntry project,
        IReadOnlyDictionary<string, JsonElement>? extensionData,
        params string[] keys)
    {
        if (project is null || extensionData is null || extensionData.Count == 0 || keys is null || keys.Length == 0)
            return;

        foreach (var key in keys)
        {
            foreach (var pair in extensionData)
            {
                if (!pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;

                project.ExtensionData ??= new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                project.ExtensionData[pair.Key] = pair.Value.Clone();
            }
        }
    }

    private static bool TryExtractGitHubRepo(string sourceUrl, out string repo)
    {
        repo = string.Empty;
        if (string.IsNullOrWhiteSpace(sourceUrl))
            return false;

        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
            return false;
        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
            return false;

        var repositoryName = segments[1];
        if (repositoryName.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repositoryName = repositoryName[..^4];
        if (string.IsNullOrWhiteSpace(repositoryName))
            return false;

        repo = $"{segments[0]}/{repositoryName}";
        return true;
    }

    private static int ApplyProjectCuration(
        IReadOnlyDictionary<string, ProjectCatalogEntry> projectBySlug,
        string curationCsvPath)
    {
        var lines = File.ReadAllLines(curationCsvPath);
        if (lines.Length <= 1)
            return 0;

        var header = SplitCsvLine(lines[0]);
        var slugIndex = Array.FindIndex(header, h => h.Equals("slug", StringComparison.OrdinalIgnoreCase));
        var statusIndex = Array.FindIndex(header, h => h.Equals("status", StringComparison.OrdinalIgnoreCase));
        var listedIndex = Array.FindIndex(header, h => h.Equals("listed", StringComparison.OrdinalIgnoreCase));
        var modeIndex = FindCsvColumnIndex(header, "mode", "projectMode", "project_mode");
        var externalUrlIndex = FindCsvColumnIndex(header, "externalUrl", "external_url", "external-url", "url");
        var aliasesIndex = FindCsvColumnIndex(header, "aliases", "alias");
        var nuGetPackageAliasesIndex = FindCsvColumnIndex(header, "packageAliases.nuget", "package-aliases.nuget");
        var powerShellGalleryPackageAliasesIndex = FindCsvColumnIndex(header, "packageAliases.powerShellGallery", "package-aliases.powerShellGallery");

        var linkColumns = BuildCsvPrefixedColumnMap(header, "links.");
        foreach (var pair in BuildCsvPrefixedColumnMap(header, "link."))
            linkColumns.TryAdd(pair.Key, pair.Value);

        AddCsvAliasColumn(linkColumns, header, "website", "website", "websiteUrl", "website_url");
        AddCsvAliasColumn(linkColumns, header, "docs", "docs", "docsUrl", "docs_url");
        AddCsvAliasColumn(linkColumns, header, "apiPowerShell", "apiPowerShell", "api_powershell", "powershellApi");
        AddCsvAliasColumn(linkColumns, header, "apiDotNet", "apiDotNet", "api_dotnet", "dotnetApi");
        AddCsvAliasColumn(linkColumns, header, "examples", "examples", "examplesUrl", "examples_url");
        AddCsvAliasColumn(linkColumns, header, "source", "source", "sourceUrl", "source_url");
        AddCsvAliasColumn(linkColumns, header, "releases", "releases", "releasesUrl", "releases_url");
        AddCsvAliasColumn(linkColumns, header, "changelog", "changelog", "changelogUrl", "changelog_url");
        AddCsvAliasColumn(linkColumns, header, "downloads", "downloads", "downloadsUrl", "downloads_url");

        var surfaceColumns = BuildCsvPrefixedColumnMap(header, "surfaces.");
        foreach (var pair in BuildCsvPrefixedColumnMap(header, "surface."))
            surfaceColumns.TryAdd(pair.Key, pair.Value);

        var apiDocsColumns = BuildCsvPrefixedColumnMap(header, "apiDocs.");
        foreach (var pair in BuildCsvPrefixedColumnMap(header, "api-docs."))
            apiDocsColumns.TryAdd(pair.Key, pair.Value);

        var hasAnyOverrideColumn = statusIndex >= 0 ||
            listedIndex >= 0 ||
            modeIndex >= 0 ||
            externalUrlIndex >= 0 ||
            aliasesIndex >= 0 ||
            nuGetPackageAliasesIndex >= 0 ||
            powerShellGalleryPackageAliasesIndex >= 0 ||
            linkColumns.Count > 0 ||
            surfaceColumns.Count > 0 ||
            apiDocsColumns.Count > 0;
        if (slugIndex < 0 || !hasAnyOverrideColumn)
            return 0;

        var updates = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;

            var parts = SplitCsvLine(lines[i]);
            if (parts.Length <= slugIndex)
                continue;

            var slug = NormalizeSlug(parts[slugIndex]);
            if (string.IsNullOrWhiteSpace(slug) || !projectBySlug.TryGetValue(slug, out var project))
                continue;

            if (statusIndex >= 0 && statusIndex < parts.Length && !string.IsNullOrWhiteSpace(parts[statusIndex]))
            {
                project.Status = parts[statusIndex].Trim();
                updates++;
            }
            if (modeIndex >= 0 && modeIndex < parts.Length && !string.IsNullOrWhiteSpace(parts[modeIndex]))
            {
                project.Mode = NormalizeProjectMode(parts[modeIndex].Trim(), "hub-full");
                updates++;
            }
            if (listedIndex >= 0 && listedIndex < parts.Length && TryParseBoolean(parts[listedIndex], out var listed))
            {
                project.Listed = listed;
                updates++;
            }
            if (externalUrlIndex >= 0 && externalUrlIndex < parts.Length && !string.IsNullOrWhiteSpace(parts[externalUrlIndex]))
            {
                project.ExternalUrl = parts[externalUrlIndex].Trim();
                updates++;
            }
            if (aliasesIndex >= 0 && aliasesIndex < parts.Length &&
                !string.IsNullOrWhiteSpace(parts[aliasesIndex]) &&
                TryParseCurationAliases(parts[aliasesIndex], out var aliases))
            {
                project.Aliases = aliases;
                updates++;
            }
            if (nuGetPackageAliasesIndex >= 0 && nuGetPackageAliasesIndex < parts.Length &&
                !string.IsNullOrWhiteSpace(parts[nuGetPackageAliasesIndex]) &&
                TryParseCurationAliases(parts[nuGetPackageAliasesIndex], out var nuGetPackageAliases))
            {
                project.PackageAliases ??= new ProjectCatalogPackageAliases();
                project.PackageAliases.NuGet = nuGetPackageAliases;
                updates++;
            }
            if (powerShellGalleryPackageAliasesIndex >= 0 && powerShellGalleryPackageAliasesIndex < parts.Length &&
                !string.IsNullOrWhiteSpace(parts[powerShellGalleryPackageAliasesIndex]) &&
                TryParseCurationAliases(parts[powerShellGalleryPackageAliasesIndex], out var powerShellGalleryPackageAliases))
            {
                project.PackageAliases ??= new ProjectCatalogPackageAliases();
                project.PackageAliases.PowerShellGallery = powerShellGalleryPackageAliases;
                updates++;
            }

            foreach (var pair in linkColumns)
            {
                var rawValue = TryGetCsvCell(parts, pair.Value);
                if (string.IsNullOrWhiteSpace(rawValue))
                    continue;

                project.Links ??= new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                project.Links[pair.Key] = rawValue.Trim();
                if (pair.Key.Equals("source", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(project.GitHubRepo) &&
                    TryExtractGitHubRepo(rawValue.Trim(), out var repo))
                {
                    project.GitHubRepo = repo;
                }
                updates++;
            }

            foreach (var pair in surfaceColumns)
            {
                var rawValue = TryGetCsvCell(parts, pair.Value);
                if (string.IsNullOrWhiteSpace(rawValue) || !TryParseBoolean(rawValue, out var surfaceEnabled))
                    continue;

                project.Surfaces ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                project.Surfaces[pair.Key] = surfaceEnabled;
                updates++;
            }

            var apiDocsUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in apiDocsColumns)
            {
                var rawValue = TryGetCsvCell(parts, pair.Value);
                if (string.IsNullOrWhiteSpace(rawValue))
                    continue;

                var key = NormalizeApiDocsCurationKey(pair.Key);
                if (string.IsNullOrWhiteSpace(key))
                    continue;

                apiDocsUpdates[key] = rawValue.Trim();
            }

            if (apiDocsUpdates.Count > 0)
            {
                ApplyProjectApiDocsCuration(project, apiDocsUpdates);
                updates += apiDocsUpdates.Count;
            }
        }

        return updates;
    }

    private static void ApplyProjectApiDocsCuration(ProjectCatalogEntry project, IReadOnlyDictionary<string, string> values)
    {
        if (project is null || values is null || values.Count == 0)
            return;

        var apiDocs = ReadProjectApiDocsExtension(project);
        foreach (var pair in values)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                continue;

            apiDocs[pair.Key] = pair.Key.Equals("relatedContentManifests", StringComparison.OrdinalIgnoreCase)
                ? SplitDelimitedList(pair.Value)
                : pair.Value;
        }

        if (apiDocs.Count == 0)
            return;

        project.ExtensionData ??= new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        project.ExtensionData.Remove("api-docs");
        project.ExtensionData["apiDocs"] = JsonSerializer.SerializeToElement(apiDocs, WebCliJson.Options);
    }

    private static Dictionary<string, object?> ReadProjectApiDocsExtension(ProjectCatalogEntry project)
    {
        var apiDocs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (project.ExtensionData is null || project.ExtensionData.Count == 0)
            return apiDocs;

        foreach (var key in new[] { "apiDocs", "api-docs" })
        {
            if (!project.ExtensionData.TryGetValue(key, out var element) || element.ValueKind != JsonValueKind.Object)
                continue;

            foreach (var property in element.EnumerateObject())
                apiDocs[property.Name] = JsonSerializer.Deserialize<object?>(property.Value.GetRawText(), WebCliJson.Options);
        }

        return apiDocs;
    }

    private static string NormalizeApiDocsCurationKey(string key)
    {
        var normalized = (key ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return string.Empty;

        normalized = normalized.Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("_", string.Empty, StringComparison.OrdinalIgnoreCase)
            .ToLowerInvariant();

        return normalized switch
        {
            "quickstarttypes" => "quickStartTypes",
            "relatedcontentmanifest" => "relatedContentManifest",
            "relatedcontentmanifests" => "relatedContentManifests",
            _ => string.Empty
        };
    }

    private static string[] SplitDelimitedList(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();

        return value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .ToArray();
    }

    private static int FindCsvColumnIndex(string[] header, params string[] names)
    {
        if (header is null || header.Length == 0 || names is null || names.Length == 0)
            return -1;

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var index = Array.FindIndex(header, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                return index;
        }

        return -1;
    }

    private static Dictionary<string, int> BuildCsvPrefixedColumnMap(string[] header, string prefix)
    {
        var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (header is null || header.Length == 0 || string.IsNullOrWhiteSpace(prefix))
            return values;

        for (var i = 0; i < header.Length; i++)
        {
            var name = header[i]?.Trim();
            if (string.IsNullOrWhiteSpace(name) ||
                !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                name.Length <= prefix.Length)
            {
                continue;
            }

            var key = name[prefix.Length..].Trim();
            if (string.IsNullOrWhiteSpace(key))
                continue;

            values.TryAdd(key, i);
        }

        return values;
    }

    private static void AddCsvAliasColumn(
        IDictionary<string, int> values,
        string[] header,
        string key,
        params string[] aliases)
    {
        if (values.ContainsKey(key))
            return;

        var index = FindCsvColumnIndex(header, aliases);
        if (index >= 0)
            values[key] = index;
    }

    private static string? TryGetCsvCell(string[] parts, int index)
    {
        if (parts is null || index < 0 || index >= parts.Length)
            return null;
        return parts[index];
    }

    private static string[] SplitCsvLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return Array.Empty<string>();

        var values = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                continue;
            }
            if (c == ',' && !inQuotes)
            {
                values.Add(sb.ToString());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        values.Add(sb.ToString());
        return values.ToArray();
    }

    private static bool TryParseCurationAliases(string value, out string[] aliases)
    {
        aliases = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var token = value.Trim();
        if (token.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                aliases = JsonSerializer.Deserialize<string[]>(token)?
                    .Where(static alias => !string.IsNullOrWhiteSpace(alias))
                    .Select(static alias => alias.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray() ?? Array.Empty<string>();
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        aliases = new[] { token };
        return true;
    }

    private static bool TryParseBoolean(string? value, out bool parsed)
    {
        parsed = false;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var token = value.Trim();
        if (bool.TryParse(token, out parsed))
            return true;
        if (token.Equals("1", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            parsed = true;
            return true;
        }
        if (token.Equals("0", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("n", StringComparison.OrdinalIgnoreCase))
        {
            parsed = false;
            return true;
        }
        return false;
    }

    internal static HashSet<string> ParseTokenSet(string? value)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value))
            return tokens;

        var parts = value.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (!string.IsNullOrWhiteSpace(part))
                tokens.Add(part.Trim());
        }

        return tokens;
    }
}
