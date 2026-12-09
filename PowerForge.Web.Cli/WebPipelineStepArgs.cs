using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using PowerForge.Web;

namespace PowerForge.Web.Cli;

/// <summary>
/// Reads and resolves pipeline step arguments from step JSON.
/// </summary>
internal static class WebPipelineStepArgs
{
    internal static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    internal static bool? GetBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.True ? true :
               value.ValueKind == JsonValueKind.False ? false : null;
    }

    internal static bool HasAnyProperty(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object || names is null || names.Length == 0)
            return false;

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (element.TryGetProperty(name, out _))
                return true;
        }

        return false;
    }

    internal static int? GetInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var num)) return num;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    internal static long? GetLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var num)) return num;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    internal static double? GetDouble(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var num)) return num;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    internal static int[] ParseIntList(string[]? values)
    {
        if (values is null || values.Length == 0)
            return Array.Empty<int>();

        var list = new List<int>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            foreach (var token in value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(token.Trim(), out var parsed) && parsed > 0)
                    list.Add(parsed);
            }
        }

        return list
            .Distinct()
            .OrderBy(v => v)
            .ToArray();
    }

    internal static WebApiDetailLevel ParseApiDetailLevel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return WebApiDetailLevel.None;
        if (Enum.TryParse<WebApiDetailLevel>(value, true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new InvalidOperationException($"Unsupported LLMS API detail level '{value}'. Expected None, Summary, or Full.");
    }

    internal static WebLlmsContentKind ParseLlmsContentKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return WebLlmsContentKind.Package;
        if (Enum.TryParse<WebLlmsContentKind>(value, true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new InvalidOperationException($"Unsupported LLMS content kind '{value}'. Expected Package or Site.");
    }

    internal static WebLlmsInstallCommandPolicy ParseLlmsInstallCommandPolicy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return WebLlmsInstallCommandPolicy.Declared;
        if (Enum.TryParse<WebLlmsInstallCommandPolicy>(value, true, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new InvalidOperationException(
            $"Unsupported LLMS install command policy '{value}'. Expected Declared, VerifiedCatalog, or None.");
    }

    internal static string[]? GetArrayOfStrings(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
                list.Add(item.GetString() ?? string.Empty);
            else if (item.ValueKind != JsonValueKind.Null)
                list.Add(item.ToString());
        }
        return list.Count == 0 ? null : list.ToArray();
    }

    internal static JsonElement[]? GetArrayOfObjects(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<JsonElement>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
                list.Add(item.Clone());
        }

        return list.Count == 0 ? null : list.ToArray();
    }

    internal static WebApiDocsSourceUrlMapping[] GetApiDocsSourceUrlMappings(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object || names is null || names.Length == 0)
            return Array.Empty<WebApiDocsSourceUrlMapping>();

        JsonElement array = default;
        var found = false;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (!element.TryGetProperty(name, out var candidate))
                continue;
            if (candidate.ValueKind != JsonValueKind.Array)
                continue;
            array = candidate;
            found = true;
            break;
        }

        if (!found)
            return Array.Empty<WebApiDocsSourceUrlMapping>();

        var results = new List<WebApiDocsSourceUrlMapping>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var pathPrefix = GetString(item, "pathPrefix") ?? GetString(item, "prefix");
            var urlPattern = GetString(item, "urlPattern") ?? GetString(item, "url") ?? GetString(item, "sourceUrl");
            var stripPathPrefix = GetBool(item, "stripPathPrefix") ?? GetBool(item, "stripPrefix") ?? false;
            if (string.IsNullOrWhiteSpace(pathPrefix) || string.IsNullOrWhiteSpace(urlPattern))
                continue;

            results.Add(new WebApiDocsSourceUrlMapping
            {
                PathPrefix = pathPrefix,
                UrlPattern = urlPattern,
                StripPathPrefix = stripPathPrefix
            });
        }

        return results.ToArray();
    }

    internal static WebSitemapEntry[] GetSitemapEntries(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return Array.Empty<WebSitemapEntry>();
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return Array.Empty<WebSitemapEntry>();

        var list = new List<WebSitemapEntry>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var path = GetString(item, "path") ?? GetString(item, "route") ?? GetString(item, "url");
            if (string.IsNullOrWhiteSpace(path)) continue;

            var alternates = new List<WebSitemapAlternate>();
            if (item.TryGetProperty("alternates", out var alternatesElement) &&
                alternatesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var alternate in alternatesElement.EnumerateArray())
                {
                    if (alternate.ValueKind != JsonValueKind.Object)
                        continue;
                    var hrefLang = GetString(alternate, "hrefLang") ?? GetString(alternate, "hreflang");
                    var altPath = GetString(alternate, "path") ?? GetString(alternate, "route");
                    var altUrl = GetString(alternate, "url") ?? GetString(alternate, "href");
                    if (string.IsNullOrWhiteSpace(hrefLang) ||
                        (string.IsNullOrWhiteSpace(altPath) && string.IsNullOrWhiteSpace(altUrl)))
                        continue;
                    alternates.Add(new WebSitemapAlternate
                    {
                        HrefLang = hrefLang,
                        Path = string.IsNullOrWhiteSpace(altPath) ? "/" : altPath,
                        Url = altUrl
                    });
                }
            }

            list.Add(new WebSitemapEntry
            {
                Path = path,
                Title = GetString(item, "title"),
                Description = GetString(item, "description"),
                Section = GetString(item, "section"),
                ChangeFrequency = GetString(item, "changefreq") ?? GetString(item, "changeFrequency"),
                Priority = GetString(item, "priority"),
                LastModified = GetString(item, "lastmod") ?? GetString(item, "lastModified"),
                Canonical = GetString(item, "canonical"),
                PublicationDate = GetString(item, "publicationDate") ?? GetString(item, "datePublished") ?? GetString(item, "publication-date"),
                NoIndex = GetBool(item, "noIndex") ?? GetBool(item, "noindex") ?? false,
                Alternates = alternates.ToArray(),
                ImageUrls = GetArrayOfStrings(item, "images") ?? Array.Empty<string>(),
                VideoUrls = GetArrayOfStrings(item, "videos") ?? Array.Empty<string>()
            });
        }
        return list.ToArray();
    }

    internal static string? ResolvePath(string baseDir, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Path.IsPathRooted(value) ? value : Path.Combine(baseDir, value);
    }

    internal static string ResolvePathWithinRoot(string baseDir, string? value, string defaultRelativePath)
    {
        var candidate = string.IsNullOrWhiteSpace(value)
            ? Path.Combine(baseDir, defaultRelativePath)
            : ResolvePath(baseDir, value);
        var resolved = Path.GetFullPath(candidate ?? Path.Combine(baseDir, defaultRelativePath));
        return PathContainment.EnsureWithin(
            baseDir,
            resolved,
            $"Path must resolve under pipeline root: {value}",
            PathRootMatch.ExcludeRoot,
            WebPipelineRunner.FileSystemPathComparison);
    }

    internal static bool TryGetObject(JsonElement source, string name, out JsonElement result)
    {
        if (source.ValueKind == JsonValueKind.Object &&
            source.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Object)
        {
            result = value;
            return true;
        }

        result = default;
        return false;
    }

    internal static void AddInputPaths(List<string> target, string? value)
    {
        if (target is null || string.IsNullOrWhiteSpace(value))
            return;
        foreach (var item in CliPatternHelper.SplitPatterns(value))
        {
            if (!string.IsNullOrWhiteSpace(item))
                target.Add(item);
        }
    }

    internal static void AddInputPaths(List<string> target, string[]? values)
    {
        if (target is null || values is null || values.Length == 0)
            return;
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            AddInputPaths(target, value);
        }
    }
}
