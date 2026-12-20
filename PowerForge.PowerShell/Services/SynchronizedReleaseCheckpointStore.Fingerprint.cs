using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static PowerForge.ModulePipelineRunner;

namespace PowerForge;

internal static partial class SynchronizedReleaseCheckpointStore
{
    internal static string CreateSynchronizedReleaseArtefactConfigurationFingerprint(
        ConfigurationArtefactSegment artefact)
    {
        var configuration = artefact.Configuration;
        var requiredModules = configuration.RequiredModules ?? new ArtefactRequiredModulesConfiguration();
        return CreateSynchronizedReleaseFingerprint(
            "ModuleArtefact",
            artefact.ArtefactType.ToString(),
            configuration.Enabled?.ToString(),
            configuration.IncludeTagName?.ToString(),
            configuration.Path,
            configuration.DestinationDirectoriesRelative?.ToString(),
            configuration.DestinationFilesRelative?.ToString(),
            configuration.DoNotClear?.ToString(),
            configuration.ArtefactName,
            configuration.ScriptName,
            configuration.ID,
            configuration.PreScriptMerge,
            configuration.PostScriptMerge,
            SerializeSynchronizedReleaseArtefactMappings(configuration.DirectoryOutput),
            SerializeSynchronizedReleaseArtefactMappings(configuration.FilesOutput),
            requiredModules.Enabled?.ToString(),
            requiredModules.Path,
            requiredModules.ModulesPath,
            requiredModules.Tool?.ToString(),
            requiredModules.Source?.ToString(),
            requiredModules.Repository,
            requiredModules.Credential?.UserName,
            (!string.IsNullOrWhiteSpace(requiredModules.Credential?.Secret)).ToString(),
            SerializeSynchronizedReleaseValues(requiredModules.ExcludeModuleName));
    }

    private static string SerializeSynchronizedReleaseArtefactMappings(
        IEnumerable<ArtefactCopyMapping>? mappings)
        => string.Join(
            "\n",
            (mappings ?? Array.Empty<ArtefactCopyMapping>())
            .Where(static mapping => mapping is not null)
            .Select(static (mapping, index) => CreateSynchronizedReleaseFingerprint(
                "ArtefactCopy",
                index.ToString(),
                mapping.Source,
                mapping.Destination)));

    internal static string CreateModulePublishOperationFingerprint(
        ModulePipelinePlan plan,
        ConfigurationPublishSegment publish)
    {
        var index = Array.IndexOf(plan.Publishes, publish);
        if (index < 0)
            throw new InvalidOperationException("Module publish operation is not present in the active module pipeline plan.");

        return CreateSynchronizedReleaseFingerprint(
            "ModulePublishOperation",
            index.ToString(),
            CreateModulePublishConfigurationFingerprint(plan, publish.Configuration));
    }

    private static string CreateModulePublishConfigurationFingerprint(
        ModulePipelinePlan plan,
        PublishConfiguration publish)
    {
        var repository = publish.Repository;
        return CreateSynchronizedReleaseFingerprint(
            "Module",
            publish.Enabled.ToString(),
            publish.Destination.ToString(),
            publish.Tool.ToString(),
            publish.ID,
            publish.UserName,
            publish.RepositoryName,
            repository?.Name,
            NormalizeModuleRepositoryFingerprintSource(repository?.Uri, plan.ProjectRoot),
            NormalizeModuleRepositoryFingerprintSource(repository?.SourceUri, plan.ProjectRoot),
            NormalizeModuleRepositoryFingerprintSource(repository?.PublishUri, plan.ProjectRoot),
            repository?.UseProviderEndpointDefaults.ToString(),
            repository?.ApiVersion.ToString(),
            repository?.Trusted.ToString(),
            repository?.Priority?.ToString(),
            repository?.EnsureRegistered.ToString(),
            repository?.UnregisterAfterUse.ToString(),
            repository?.CredentialProvider?.Kind.ToString(),
            repository?.CredentialProvider?.JFrogPlatformUri,
            repository?.CredentialProvider?.JFrogOidcProvider,
            repository?.CredentialProvider?.JFrogOidcProviderType.ToString(),
            publish.OverwriteTagName,
            publish.DoNotMarkAsPreRelease.ToString(),
            publish.GenerateReleaseNotes.ToString(),
            publish.ReuseExistingRelease.ToString(),
            publish.ReplaceExistingAssets.ToString(),
            publish.UseAsDependencyVersionSource.ToString(),
            publish.PublishRequiredModules.ToString(),
            publish.SkipDependenciesCheck.ToString(),
            NormalizeModuleRepositoryFingerprintSource(publish.RequiredModuleSourceRepository, plan.ProjectRoot),
            NormalizeModuleRepositoryFingerprintSource(publish.RequiredModuleSourceRepositoryUri, plan.ProjectRoot),
            publish.Force.ToString());
    }

