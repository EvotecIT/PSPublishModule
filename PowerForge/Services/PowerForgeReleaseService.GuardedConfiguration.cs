using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    private static ModulePipelineConfigurationContext LoadGuardedModule(
        PowerForgeReleaseSpec spec, string source, string repositoryRoot)
    {
        var module = spec.Module ?? throw new InvalidOperationException("Guarded release requires a module section.");
        if (!string.IsNullOrWhiteSpace(module.ScriptPath))
            throw new InvalidOperationException("Guarded release requires a JSON module configuration.");
        var configurationDirectory = Path.GetDirectoryName(source)!;
        var moduleRoot = PathTokenProtection.GetFullPath(configurationDirectory, module.RepositoryRoot ?? ".");
        var moduleConfig = string.IsNullOrWhiteSpace(module.ConfigPath)
            ? Path.Combine(repositoryRoot, "powerforge.json")
            : PathTokenProtection.GetFullPath(moduleRoot, module.ConfigPath!);
        var context = new ModulePipelineConfigurationService().Load(moduleConfig);
        module.ModuleName = FirstNonEmpty(module.ModuleName, context.Spec.Build.Name)!;
        module.ConfigPath = moduleConfig;
        module.ManifestPath = string.IsNullOrWhiteSpace(module.ManifestPath)
            ? Path.Combine(context.ProjectRoot, $"{module.ModuleName}.psd1")
            : PathTokenProtection.GetFullPath(moduleRoot, module.ManifestPath!);
        return context;
    }

    private static void ApplyGuardedReleaseConfiguration(
        PowerForgeReleaseSpec spec, PowerForgeGuardedReleaseRequest request, string revision)
    {
        var packages = spec.Packages ?? throw new InvalidOperationException("Guarded release requires a packages section.");
        var publish = request.Operation == PowerForgeGuardedReleaseOperation.Publish;
        if (publish && spec.GitHub is null)
            throw new InvalidOperationException("Guarded publication requires a GitHub section.");
        var github = spec.GitHub ??= new PowerForgeReleaseGitHubOptions();
        if (spec.Module!.IncludesPackages)
            throw new InvalidOperationException("Guarded release requires its packages in the separate Packages section.");
        if (packages.VersionTracks is null || packages.VersionTracks.Count == 0)
            throw new InvalidOperationException("Guarded release requires at least one package version track.");

        spec.Module.ModuleVersion = request.Version;
        foreach (var track in packages.VersionTracks.Values)
            track.ExpectedVersion = request.Version;

        github.Commitish = publish || request.Operation == PowerForgeGuardedReleaseOperation.Plan ? revision : null;
        if (publish)
        {
            packages.UpdateVersions = false;
        }
        else
        {
            github.Publish = false;
            if (spec.Tools?.GitHub is { } toolDestination)
                toolDestination.Publish = false;
        }
        if (string.IsNullOrWhiteSpace(request.GitHubTokenEnvironmentVariable))
            return;

        var name = request.GitHubTokenEnvironmentVariable!;
        if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
            throw new InvalidOperationException($"GitHub credential environment variable '{name}' is missing or empty.");

        github.Token = github.TokenFilePath = null;
        github.TokenEnvName = name;
        packages.GitHubAccessToken = packages.GitHubAccessTokenFilePath = null;
        packages.GitHubAccessTokenEnvName = name;
        if (spec.Tools?.GitHub is { } tools)
        {
            tools.Token = tools.TokenFilePath = null;
            tools.TokenEnvName = name;
        }
    }

    private static void ValidateGuardedSigning(
        PowerForgeReleaseSpec spec,
        ModulePipelineConfigurationContext module,
        PowerForgeGuardedReleaseResult result,
        bool planOnly,
        string configurationDirectory)
    {
        // Planning has no signing side effects and can be run on hosts without a certificate store.
        if (planOnly)
            return;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            throw new InvalidOperationException("Guarded signing requires the Windows certificate store.");
        var packages = spec.Packages!;
        if (string.IsNullOrWhiteSpace(packages.CertificateThumbprint) ||
            !Enum.TryParse<StoreLocation>(packages.CertificateStore, true, out var storeLocation) ||
            !Enum.IsDefined(typeof(StoreLocation), storeLocation))
            throw new InvalidOperationException("The release config must specify the package signing certificate thumbprint and store.");
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        using var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, packages.CertificateThumbprint!, validOnly: false)
            .Cast<X509Certificate2>().FirstOrDefault();
        if (certificate is null)
            throw new InvalidOperationException($"Signing certificate '{packages.CertificateThumbprint}' was not found in {storeLocation}\\My.");
        CodeSigningCertificateValidation.Validate(certificate);
        if (certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(7))
            throw new InvalidOperationException($"Signing certificate '{certificate.Thumbprint}' expires on {certificate.NotAfter.ToUniversalTime():O}.");
        result.CertificateThumbprint = certificate.Thumbprint;
        result.CertificateExpiresUtc = certificate.NotAfter.ToUniversalTime();

        var gallery = module.Spec.Segments.OfType<ConfigurationPublishSegment>().Select(segment => segment.Configuration)
            .FirstOrDefault(configuration => configuration.Enabled && configuration.Destination == PublishDestination.PowerShellGallery);
        var files = new[] { packages.PublishApiKeyFilePath, packages.GitHubAccessTokenFilePath, spec.GitHub?.TokenFilePath }
            .Where(file => !string.IsNullOrWhiteSpace(file))
            .Select(file => PathTokenProtection.GetFullPath(configurationDirectory, file!));
        if (!string.IsNullOrWhiteSpace(gallery?.ApiKeyFilePath))
            files = files.Append(PathTokenProtection.GetFullPath(module.ProjectRoot, gallery!.ApiKeyFilePath!));
        foreach (var path in files.Distinct())
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0)
                throw new InvalidOperationException($"Required release credential file is missing or empty: {path}");
        }
    }

    internal object PrepareReleaseMetadata(string sourcePath, string? effectivePath, string version,
        Func<string, string, string, ModulePipelineResult> prepareManifest)
    {
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("PrepareMetadata requires an exact x.y.z version.");
        var spec = LoadConfiguration(string.IsNullOrWhiteSpace(effectivePath) ? sourcePath : effectivePath!);
        ApplyGuardedReleaseConfiguration(spec, new PowerForgeGuardedReleaseRequest
        {
            Operation = PowerForgeGuardedReleaseOperation.PrepareMetadata,
            Version = version
        }, string.Empty);
        var module = LoadGuardedModule(spec, sourcePath, Path.GetDirectoryName(sourcePath)!);
        var output = Path.Combine(Path.GetTempPath(), "PowerForge", "ReleaseEvidence", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        return PrepareGuardedMetadata(spec, new PowerForgeReleaseRequest
        {
            ConfigPath = sourcePath,
            ModuleVersion = version
        }, module, output, prepareManifest);
    }

    private object PrepareGuardedMetadata(
        PowerForgeReleaseSpec spec, PowerForgeReleaseRequest request,
        ModulePipelineConfigurationContext moduleConfig, string evidence,
        Func<string, string, string, ModulePipelineResult> prepareManifest)
    {
        var readme = ResolveGuardedReadme(moduleConfig);
        string? amendedReadme = null;
        if (!string.IsNullOrWhiteSpace(readme))
        {
            var source = File.ReadAllText(readme!);
            var header = new Regex(@"(?m)^Help Version: [^\r\n]*", RegexOptions.CultureInvariant);
            if (header.Matches(source).Count != 1)
                throw new InvalidOperationException($"Generated module README must contain one Help Version field: {readme}");
            amendedReadme = header.Replace(source, $"Help Version: {request.ModuleVersion}");
        }

        var packages = spec.Packages!;
        packages.StagingPath = Path.Combine(evidence, "projects");
        packages.OutputPath = Path.Combine(evidence, "packages");
        packages.ReleaseZipOutputPath = Path.Combine(evidence, "releases");
        packages.PlanOutputPath = Path.Combine(evidence, "project.build.plan.json");
        packages.CleanStaging = false;
        packages.CreateReleaseZip = false;
        packages.SignAssemblies = false;
        packages.SignPackages = false;
        var packageResult = _executePackages(new ProjectBuildHostRequest
        {
            ConfigPath = request.ConfigPath,
            ExecuteBuild = true,
            PlanOnly = false,
            UpdateVersions = true,
            Build = false,
            StageNuget = false,
            PublishNuget = false,
            PublishGitHub = false,
            CancellationToken = request.CancellationToken
        }, packages, request.ConfigPath);
        if (!packageResult.Success)
            throw new InvalidOperationException(packageResult.ErrorMessage ?? "Project version preparation failed.");

        request.CancellationToken.ThrowIfCancellationRequested();
        var result = prepareManifest(moduleConfig.ConfigPath, request.ModuleVersion!, Path.Combine(evidence, "module"));
        if (amendedReadme is not null)
            File.WriteAllText(readme!, amendedReadme, new UTF8Encoding(false));
        return new
        {
            Success = true,
            Operation = "PrepareMetadata",
            Version = request.ModuleVersion,
            Packages = packageResult.Result,
            Module = result,
            OutputRoot = evidence
        };
    }

    private static string? ResolveGuardedReadme(ModulePipelineConfigurationContext module)
    {
        var configured = module.Spec.Segments.OfType<ConfigurationDocumentationSegment>()
            .FirstOrDefault()?.Configuration.PathReadme;
        return string.IsNullOrWhiteSpace(configured)
            ? null
            : PathTokenProtection.GetFullPath(module.ProjectRoot, configured!);
    }
}
