using System.Collections;

namespace PowerForge;

internal sealed class DotNetRepositoryReleasePreparationService
{
    public DotNetRepositoryReleasePreparedContext Prepare(DotNetRepositoryReleasePreparationRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        SigningRecoverySettings.ValidateParallelism(request.SignParallelism);
        if (request.VersionLookupParallelism is < 1 or > 32) throw new System.ArgumentOutOfRangeException(nameof(request.VersionLookupParallelism));
        if (request.PackageValidationParallelism is < 1 or > 32) throw new System.ArgumentOutOfRangeException(nameof(request.PackageValidationParallelism));
        if (request.ToolPublishParallelism is < 1 or > 8) throw new System.ArgumentOutOfRangeException(nameof(request.ToolPublishParallelism));
        if (request.PublishParallelism is < 1 or > 32) throw new System.ArgumentOutOfRangeException(nameof(request.PublishParallelism));
        if (string.IsNullOrWhiteSpace(request.CurrentPath))
            throw new ArgumentException("Current path is required.", nameof(request));

        var rootPath = string.IsNullOrWhiteSpace(request.RootPath)
            ? request.CurrentPath
            : ProjectBuildConfigurationLoader.ResolveOptionalPath(request.RootPath, request.CurrentPath)!;

        var secret = ProjectBuildConfigurationLoader.ResolveSecret(
            request.NugetCredentialSecret,
            request.NugetCredentialSecretFilePath,
            request.NugetCredentialSecretEnvName,
            request.CurrentPath);
        var credential = (!string.IsNullOrWhiteSpace(request.NugetCredentialUserName) || !string.IsNullOrWhiteSpace(secret))
            ? new RepositoryCredential
            {
                UserName = string.IsNullOrWhiteSpace(request.NugetCredentialUserName) ? null : request.NugetCredentialUserName!.Trim(),
                Secret = secret
            }
            : null;

        var publishApiKey = ProjectBuildConfigurationLoader.ResolveSecret(
            request.PublishApiKey,
            request.PublishApiKeyFilePath,
            request.PublishApiKeyEnvName,
            request.CurrentPath);

        var expectedByProject = ParseExpectedVersionMap(request.ExpectedVersionMap);
        var mappedStore = request.CertificateStore == CertificateStoreLocation.LocalMachine
            ? PowerForge.CertificateStoreLocation.LocalMachine
            : PowerForge.CertificateStoreLocation.CurrentUser;

        return new DotNetRepositoryReleasePreparedContext
        {
            RootPath = rootPath,
            Spec = new DotNetRepositoryReleaseSpec
            {
                RootPath = rootPath,
                ExpectedVersion = request.ExpectedVersion,
                ExpectedVersionsByProject = expectedByProject.Count == 0 ? null : expectedByProject,
                ExpectedVersionMapAsInclude = request.ExpectedVersionMapAsInclude,
                ExpectedVersionMapUseWildcards = request.ExpectedVersionMapUseWildcards,
                AlignPackageVersions = request.AlignPackageVersions,
                IncludeProjects = request.IncludeProject,
                ExcludeProjects = request.ExcludeProject,
                ExcludeDirectories = request.ExcludeDirectories,
                VersionSources = request.NugetSource,
                VersionSourceCredential = credential,
                IncludePrerelease = request.IncludePrerelease,
                Configuration = string.IsNullOrWhiteSpace(request.Configuration) ? "Release" : request.Configuration,
                OutputPath = ProjectBuildConfigurationLoader.ResolveOptionalPath(request.OutputPath, rootPath),
                CertificateThumbprint = request.CertificateThumbprint,
                CertificateStore = mappedStore,
                SignParallelism = request.SignParallelism,
                VersionLookupParallelism = request.VersionLookupParallelism,
                PackageValidationParallelism = request.PackageValidationParallelism,
                ToolPublishParallelism = request.ToolPublishParallelism,
                GraphRestore = request.GraphRestore,
                PublishParallelism = request.PublishParallelism,
                SigningCheckpointDirectory = request.SigningCheckpointDirectory,
                TimestampFallbackUrl = request.TimestampFallbackUrl,
                TimeStampServer = request.TimeStampServer,
                SignAssemblies = ResolveSigningEnabled(request.SignAssemblies, request.CertificateThumbprint),
                SignDependencyAssemblies = request.SignDependencyAssemblies ?? false,
                SignPackages = ResolveSigningEnabled(request.SignPackages, request.CertificateThumbprint),
                OverwriteSignedAssemblies = request.OverwriteSignedAssemblies,
                OverwriteSignedPackages = request.OverwriteSignedPackages,
                Pack = !request.SkipPack,
                IncludeSymbols = request.IncludeSymbols,
                Publish = request.Publish,
                PublishSource = request.PublishSource,
                PublishApiKey = publishApiKey,
                SkipDuplicate = request.SkipDuplicate,
                PublishFailFast = request.PublishFailFast
            }
        };
    }

    private static bool ResolveSigningEnabled(bool? configuredValue, string? certificateThumbprint)
        => configuredValue ?? !string.IsNullOrWhiteSpace(certificateThumbprint);

    private static Dictionary<string, string> ParseExpectedVersionMap(IDictionary? entries)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (entries is null || entries.Count == 0)
            return map;

        foreach (DictionaryEntry entry in entries)
        {
            var key = entry.Key?.ToString()?.Trim();
            var value = entry.Value?.ToString()?.Trim();

            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("ExpectedVersionMap entries must include both project name and version.", nameof(entries));

            map[key!] = value!;
        }

        return map;
    }
}
