using PowerForge;
using PowerForge.Cli;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static partial class Program
{
    /// <summary>
    /// Reads a census baseline and resolves its relative product paths against the baseline directory,
    /// so products match regardless of the working directory.
    /// </summary>
    private static PowerShellCompilationCensusResult? DeserializePortableCensusBaseline(string json, string baselineDirectory)
    {
        var root = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        if (root is JsonObject values && values["products"] is JsonArray products)
        {
            foreach (var product in products.OfType<JsonObject>())
            {
                if (product["path"] is JsonValue value &&
                    value.TryGetValue<string>(out var path) &&
                    !string.IsNullOrWhiteSpace(path) &&
                    !Path.IsPathFullyQualified(path))
                    product["path"] = Path.GetFullPath(path, baselineDirectory);
            }
        }

        return root.Deserialize(CliJson.Context.PowerShellCompilationCensusResult);
    }

    /// <summary>
    /// Serializes a census so the same sources give the same baseline on every computer: paths below the
    /// baseline directory are written relative to it, and the measured analysis time is written as zero.
    /// </summary>
    private static string SerializePortableCensusBaseline(PowerShellCompilationCensusResult result, string baselineDirectory)
    {
        var root = JsonSerializer.SerializeToNode(result, CliJson.Context.PowerShellCompilationCensusResult)!;
        MakePortable(root);
        return root.ToJsonString();

        void MakePortable(JsonNode? node)
        {
            if (node is JsonArray items)
            {
                foreach (var item in items) MakePortable(item);
                return;
            }

            if (node is not JsonObject values) return;
            foreach (var property in values.ToArray())
            {
                if (property.Key == "analysisMilliseconds")
                    values[property.Key] = 0;
                else if (property.Key is "path" or "sourcePath" && property.Value is JsonValue value)
                    values[property.Key] = MakeRelative(value.GetValue<string>());
                else
                    MakePortable(property.Value);
            }
        }

        string MakeRelative(string path)
        {
            if (!Path.IsPathFullyQualified(path)) return path;
            var relative = Path.GetRelativePath(baselineDirectory, path);
            return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)
                ? path
                : relative.Replace(Path.DirectorySeparatorChar, '/');
        }
    }
}
