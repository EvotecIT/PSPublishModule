using OfficeIMO.Yaml;

namespace PowerForge.Tests;

/// <summary>Reads GitHub workflow and action files, which must not repeat keys.</summary>
internal static class WorkflowYaml
{
    private static readonly YamlLoadOptions Options = new() { DuplicateKeys = YamlDuplicateKeyPolicy.Error };

    internal static YamlMapping Read(string yaml) => YamlDocument.Parse(yaml, Options).Root!.AsMapping();

    internal static YamlMapping[] Steps(YamlNode job) =>
        job.AsMapping()["steps"].AsSequence().Select(step => step.AsMapping()).ToArray();

    internal static YamlMapping? FindStep(YamlNode job, string name) =>
        Steps(job).FirstOrDefault(step => TextOf(step, "name") == name);

    internal static string? TextOf(YamlMapping mapping, string key) =>
        mapping.TryGetValue(key, out var value) ? value!.AsString() : null;
}
