using System;

namespace PowerForge;

internal static class SigningRecoverySettings
{
    internal static string? Checkpoint(string? configured)
        => Resolve(configured, Environment.GetEnvironmentVariable("POWERFORGE_SIGNING_CHECKPOINT"));

    internal static string? Timestamp(string? configured)
    {
        var value = Resolve(configured, Environment.GetEnvironmentVariable("POWERFORGE_TIMESTAMP_FALLBACK"));
        if (value is null) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0)
            throw new ArgumentException("Expected an HTTPS timestamp fallback URL without credentials.", nameof(configured));
        return url.AbsoluteUri;
    }

    internal static string? Resolve(string? configured, string? environmentDefault)
    {
        var value = string.IsNullOrWhiteSpace(configured) ? environmentDefault : configured;
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }
}
