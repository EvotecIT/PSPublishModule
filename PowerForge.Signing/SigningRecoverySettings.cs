using System;

namespace PowerForge;

internal static class SigningRecoverySettings
{
    internal static void ValidateParallelism(int? value)
    {
        if (value is < 1 or > SigningScheduler.MaxParallelism)
            throw new ArgumentOutOfRangeException("SignParallelism", "Signing parallelism must be between 1 and 32.");
    }

    internal static string? Checkpoint(string? configured)
    {
        var directory = Resolve(configured, Environment.GetEnvironmentVariable("POWERFORGE_SIGNING_CHECKPOINT"));
        if (directory != null) ValidateDirectory(directory);
        return directory;
    }

    internal static void ValidateDirectory(string directory)
    {
        if (directory.Length < 3 || !((directory[0] >= 'A' && directory[0] <= 'Z') ||
            (directory[0] >= 'a' && directory[0] <= 'z')) || directory[1] != ':' ||
            (directory[2] != '\\' && directory[2] != '/'))
            throw new ArgumentException("Expected an absolute local signing checkpoint directory.", nameof(directory));
        if (System.IO.Path.DirectorySeparatorChar == '\\')
        {
            for (var current = new System.IO.DirectoryInfo(directory); current != null; current = current.Parent)
            {
                if (System.IO.File.Exists(current.FullName) || (current.Exists &&
                    (current.Attributes & System.IO.FileAttributes.ReparsePoint) != 0))
                    throw new System.IO.IOException("Signing checkpoint directory and its parents must be regular directories.");
            }
        }
    }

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
