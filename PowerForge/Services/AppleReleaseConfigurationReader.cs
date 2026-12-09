using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Reads the Apple section of a unified release configuration for the Apple services below the release service.
/// </summary>
internal static class AppleReleaseConfigurationReader
{
    internal static PowerForgeAppleReleaseOptions? LoadAppleApps(string content, string sourcePath)
    {
        if (content is null)
            throw new ArgumentNullException(nameof(content));
        PowerForgeReleaseConfigurationSecretValidator.ValidateJson(content);
        var configuration = JsonSerializer.Deserialize<AppleReleaseConfigurationSection>(content, PowerForgeJson.ConfigRead);
        return configuration is null
            ? throw new InvalidOperationException($"Unable to deserialize unified release config: {sourcePath}")
            : configuration.AppleApps;
    }

    private sealed class AppleReleaseConfigurationSection
    {
        public PowerForgeAppleReleaseOptions? AppleApps { get; set; }
    }
}
