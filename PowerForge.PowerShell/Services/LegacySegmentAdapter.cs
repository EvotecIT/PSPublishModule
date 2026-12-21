using System.Collections;
using System.Management.Automation;

namespace PowerForge;

/// <summary>
/// Adapts legacy PSPublishModule DSL outputs (hashtables/dictionaries) and settings script blocks into typed configuration segments.
/// </summary>
public static class LegacySegmentAdapter
{
    /// <summary>
    /// Resolves the module name from the legacy configuration dictionary.
    /// </summary>
    /// <param name="configuration">Legacy configuration dictionary.</param>
    /// <returns>Module name.</returns>
    /// <exception cref="PSArgumentException">Thrown when ModuleName is missing.</exception>
    public static string ResolveModuleNameFromLegacyConfiguration(IDictionary configuration)
    {
        if (configuration is null) return string.Empty;

        var info = GetDictionary(configuration, "Information");
        var moduleName = info is null ? null : GetString(info, "ModuleName");
        if (string.IsNullOrWhiteSpace(moduleName))
            throw new PSArgumentException("Configuration.Information.ModuleName is required.");

        return moduleName!.Trim();
    }

    /// <summary>
    /// Collects typed configuration segments from a legacy DSL settings script block.
    /// </summary>
    /// <param name="settings">Settings script block that returns typed segments and/or dictionaries.</param>
    /// <returns>Typed configuration segments.</returns>
    public static IConfigurationSegment[] CollectFromSettings(ScriptBlock? settings)
    {
        if (settings is null) return Array.Empty<IConfigurationSegment>();

        var segments = new List<IConfigurationSegment>();
        foreach (var obj in settings.Invoke())
        {
            var baseObj = obj?.BaseObject;
            if (baseObj is null) continue;
            if (baseObj is PSObject pso) baseObj = pso.BaseObject;

            if (baseObj is IConfigurationSegment typed)
            {
                segments.Add(typed);
                continue;
            }

            if (baseObj is IDictionary dict)
            {
                AddLegacySegmentDictionary(dict, segments);
            }
        }

        return segments.ToArray();
    }

