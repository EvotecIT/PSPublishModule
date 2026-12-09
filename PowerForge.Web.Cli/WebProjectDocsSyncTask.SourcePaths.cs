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
