using static PowerForge.ControlledBuildProvenance;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    internal static string ResolveRunDotNetExecutablePath()
    {
        string? configuredPath = Environment.GetEnvironmentVariable("POWERFORGE_DOTNET_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string candidate;
            try
            {
                candidate = Path.GetFullPath(configuredPath.Trim().Trim('"'));
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "POWERFORGE_DOTNET_PATH must identify a rooted trusted dotnet executable.",
                    exception);
            }
            if (!Path.IsPathRooted(configuredPath.Trim().Trim('"')) ||
                !TryResolveTrustedBuildTool("dotnet", out string configuredTool) ||
                !string.Equals(
                    candidate,
                    configuredTool,
                    DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"POWERFORGE_DOTNET_PATH does not identify a trusted dotnet installation: {configuredPath}.");
            }
            return configuredTool;
        }

        if (!TryResolveTrustedBuildTool("dotnet", out string dotNetPath))
        {
            throw new InvalidOperationException(
                "A trusted dotnet executable could not be resolved for the publish run.");
        }
        return dotNetPath;
    }

    internal static string ResolveDotNetChildExecutable(
        string fileName,
        string? workingDirectory = null)
    {
        if (!fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return fileName;

        string? path = DotNetToolchainScope.ActiveDotNetExecutablePath;
        string? expectedSha256 = DotNetToolchainScope.ActiveDotNetExecutableSha256;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = ResolveRunDotNetExecutablePath();
            string sha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
            ValidateDotNetExecutableSnapshot(path, sha256);
            expectedSha256 = sha256;
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                DotNetToolchainScope.ActiveDotNetExecutablePath = path;
                DotNetToolchainScope.ActiveDotNetExecutableSha256 = sha256;
            }
        }
        string resolvedPath = path!;
        ValidateDotNetExecutableSnapshot(resolvedPath, expectedSha256);
        if (DotNetToolchainScope.ActiveToolSnapshotScope && DotNetToolchainScope.ActiveStrictDotNetEnvironment)
        {
            string effectiveWorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : workingDirectory!;
            TrustedDotNetInstallationSnapshot snapshot = DotNetToolchainScope.ActiveDotNetInstallationSnapshot ??=
                TrustedDotNetInstallationSnapshot.Create(
                    resolvedPath,
                    effectiveWorkingDirectory);
            snapshot.EnsureSelection(
                resolvedPath,
                effectiveWorkingDirectory);
            snapshot.ValidateUnchanged(verifyHashes: false);
        }
        return resolvedPath;
    }

    internal static void ValidateActiveDotNetInstallationSnapshot(string fileName, bool verifyHashes)
    {
        string? activePath = DotNetToolchainScope.ActiveDotNetExecutablePath;
        if (string.IsNullOrWhiteSpace(activePath) ||
            !string.Equals(
                Path.GetFullPath(fileName),
                Path.GetFullPath(activePath),
                DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return;
        }
        DotNetToolchainScope.ActiveDotNetInstallationSnapshot?.ValidateUnchanged(verifyHashes);
    }

    internal static string ResolveRunGitExecutablePath()
    {
        string? configuredPath = Environment.GetEnvironmentVariable("POWERFORGE_GIT_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string candidate;
            try
            {
                candidate = Path.GetFullPath(configuredPath.Trim().Trim('"'));
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "POWERFORGE_GIT_PATH must identify a rooted trusted Git executable.",
                    exception);
            }
            if (!Path.IsPathRooted(configuredPath.Trim().Trim('"')) ||
                !TryResolveTrustedBuildTool("git", out string configuredTool) ||
                !string.Equals(
                    candidate,
                    configuredTool,
                    DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"POWERFORGE_GIT_PATH does not identify a trusted Git executable: {configuredPath}.");
            }
            return configuredTool;
        }

        if (!TryResolveTrustedBuildTool("git", out string gitPath))
            throw new InvalidOperationException("A trusted Git executable could not be resolved for the publish run.");
        return gitPath;
    }

    internal static string ResolveGitChildExecutable(string fileName)
    {
        if (!fileName.Equals("git", StringComparison.OrdinalIgnoreCase))
            return fileName;

        string? path = DotNetToolchainScope.ActiveGitExecutablePath;
        string? expectedSha256 = DotNetToolchainScope.ActiveGitExecutableSha256;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = ResolveRunGitExecutablePath();
            string sha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
            ValidateGitExecutableSnapshot(path, sha256);
            expectedSha256 = sha256;
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                PublishProvenanceLease gitExecutableLease = PublishProvenanceLease.Create(new[] { path });
                try
                {
                    ValidateGitExecutableSnapshot(path, sha256);
                    DotNetToolchainScope.ActiveGitExecutablePath = path;
                    DotNetToolchainScope.ActiveGitExecutableSha256 = sha256;
                    DotNetToolchainScope.ActiveGitExecutableLease = gitExecutableLease;
                }
                catch
                {
                    gitExecutableLease.Dispose();
                    throw;
                }
            }
        }
        string resolvedPath = path!;
        PublishProvenanceLease? lease = DotNetToolchainScope.ActiveGitExecutableLease;
        if (DotNetToolchainScope.ActiveToolSnapshotScope && lease is not null)
            lease.ValidateUnchanged();
        else
            ValidateGitExecutableSnapshot(resolvedPath, expectedSha256);
        return resolvedPath;
    }

    internal static void ValidateGitExecutableSnapshot(string path, string? expectedSha256)
    {
        if (!IsIndependentlyTrustedGitExecutable(path))
            throw new InvalidOperationException($"The selected Git executable is not independently trusted: {path}.");
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return;

        string actualSha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The selected Git executable changed after admission: {path}.");
    }

    internal static void ValidateDotNetExecutableSnapshot(string path, string? expectedSha256)
    {
        if (!IsIndependentlyTrustedDotNetExecutable(path))
        {
            throw new InvalidOperationException(
                $"The selected dotnet executable is not independently trusted: {path}.");
        }
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return;

        string actualSha256 = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(path));
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The selected dotnet executable changed after admission: {path}.");
        }
    }

    private static void ValidateExplicitDotNetEnvironmentVariables(
        IReadOnlyDictionary<string, string?>? environmentVariables)
    {
        foreach (KeyValuePair<string, string?> variable in
                 environmentVariables ?? new Dictionary<string, string?>())
        {
            if (IsUncontrolledRuntimeInjectionEnvironmentVariable(variable.Key) &&
                !string.IsNullOrEmpty(variable.Value))
            {
                throw new InvalidOperationException(
                    $"Dotnet environment variable '{variable.Key}' is not allowed because it can inject executable runtime or build behavior.");
            }
        }
    }

    internal static void ValidateNativeAotEnvironmentVariables(DotNetPublishPlan plan)
    {
        bool hasNativeAot = PlanUsesNativeAot(plan);
        if (hasNativeAot &&
            plan.EnvironmentVariables.TryGetValue("PATH", out string? path) &&
            !string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException(
                "An explicit PATH is not allowed for NativeAOT publish because it can replace native compiler or linker tools.");
        }
    }

    private static bool PlanUsesNativeAot(DotNetPublishPlan plan)
        => (plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .SelectMany(target => target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            .Any(combination => combination.Style == DotNetPublishStyle.AotSpeed ||
                                combination.Style == DotNetPublishStyle.AotSize);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            Environment.GetEnvironmentVariables().Keys
                .Cast<object?>()
                .Select(key => key?.ToString())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!),
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: null);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        string resolvedDotNetExecutablePath)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            Environment.GetEnvironmentVariables().Keys
                .Cast<object?>()
                .Select(key => key?.ToString())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!),
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: resolvedDotNetExecutablePath);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames)
        => CreateSafeDotNetChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient: true,
            resolvedDotNetExecutablePath: null);

    internal static IReadOnlyDictionary<string, string?> CreateSafeDotNetChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient,
        string? resolvedDotNetExecutablePath = null)
        => CreateSafeBuildChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient,
            configureDotNetRuntime: true,
            resolvedDotNetExecutablePath: resolvedDotNetExecutablePath);

    internal static IReadOnlyDictionary<string, string?> CreateSafeMsBuildChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient)
        => CreateSafeBuildChildEnvironment(
            environmentVariables,
            inheritedVariableNames,
            removeUnapprovedAmbient,
            configureDotNetRuntime: false,
            resolvedDotNetExecutablePath: null);

    private static IReadOnlyDictionary<string, string?> CreateSafeBuildChildEnvironment(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IEnumerable<string> inheritedVariableNames,
        bool removeUnapprovedAmbient,
        bool configureDotNetRuntime,
        string? resolvedDotNetExecutablePath)
    {
        ValidateExplicitDotNetEnvironmentVariables(environmentVariables);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string?> variable in
                 environmentVariables ?? new Dictionary<string, string?>())
        {
            values[variable.Key] = variable.Value;
        }
        foreach (string name in inheritedVariableNames)
        {
            if (!string.IsNullOrWhiteSpace(name) &&
                !values.ContainsKey(name) &&
                (IsUncontrolledRuntimeInjectionEnvironmentVariable(name) ||
                 (removeUnapprovedAmbient &&
                 !IsApprovedDotNetChildAmbientEnvironmentVariable(name))))
                values[name] = null;
        }
        string? resolvedDotNetPath = configureDotNetRuntime
            ? string.IsNullOrWhiteSpace(resolvedDotNetExecutablePath)
                ? ResolveDotNetChildExecutable("dotnet")
                : Path.GetFullPath(resolvedDotNetExecutablePath)
            : null;
        values["DOTNET_ROOT"] = resolvedDotNetPath is null
            ? null
            : Path.GetDirectoryName(resolvedDotNetPath);
        values["DOTNET_ROOT(x86)"] = null;
        values["DOTNET_MULTILEVEL_LOOKUP"] = configureDotNetRuntime ? "0" : null;
        foreach (string name in DisabledUserMsBuildImportEnvironmentVariables)
            values[name] = "false";
        if (configureDotNetRuntime && DotNetToolchainScope.ActiveNativeAotPublish)
        {
            string dotNetPath = resolvedDotNetPath!;
            string trustedNativeAotPath = BuildTrustedNativeAotPath(
                dotNetPath,
                Environment.GetEnvironmentVariable("PATH"));
            if (DotNetToolchainScope.ActiveToolSnapshotScope)
            {
                TrustedNativeAotPathSnapshot snapshot = DotNetToolchainScope.ActiveNativeAotPathSnapshot ??=
                    TrustedNativeAotPathSnapshot.Create(trustedNativeAotPath);
                snapshot.EnsurePath(trustedNativeAotPath);
                snapshot.ValidateUnchanged(verifyHashes: false);
            }
            values["PATH"] = trustedNativeAotPath;
        }
        return values;
    }

    private static readonly string[] DisabledUserMsBuildImportEnvironmentVariables =
    {
        "ImportUserLocationsByWildcardBeforeMicrosoftCommonProps",
        "ImportUserLocationsByWildcardAfterMicrosoftCommonProps",
        "ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftCommonTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftVisualBasicTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftVisualBasicTargets",
        "ImportUserLocationsByWildcardBeforeMicrosoftNetFrameworkProps",
        "ImportUserLocationsByWildcardAfterMicrosoftNetFrameworkProps",
        "ImportUserLocationsByWildcardBeforeMicrosoftNetFrameworkTargets",
        "ImportUserLocationsByWildcardAfterMicrosoftNetFrameworkTargets"
    };

    private static bool IsApprovedDotNetChildAmbientEnvironmentVariable(string name)
        => IsApprovedControlledBuildEnvironmentVariable(name) ||
           // Sanitizer-generated removals must not erase the runner's lifetime defaults.
           // Explicit caller values (including null) are still copied before filtering.
           name.Equals(DotNetProcessLifetime.DisableNodeReuseEnvironmentVariable, StringComparison.OrdinalIgnoreCase) ||
           name.Equals(DotNetProcessLifetime.DisableCliMsBuildServerEnvironmentVariable, StringComparison.OrdinalIgnoreCase) ||
           name.Equals("APPDATA", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("HOME", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("LOCALAPPDATA", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("NUMBER_OF_PROCESSORS", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("OS", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("SYSTEMDRIVE", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TEMP", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TMP", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("TMPDIR", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("USERPROFILE", StringComparison.OrdinalIgnoreCase);
}