    private static string? NormalizeModuleRepositoryFingerprintSource(string? source, string projectRoot)
        => string.IsNullOrWhiteSpace(source)
            ? null
            : ManagedModuleRepositoryPathResolver.NormalizeSource(source!, projectRoot);

    internal static string CreatePackageBuildPublishOperationFingerprint(
        ModulePipelinePlan plan,
        ConfigurationPackageBuildSegment segment,
        PackageBuildPublishDestination destination)
    {
        var packageBuild = segment.Configuration ?? throw new InvalidOperationException("PackageBuild configuration is missing.");
        var configuration = MapPackageBuildConfiguration(packageBuild, plan.ProjectRoot);
        var configPath = Path.Combine(plan.ProjectRoot, "module.packagebuild.inline.json");
        var laneLabel = packageBuild.Name ?? configPath;
        var checkpointKey = ResolveSynchronizedReleaseLaneKey(
            plan,
            ReleaseVersionSource.PackageBuild,
            segment,
            laneLabel);
        return CreatePackagePublishOperationFingerprint(
            "PackageBuild",
            laneLabel,
            checkpointKey,
            configPath,
            ToReleasePublishDestination(destination),
            configuration);
    }

    internal static ReleasePublishDestination ToReleasePublishDestination(PackageBuildPublishDestination destination)
        => destination == PackageBuildPublishDestination.NuGet
            ? ReleasePublishDestination.NuGet
            : ReleasePublishDestination.GitHub;

    internal static string CreatePackagePublishOperationFingerprint(
        string laneType,
        string laneLabel,
        string checkpointKey,
        string configurationPath,
        ReleasePublishDestination destination,
        ProjectBuildConfiguration configuration)
        => CreateSynchronizedReleaseFingerprint(
            laneType,
            laneLabel,
            checkpointKey,
            configurationPath,
            destination.ToString(),
            configuration.RootPath,
            configuration.PublishSource,
            configuration.UseGitHubPackages.ToString(),
            configuration.GitHubPackagesOwner,
            configuration.GitHubUsername,
            configuration.GitHubRepositoryName,
            configuration.GitHubReleaseMode,
            configuration.GitHubPrimaryProject,
            configuration.GitHubTagName,
            configuration.GitHubTagTemplate,
            configuration.GitHubTagConflictPolicy);

