using System.IO;
using System.Linq;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Reads project build configuration files and resolves the paths and secrets they reference.
/// </summary>
internal static class ProjectBuildConfigurationLoader
{
    /// <summary>
    /// Loads project build configuration from JSON.
    /// </summary>
    public static ProjectBuildConfiguration Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Config file not found.", path);

        var json = File.ReadAllText(path);
        var options = PowerForgeJson.ConfigRead;

        using var document = JsonDocument.Parse(json, PowerForgeJson.DocumentRead);
        var packages = document.RootElement.ValueKind == JsonValueKind.Object
            ? document.RootElement.EnumerateObject()
                .FirstOrDefault(static property => property.Name.Equals("Packages", StringComparison.OrdinalIgnoreCase))
                .Value
            : default;
        var configurationJson = packages.ValueKind == JsonValueKind.Object ? packages.GetRawText() : json;

        var config = JsonSerializer.Deserialize<ProjectBuildConfiguration>(configurationJson, options);
        if (config is null)
            throw new InvalidOperationException("Config file could not be parsed.");
        return config;
    }

    /// <summary>
    /// Resolves an optional path relative to a base path.
    /// </summary>
    public static string? ResolveOptionalPath(string? value, string basePath)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return PathValueResolver.Resolve(basePath, value!);
    }

    /// <summary>
    /// Resolves a secret from file, environment, or inline text.
    /// </summary>
    public static string? ResolveSecret(string? inline, string? filePath, string? envName, string basePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try
            {
                var full = PathValueResolver.Resolve(basePath, filePath!);
                if (File.Exists(full))
                    return File.ReadAllText(full).Trim();
            }
            catch
            {
                // best effort
            }
        }

        if (!string.IsNullOrWhiteSpace(envName))
        {
            try
            {
                var value = Environment.GetEnvironmentVariable(envName);
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
            catch
            {
                // best effort
            }
        }

        if (!string.IsNullOrWhiteSpace(inline))
            return inline!.Trim();

        return null;
    }
}
