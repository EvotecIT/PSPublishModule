namespace PowerForge;

/// <summary>
/// Decides which target frameworks a module build publishes and which ones its PowerShell 7 version check follows.
/// Every build surface (cmdlets, CLI, build profiles, pipeline and bootstrapper regeneration) uses this one place.
/// </summary>
internal static class ModuleTargetFrameworks
{
    /// <summary>Returns the frameworks a module build publishes when none are configured: net472 and net10.0.</summary>
    internal static string[] CreateDefault() => new[] { "net472", "net10.0" };

    /// <summary>Returns the configured frameworks, or the defaults when none are configured.</summary>
    internal static string[] ForPublish(IReadOnlyCollection<string>? frameworks)
        => frameworks is { Count: > 0 } ? frameworks.ToArray() : CreateDefault();

    /// <summary>Returns whether the build publishes binaries from a .NET project rather than keeping an existing payload.</summary>
    internal static bool Publishes(ModuleBuildSpec spec)
        => !spec.RefreshManifestOnly && !spec.SkipDotNetBuild && !string.IsNullOrWhiteSpace(spec.CsprojPath);

    /// <summary>
    /// Returns the frameworks the PowerShell 7 version check is derived from. A build that keeps an existing payload
    /// publishes nothing, so only frameworks it lists count; the publish defaults apply only to builds that publish.
    /// </summary>
    internal static string[] ForVersionCheck(ModuleBuildSpec? spec)
    {
        if (spec is null)
            return CreateDefault();
        return Publishes(spec) ? ForPublish(spec.Frameworks) : spec.Frameworks;
    }
}