    /// <summary>
    /// Collects typed configuration segments from the legacy configuration dictionary.
    /// </summary>
    /// <param name="configuration">Legacy configuration dictionary.</param>
    /// <returns>Typed configuration segments.</returns>
    public static IConfigurationSegment[] CollectFromLegacyConfiguration(IDictionary configuration)
    {
        if (configuration is null) return Array.Empty<IConfigurationSegment>();

        var segments = new List<IConfigurationSegment>();

        var info = GetDictionary(configuration, "Information");
        var manifest = info is null ? null : GetDictionary(info, "Manifest");
        if (manifest is not null)
        {
            var tags = GetStringArray(manifest, "Tags") ?? GetNestedStringArray(manifest, "PrivateData", "PSData", "Tags");
            var iconUri = GetString(manifest, "IconUri") ?? GetNestedString(manifest, "PrivateData", "PSData", "IconUri");
            var projectUri = GetString(manifest, "ProjectUri") ?? GetNestedString(manifest, "PrivateData", "PSData", "ProjectUri");
            var prerelease = GetString(manifest, "Prerelease") ?? GetString(manifest, "PrereleaseTag");

            segments.Add(new ConfigurationManifestSegment
            {
                Configuration = new ManifestConfiguration
                {
                    ModuleVersion = GetString(manifest, "ModuleVersion") ?? string.Empty,
                    CompatiblePSEditions = GetStringArray(manifest, "CompatiblePSEditions") ?? Array.Empty<string>(),
                    Author = GetString(manifest, "Author") ?? string.Empty,
                    CompanyName = GetString(manifest, "CompanyName"),
                    Description = GetString(manifest, "Description"),
                    ProcessorArchitecture = GetString(manifest, "ProcessorArchitecture"),
                    Tags = tags,
                    IconUri = iconUri,
                    ProjectUri = projectUri,
                    Prerelease = prerelease
                }
            });

            AddRequiredModuleSegments(GetValue(manifest, "RequiredModules"), segments);
        }

        var steps = GetDictionary(configuration, "Steps");
        if (steps is not null)
        {
            var buildModule = GetDictionary(steps, "BuildModule");
            if (buildModule is not null)
            {
                segments.Add(new ConfigurationBuildSegment
                {
                    BuildModule = new BuildModuleConfiguration
                    {
                        LocalVersion = GetBool(buildModule, "LocalVersion"),
                        VersionedInstallStrategy = TryParseInstallationStrategy(GetString(buildModule, "VersionedInstallStrategy")),
                        VersionedInstallKeep = GetInt(buildModule, "VersionedInstallKeep")
                    }
                });
            }

            var buildLibraries = GetDictionary(steps, "BuildLibraries");
            if (buildLibraries is not null)
            {
                segments.Add(new ConfigurationBuildLibrariesSegment
                {
                    BuildLibraries = new BuildLibrariesConfiguration
                    {
                        Configuration = GetString(buildLibraries, "Configuration"),
                        Framework = GetStringArray(buildLibraries, "Framework"),
                        ProjectName = GetString(buildLibraries, "ProjectName"),
                        NETProjectPath = GetString(buildLibraries, "NETProjectPath"),
                        DesktopDependencyAssetFrameworks = GetStringDictionary(buildLibraries, "DesktopDependencyAssetFrameworks"),
                        ExcludeLibraryFilter = GetStringArray(buildLibraries, "ExcludeLibraryFilter") ?? GetStringArray(buildLibraries, "NETExcludeLibraryFilter"),
                        IgnoreLibraryOnLoad = GetStringArray(buildLibraries, "IgnoreLibraryOnLoad") ?? GetStringArray(buildLibraries, "NETIgnoreLibraryOnLoad"),
                        SharedAssemblies = GetStringArray(buildLibraries, "SharedAssemblies") ?? GetStringArray(buildLibraries, "NETSharedAssemblies"),
                        PreloadSharedAssemblies = GetStringArray(buildLibraries, "PreloadSharedAssemblies") ?? GetStringArray(buildLibraries, "NETPreloadSharedAssemblies"),
                        MinimumCorePowerShellVersion = GetString(buildLibraries, "MinimumCorePowerShellVersion", "NETMinimumCorePowerShellVersion"),
                        UseAssemblyLoadContext = HasKey(buildLibraries, "UseAssemblyLoadContext")
                            ? GetBool(buildLibraries, "UseAssemblyLoadContext")
                            : HasKey(buildLibraries, "NETAssemblyLoadContext")
                                ? GetBool(buildLibraries, "NETAssemblyLoadContext")
                                : null,
                        DevelopmentBinaries = GetNullableBool(buildLibraries, "DevelopmentBinaries", "NETDevelopmentBinaries"),
                        DevelopmentBinariesMode = TryParseDevelopmentBinaryMode(GetString(buildLibraries, "DevelopmentBinariesMode", "NETDevelopmentBinariesMode")),
                        DevelopmentBinariesPath = GetString(buildLibraries, "DevelopmentBinariesPath", "NETDevelopmentBinariesPath"),
                        DevelopmentBinariesEnvironmentVariable = GetString(buildLibraries, "DevelopmentBinariesEnvironmentVariable", "NETDevelopmentBinariesEnvironmentVariable"),
                        DevelopmentConfigurationEnvironmentVariable = GetString(buildLibraries, "DevelopmentConfigurationEnvironmentVariable", "NETDevelopmentConfigurationEnvironmentVariable"),
                        DevelopmentSourceBootstrapperMode = TryParseDevelopmentSourceBootstrapperMode(GetString(buildLibraries, "DevelopmentSourceBootstrapperMode", "NETDevelopmentSourceBootstrapperMode")),
                        AssemblyTypeAcceleratorMode = TryParseAssemblyTypeAcceleratorExportMode(GetString(buildLibraries, "AssemblyTypeAcceleratorMode"))
                            ?? TryParseAssemblyTypeAcceleratorExportMode(GetString(buildLibraries, "NETAssemblyTypeAcceleratorMode")),
                        AssemblyTypeAccelerators = GetStringArray(buildLibraries, "AssemblyTypeAccelerators")
                            ?? GetStringArray(buildLibraries, "NETAssemblyTypeAccelerators"),
                        AssemblyTypeAcceleratorAssemblies = GetStringArray(buildLibraries, "AssemblyTypeAcceleratorAssemblies")
                            ?? GetStringArray(buildLibraries, "NETAssemblyTypeAcceleratorAssemblies"),
                        NETDoNotCopyLibrariesRecursively = HasKey(buildLibraries, "NETDoNotCopyLibrariesRecursively")
                            ? GetBool(buildLibraries, "NETDoNotCopyLibrariesRecursively")
                            : null,
                        ReadyToRun = GetNullableBool(buildLibraries, "ReadyToRun", "NETReadyToRun"),
                        ReadyToRunFramework = GetString(buildLibraries, "ReadyToRunFramework", "NETReadyToRunFramework"),
                        ReadyToRunRuntimeIdentifiers = GetStringArray(buildLibraries, "ReadyToRunRuntimeIdentifiers") ?? GetStringArray(buildLibraries, "NETReadyToRunRuntimeIdentifier"),
                        ReadyToRunScope = TryParseReadyToRunScope(GetString(buildLibraries, "ReadyToRunScope", "NETReadyToRunScope"))
                    }
                });
            }
        }

        return segments.ToArray();
    }

