using System;
using System.Management.Automation;

namespace PSPublishModule;

internal static class PowerShellArtifactPaths
{
    internal static string Resolve(SessionState session, string path)
    {
        var resolved = session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out _);
        if (!string.Equals(provider?.Name, "FileSystem", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"PowerShell artifact paths must use the FileSystem provider: '{path}'.", nameof(path));
        return resolved;
    }
}
