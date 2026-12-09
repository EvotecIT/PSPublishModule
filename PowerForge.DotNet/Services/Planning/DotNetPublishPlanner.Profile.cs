namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    internal static DotNetPublishSpec ResolveProfile(DotNetPublishSpec spec)
    {
        var profiles = (spec.Profiles ?? Array.Empty<DotNetPublishProfile>())
            .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
            .ToArray();
        if (profiles.Length == 0)
            return spec;

        var profileName = !string.IsNullOrWhiteSpace(spec.Profile)
            ? spec.Profile!.Trim()
            : profiles.FirstOrDefault(p => p.Default)?.Name;
        if (string.IsNullOrWhiteSpace(profileName))
            return spec;

        var profile = profiles.FirstOrDefault(p => p.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            throw new ArgumentException($"Profile '{profileName}' was not found.", nameof(spec));

        var selectedTargets = CloneTargets(spec.Targets ?? Array.Empty<DotNetPublishTarget>());
        var profileTargets = profile.Targets ?? Array.Empty<string>();
        if (profileTargets.Length > 0)
        {
            var names = new HashSet<string>(
                profileTargets.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var missing = names.Where(n => selectedTargets.All(t => !t.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (missing.Length > 0)
                throw new ArgumentException(
                    $"Profile '{profile.Name}' references unknown target(s): {string.Join(", ", missing)}.",
                    nameof(spec));

            selectedTargets = selectedTargets.Where(t => names.Contains(t.Name)).ToArray();
        }

        if (selectedTargets.Length == 0)
            throw new ArgumentException($"Profile '{profile.Name}' did not resolve any targets.", nameof(spec));

        var selectedTargetNames = new HashSet<string>(
            selectedTargets.Select(t => t.Name),
            StringComparer.OrdinalIgnoreCase);

        var allTargetNames = new HashSet<string>(
            (spec.Targets ?? Array.Empty<DotNetPublishTarget>())
                .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
                .Select(t => t.Name.Trim()),
            StringComparer.OrdinalIgnoreCase);
        ValidateAdditionalPublishTargetNames(spec.Installers, allTargetNames, nameof(spec));

        var selectedInstallers = CloneInstallers(spec.Installers ?? Array.Empty<DotNetPublishInstaller>())
            .Where(i =>
                string.IsNullOrWhiteSpace(i.PrepareFromTarget)
                || selectedTargetNames.Contains(i.PrepareFromTarget.Trim()))
            .ToArray();
        foreach (var installer in selectedInstallers)
            RetainSelectedAdditionalPublishTargets(installer.Versioning, selectedTargetNames);

        var runtimes = (profile.Runtimes ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var frameworks = (profile.Frameworks ?? Array.Empty<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (runtimes.Length > 0)
        {
            foreach (var t in selectedTargets)
                t.Publish.Runtimes = runtimes;
        }

        if (frameworks.Length > 0)
        {
            var first = frameworks[0];
            foreach (var t in selectedTargets)
            {
                t.Publish.Framework = first;
                t.Publish.Frameworks = frameworks;
            }
        }

        if (profile.Style.HasValue)
        {
            foreach (var t in selectedTargets)
            {
                t.Publish.Style = profile.Style.Value;
                t.Publish.Styles = new[] { profile.Style.Value };
            }
        }

        var dotNet = CloneDotNet(spec.DotNet);
        if (runtimes.Length > 0)
            dotNet.Runtimes = runtimes;

        return new DotNetPublishSpec
        {
            SchemaVersion = spec.SchemaVersion,
            Profile = profile.Name,
            Profiles = spec.Profiles ?? Array.Empty<DotNetPublishProfile>(),
            Projects = CloneProjects(spec.Projects),
            SigningProfiles = DotNetPublishSigningProfileResolver.CloneSigningProfiles(spec.SigningProfiles),
            Bundles = CloneBundles(spec.Bundles)
                .Where(b =>
                    string.IsNullOrWhiteSpace(b.PrepareFromTarget)
                    || selectedTargetNames.Contains(b.PrepareFromTarget.Trim()))
                .ToArray(),
            Installers = selectedInstallers,
            StorePackages = CloneStorePackages(spec.StorePackages)
                .Where(i =>
                    string.IsNullOrWhiteSpace(i.PrepareFromTarget)
                    || selectedTargetNames.Contains(i.PrepareFromTarget.Trim()))
                .ToArray(),
            BenchmarkGates = CloneBenchmarkGates(spec.BenchmarkGates),
            Hooks = CloneCommandHooks(spec.Hooks),
            Matrix = CloneMatrix(spec.Matrix),
            DotNet = dotNet,
            Targets = selectedTargets,
            Outputs = CloneOutputs(spec.Outputs)
        };
    }

    internal static void RetainSelectedAdditionalPublishTargets(
        DotNetPublishMsiVersionOptions? versioning,
        ISet<string> selectedTargetNames)
    {
        if (versioning is null)
            return;
        if (selectedTargetNames is null)
            throw new ArgumentNullException(nameof(selectedTargetNames));

        versioning.AdditionalPublishTargets = (versioning.AdditionalPublishTargets ?? Array.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name) && selectedTargetNames.Contains(name.Trim()))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static void ValidateAdditionalPublishTargetNames(
        IEnumerable<DotNetPublishInstaller>? installers,
        ISet<string> allTargetNames,
        string parameterName)
    {
        if (allTargetNames is null)
            throw new ArgumentNullException(nameof(allTargetNames));

        foreach (var installer in installers ?? Array.Empty<DotNetPublishInstaller>())
        {
            if (installer?.Versioning is not { Enabled: true, ApplyToPublish: true })
                continue;

            string[] missingAdditionalTargets = (installer.Versioning.AdditionalPublishTargets ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Where(name => !allTargetNames.Contains(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (missingAdditionalTargets.Length > 0)
            {
                throw new ArgumentException(
                    $"Installer '{installer.Id}' references unknown additional publish target(s): {string.Join(", ", missingAdditionalTargets)}.",
                    parameterName);
            }
        }
    }

    private static DotNetPublishDotNetOptions CloneDotNet(DotNetPublishDotNetOptions dotNet)
    {
        dotNet ??= new DotNetPublishDotNetOptions();
        return new DotNetPublishDotNetOptions
        {
            ProjectRoot = dotNet.ProjectRoot,
            AllowOutputOutsideProjectRoot = dotNet.AllowOutputOutsideProjectRoot,
            AllowManifestOutsideProjectRoot = dotNet.AllowManifestOutsideProjectRoot,
            LockedOutputGuard = dotNet.LockedOutputGuard,
            OnLockedOutput = dotNet.OnLockedOutput,
            LockedOutputSampleLimit = dotNet.LockedOutputSampleLimit,
            SolutionPath = dotNet.SolutionPath,
            Configuration = dotNet.Configuration,
            Restore = dotNet.Restore,
            Clean = dotNet.Clean,
            Build = dotNet.Build,
            NoRestoreInPublish = dotNet.NoRestoreInPublish,
            NoBuildInPublish = dotNet.NoBuildInPublish,
            UseControlledSourceProvenance = dotNet.UseControlledSourceProvenance,
            Runtimes = (dotNet.Runtimes ?? Array.Empty<string>()).ToArray(),
            TrustedBuildPackages = (dotNet.TrustedBuildPackages ?? Array.Empty<string>()).ToArray(),
            MsBuildProperties = dotNet.MsBuildProperties is null
                ? null
                : new Dictionary<string, string>(dotNet.MsBuildProperties, StringComparer.OrdinalIgnoreCase),
            EnvironmentVariables = CloneEnvironmentVariables(dotNet.EnvironmentVariables)
        };
    }

    private static Dictionary<string, DotNetPublishEnvironmentVariable>? CloneEnvironmentVariables(
        Dictionary<string, DotNetPublishEnvironmentVariable>? environmentVariables)
    {
        if (environmentVariables is null)
            return null;

        var clone = new Dictionary<string, DotNetPublishEnvironmentVariable>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in environmentVariables)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
                continue;

            var value = entry.Value ?? new DotNetPublishEnvironmentVariable();
            clone[entry.Key.Trim()] = new DotNetPublishEnvironmentVariable
            {
                Value = value.Value,
                FromEnvironmentVariable = value.FromEnvironmentVariable,
                FromEnvironmentVariables = (value.FromEnvironmentVariables ?? Array.Empty<string>()).ToArray(),
                Required = value.Required,
                ResolvePathRelativeToProjectRoot = value.ResolvePathRelativeToProjectRoot,
                Secret = value.Secret
            };
        }

        return clone;
    }

    private static Dictionary<string, string?> ResolveDotNetEnvironmentVariables(
        Dictionary<string, DotNetPublishEnvironmentVariable>? environmentVariables,
        string projectRoot,
        bool enforceRequired)
    {
        var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in environmentVariables ?? new Dictionary<string, DotNetPublishEnvironmentVariable>(StringComparer.OrdinalIgnoreCase))
        {
            var targetName = (entry.Key ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(targetName))
                continue;

            var definition = entry.Value ?? new DotNetPublishEnvironmentVariable();
            var value = definition.Value;
            var sources = BuildEnvironmentSourceList(targetName, definition);

            if (value is null)
            {
                foreach (var source in sources)
                {
                    var candidate = GetEnvironmentVariable(source);
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        value = candidate;
                        break;
                    }
                }
            }

            if (enforceRequired && definition.Required && string.IsNullOrWhiteSpace(value))
            {
                var sourceList = sources.Length == 0
                    ? targetName
                    : string.Join(", ", sources);
                throw new InvalidOperationException(
                    $"Required dotnet environment variable '{targetName}' could not be resolved. " +
                    $"Set one of: {sourceList}.");
            }

            if (value is not null && definition.ResolvePathRelativeToProjectRoot)
                value = DotNetPublishPaths.ResolvePath(projectRoot, value);

            if (value is not null)
                resolved[targetName] = value;
        }

        return resolved;
    }

    private static string[] BuildEnvironmentSourceList(string targetName, DotNetPublishEnvironmentVariable definition)
    {
        var sources = new List<string>();
        if (!string.IsNullOrWhiteSpace(definition.FromEnvironmentVariable))
            sources.Add(definition.FromEnvironmentVariable!.Trim());

        foreach (var source in definition.FromEnvironmentVariables ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(source))
                sources.Add(source.Trim());
        }

        if (sources.Count == 0)
            sources.Add(targetName);

        return sources
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? GetEnvironmentVariable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value))
            return value;

        try
        {
            value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        catch
        {
            // Non-Windows platforms may not support user-scoped environment variables.
        }

        try
        {
            return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
        }
        catch
        {
            return null;
        }
    }

    private static DotNetPublishStatePreservationOptions? NormalizeStatePreservationOptions(
        string targetName,
        DotNetPublishStatePreservationOptions? state)
    {
        var clone = CloneStatePreservationOptions(state);
        if (clone is null) return null;
        if (!clone.Enabled) return clone;

        clone.StoragePath = string.IsNullOrWhiteSpace(clone.StoragePath)
            ? null
            : clone.StoragePath!.Trim();

        var rules = CloneStateRules(clone.Rules);
        if (rules.Length == 0)
            throw new ArgumentException($"Target '{targetName}' State requires at least one rule when Enabled=true.");

        for (var i = 0; i < rules.Length; i++)
        {
            var rule = rules[i];
            if (string.IsNullOrWhiteSpace(rule.SourcePath))
            {
                throw new ArgumentException(
                    $"Target '{targetName}' State rule at index {i} requires SourcePath.");
            }

            rule.SourcePath = rule.SourcePath.Trim();
            rule.DestinationPath = string.IsNullOrWhiteSpace(rule.DestinationPath)
                ? rule.SourcePath
                : rule.DestinationPath!.Trim();
        }

        clone.Rules = rules;
        return clone;
    }
}