    internal static string CreatePackageLaneConfigurationFingerprint(
        string laneType,
        string laneLabel,
        string checkpointKey,
        string configurationPath,
        ProjectBuildConfiguration configuration)
        => CreateSynchronizedReleaseFingerprint(
            "PackageLane",
            laneType,
            laneLabel,
            checkpointKey,
            configurationPath,
            configuration.RootPath,
            configuration.ExpectedVersion,
            SerializeSynchronizedReleaseStringMap(configuration.ExpectedVersionMap),
            SerializeSynchronizedReleaseVersionTracks(configuration.VersionTracks),
            SerializeSynchronizedReleaseVersionBindings(configuration.VersionBindings),
            configuration.ExpectedVersionMapAsInclude.ToString(),
            configuration.ExpectedVersionMapUseWildcards.ToString(),
            configuration.AlignPackageVersions.ToString(),
            SerializeSynchronizedReleaseValues(configuration.IncludeProjects),
            SerializeSynchronizedReleaseValues(configuration.ExcludeProjects),
            SerializeSynchronizedReleaseValues(configuration.ExcludeDirectories),
            SerializeSynchronizedReleaseValues(configuration.NugetSource),
            configuration.IncludePrerelease.ToString(),
            configuration.Configuration,
            configuration.OutputPath,
            configuration.ReleaseZipOutputPath,
            configuration.StagingPath,
            configuration.CleanStaging?.ToString(),
            configuration.PlanOnly?.ToString(),
            configuration.PlanOutputPath,
            configuration.UpdateVersions?.ToString(),
            configuration.Build?.ToString(),
            configuration.GraphRestore == true ? configuration.PackStrategy + "|graph-restore" : configuration.PackStrategy,
            configuration.IncludeSymbols?.ToString(),
            configuration.PublishNuget?.ToString(),
            configuration.PublishGitHub?.ToString(),
            configuration.CreateReleaseZip?.ToString(),
            configuration.UseGitHubPackages.ToString(),
            configuration.GitHubPackagesOwner,
            configuration.PublishSource,
            configuration.SkipDuplicate?.ToString(),
            configuration.PublishFailFast?.ToString(),
            configuration.CertificateThumbprint,
            configuration.CertificateStore,
            ((configuration.SignAssemblies ?? !string.IsNullOrWhiteSpace(configuration.CertificateThumbprint)) ||
             (configuration.SignPackages ?? !string.IsNullOrWhiteSpace(configuration.CertificateThumbprint))) &&
            SigningRecoverySettings.Timestamp(configuration.TimestampFallbackUrl) is string fallback
                ? configuration.TimeStampServer + "|fallback=" + fallback
                : configuration.TimeStampServer,
            configuration.SignAssemblies?.ToString(),
            configuration.SignDependencyAssemblies?.ToString(),
            configuration.SignPackages?.ToString(),
            configuration.OverwriteSignedAssemblies?.ToString(),
            configuration.OverwriteSignedPackages?.ToString(),
            configuration.GitHubUsername,
            configuration.GitHubRepositoryName,
            configuration.GitHubIsPreRelease.ToString(),
            configuration.GitHubIncludeProjectNameInTag.ToString(),
            configuration.GitHubGenerateReleaseNotes.ToString(),
            configuration.GitHubReleaseName,
            configuration.GitHubTagName,
            configuration.GitHubTagTemplate,
            configuration.GitHubReleaseMode,
            configuration.GitHubPrimaryProject,
            configuration.GitHubTagConflictPolicy);

    private static string SerializeSynchronizedReleaseStringMap(
        IReadOnlyDictionary<string, string>? values)
        => values is null
            ? string.Empty
            : JsonSerializer.Serialize(values
                .OrderBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static entry => new[] { entry.Key, entry.Value })
                .ToArray());

    private static string SerializeSynchronizedReleaseVersionTracks(
        IReadOnlyDictionary<string, ProjectBuildVersionTrack>? tracks)
        => tracks is null
            ? string.Empty
            : JsonSerializer.Serialize(tracks
                .OrderBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static entry => new[]
                {
                    entry.Key,
                    entry.Value?.ExpectedVersion ?? string.Empty,
                    entry.Value?.AnchorProject ?? string.Empty,
                    entry.Value?.AnchorPackageId ?? string.Empty,
                    SerializeSynchronizedReleaseValues(entry.Value?.Projects),
                    SerializeSynchronizedReleaseValues(entry.Value?.NugetSource),
                    entry.Value?.IncludePrerelease?.ToString() ?? string.Empty
                })
                .ToArray());

    private static string SerializeSynchronizedReleaseVersionBindings(
        IReadOnlyList<ProjectVersionBinding>? bindings)
        => bindings is null
            ? string.Empty
            : JsonSerializer.Serialize(bindings.Select(static binding => new[]
            {
                binding?.Path?.Trim() ?? string.Empty,
                binding?.Project?.Trim() ?? string.Empty,
                binding?.Pattern ?? string.Empty,
                binding?.Replacement ?? string.Empty,
                binding?.SyncAgentPluginCompatibility.ToString() ?? string.Empty
            }).ToArray());

    private static string SerializeSynchronizedReleaseValues(IEnumerable<string>? values)
        => values is null
            ? string.Empty
            : JsonSerializer.Serialize(values.Select(static value => value?.Trim() ?? string.Empty).ToArray());

    internal static string CreateSynchronizedReleaseFingerprint(params string?[] values)
    {
        var serialized = JsonSerializer.Serialize(
            values.Select(static value => value?.Trim() ?? string.Empty).ToArray());
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(serialized)))
            .Replace("-", string.Empty)
            .ToLowerInvariant();
    }
}