    private static void AddLegacySegmentDictionary(IDictionary dict, List<IConfigurationSegment> output)
    {
        var type = GetString(dict, "Type");
        if (string.IsNullOrWhiteSpace(type)) return;

        if (string.Equals(type, "Manifest", StringComparison.OrdinalIgnoreCase))
        {
            var conf = GetDictionary(dict, "Configuration");
            if (conf is null) return;

            output.Add(new ConfigurationManifestSegment
            {
                Configuration = new ManifestConfiguration
                {
                    ModuleVersion = GetString(conf, "ModuleVersion") ?? string.Empty,
                    CompatiblePSEditions = GetStringArray(conf, "CompatiblePSEditions") ?? Array.Empty<string>(),
                    Author = GetString(conf, "Author") ?? string.Empty,
                    CompanyName = GetString(conf, "CompanyName"),
                    Description = GetString(conf, "Description"),
                    ProcessorArchitecture = GetString(conf, "ProcessorArchitecture"),
                    Tags = GetStringArray(conf, "Tags"),
                    IconUri = GetString(conf, "IconUri"),
                    ProjectUri = GetString(conf, "ProjectUri"),
                    Prerelease = GetString(conf, "Prerelease") ?? GetString(conf, "PrereleaseTag")
                }
            });

            return;
        }

        if (string.Equals(type, "Build", StringComparison.OrdinalIgnoreCase))
        {
            var conf = GetDictionary(dict, "BuildModule");
            if (conf is null) return;

            output.Add(new ConfigurationBuildSegment
            {
                BuildModule = new BuildModuleConfiguration
                {
                    LocalVersion = GetBool(conf, "LocalVersion"),
                    VersionedInstallStrategy = TryParseInstallationStrategy(GetString(conf, "VersionedInstallStrategy")),
                    VersionedInstallKeep = GetInt(conf, "VersionedInstallKeep")
                }
            });
            return;
        }

        if (string.Equals(type, "BuildLibraries", StringComparison.OrdinalIgnoreCase))
        {
            var conf = GetDictionary(dict, "BuildLibraries");
            if (conf is null) return;

            output.Add(new ConfigurationBuildLibrariesSegment
            {
                BuildLibraries = new BuildLibrariesConfiguration
                {
                    Configuration = GetString(conf, "Configuration"),
                    Framework = GetStringArray(conf, "Framework"),
                    ProjectName = GetString(conf, "ProjectName"),
                    NETProjectPath = GetString(conf, "NETProjectPath"),
                    DesktopDependencyAssetFrameworks = GetStringDictionary(conf, "DesktopDependencyAssetFrameworks"),
                    ExcludeLibraryFilter = GetStringArray(conf, "ExcludeLibraryFilter") ?? GetStringArray(conf, "NETExcludeLibraryFilter"),
                    IgnoreLibraryOnLoad = GetStringArray(conf, "IgnoreLibraryOnLoad") ?? GetStringArray(conf, "NETIgnoreLibraryOnLoad"),
                    SharedAssemblies = GetStringArray(conf, "SharedAssemblies") ?? GetStringArray(conf, "NETSharedAssemblies"),
                    PreloadSharedAssemblies = GetStringArray(conf, "PreloadSharedAssemblies") ?? GetStringArray(conf, "NETPreloadSharedAssemblies"),
                    MinimumCorePowerShellVersion = GetString(conf, "MinimumCorePowerShellVersion", "NETMinimumCorePowerShellVersion"),
                    UseAssemblyLoadContext = HasKey(conf, "UseAssemblyLoadContext")
                        ? GetBool(conf, "UseAssemblyLoadContext")
                        : HasKey(conf, "NETAssemblyLoadContext")
                            ? GetBool(conf, "NETAssemblyLoadContext")
                            : null,
                    DevelopmentBinaries = GetNullableBool(conf, "DevelopmentBinaries", "NETDevelopmentBinaries"),
                    DevelopmentBinariesMode = TryParseDevelopmentBinaryMode(GetString(conf, "DevelopmentBinariesMode", "NETDevelopmentBinariesMode")),
                    DevelopmentBinariesPath = GetString(conf, "DevelopmentBinariesPath", "NETDevelopmentBinariesPath"),
                    DevelopmentBinariesEnvironmentVariable = GetString(conf, "DevelopmentBinariesEnvironmentVariable", "NETDevelopmentBinariesEnvironmentVariable"),
                    DevelopmentConfigurationEnvironmentVariable = GetString(conf, "DevelopmentConfigurationEnvironmentVariable", "NETDevelopmentConfigurationEnvironmentVariable"),
                    DevelopmentSourceBootstrapperMode = TryParseDevelopmentSourceBootstrapperMode(GetString(conf, "DevelopmentSourceBootstrapperMode", "NETDevelopmentSourceBootstrapperMode")),
                    AssemblyTypeAcceleratorMode = TryParseAssemblyTypeAcceleratorExportMode(GetString(conf, "AssemblyTypeAcceleratorMode"))
                        ?? TryParseAssemblyTypeAcceleratorExportMode(GetString(conf, "NETAssemblyTypeAcceleratorMode")),
                    AssemblyTypeAccelerators = GetStringArray(conf, "AssemblyTypeAccelerators")
                        ?? GetStringArray(conf, "NETAssemblyTypeAccelerators"),
                    AssemblyTypeAcceleratorAssemblies = GetStringArray(conf, "AssemblyTypeAcceleratorAssemblies")
                        ?? GetStringArray(conf, "NETAssemblyTypeAcceleratorAssemblies"),
                    NETDoNotCopyLibrariesRecursively = HasKey(conf, "NETDoNotCopyLibrariesRecursively")
                        ? GetBool(conf, "NETDoNotCopyLibrariesRecursively")
                        : null,
                    ReadyToRun = GetNullableBool(conf, "ReadyToRun", "NETReadyToRun"),
                    ReadyToRunFramework = GetString(conf, "ReadyToRunFramework", "NETReadyToRunFramework"),
                    ReadyToRunRuntimeIdentifiers = GetStringArray(conf, "ReadyToRunRuntimeIdentifiers") ?? GetStringArray(conf, "NETReadyToRunRuntimeIdentifier"),
                    ReadyToRunScope = TryParseReadyToRunScope(GetString(conf, "ReadyToRunScope", "NETReadyToRunScope"))
                }
            });
            return;
        }

        if (string.Equals(type, "RequiredModule", StringComparison.OrdinalIgnoreCase))
        {
            AddRequiredModuleSegments(GetValue(dict, "Configuration"), output);
        }
    }

