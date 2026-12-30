using System.Collections.Generic;
using OfficeIMO;
using OfficeIMO.Yaml;

namespace PowerForge.Web;

/// <summary>
/// Reads YAML the way website content expects it: values keep the text the author wrote, so
/// <c>version: 1.10</c> stays <c>1.10</c>. Only empty values, <c>~</c> and <c>null</c> become null.
/// </summary>
internal static class WebYaml
{
    private static readonly YamlSerializerOptions ModelOptions = new()
    {
        PropertyNamingPolicy = OfficeNamingPolicy.CamelCase,
        // YAML 1.1 lets flags accept yes/no/on/off. String properties keep their text under every schema.
        ReaderOptions = new YamlReaderOptions { Schema = YamlSchema.Yaml11 }
    };

    /// <summary>Reads a single document as strings, lists, dictionaries and nulls.</summary>
    internal static object? ReadValue(string yaml)
    {
        using var document = YamlDocument.Parse(yaml);
        if (document.Documents.Count > 1)
            throw new FormatException("Expected one YAML document but found " + document.Documents.Count + ".");
        return document.Documents.Count == 0 ? null : ToValue(document.Documents[0].Root);
    }

    /// <summary>Reads a document into a model with camel-case keys. Unknown keys are ignored.</summary>
    internal static T? ReadModel<T>(string yaml) => YamlSerializer.Deserialize<T>(yaml, ModelOptions);

    private static object? ToValue(YamlNode node)
    {
        // "!" starts a tag. Fail instead of dropping it, so text such as "title: !Important news" keeps its first word.
        if (node.Tag is { } tag && !tag.StartsWith("tag:yaml.org,2002:", StringComparison.Ordinal))
            throw new FormatException("The YAML tag '" + tag + "' is not supported.");

        switch (node)
        {
            case YamlAlias alias:
                return ToValue(alias.Target);
            case YamlMapping mapping:
                var map = new Dictionary<string, object?>(mapping.Count);
                foreach (var entry in mapping)
                    map[ToValue(entry.Key) as string ?? entry.Key.ToString() ?? string.Empty] = ToValue(entry.Value);
                return map;
            case YamlSequence sequence:
                var items = new List<object?>(sequence.Count);
                foreach (var item in sequence)
                    items.Add(ToValue(item));
                return items;
            default:
                return node.IsNull ? null : node.AsString();
        }
    }
}
