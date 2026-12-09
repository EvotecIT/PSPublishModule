using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebProjectApiDocsTask
{
    private static JsonObject BuildProjectCoverageProjectNode(ProjectApiDocsPreparedInput prepared, JsonElement root, string suiteCoveragePath)
    {
        var projectCoveragePath = Path.Combine(prepared.OutputPath, "coverage.json");
        return new JsonObject
        {
            ["id"] = prepared.SuiteEntry.Id,
            ["label"] = prepared.SuiteEntry.Label,
            ["coveragePath"] = BuildSuiteArtifactRelativePath(suiteCoveragePath, projectCoveragePath),
            ["typeCount"] = ReadIntByPath(root, "types.count"),
            ["memberCount"] = ReadIntByPath(root, "members.count"),
            ["commandCount"] = ReadIntByPath(root, "powershell.commandCount")
        };
    }

    private static JsonObject BuildAggregatedCoverageGroup(IReadOnlyList<JsonElement> roots, string groupName)
    {
        if (string.Equals(groupName, "types", StringComparison.OrdinalIgnoreCase))
        {
            var missingQuickStart = MergeStringListByPath(roots, 100, "types.quickStartMissingRelatedContent.types");
            return new JsonObject
            {
                ["count"] = SumIntByPath(roots, "types.count"),
                ["summary"] = BuildMergedCoveragePercent(roots, "types.summary"),
                ["remarks"] = BuildMergedCoveragePercent(roots, "types.remarks"),
                ["codeExamples"] = BuildMergedCoveragePercent(roots, "types.codeExamples"),
                ["relatedContent"] = BuildMergedCoveragePercent(roots, "types.relatedContent"),
                ["quickStartRelatedContent"] = BuildMergedCoveragePercent(roots, "types.quickStartRelatedContent"),
                ["quickStartMissingRelatedContent"] = new JsonObject
                {
                    ["count"] = SumIntByPath(roots, "types.quickStartMissingRelatedContent.count"),
                    ["types"] = new JsonArray(missingQuickStart.Select(static item => (JsonNode?)item).ToArray())
                }
            };
        }

        return new JsonObject();
    }

    private static JsonObject BuildAggregatedMemberCoverageGroup(IReadOnlyList<JsonElement> roots)
    {
        return new JsonObject
        {
            ["count"] = SumIntByPath(roots, "members.count"),
            ["summary"] = BuildMergedCoveragePercent(roots, "members.summary"),
            ["codeExamples"] = BuildMergedCoveragePercent(roots, "members.codeExamples"),
            ["relatedContent"] = BuildMergedCoveragePercent(roots, "members.relatedContent")
        };
    }

    private static JsonObject BuildAggregatedSourceCoverageGroup(IReadOnlyList<JsonElement> roots)
    {
        return new JsonObject
        {
            ["types"] = BuildMergedSourceCoverageNode(roots, "source.types"),
            ["members"] = BuildMergedSourceCoverageNode(roots, "source.members"),
            ["powershell"] = BuildMergedSourceCoverageNode(roots, "source.powershell")
        };
    }

    private static JsonObject BuildAggregatedPowerShellCoverageGroup(IReadOnlyList<JsonElement> roots)
    {
        return new JsonObject
        {
            ["commandCount"] = SumIntByPath(roots, "powershell.commandCount"),
            ["summary"] = BuildMergedCoveragePercent(roots, "powershell.summary"),
            ["remarks"] = BuildMergedCoveragePercent(roots, "powershell.remarks"),
            ["codeExamples"] = BuildMergedCoveragePercent(roots, "powershell.codeExamples"),
            ["authoredHelpCodeExamples"] = BuildMergedCoveragePercent(roots, "powershell.authoredHelpCodeExamples"),
            ["importedScriptCodeExamples"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptCodeExamples"),
            ["generatedFallbackCodeExamples"] = BuildMergedCoveragePercent(roots, "powershell.generatedFallbackCodeExamples"),
            ["generatedFallbackOnlyExamples"] = BuildMergedCoveragePercent(roots, "powershell.generatedFallbackOnlyExamples"),
            ["importedScriptPlaybackMedia"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMedia"),
            ["importedScriptPlaybackMediaWithPoster"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMediaWithPoster"),
            ["importedScriptPlaybackMediaWithoutPoster"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMediaWithoutPoster"),
            ["importedScriptPlaybackMediaUnsupportedSidecars"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMediaUnsupportedSidecars"),
            ["importedScriptPlaybackMediaOversizedAssets"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMediaOversizedAssets"),
            ["importedScriptPlaybackMediaStaleAssets"] = BuildMergedCoveragePercent(roots, "powershell.importedScriptPlaybackMediaStaleAssets"),
            ["parameters"] = BuildMergedCoveragePercent(roots, "powershell.parameters"),
            ["commandsMissingCodeExamples"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsMissingCodeExamples")),
            ["commandsUsingAuthoredHelpCodeExamples"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingAuthoredHelpCodeExamples")),
            ["commandsUsingImportedScriptCodeExamples"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptCodeExamples")),
            ["commandsUsingGeneratedFallbackCodeExamples"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingGeneratedFallbackCodeExamples")),
            ["commandsUsingGeneratedFallbackOnlyExamples"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingGeneratedFallbackOnlyExamples")),
            ["commandsUsingImportedScriptPlaybackMedia"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptPlaybackMedia")),
            ["commandsUsingImportedScriptPlaybackMediaWithoutPoster"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptPlaybackMediaWithoutPoster")),
            ["commandsUsingImportedScriptPlaybackMediaUnsupportedSidecars"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptPlaybackMediaUnsupportedSidecars")),
            ["commandsUsingImportedScriptPlaybackMediaOversizedAssets"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptPlaybackMediaOversizedAssets")),
            ["commandsUsingImportedScriptPlaybackMediaStaleAssets"] = BuildJsonArray(MergeStringListByPath(roots, 100, "powershell.commandsUsingImportedScriptPlaybackMediaStaleAssets"))
        };
    }

    private static JsonObject BuildMergedSourceCoverageNode(IReadOnlyList<JsonElement> roots, string basePath)
    {
        return new JsonObject
        {
            ["count"] = SumIntByPath(roots, $"{basePath}.count"),
            ["path"] = BuildMergedCoveragePercent(roots, $"{basePath}.path"),
            ["urlPresent"] = BuildMergedCoveragePercent(roots, $"{basePath}.urlPresent"),
            ["url"] = BuildMergedCoveragePercent(roots, $"{basePath}.url"),
            ["invalidUrl"] = BuildCountAndSamplesNode(roots, $"{basePath}.invalidUrl"),
            ["unresolvedTemplateToken"] = BuildCountAndSamplesNode(roots, $"{basePath}.unresolvedTemplateToken"),
            ["repoMismatchHints"] = BuildCountAndSamplesNode(roots, $"{basePath}.repoMismatchHints")
        };
    }

    private static JsonObject BuildMergedCoveragePercent(IReadOnlyList<JsonElement> roots, string basePath)
    {
        var covered = SumIntByPath(roots, $"{basePath}.covered");
        var total = SumIntByPath(roots, $"{basePath}.total");
        var percent = total <= 0 ? 100d : Math.Round((covered * 100d) / total, 2, MidpointRounding.AwayFromZero);
        return new JsonObject
        {
            ["covered"] = covered,
            ["total"] = total,
            ["percent"] = percent
        };
    }

    private static JsonObject BuildCountAndSamplesNode(IReadOnlyList<JsonElement> roots, string basePath)
    {
        var samples = MergeStringListByPath(roots, 24, $"{basePath}.samples");
        return new JsonObject
        {
            ["count"] = SumIntByPath(roots, $"{basePath}.count"),
            ["samples"] = BuildJsonArray(samples)
        };
    }

    private static int SumIntByPath(IReadOnlyList<JsonElement> roots, string path)
        => roots.Sum(root => ReadIntByPath(root, path));

    private static int ReadIntByPath(JsonElement root, string path)
    {
        if (!TryGetJsonElementByPath(root, path, out var value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var intValue))
            return intValue;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out intValue))
            return intValue;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var doubleValue))
            return (int)Math.Round(doubleValue, MidpointRounding.AwayFromZero);
        return 0;
    }

    private static bool TryGetJsonBoolByPath(JsonElement root, string path, out bool value)
    {
        value = false;
        if (!TryGetJsonElementByPath(root, path, out var element))
            return false;
        if (element.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }
        if (element.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }
        if (element.ValueKind == JsonValueKind.String && bool.TryParse(element.GetString(), out value))
            return true;
        return false;
    }

    private static string[] MergeStringListByPath(IReadOnlyList<JsonElement> roots, int limit, string path)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!TryGetJsonElementByPath(root, path, out var element) || element.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in element.EnumerateArray())
            {
                var value = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                values.Add(value.Trim());
            }
        }

        return values
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToArray();
    }

    private static JsonArray BuildJsonArray(IReadOnlyList<string> values)
        => new(values.Select(static value => (JsonNode?)value).ToArray());

    private static bool TryGetJsonElementByPath(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
                return false;
        }

        return true;
    }

    private static void EnsureParentDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
    }

    private static string? BuildSuiteArtifactRelativePath(string manifestPath, string? artifactPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || string.IsNullOrWhiteSpace(artifactPath))
            return null;

        var manifestDirectory = Path.GetDirectoryName(manifestPath);
        if (string.IsNullOrWhiteSpace(manifestDirectory))
            return null;

        var relative = Path.GetRelativePath(manifestDirectory, artifactPath)
            .Replace('\\', '/');
        if (!relative.StartsWith(".", StringComparison.Ordinal))
            relative = "./" + relative;
        return relative;
    }

    private static string? BuildRelativeApiArtifactUrl(string apiOutputPath, string? artifactPath)
    {
        if (string.IsNullOrWhiteSpace(apiOutputPath) || string.IsNullOrWhiteSpace(artifactPath))
            return null;

        var relative = Path.GetRelativePath(apiOutputPath, artifactPath)
            .Replace('\\', '/');
        if (!relative.StartsWith(".", StringComparison.Ordinal))
            relative = "./" + relative;
        return relative;
    }

    private static string BuildSuiteArtifactsSummary(ProjectApiSuiteArtifacts? artifacts)
    {
        if (artifacts is null)
            return string.Empty;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(artifacts.SearchPath))
            parts.Add($"suite-search={Path.GetFileName(artifacts.SearchPath)}");
        if (!string.IsNullOrWhiteSpace(artifacts.XrefMapPath))
            parts.Add($"suite-xref={Path.GetFileName(artifacts.XrefMapPath)}");
        if (!string.IsNullOrWhiteSpace(artifacts.CoveragePath))
            parts.Add($"suite-coverage={Path.GetFileName(artifacts.CoveragePath)}");
        if (!string.IsNullOrWhiteSpace(artifacts.RelatedContentPath))
            parts.Add($"suite-guides={Path.GetFileName(artifacts.RelatedContentPath)}");
        if (!string.IsNullOrWhiteSpace(artifacts.NarrativePath))
            parts.Add($"suite-narrative={Path.GetFileName(artifacts.NarrativePath)}");
        return parts.Count == 0 ? string.Empty : "; " + string.Join("; ", parts);
    }
}