    private static void AddRequiredModuleSegments(object? value, List<IConfigurationSegment> output)
    {
        if (value is null) return;

        if (value is PSObject pso)
            value = pso.BaseObject;

        if (value is string s && !string.IsNullOrWhiteSpace(s))
        {
            output.Add(new ConfigurationModuleSegment
            {
                Kind = ModuleDependencyKind.RequiredModule,
                Configuration = new ModuleDependencyConfiguration { ModuleName = s.Trim() }
            });
            return;
        }

        if (value is IDictionary d)
        {
            var name = GetString(d, "ModuleName") ?? GetString(d, "Module");
            if (string.IsNullOrWhiteSpace(name)) return;

            output.Add(new ConfigurationModuleSegment
            {
                Kind = ModuleDependencyKind.RequiredModule,
                Configuration = new ModuleDependencyConfiguration
                {
                    ModuleName = name!.Trim(),
                    ModuleVersion = GetString(d, "ModuleVersion"),
                    MinimumVersion = GetString(d, "MinimumVersion"),
                    RequiredVersion = GetString(d, "RequiredVersion"),
                    Guid = GetString(d, "Guid"),
                    VersionSource = TryParseModuleDependencyVersionSource(GetString(d, "VersionSource"))
                        ?? ModuleDependencyVersionSource.Installed
                }
            });
            return;
        }

        if (value is IEnumerable e && value is not string)
        {
            foreach (var item in e)
                AddRequiredModuleSegments(item, output);
        }
    }

