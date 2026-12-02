using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>
/// Loads and inspects a module pipeline JSON configuration for non-PowerShell hosts.
/// </summary>
public sealed class ModulePipelineConfigurationService
{
    internal const string ExpectedConfigurationHashEnvironmentVariable = "POWERFORGE_MODULE_RELEASE_CONFIG_SHA256";
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    /// <summary>
    /// Loads a module pipeline configuration, validates its required build identity,
    /// and resolves project-relative publish and artefact paths.
    /// </summary>
    /// <param name="configPath">Path to the module pipeline JSON document.</param>
    public ModulePipelineConfigurationContext Load(string configPath) => Load(configPath, null);

    internal ModulePipelineConfigurationContext Load(string configPath, string? expectedHash)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            throw new ArgumentException("Module pipeline config path is required.", nameof(configPath));

        var fullPath = Path.GetFullPath(configPath.Trim().Trim('"'));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Module pipeline config was not found: {fullPath}", fullPath);

        var content = File.ReadAllText(fullPath);
        if (expectedHash is not null && !string.Equals(
                ComputeConfigurationHash(content), expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Module configuration differs from the authorized release input: {fullPath}");
        return LoadContent(fullPath, content);
    }

    internal static string ComputeConfigurationHash(string content)
    {
        using var sha = SHA256.Create();
        var bytes = Encoding.UTF8.GetBytes(content.TrimStart('\uFEFF').Replace("\r\n", "\n"));
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }

    internal ModulePipelineConfigurationContext LoadContent(string fullPath, string content)
    {
        ModulePipelineSpec? spec;
        try
        {
            spec = JsonSerializer.Deserialize<ModulePipelineSpec>(content, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Module pipeline config is not valid JSON: {fullPath}. {ex.Message}", ex);
        }

        if (spec?.Build is null)
            throw new InvalidOperationException($"Module pipeline config requires a Build section: {fullPath}");
        if (string.IsNullOrWhiteSpace(spec.Build.Name))
            throw new InvalidOperationException($"Module pipeline config requires Build.Name: {fullPath}");
        if (string.IsNullOrWhiteSpace(spec.Build.SourcePath))
            throw new InvalidOperationException($"Module pipeline config requires Build.SourcePath: {fullPath}");

        var configDirectory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var projectRoot = PathTokenProtection.GetFullPath(configDirectory, spec.Build.SourcePath);
        if (!Directory.Exists(projectRoot))
            throw new DirectoryNotFoundException($"Module pipeline Build.SourcePath was not found: {projectRoot}");

        spec.Build.SourcePath = projectRoot;
        ResolveProjectPaths(spec, projectRoot);

        var context = new ModulePipelineConfigurationContext
        {
            ConfigPath = fullPath,
            ConfigDirectory = configDirectory,
            ProjectRoot = projectRoot,
            Spec = spec,
            EffectiveVersion = ResolveEffectiveVersion(spec),
            ArtifactPaths = ResolveArtifactPaths(spec, projectRoot)
        };
        context.PackageConfigurationPaths = ResolvePackageConfigurationPaths(context);
        context.PackageArtifactPaths = ResolvePackageArtifactPaths(context);
        return context;
    }

    /// <summary>
    /// Attempts to load a valid module pipeline configuration.
    /// </summary>
    public bool TryLoad(string configPath, out ModulePipelineConfigurationContext? context)
    {
        try
        {
            context = Load(configPath);
            return true;
        }
        catch (ArgumentException)
        {
        }
        catch (IOException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        context = null;
        return false;
    }

    /// <summary>
    /// Resolves the effective module version using the same last-manifest-wins
    /// semantics as module pipeline execution.
    /// </summary>
    public static string? ResolveEffectiveVersion(ModulePipelineSpec? spec)
    {
        var manifestVersion = (spec?.Segments ?? Array.Empty<IConfigurationSegment>())
            .OfType<ConfigurationManifestSegment>()
            .Select(segment => segment.Configuration?.ModuleVersion)
            .LastOrDefault(version => !string.IsNullOrWhiteSpace(version));
        return string.IsNullOrWhiteSpace(manifestVersion)
            ? NullIfWhiteSpace(spec?.Build?.Version)
            : manifestVersion!.Trim();
    }

    private static void ResolveProjectPaths(ModulePipelineSpec spec, string projectRoot)
    {
        foreach (var publish in (spec.Segments ?? Array.Empty<IConfigurationSegment>())
                     .OfType<ConfigurationPublishSegment>())
        {
            if (publish.Configuration is null)
                throw new InvalidOperationException($"Module pipeline segment '{publish.Type}' requires a Configuration object.");

            if (!string.IsNullOrWhiteSpace(publish.Configuration.ApiKeyFilePath))
            {
                publish.Configuration.ApiKeyFilePath = PathTokenProtection.GetFullPath(
                    projectRoot,
                    publish.Configuration.ApiKeyFilePath!);
            }
        }

        foreach (var artefact in (spec.Segments ?? Array.Empty<IConfigurationSegment>())
                     .OfType<ConfigurationArtefactSegment>())
        {
            if (artefact.Configuration is null)
                throw new InvalidOperationException($"Module pipeline segment '{artefact.Type}' requires a Configuration object.");

            if (!string.IsNullOrWhiteSpace(artefact.Configuration.Path))
            {
                artefact.Configuration.Path = PathTokenProtection.GetFullPath(
                    projectRoot,
                    artefact.Configuration.Path!);
            }
        }
    }

    private static string[] ResolveArtifactPaths(ModulePipelineSpec spec, string projectRoot)
    {
        var configuredPaths = (spec.Segments ?? Array.Empty<IConfigurationSegment>())
            .OfType<ConfigurationArtefactSegment>()
            .Where(segment => segment.Configuration?.Enabled == true)
            .Select(segment => string.IsNullOrWhiteSpace(segment.Configuration.Path)
                ? Path.Combine(projectRoot, "Artefacts", segment.ArtefactType.ToString())
                : segment.Configuration.Path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (configuredPaths.Length > 0)
            return configuredPaths;

        return new[]
        {
            Path.Combine(projectRoot, "Artefacts", "Packed"),
            Path.Combine(projectRoot, "Artefacts", "PackedWithModules"),
            Path.Combine(projectRoot, "Artefacts", "Unpacked")
        };
    }

    /// <summary>
    /// Resolves a referenced project-build configuration using the same project-root-first,
    /// module-config-directory fallback semantics as module pipeline execution.
    /// </summary>
    public static string ResolveProjectBuildConfigurationPath(
        ModulePipelineConfigurationContext context,
        ProjectBuildConfigurationReference reference)
    {
        if (context is null)
            throw new ArgumentNullException(nameof(context));
        if (reference is null)
            throw new ArgumentNullException(nameof(reference));
        if (string.IsNullOrWhiteSpace(reference.ConfigPath))
            throw new InvalidOperationException("Enabled ProjectBuild segments require ConfigPath.");

        var projectRelativePath = PathValueResolver.Resolve(context.ProjectRoot, reference.ConfigPath);
        if (File.Exists(projectRelativePath))
            return projectRelativePath;

        var configRelativePath = PathValueResolver.Resolve(context.ConfigDirectory, reference.ConfigPath);
        return File.Exists(configRelativePath)
            ? configRelativePath
            : projectRelativePath;
    }

    private static string[] ResolvePackageConfigurationPaths(ModulePipelineConfigurationContext context)
        => (context.Spec.Segments ?? Array.Empty<IConfigurationSegment>())
            .OfType<ConfigurationProjectBuildSegment>()
            .Where(static segment => segment.Configuration.Enabled)
            .Select(segment => ResolveProjectBuildConfigurationPath(context, segment.Configuration))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string[] ResolvePackageArtifactPaths(
        ModulePipelineConfigurationContext context)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in context.Spec.Segments ?? Array.Empty<IConfigurationSegment>())
        {
            switch (segment)
            {
                case ConfigurationProjectBuildSegment project when project.Configuration.Enabled:
                {
                    var configPath = ResolveProjectBuildConfigurationPath(context, project.Configuration);
                    var configuration = new ProjectBuildSupportService(new NullLogger()).LoadConfig(configPath);
                    ProjectBuildConfigurationAdapter.ApplyReference(configuration, project.Configuration);
                    AddPackageArtifactPaths(
                        paths,
                        configuration,
                        Path.GetDirectoryName(configPath) ?? context.ProjectRoot,
                        inlinePathBase: null);
                    break;
                }
                case ConfigurationPackageBuildSegment package when package.Configuration.Enabled:
                {
                    var configuration = ProjectBuildConfigurationAdapter.FromPackageBuild(package.Configuration);
                    AddPackageArtifactPaths(paths, configuration, context.ProjectRoot, context.ProjectRoot);
                    break;
                }
            }
        }

        return paths.ToArray();
    }

    private static void AddPackageArtifactPaths(
        ISet<string> paths,
        ProjectBuildConfiguration configuration,
        string configDirectory,
        string? inlinePathBase)
    {
        var rootPath = ProjectBuildSupportService.ResolveOptionalPath(
                           configuration.RootPath,
                           inlinePathBase ?? configDirectory)
                       ?? (inlinePathBase ?? configDirectory);
        var outputBase = inlinePathBase ?? rootPath;
        var stagingPath = ProjectBuildSupportService.ResolveOptionalPath(configuration.StagingPath, outputBase);
        var outputPath = ProjectBuildSupportService.ResolveOptionalPath(configuration.OutputPath, outputBase)
                         ?? (!string.IsNullOrWhiteSpace(stagingPath)
                             ? Path.Combine(stagingPath!, "packages")
                             : null);
        var releaseZipPath = ProjectBuildSupportService.ResolveOptionalPath(configuration.ReleaseZipOutputPath, outputBase)
                             ?? (!string.IsNullOrWhiteSpace(stagingPath)
                                 ? Path.Combine(stagingPath!, "releases")
                                 : null);
        foreach (var path in new[] { stagingPath, outputPath, releaseZipPath })
        {
            if (!string.IsNullOrWhiteSpace(path))
                paths.Add(path!);
        }
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new ConfigurationSegmentJsonConverter());
        return options;
    }
}

/// <summary>
/// Resolved view of a module pipeline JSON configuration.
/// </summary>
public sealed class ModulePipelineConfigurationContext
{
    /// <summary>Absolute configuration path.</summary>
    public string ConfigPath { get; set; } = string.Empty;

    /// <summary>Absolute directory containing the module pipeline configuration.</summary>
    public string ConfigDirectory { get; set; } = string.Empty;

    /// <summary>Absolute module project root resolved from Build.SourcePath.</summary>
    public string ProjectRoot { get; set; } = string.Empty;

    /// <summary>Validated module pipeline specification.</summary>
    public ModulePipelineSpec Spec { get; set; } = new();

    /// <summary>Effective version after applying last-manifest-wins semantics.</summary>
    public string? EffectiveVersion { get; set; }

    /// <summary>Resolved candidate artefact output directories.</summary>
    public string[] ArtifactPaths { get; set; } = Array.Empty<string>();

    /// <summary>Resolved candidate output directories for enabled package-build lanes.</summary>
    public string[] PackageArtifactPaths { get; set; } = Array.Empty<string>();

    /// <summary>Resolved referenced project-build configuration files used by enabled package lanes.</summary>
    public string[] PackageConfigurationPaths { get; set; } = Array.Empty<string>();
}
