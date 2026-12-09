using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebApiDocsTask
{
    internal static JsonDocument CreateMergedApiDocsStepDocument(
        JsonElement parentStep,
        JsonElement input,
        Action<JsonObject>? transform = null)
    {
        var parentNode = JsonNode.Parse(parentStep.GetRawText()) as JsonObject
                         ?? throw new InvalidOperationException("apidocs batch parent step must be a JSON object.");
        parentNode.Remove("inputs");
        parentNode.Remove("entries");

        if (input.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("apidocs batch inputs must be JSON objects.");

        // A child overrides inherited copy regardless of which supported alias it uses.
        foreach (var (primary, alias) in new[] { ("indexLead", "index-lead"), ("indexDescription", "index-description") })
        {
            if (!input.TryGetProperty(primary, out _) && !input.TryGetProperty(alias, out _))
                continue;
            parentNode.Remove(primary);
            parentNode.Remove(alias);
        }

        foreach (var property in input.EnumerateObject())
            parentNode[property.Name] = JsonNode.Parse(property.Value.GetRawText());

        transform?.Invoke(parentNode);
        return JsonDocument.Parse(parentNode.ToJsonString());
    }

    private static string? GetApiSuiteString(JsonElement source, string primaryName, string aliasName)
    {
        var direct = GetString(source, primaryName) ?? GetString(source, aliasName);
        if (!string.IsNullOrWhiteSpace(direct))
            return direct;

        if (TryGetObject(source, "suite", out var suiteObject))
        {
            direct = GetString(suiteObject, primaryName) ?? GetString(suiteObject, aliasName);
            if (!string.IsNullOrWhiteSpace(direct))
                return direct;
        }

        if (TryGetObject(source, "apiSuite", out var apiSuiteObject) ||
            TryGetObject(source, "api-suite", out apiSuiteObject))
        {
            direct = GetString(apiSuiteObject, primaryName) ?? GetString(apiSuiteObject, aliasName);
            if (!string.IsNullOrWhiteSpace(direct))
                return direct;
        }

        return null;
    }

    private static WebApiDocsSuiteEntry[] GetApiSuiteEntries(JsonElement source)
    {
        var entries = new List<WebApiDocsSuiteEntry>();
        AddApiSuiteEntries(entries, GetArrayOfObjects(source, "suiteEntries"));
        AddApiSuiteEntries(entries, GetArrayOfObjects(source, "suite-entries"));

        if (TryGetObject(source, "suite", out var suiteObject))
            AddApiSuiteEntries(entries, GetArrayOfObjects(suiteObject, "entries"));

        if (TryGetObject(source, "apiSuite", out var apiSuiteObject) ||
            TryGetObject(source, "api-suite", out apiSuiteObject))
        {
            AddApiSuiteEntries(entries, GetArrayOfObjects(apiSuiteObject, "entries"));
        }

        return entries
            .Where(static entry => !string.IsNullOrWhiteSpace(entry.Label) && !string.IsNullOrWhiteSpace(entry.Href))
            .GroupBy(static entry => string.IsNullOrWhiteSpace(entry.Id) ? entry.Href : entry.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .OrderBy(static entry => entry.Order ?? int.MaxValue)
            .ThenBy(static entry => entry.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void AddApiSuiteEntries(List<WebApiDocsSuiteEntry> entries, JsonElement[]? items)
    {
        if (items is not { Length: > 0 })
            return;

        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var entry = new WebApiDocsSuiteEntry
            {
                Id = GetString(item, "id") ?? string.Empty,
                Label = GetString(item, "label") ?? GetString(item, "name") ?? string.Empty,
                Href = GetString(item, "href") ?? GetString(item, "url") ?? string.Empty,
                Summary = GetString(item, "summary") ?? GetString(item, "description"),
                Order = GetInt(item, "order")
            };
            if (!string.IsNullOrWhiteSpace(entry.Label) && !string.IsNullOrWhiteSpace(entry.Href))
                entries.Add(entry);
        }
    }

    private static ApiSuiteStepSpec? BuildApiSuiteSpec(JsonElement parentStep, JsonElement[] inputs)
    {
        if (inputs.Length <= 1)
            return null;

        var entries = GetApiSuiteEntries(parentStep).ToList();
        if (entries.Count == 0)
        {
            for (var index = 0; index < inputs.Length; index++)
            {
                var input = inputs[index];
                var href = GetString(input, "suiteHref") ??
                           GetString(input, "suite-href") ??
                           GetString(input, "baseUrl") ??
                           GetString(input, "base-url");
                if (string.IsNullOrWhiteSpace(href))
                    continue;

                entries.Add(new WebApiDocsSuiteEntry
                {
                    Id = GetApiSuiteInputId(input, index),
                    Label = GetString(input, "suiteLabel") ??
                            GetString(input, "suite-label") ??
                            GetString(input, "label") ??
                            GetString(input, "name") ??
                            GetString(input, "title") ??
                            GetString(input, "id") ??
                            $"API {index + 1}",
                    Href = href,
                    Summary = GetString(input, "suiteSummary") ??
                              GetString(input, "suite-summary") ??
                              GetString(input, "summary") ??
                              GetString(input, "description"),
                    Order = GetInt(input, "suiteOrder") ?? GetInt(input, "suite-order") ?? index
                });
            }
        }

        if (entries.Count <= 1)
            return null;

        return new ApiSuiteStepSpec
        {
            Title = GetApiSuiteString(parentStep, "suiteTitle", "suite-title"),
            HomeUrl = GetApiSuiteString(parentStep, "suiteHomeUrl", "suite-home-url"),
            HomeLabel = GetApiSuiteString(parentStep, "suiteHomeLabel", "suite-home-label"),
            Entries = entries
                .GroupBy(static entry => string.IsNullOrWhiteSpace(entry.Id) ? entry.Href : entry.Id, StringComparer.OrdinalIgnoreCase)
                .Select(static group => group.First())
                .OrderBy(static entry => entry.Order ?? int.MaxValue)
                .ThenBy(static entry => entry.Label, StringComparer.OrdinalIgnoreCase)
                .ToArray()
        };
    }

    private static string GetApiSuiteInputId(JsonElement input, int index)
    {
        var id = GetString(input, "suiteId") ??
                 GetString(input, "suite-id") ??
                 GetString(input, "id");
        if (!string.IsNullOrWhiteSpace(id))
            return id.Trim();

        id = GetString(input, "name") ?? GetString(input, "title");
        if (!string.IsNullOrWhiteSpace(id))
            return WebProjectCatalogTask.NormalizeSlug(id) ?? $"api-{index + 1}";

        return $"api-{index + 1}";
    }

    private static void ApplyApiSuiteToStepNode(JsonObject node, ApiSuiteStepSpec? suite, string currentId)
    {
        if (suite is null || node is null || suite.Entries.Count <= 1)
            return;

        SetJsonPropertyIfMissing(node, "suiteTitle", suite.Title);
        SetJsonPropertyIfMissing(node, "suiteHomeUrl", suite.HomeUrl);
        SetJsonPropertyIfMissing(node, "suiteHomeLabel", suite.HomeLabel);
        SetJsonPropertyIfMissing(node, "suiteCurrentId", currentId);
        if (!HasAnyJsonProperty(node, "suiteEntries", "suite-entries"))
            node["suiteEntries"] = BuildApiSuiteEntriesNode(suite.Entries);
    }

    private static bool HasAnyJsonProperty(JsonObject node, params string[] names)
    {
        foreach (var name in names)
        {
            if (node.ContainsKey(name))
                return true;
        }

        return false;
    }

    private static void SetJsonPropertyIfMissing(JsonObject node, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || HasAnyJsonProperty(node, name))
            return;

        node[name] = value;
    }

    internal static JsonArray BuildApiSuiteEntriesNode(IReadOnlyList<WebApiDocsSuiteEntry> entries)
    {
        var array = new JsonArray();
        foreach (var entry in entries ?? Array.Empty<WebApiDocsSuiteEntry>())
        {
            array.Add(new JsonObject
            {
                ["id"] = entry.Id,
                ["label"] = entry.Label,
                ["href"] = entry.Href,
                ["summary"] = entry.Summary,
                ["order"] = entry.Order
            });
        }

        return array;
    }

    private sealed class ApiSuiteStepSpec
    {
        public string? Title { get; init; }
        public string? HomeUrl { get; init; }
        public string? HomeLabel { get; init; }
        public IReadOnlyList<WebApiDocsSuiteEntry> Entries { get; init; } = Array.Empty<WebApiDocsSuiteEntry>();
    }
}
