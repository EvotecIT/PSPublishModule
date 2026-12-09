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
    private static void CopyDirectory(string sourceRoot, string destinationRoot)
    {
        Directory.CreateDirectory(destinationRoot);
        foreach (var filePath in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceRoot, filePath);
            var destination = Path.Combine(destinationRoot, relative);
            var destinationDirectory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(destinationDirectory))
                Directory.CreateDirectory(destinationDirectory);
            File.Copy(filePath, destination, overwrite: true);
        }
    }

    internal static string ResolveExistingProjectSourcePath(string sourcesRoot, string slug, IReadOnlyList<string> candidates)
    {
        foreach (var candidate in candidates)
        {
            var resolved = BuildProjectSourcePath(sourcesRoot, slug, candidate);
            if (Directory.Exists(resolved))
                return resolved;
        }

        return GetExpectedProjectSourcePath(sourcesRoot, slug, candidates);
    }

    private static string GetExpectedProjectSourcePath(string sourcesRoot, string slug, IReadOnlyList<string> candidates)
    {
        var candidate = candidates.Count > 0 ? candidates[0] : "Docs";
        return BuildProjectSourcePath(sourcesRoot, slug, candidate);
    }

    private static string BuildProjectSourcePath(string sourcesRoot, string slug, string relativeOrAbsolutePath)
    {
        if (Path.IsPathRooted(relativeOrAbsolutePath))
            return Path.GetFullPath(relativeOrAbsolutePath);

        var normalized = relativeOrAbsolutePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(sourcesRoot, slug, normalized));
    }

    internal static IReadOnlyList<string> ResolvePathCandidates(
        JsonElement step,
        IReadOnlyList<string> arrayKeys,
        IReadOnlyList<string> scalarKeys,
        IReadOnlyList<string> defaults)
    {
        var values = new List<string>();

        foreach (var arrayKey in arrayKeys)
        {
            var arrayValues = GetArrayOfStrings(step, arrayKey);
            if (arrayValues is null)
                continue;

            foreach (var value in arrayValues)
                AddPathCandidate(values, value);
        }

        foreach (var scalarKey in scalarKeys)
        {
            var value = GetString(step, scalarKey);
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var tokens = value.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var token in tokens)
                AddPathCandidate(values, token);
        }

        if (values.Count == 0)
        {
            foreach (var fallback in defaults)
                AddPathCandidate(values, fallback);
        }

        return values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static HashSet<string> ResolveProjectDocsProjectFilter(JsonElement step)
    {
        var selected = WebProjectCatalogTask.ParseTokenSet(
            GetString(step, "projects") ??
            GetString(step, "project") ??
            GetString(step, "projectSlugs") ??
            GetString(step, "project-slugs"));

        foreach (var key in new[] { "projects", "projectSlugs", "project-slugs" })
        {
            var values = GetArrayOfStrings(step, key);
            if (values is null)
                continue;

            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    selected.Add(value.Trim());
            }
        }

        if (selected.Count == 0)
            return selected;

        return selected
            .Select(WebProjectCatalogTask.NormalizeSlug)
            .Where(static slug => !string.IsNullOrWhiteSpace(slug))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static void AddPathCandidate(ICollection<string> values, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var normalized = value.Trim();
        if (normalized.Length == 0)
            return;

        values.Add(normalized);
    }

    private static string NormalizeRelativePathSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var normalized = value.Trim()
            .Replace('\\', '/')
            .Trim('/');
        if (normalized.Length == 0)
            return string.Empty;
        if (normalized.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException($"project-docs-sync section folder cannot contain '..': {value}");
        if (Path.IsPathRooted(normalized))
            throw new InvalidOperationException($"project-docs-sync section folder must be relative: {value}");

        return normalized.Replace('/', Path.DirectorySeparatorChar);
    }
}
