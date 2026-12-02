using System.Text.RegularExpressions;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    private static readonly Regex AuthorizedConfigurationFileName = new(
        @"^\.release\.authorized\.(?<version>\d+\.\d+\.\d+)\.(?<commit>[0-9a-f]{40}|[0-9a-f]{64})\.json$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex StagedDotNetPublishConfigurationFileName = new(
        @"^\.release\.dotnetpublish\.(?<sha256>[0-9a-f]{64})\.json$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static void BindGeneratedConfigurationInput(
        DotNetPublishPlan plan,
        PowerForgeReleaseRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EffectiveConfigurationPath))
            return;

        string effectiveConfigPath = Path.GetFullPath(request.EffectiveConfigurationPath!.Trim().Trim('"'));
        if (!AuthorizedConfigurationFileName.IsMatch(Path.GetFileName(effectiveConfigPath)))
        {
            throw new InvalidOperationException(
                "Generated configuration attestation is accepted only for the deterministic " +
                ".release.authorized.<version>.<commit>.json wrapper output.");
        }

        string sourceConfigDirectory = Path.GetDirectoryName(Path.GetFullPath(request.ConfigPath))
            ?? Directory.GetCurrentDirectory();
        GitCommandResult gitRootResult = GitClient.CreateTrustedSystemClient()
            .ShowTopLevelAsync(sourceConfigDirectory, request.CancellationToken)
            .GetAwaiter()
            .GetResult();
        if (!gitRootResult.Succeeded || string.IsNullOrWhiteSpace(gitRootResult.StdOut))
        {
            throw new InvalidOperationException(
                "Generated authorized configuration requires a source configuration inside a Git checkout.");
        }

        string gitRoot = Path.GetFullPath(gitRootResult.StdOut.Trim());
        if (PathIsWithin(effectiveConfigPath, gitRoot))
        {
            throw new InvalidOperationException(
                "Generated authorized configuration must be stored outside the release checkout.");
        }

        if (!File.Exists(effectiveConfigPath) ||
            string.IsNullOrWhiteSpace(request.LoadedConfigurationSha256) ||
            !string.Equals(
                AppleNotarizationService.ComputeFileSha256(effectiveConfigPath),
                request.LoadedConfigurationSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Generated configuration attestation does not match the exact configuration loaded by the release engine.");
        }

        string effectiveConfigDirectory = Path.GetDirectoryName(effectiveConfigPath)
            ?? throw new InvalidOperationException("Generated authorized configuration directory could not be resolved.");
        string[] referencedConfigurationPaths = ResolveStagedConfigurationReferences(effectiveConfigPath).ToArray();
        string? invalidReference = referencedConfigurationPaths.FirstOrDefault(path => !IsTrustedStagedConfiguration(path));
        if (invalidReference is not null)
        {
            throw new InvalidOperationException(
                $"Staged DotNet publish configuration '{invalidReference}' is missing or does not match its SHA-256 filename.");
        }

        string[] stagedConfigurationPaths = plan.ConfigurationInputPaths
            .Concat(referencedConfigurationPaths)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Where(path => string.Equals(
                Path.GetDirectoryName(path),
                effectiveConfigDirectory,
                StringComparison.OrdinalIgnoreCase))
            .Where(path => IsTrustedStagedConfiguration(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        plan.ConfigurationInputPaths = plan.ConfigurationInputPaths
            .Concat(new[] { effectiveConfigPath })
            .Concat(stagedConfigurationPaths)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        plan.GeneratedConfigurationInputPaths = new[] { effectiveConfigPath }
            .Concat(stagedConfigurationPaths)
            .ToArray();
        plan.GeneratedConfigurationInputSha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [effectiveConfigPath] = request.LoadedConfigurationSha256!
        };
        foreach (string stagedConfigurationPath in stagedConfigurationPaths)
        {
            Match stagedMatch = StagedDotNetPublishConfigurationFileName.Match(Path.GetFileName(stagedConfigurationPath));
            plan.GeneratedConfigurationInputSha256[stagedConfigurationPath] = stagedMatch.Groups["sha256"].Value;
        }
        plan.GeneratedProvenancePaths = request.GeneratedProvenancePaths.ToArray();
        DotNetPublishPipelineRunner.ValidateGeneratedConfigurationInputs(plan);
    }

    private static bool IsTrustedStagedConfiguration(string path)
    {
        if (!File.Exists(path))
            return false;
        Match match = StagedDotNetPublishConfigurationFileName.Match(Path.GetFileName(path));
        return match.Success && string.Equals(
            AppleNotarizationService.ComputeFileSha256(path),
            match.Groups["sha256"].Value,
            StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> ResolveStagedConfigurationReferences(string effectiveConfigPath)
    {
        PowerForgeReleaseSpec effectiveSpec = LoadConfiguration(effectiveConfigPath);
        string? reference = effectiveSpec.Tools?.DotNetPublishConfigPath;
        if (string.IsNullOrWhiteSpace(reference))
            yield break;
        string directory = Path.GetDirectoryName(effectiveConfigPath) ?? Directory.GetCurrentDirectory();
        yield return Path.GetFullPath(Path.IsPathRooted(reference)
            ? reference
            : Path.Combine(directory, reference));
    }

    internal static IEnumerable<PowerForgeReleaseAssetEntry> CreateConfigurationAssetEntries(
        DotNetPublishPlan? plan,
        string? checksumsPath)
    {
        DotNetPublishPipelineRunner.ValidateGeneratedConfigurationInputs(plan);
        if (plan is null)
            yield break;

        string stagingDirectory = !string.IsNullOrWhiteSpace(checksumsPath)
            ? Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(checksumsPath!))!,
                "release.configuration-assets")
            : Path.Combine(
                Path.GetTempPath(),
                "PowerForge.ReleaseConfigurationAssets",
                Guid.NewGuid().ToString("N"));
        foreach (string path in GetDotNetGitHubConfigurationAssets(plan, stagingDirectory))
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            yield return new PowerForgeReleaseAssetEntry
            {
                Path = Path.GetFullPath(path),
                Category = PowerForgeReleaseAssetCategory.Metadata,
                Source = "AuthorizedConfiguration"
            };
        }
    }

    private static bool PathIsWithin(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, FrameworkCompatibility.GetPathStringComparison(root));
    }
}
