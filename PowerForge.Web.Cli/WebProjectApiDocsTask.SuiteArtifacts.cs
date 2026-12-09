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
    private static string? WriteProjectApiSuiteSearch(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string suiteSearchPath,
        WebConsoleLogger? logger)
    {
        var items = new List<JsonObject>();
        foreach (var prepared in preparedInputs)
        {
            var searchPath = Path.Combine(prepared.OutputPath, "search.json");
            if (!File.Exists(searchPath))
            {
                logger?.Warn($"project-apidocs: suite search skipped missing file {searchPath}");
                continue;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(searchPath));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var node = JsonNode.Parse(item.GetRawText()) as JsonObject ?? new JsonObject();
                node["suiteEntryId"] = prepared.SuiteEntry.Id;
                node["suiteEntryLabel"] = prepared.SuiteEntry.Label;
                items.Add(node);
            }
        }

        var deduped = items
            .GroupBy(
                static item => item["url"]?.ToString() ?? item["slug"]?.ToString() ?? Guid.NewGuid().ToString("N"),
                StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .OrderBy(static item => item["suiteEntryLabel"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item["displayName"]?.ToString() ?? item["title"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (deduped.Length == 0)
            return null;

        var payload = new JsonObject
        {
            ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["suite"] = BuildProjectApiSuiteMetadataNode(suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries),
            ["itemCount"] = deduped.Length,
            ["items"] = new JsonArray(deduped.Cast<JsonNode?>().ToArray())
        };

        EnsureParentDirectory(suiteSearchPath);
        File.WriteAllText(
            suiteSearchPath,
            JsonSerializer.Serialize(payload, PowerForgeJson.Report));
        return suiteSearchPath;
    }

    private static string? WriteProjectApiSuiteXref(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        string suiteXrefMapPath,
        WebConsoleLogger? logger)
    {
        var inputs = preparedInputs
            .Select(static prepared => Path.Combine(prepared.OutputPath, "xrefmap.json"))
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (inputs.Length == 0)
            return null;

        var options = new WebXrefMergeOptions
        {
            OutputPath = suiteXrefMapPath,
            PreferLast = true,
            Recursive = false
        };
        options.Inputs.AddRange(inputs);
        var merge = WebXrefMapMerger.Merge(options);
        foreach (var warning in merge.Warnings)
            logger?.Warn($"project-apidocs: {warning}");
        return merge.OutputPath;
    }

    private static string? WriteProjectApiSuiteCoverage(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string suiteCoveragePath,
        WebConsoleLogger? logger)
    {
        var coverageDocuments = new List<(ProjectApiDocsPreparedInput Prepared, JsonDocument Document)>();
        try
        {
            foreach (var prepared in preparedInputs)
            {
                var coveragePath = Path.Combine(prepared.OutputPath, "coverage.json");
                if (!File.Exists(coveragePath))
                {
                    logger?.Warn($"project-apidocs: suite coverage skipped missing file {coveragePath}");
                    continue;
                }

                coverageDocuments.Add((prepared, JsonDocument.Parse(File.ReadAllText(coveragePath))));
            }

            if (coverageDocuments.Count == 0)
                return null;

            var payload = new JsonObject
            {
                ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                ["suite"] = BuildProjectApiSuiteMetadataNode(suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries),
                ["projectCount"] = coverageDocuments.Count,
                ["projects"] = new JsonArray(coverageDocuments.Select(item => BuildProjectCoverageProjectNode(item.Prepared, item.Document.RootElement, suiteCoveragePath)).Cast<JsonNode?>().ToArray()),
                ["types"] = BuildAggregatedCoverageGroup(coverageDocuments.Select(static item => item.Document.RootElement).ToArray(), "types"),
                ["members"] = BuildAggregatedMemberCoverageGroup(coverageDocuments.Select(static item => item.Document.RootElement).ToArray()),
                ["source"] = BuildAggregatedSourceCoverageGroup(coverageDocuments.Select(static item => item.Document.RootElement).ToArray()),
                ["powershell"] = BuildAggregatedPowerShellCoverageGroup(coverageDocuments.Select(static item => item.Document.RootElement).ToArray())
            };

            EnsureParentDirectory(suiteCoveragePath);
            File.WriteAllText(
                suiteCoveragePath,
                JsonSerializer.Serialize(payload, PowerForgeJson.Report));
            return suiteCoveragePath;
        }
        finally
        {
            foreach (var (_, document) in coverageDocuments)
                document.Dispose();
        }
    }

    private static string? WriteProjectApiSuiteRelatedContent(
        IReadOnlyList<ProjectApiDocsPreparedInput> preparedInputs,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string suiteRelatedContentPath,
        WebConsoleLogger? logger)
    {
        var items = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var prepared in preparedInputs)
        {
            if (prepared.RelatedContentManifestPaths is not { Count: > 0 })
                continue;

            var warnings = new List<string>();
            var entries = WebApiDocsGenerator.LoadRelatedContentManifestEntriesFromPaths(prepared.RelatedContentManifestPaths, warnings);
            foreach (var warning in warnings)
                logger?.Warn($"project-apidocs: {warning}");

            foreach (var entry in entries)
            {
                var title = WebProjectCatalogTask.NormalizeOptionalString(entry.Title);
                var url = WebProjectCatalogTask.NormalizeOptionalString(entry.Url);
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                    continue;

                var kind = WebProjectCatalogTask.NormalizeOptionalString(entry.Kind) ?? "guide";
                var dedupeKey = string.Join("|", prepared.SuiteEntry.Id, url, title, kind);
                if (!seen.Add(dedupeKey))
                    continue;

                var targets = entry.Targets
                    .Where(static target => !string.IsNullOrWhiteSpace(target))
                    .Select(static target => target.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(static target => target, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var node = new JsonObject
                {
                    ["title"] = title,
                    ["url"] = url,
                    ["summary"] = WebProjectCatalogTask.NormalizeOptionalString(entry.Summary),
                    ["kind"] = kind,
                    ["order"] = entry.Order,
                    ["targetCount"] = targets.Length,
                    ["suiteEntryId"] = prepared.SuiteEntry.Id,
                    ["suiteEntryLabel"] = prepared.SuiteEntry.Label
                };
                if (targets.Length > 0)
                    node["targets"] = new JsonArray(targets.Select(static target => (JsonNode?)target).ToArray());

                items.Add(node);
            }
        }

        var ordered = items
            .OrderBy(static item => item["suiteEntryLabel"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(static item => item["order"]?.GetValue<int?>() ?? int.MaxValue)
            .ThenBy(static item => item["title"]?.ToString(), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (ordered.Length == 0)
            return null;

        var payload = new JsonObject
        {
            ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["suite"] = BuildProjectApiSuiteMetadataNode(suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries),
            ["itemCount"] = ordered.Length,
            ["items"] = new JsonArray(ordered.Cast<JsonNode?>().ToArray())
        };

        EnsureParentDirectory(suiteRelatedContentPath);
        File.WriteAllText(
            suiteRelatedContentPath,
            JsonSerializer.Serialize(payload, PowerForgeJson.Report));
        return suiteRelatedContentPath;
    }

    private static string? WriteProjectApiSuiteNarrative(
        IReadOnlyList<string> suiteNarrativeManifestPaths,
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries,
        string suiteNarrativePath,
        WebConsoleLogger? logger)
    {
        if (suiteNarrativeManifestPaths is not { Count: > 0 })
            return null;

        var suiteEntryMap = (suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>())
            .Where(static entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id))
            .GroupBy(static entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
        var sections = new List<ProjectApiSuiteNarrativeSection>();
        string? narrativeSummary = null;
        var sectionOrder = 0;

        foreach (var rawPath in suiteNarrativeManifestPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (!File.Exists(fullPath))
            {
                logger?.Warn($"project-apidocs: suite narrative manifest was not found: {fullPath}");
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(fullPath));
                var root = document.RootElement;
                if (string.IsNullOrWhiteSpace(narrativeSummary))
                {
                    narrativeSummary = WebProjectCatalogTask.NormalizeOptionalString(
                        GetString(root, "summary") ??
                        GetString(root, "description") ??
                        GetString(root, "lead"));
                }

                var sectionElements = EnumerateSuiteNarrativeSectionElements(root);
                foreach (var sectionElement in sectionElements)
                {
                    var section = ParseProjectApiSuiteNarrativeSection(sectionElement, fullPath, sectionOrder, suiteEntryMap, logger);
                    if (section is null || section.Items.Count == 0)
                        continue;

                    AddProjectApiSuiteNarrativeSection(sections, section);
                    sectionOrder++;
                }
            }
            catch (Exception ex)
            {
                logger?.Warn($"project-apidocs: suite narrative manifest '{fullPath}' failed to load ({ex.GetType().Name}: {ex.Message})");
            }
        }

        var orderedSections = sections
            .OrderBy(static section => section.Order)
            .ThenBy(static section => section.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (orderedSections.Length == 0)
            return null;

        var narrativeItems = orderedSections
            .SelectMany(static section => section.Items)
            .ToArray();
        var coveredSuiteEntryIds = narrativeItems
            .SelectMany(static item => item.SuiteEntryIds)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var uncoveredSuiteEntries = (suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>())
            .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id) && !coveredSuiteEntryIds.Contains(entry.Id, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var coveredSuiteEntryCount = (suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>())
            .Count(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id) && coveredSuiteEntryIds.Contains(entry.Id, StringComparer.OrdinalIgnoreCase));
        var totalSuiteEntryCount = (suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>())
            .Count(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id));
        var itemsWithAudience = narrativeItems.Count(static item => !string.IsNullOrWhiteSpace(item.Audience));
        var itemsWithEstimatedTime = narrativeItems.Count(static item => !string.IsNullOrWhiteSpace(item.EstimatedTime));

        var payload = new JsonObject
        {
            ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["suite"] = BuildProjectApiSuiteMetadataNode(suiteTitle, suiteHomeUrl, suiteHomeLabel, suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>()),
            ["summary"] = narrativeSummary,
            ["content"] = new JsonObject
            {
                ["summaryPresent"] = !string.IsNullOrWhiteSpace(narrativeSummary),
                ["itemsWithAudience"] = new JsonObject
                {
                    ["total"] = narrativeItems.Length,
                    ["covered"] = itemsWithAudience,
                    ["percent"] = narrativeItems.Length == 0 ? 0d : Math.Round(itemsWithAudience * 100d / narrativeItems.Length, 2, MidpointRounding.AwayFromZero)
                },
                ["itemsWithEstimatedTime"] = new JsonObject
                {
                    ["total"] = narrativeItems.Length,
                    ["covered"] = itemsWithEstimatedTime,
                    ["percent"] = narrativeItems.Length == 0 ? 0d : Math.Round(itemsWithEstimatedTime * 100d / narrativeItems.Length, 2, MidpointRounding.AwayFromZero)
                }
            },
            ["coverage"] = new JsonObject
            {
                ["suiteEntries"] = new JsonObject
                {
                    ["total"] = totalSuiteEntryCount,
                    ["covered"] = coveredSuiteEntryCount,
                    ["uncoveredCount"] = uncoveredSuiteEntries.Length,
                    ["percent"] = totalSuiteEntryCount == 0 ? 100d : Math.Round(coveredSuiteEntryCount * 100d / totalSuiteEntryCount, 2, MidpointRounding.AwayFromZero),
                    ["coveredIds"] = new JsonArray(coveredSuiteEntryIds.Select(static value => (JsonNode?)value).ToArray()),
                    ["uncoveredIds"] = new JsonArray(uncoveredSuiteEntries.Select(static entry => (JsonNode?)entry.Id).ToArray()),
                    ["uncoveredLabels"] = new JsonArray(uncoveredSuiteEntries.Select(static entry => (JsonNode?)entry.Label).ToArray())
                }
            },
            ["sectionCount"] = orderedSections.Length,
            ["itemCount"] = narrativeItems.Length,
            ["sections"] = new JsonArray(orderedSections.Select(BuildProjectApiSuiteNarrativeSectionNode).Cast<JsonNode?>().ToArray())
        };

        EnsureParentDirectory(suiteNarrativePath);
        File.WriteAllText(
            suiteNarrativePath,
            JsonSerializer.Serialize(payload, PowerForgeJson.Report));
        return suiteNarrativePath;
    }

    private static IReadOnlyList<JsonElement> EnumerateSuiteNarrativeSectionElements(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().ToArray();

        if (root.ValueKind != JsonValueKind.Object)
            return Array.Empty<JsonElement>();

        foreach (var propertyName in new[] { "sections", "items", "entries", "links" })
        {
            if (root.TryGetProperty(propertyName, out var property))
            {
                if (property.ValueKind == JsonValueKind.Array)
                {
                    if (string.Equals(propertyName, "sections", StringComparison.OrdinalIgnoreCase))
                        return property.EnumerateArray().ToArray();

                    return new[] { root };
                }
            }
        }

        return Array.Empty<JsonElement>();
    }

    private static ProjectApiSuiteNarrativeSection? ParseProjectApiSuiteNarrativeSection(
        JsonElement element,
        string sourcePath,
        int order,
        IReadOnlyDictionary<string, WebApiDocsSuiteEntry> suiteEntryMap,
        WebConsoleLogger? logger)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            logger?.Warn($"project-apidocs: suite narrative manifest '{Path.GetFileName(sourcePath)}' contains a non-object section that was ignored.");
            return null;
        }

        var isImplicitSection = !element.TryGetProperty("items", out _) &&
                                !element.TryGetProperty("entries", out _) &&
                                !element.TryGetProperty("links", out _);
        var title = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "title") ?? GetString(element, "name") ?? GetString(element, "label"));
        var summary = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "summary") ?? GetString(element, "description"));
        if (string.IsNullOrWhiteSpace(title))
            title = isImplicitSection ? "Start Here" : $"Section {order + 1}";

        var itemElements = isImplicitSection
            ? new[] { element }
            : EnumerateSuiteNarrativeItemElements(element);
        var items = new List<ProjectApiSuiteNarrativeItem>();
        var itemOrder = 0;
        foreach (var itemElement in itemElements)
        {
            var item = ParseProjectApiSuiteNarrativeItem(itemElement, sourcePath, itemOrder, suiteEntryMap, logger);
            if (item is null)
                continue;

            items.Add(item);
            itemOrder++;
        }

        if (items.Count == 0)
            return null;

        var id = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "id")) ?? WebProjectCatalogTask.NormalizeSlug(title) ?? $"section-{order + 1}";
        return new ProjectApiSuiteNarrativeSection
        {
            Id = id,
            Title = title,
            Summary = summary,
            Order = GetInt(element, "order") ?? order,
            Items = items
                .OrderBy(static item => item.Order)
                .ThenBy(static item => item.Title, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static IReadOnlyList<JsonElement> EnumerateSuiteNarrativeItemElements(JsonElement section)
    {
        foreach (var propertyName in new[] { "items", "entries", "links" })
        {
            if (section.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Array)
                return property.EnumerateArray().ToArray();
        }

        return Array.Empty<JsonElement>();
    }

    private static ProjectApiSuiteNarrativeItem? ParseProjectApiSuiteNarrativeItem(
        JsonElement element,
        string sourcePath,
        int order,
        IReadOnlyDictionary<string, WebApiDocsSuiteEntry> suiteEntryMap,
        WebConsoleLogger? logger)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            logger?.Warn($"project-apidocs: suite narrative manifest '{Path.GetFileName(sourcePath)}' contains a non-object item that was ignored.");
            return null;
        }

        var title = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "title") ?? GetString(element, "name") ?? GetString(element, "label"));
        var url = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "url") ?? GetString(element, "href") ?? GetString(element, "link"));
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
        {
            logger?.Warn($"project-apidocs: suite narrative manifest '{Path.GetFileName(sourcePath)}' contains an item missing title/url and it was ignored.");
            return null;
        }

        var suiteEntryIds = ResolveSuiteNarrativeEntryIds(element, suiteEntryMap, logger, sourcePath);
        return new ProjectApiSuiteNarrativeItem
        {
            Title = title,
            Url = url,
            Summary = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "summary") ?? GetString(element, "description")),
            Kind = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "kind") ?? GetString(element, "type")) ?? "guide",
            Audience = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "audience")),
            EstimatedTime = WebProjectCatalogTask.NormalizeOptionalString(GetString(element, "estimatedTime") ?? GetString(element, "estimated-time") ?? GetString(element, "duration")),
            Order = GetInt(element, "order") ?? order,
            SuiteEntryIds = suiteEntryIds.ToArray(),
            SuiteEntryLabels = suiteEntryIds
                .Where(suiteEntryMap.ContainsKey)
                .Select(id => suiteEntryMap[id].Label)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
        };
    }

    private static IReadOnlyList<string> ResolveSuiteNarrativeEntryIds(
        JsonElement element,
        IReadOnlyDictionary<string, WebApiDocsSuiteEntry> suiteEntryMap,
        WebConsoleLogger? logger,
        string sourcePath)
    {
        var ids = new List<string>();

        var scalar = WebProjectCatalogTask.NormalizeOptionalString(
            GetString(element, "suiteEntryId") ??
            GetString(element, "suite-entry-id") ??
            GetString(element, "project"));
        if (!string.IsNullOrWhiteSpace(scalar))
            ids.Add(scalar);

        var arrays = new[]
        {
            GetArrayOfStrings(element, "suiteEntryIds"),
            GetArrayOfStrings(element, "suite-entry-ids"),
            GetArrayOfStrings(element, "suiteEntries"),
            GetArrayOfStrings(element, "suite-entries"),
            GetArrayOfStrings(element, "projects")
        };
        foreach (var array in arrays)
        {
            if (array is null)
                continue;

            ids.AddRange(array.Where(static value => !string.IsNullOrWhiteSpace(value)));
        }

        var resolved = ids
            .Select(static id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var id in resolved)
        {
            if (!suiteEntryMap.ContainsKey(id))
                logger?.Warn($"project-apidocs: suite narrative manifest '{Path.GetFileName(sourcePath)}' references unknown suite entry '{id}'.");
        }

        return resolved;
    }

    private static void AddProjectApiSuiteNarrativeSection(
        List<ProjectApiSuiteNarrativeSection> sections,
        ProjectApiSuiteNarrativeSection section)
    {
        var existing = sections.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, section.Id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(candidate.Title, section.Title, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            sections.Add(section);
            return;
        }

        if (string.IsNullOrWhiteSpace(existing.Summary) && !string.IsNullOrWhiteSpace(section.Summary))
            existing.Summary = section.Summary;
        existing.Order = Math.Min(existing.Order, section.Order);
        foreach (var item in section.Items)
        {
            var duplicate = existing.Items.Any(existingItem =>
                string.Equals(existingItem.Title, item.Title, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existingItem.Url, item.Url, StringComparison.OrdinalIgnoreCase));
            if (!duplicate)
                existing.Items.Add(item);
        }
    }

    private static JsonObject BuildProjectApiSuiteNarrativeSectionNode(ProjectApiSuiteNarrativeSection section)
    {
        return new JsonObject
        {
            ["id"] = section.Id,
            ["title"] = section.Title,
            ["summary"] = section.Summary,
            ["order"] = section.Order,
            ["itemCount"] = section.Items.Count,
            ["items"] = new JsonArray(section.Items
                .OrderBy(static item => item.Order)
                .ThenBy(static item => item.Title, StringComparer.OrdinalIgnoreCase)
                .Select(static item => (JsonNode?)new JsonObject
                {
                    ["title"] = item.Title,
                    ["url"] = item.Url,
                    ["summary"] = item.Summary,
                    ["kind"] = item.Kind,
                    ["audience"] = item.Audience,
                    ["estimatedTime"] = item.EstimatedTime,
                    ["order"] = item.Order,
                    ["suiteEntryIds"] = new JsonArray(item.SuiteEntryIds.Select(static value => (JsonNode?)value).ToArray()),
                    ["suiteEntryLabels"] = new JsonArray(item.SuiteEntryLabels.Select(static value => (JsonNode?)value).ToArray())
                })
                .ToArray())
        };
    }

    private static JsonObject BuildProjectApiSuiteMetadataNode(
        string? suiteTitle,
        string? suiteHomeUrl,
        string? suiteHomeLabel,
        IReadOnlyList<WebApiDocsSuiteEntry> suiteEntries)
    {
        return new JsonObject
        {
            ["title"] = suiteTitle,
            ["homeUrl"] = suiteHomeUrl,
            ["homeLabel"] = suiteHomeLabel,
            ["entryCount"] = suiteEntries?.Count ?? 0,
            ["entries"] = WebPipelineRunner.BuildApiSuiteEntriesNode(suiteEntries ?? Array.Empty<WebApiDocsSuiteEntry>())
        };
    }
}
