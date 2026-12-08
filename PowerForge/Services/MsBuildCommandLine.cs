namespace PowerForge;

/// <summary>
/// Formats values for MSBuild command-line arguments.
/// </summary>
internal static class MsBuildCommandLine
{
    internal static string BuildListPropertyValue(IEnumerable<string> values)
        => $"\"{string.Join(";", (values ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()))}\"";
}
