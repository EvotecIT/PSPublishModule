using System;

namespace PowerForge;

/// <summary>A required module entry being resolved for a module manifest, before it is written.</summary>
internal sealed class RequiredModuleDraft
{
    public string ModuleName { get; }
    public string? ModuleVersion { get; }
    public string? MinimumVersion { get; }
    public string? RequiredVersion { get; }
    public string? Guid { get; }
    public ModuleDependencyVersionSource VersionSource { get; }
    public bool MatchPrereleaseByBaseVersion { get; }
    public string? ResolvedVersion { get; }
    public string? ResolvedMinimumVersion { get; }

    public RequiredModuleDraft(string moduleName, string? moduleVersion, string? minimumVersion, string? requiredVersion, string? guid)
        : this(moduleName, moduleVersion, minimumVersion, requiredVersion, guid, ModuleDependencyVersionSource.Installed)
    {
    }

    public RequiredModuleDraft(
        string moduleName,
        string? moduleVersion,
        string? minimumVersion,
        string? requiredVersion,
        string? guid,
        ModuleDependencyVersionSource versionSource,
        bool matchPrereleaseByBaseVersion = false,
        string? resolvedVersion = null,
        string? resolvedMinimumVersion = null)
    {
        ModuleName = moduleName;
        ModuleVersion = moduleVersion;
        MinimumVersion = minimumVersion;
        RequiredVersion = requiredVersion;
        Guid = guid;
        VersionSource = versionSource;
        MatchPrereleaseByBaseVersion = matchPrereleaseByBaseVersion;
        ResolvedVersion = string.IsNullOrWhiteSpace(resolvedVersion) ? null : resolvedVersion!.Trim();
        ResolvedMinimumVersion = string.IsNullOrWhiteSpace(resolvedMinimumVersion) ? null : resolvedMinimumVersion!.Trim();
    }
}
