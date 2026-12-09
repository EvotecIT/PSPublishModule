using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

/// <summary>Resolves project source folders from step path candidates; shared by the project docs sync and project API docs steps.</summary>
internal static class WebProjectSourcePaths
{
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

    internal static string GetExpectedProjectSourcePath(string sourcesRoot, string slug, IReadOnlyList<string> candidates)
    {
        var candidate = candidates.Count > 0 ? candidates[0] : "Docs";
        return BuildProjectSourcePath(sourcesRoot, slug, candidate);
    }

    internal static string BuildProjectSourcePath(string sourcesRoot, string slug, string relativeOrAbsolutePath)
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

    private static void AddPathCandidate(ICollection<string> values, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var normalized = value.Trim();
        if (normalized.Length == 0)
            return;

        values.Add(normalized);
    }
}