    private static InstallationStrategy? TryParseInstallationStrategy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Enum.TryParse<InstallationStrategy>(value!.Trim(), ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static ModuleDependencyVersionSource? TryParseModuleDependencyVersionSource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Enum.TryParse<ModuleDependencyVersionSource>(value!.Trim(), ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static AssemblyTypeAcceleratorExportMode? TryParseAssemblyTypeAcceleratorExportMode(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        return Enum.TryParse<AssemblyTypeAcceleratorExportMode>(trimmed, ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static ModuleDevelopmentBinaryMode? TryParseDevelopmentBinaryMode(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        return Enum.TryParse<ModuleDevelopmentBinaryMode>(trimmed, ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static ModuleReadyToRunScope? TryParseReadyToRunScope(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        return Enum.TryParse<ModuleReadyToRunScope>(trimmed, ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static ModuleDevelopmentSourceBootstrapperMode? TryParseDevelopmentSourceBootstrapperMode(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        return Enum.TryParse<ModuleDevelopmentSourceBootstrapperMode>(trimmed, ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static Dictionary<string, string>? GetStringDictionary(IDictionary dict, string key)
    {
        IDictionary? values = GetDictionary(dict, key);
        if (values is null) return null;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in values)
        {
            string name = LanguagePrimitives.ConvertTo<string>(entry.Key);
            string value = LanguagePrimitives.ConvertTo<string>(entry.Value);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Desktop dependency package IDs and asset frameworks must be nonempty strings.");
            result.Add(name, value);
        }
        return result;
    }

    private static IDictionary? GetDictionary(IDictionary dict, string key)
    {
        var v = GetValue(dict, key);
        if (v is PSObject pso) v = pso.BaseObject;
        return v as IDictionary;
    }

    private static object? GetValue(IDictionary dict, string key)
    {
        if (dict is null || string.IsNullOrWhiteSpace(key)) return null;

        if (dict.Contains(key))
        {
            try { return dict[key]; } catch { return null; }
        }

        foreach (DictionaryEntry entry in dict)
        {
            var k = entry.Key?.ToString();
            if (k is null) continue;
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return entry.Value;
        }

        return null;
    }

    private static bool HasKey(IDictionary dict, string key)
        => GetValue(dict, key) is not null;

    private static string? GetString(IDictionary dict, string key)
    {
        var v = GetValue(dict, key);
        if (v is PSObject pso) v = pso.BaseObject;
        return v?.ToString();
    }

    private static string? GetString(IDictionary dict, string key, string alias)
        => GetString(dict, key) ?? GetString(dict, alias);

    private static bool? GetNullableBool(IDictionary dict, string key, string alias)
    {
        if (HasKey(dict, key)) return GetBool(dict, key);
        if (HasKey(dict, alias)) return GetBool(dict, alias);
        return null;
    }

    private static bool GetBool(IDictionary dict, string key)
    {
        var v = GetValue(dict, key);
        if (v is PSObject pso) v = pso.BaseObject;

        if (v is bool b) return b;
        if (v is SwitchParameter sp) return sp.IsPresent;
        if (v is string s && bool.TryParse(s, out var parsed)) return parsed;
        return false;
    }

    private static int? GetInt(IDictionary dict, string key)
    {
        var v = GetValue(dict, key);
        if (v is PSObject pso) v = pso.BaseObject;

        if (v is int i) return i;
        if (v is long l) return checked((int)l);
        if (v is string s && int.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    private static string[]? GetStringArray(IDictionary dict, string key)
    {
        var v = GetValue(dict, key);
        if (v is PSObject pso) v = pso.BaseObject;

        if (v is null) return null;
        if (v is string s) return new[] { s };
        if (v is string[] sa) return sa;

        if (v is IEnumerable e)
        {
            var list = new List<string>();
            foreach (var item in e)
            {
                if (item is null) continue;
                if (item is PSObject pp) list.Add(pp.BaseObject?.ToString() ?? string.Empty);
                else list.Add(item.ToString() ?? string.Empty);
            }
            return list.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        }

        return null;
    }

    private static string? GetNestedString(IDictionary root, string key1, string key2, string key3)
    {
        var d1 = GetDictionary(root, key1);
        var d2 = d1 is null ? null : GetDictionary(d1, key2);
        return d2 is null ? null : GetString(d2, key3);
    }

    private static string[]? GetNestedStringArray(IDictionary root, string key1, string key2, string key3)
    {
        var d1 = GetDictionary(root, key1);
        var d2 = d1 is null ? null : GetDictionary(d1, key2);
        return d2 is null ? null : GetStringArray(d2, key3);
    }
}
