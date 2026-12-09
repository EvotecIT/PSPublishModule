using System.Globalization;
using System.Text;
using static PowerForge.DotNetPublishPipelineRunner;
using static PowerForge.MsiVersionStateLedger;

namespace PowerForge;

/// <summary>
/// Resolves MSI versions and coordinates the shared Git-tag MSI version authority.
/// </summary>
internal static class MsiVersionAuthority
{
    internal static string NormalizeMsiGitRemote(string? value)
    {
        var remote = string.IsNullOrWhiteSpace(value) ? "origin" : value!.Trim();
        if (remote.StartsWith("-", StringComparison.Ordinal)
            || remote.Any(char.IsControl)
            || remote.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException(
                "The MSI version Git remote is invalid. Use a configured remote name or credential-free URL.");
        }

        if (Uri.TryCreate(remote, UriKind.Absolute, out var uri)
            && !string.IsNullOrWhiteSpace(uri.UserInfo)
            && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || uri.UserInfo.Contains(':')))
        {
            throw new InvalidOperationException(
                "The MSI version Git remote must not contain embedded credentials. " +
                "Use the normal Git credential flow instead.");
        }

        return remote;
    }

    internal static string NormalizeMsiGitRefPath(string? value, string label, string? defaultValue = null)
    {
        var candidate = string.IsNullOrWhiteSpace(value) ? defaultValue : value;
        if (string.IsNullOrWhiteSpace(candidate))
            throw new InvalidOperationException($"{label} cannot be empty.");

        var normalized = new StringBuilder(candidate!.Length);
        var previousSeparator = false;
        foreach (var character in candidate.Trim().ToLowerInvariant())
        {
            var allowed = (character >= 'a' && character <= 'z')
                          || (character >= '0' && character <= '9')
                          || character is '-' or '_' or '.';
            if (allowed)
            {
                normalized.Append(character);
                previousSeparator = false;
                continue;
            }

            if (character == '/')
            {
                if (!previousSeparator && normalized.Length > 0)
                    normalized.Append('/');
                previousSeparator = true;
                continue;
            }

            if (!previousSeparator && normalized.Length > 0)
                normalized.Append('-');
            previousSeparator = true;
        }

        var result = normalized.ToString().Trim('/', '.', '-');
        var segments = result.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0
            || segments.Any(segment => segment is "." or ".." || segment.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"{label} '{candidate}' cannot form a safe Git ref path.");
        }

        return string.Join("/", segments);
    }

    private static MsiVersionState? ReadMsiGitTagVersionState(
        string projectRoot,
        string remote,
        string tagPrefix,
        string authorityKey)
    {
        var refPrefix = BuildMsiGitTagRefPrefix(tagPrefix, authorityKey);
        ValidateMsiGitRef(projectRoot, refPrefix + "0.0.0");
        var result = DotNetPublishProcessExecutor.RunProcessCore(
            "git",
            projectRoot,
            new[] { "ls-remote", "--refs", "--tags", remote, refPrefix + "*" },
            TimeSpan.FromSeconds(30),
            environmentVariables: null);
        if (result.ExitCode != 0 || result.TimedOut)
        {
            throw new InvalidOperationException(
                $"Unable to read shared MSI version authority ref '{refPrefix}' from the configured Git remote. " +
                "Verify Git connectivity and credentials before publishing.");
        }

        MsiVersionState? latest = null;
        foreach (var line in result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('\t');
            if (separator < 0 || separator + 1 >= line.Length)
                continue;

            var gitRef = line.Substring(separator + 1).Trim();
            if (!gitRef.StartsWith(refPrefix, StringComparison.Ordinal))
                continue;

            var version = gitRef.Substring(refPrefix.Length);
            if (!TryParseMsiVersion(version, out var major, out var minor, out var patch))
                continue;

            var candidate = new MsiVersionState
            {
                LastPatch = patch,
                Version = $"{major}.{minor}.{patch}"
            };
            latest = SelectLatestMsiVersionState(latest, candidate);
        }

        return latest;
    }

    internal static void ReserveMsiGitTagVersion(
        DotNetPublishMsiVersionPlan version,
        string context,
        string reservationOwner)
    {
        if (version.Authority != DotNetPublishMsiVersionAuthorityKind.GitTags)
            return;

        if (string.IsNullOrWhiteSpace(version.AuthorityWorkingDirectory)
            || string.IsNullOrWhiteSpace(version.AuthorityKey)
            || string.IsNullOrWhiteSpace(version.GitRemote)
            || string.IsNullOrWhiteSpace(version.GitTagPrefix))
        {
            throw new InvalidOperationException(
                $"Shared Git-tag MSI authority is incomplete for {context}.");
        }

        var workingDirectory = version.AuthorityWorkingDirectory!;
        var remote = NormalizeMsiGitRemote(version.GitRemote);
        var tagPrefix = NormalizeMsiGitRefPath(version.GitTagPrefix, "MSI version Git tag prefix", "powerforge-msi");
        var authorityKey = NormalizeMsiGitRefPath(version.AuthorityKey, "MSI version authority key");
        var targetRef = BuildMsiGitTagRefPrefix(tagPrefix, authorityKey) + version.Version;
        ValidateMsiGitRef(workingDirectory, targetRef);

        var head = RunRequiredGit(workingDirectory, "rev-parse", "HEAD");
        var emptyTree = CreateEmptyGitTree(workingDirectory);
        var timestamp = DateTimeOffset.UtcNow;
        var identityEnvironment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["GIT_AUTHOR_NAME"] = "PowerForge MSI Authority",
            ["GIT_AUTHOR_EMAIL"] = "powerforge-msi@invalid.local",
            ["GIT_AUTHOR_DATE"] = timestamp.ToString("o", CultureInfo.InvariantCulture),
            ["GIT_COMMITTER_NAME"] = "PowerForge MSI Authority",
            ["GIT_COMMITTER_EMAIL"] = "powerforge-msi@invalid.local",
            ["GIT_COMMITTER_DATE"] = timestamp.ToString("o", CultureInfo.InvariantCulture)
        };
        var reservationMessage =
            $"Reserve MSI {version.Version}{Environment.NewLine}{Environment.NewLine}" +
            $"authority={authorityKey}{Environment.NewLine}" +
            $"owner={reservationOwner}{Environment.NewLine}" +
            $"source={head}{Environment.NewLine}" +
            $"createdUtc={timestamp:o}{Environment.NewLine}";
        var reservationCommit = DotNetPublishProcessExecutor.RunProcessCore(
            "git",
            workingDirectory,
            new[] { "commit-tree", emptyTree, "-m", reservationMessage },
            TimeSpan.FromSeconds(30),
            identityEnvironment);
        if (reservationCommit.ExitCode != 0
            || reservationCommit.TimedOut
            || string.IsNullOrWhiteSpace(reservationCommit.StdOut))
        {
            throw new InvalidOperationException(
                $"Unable to create the shared MSI version reservation object for {context}.");
        }

        var objectId = reservationCommit.StdOut.Trim();
        var push = DotNetPublishProcessExecutor.RunProcessCore(
            "git",
            workingDirectory,
            new[] { "push", "--porcelain", remote, $"{objectId}:{targetRef}" },
            TimeSpan.FromSeconds(60),
            environmentVariables: null);
        if (push.ExitCode != 0 || push.TimedOut)
        {
            throw new InvalidOperationException(
                $"MSI version '{version.Version}' is already reserved or the shared authority " +
                $"ref '{targetRef}' rejected the reservation for {context}. Re-plan or rerun to allocate the next version.");
        }
    }

    private static string CreateEmptyGitTree(string workingDirectory)
    {
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), "PowerForge", "MsiVersionAuthority");
        Directory.CreateDirectory(temporaryDirectory);
        var indexPath = Path.Combine(temporaryDirectory, Guid.NewGuid().ToString("N") + ".index");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["GIT_INDEX_FILE"] = indexPath
        };

        try
        {
            var initialize = DotNetPublishProcessExecutor.RunProcessCore(
                "git",
                workingDirectory,
                new[] { "read-tree", "--empty" },
                TimeSpan.FromSeconds(30),
                environment);
            if (initialize.ExitCode != 0 || initialize.TimedOut)
                throw new InvalidOperationException("Unable to initialize an isolated MSI reservation tree.");

            var tree = DotNetPublishProcessExecutor.RunProcessCore(
                "git",
                workingDirectory,
                new[] { "write-tree" },
                TimeSpan.FromSeconds(30),
                environment);
            if (tree.ExitCode != 0 || tree.TimedOut || string.IsNullOrWhiteSpace(tree.StdOut))
                throw new InvalidOperationException("Unable to create an isolated MSI reservation tree.");

            return tree.StdOut.Trim();
        }
        finally
        {
            TryDeleteFile(indexPath);
            TryDeleteFile(indexPath + ".lock");
        }
    }

    private static void ValidateMsiGitRef(string workingDirectory, string gitRef)
    {
        var result = DotNetPublishProcessExecutor.RunProcessCore(
            "git",
            workingDirectory,
            new[] { "check-ref-format", gitRef },
            TimeSpan.FromSeconds(30),
            environmentVariables: null);
        if (result.ExitCode != 0 || result.TimedOut)
        {
            throw new InvalidOperationException(
                $"MSI version authority ref '{gitRef}' is not a valid Git ref. " +
                "Choose a simpler GitTagPrefix or AuthorityKey.");
        }
    }

    private static string RunRequiredGit(string workingDirectory, params string[] arguments)
    {
        var result = DotNetPublishProcessExecutor.RunProcessCore(
            "git",
            workingDirectory,
            arguments,
            TimeSpan.FromSeconds(30),
            environmentVariables: null);
        if (result.ExitCode != 0 || result.TimedOut || string.IsNullOrWhiteSpace(result.StdOut))
            throw new InvalidOperationException("Unable to resolve Git source provenance for the shared MSI version authority.");

        return result.StdOut.Trim();
    }

    private static string BuildMsiGitTagRefPrefix(string tagPrefix, string authorityKey)
        => $"refs/tags/{tagPrefix}/{authorityKey}/";

    internal static string? BuildMsiVersionAuthorityReference(MsiVersionResolution version)
    {
        if (version.Authority != DotNetPublishMsiVersionAuthorityKind.GitTags
            || string.IsNullOrWhiteSpace(version.GitTagPrefix)
            || string.IsNullOrWhiteSpace(version.AuthorityKey)
            || string.IsNullOrWhiteSpace(version.Version))
        {
            return version.StatePath;
        }

        return BuildMsiGitTagRefPrefix(version.GitTagPrefix!, version.AuthorityKey!) + version.Version;
    }

    internal static string? BuildMsiVersionCoordinationKey(DotNetPublishMsiVersionPlan version)
    {
        if (version.Authority != DotNetPublishMsiVersionAuthorityKind.GitTags)
            return version.StatePath;

        return FormatMsiGitCoordinationKey(version.GitRemote, version.GitTagPrefix, version.AuthorityKey);
    }

    private static string FormatMsiGitCoordinationKey(string? gitRemote, string? gitTagPrefix, string? authorityKey)
        => $"git:{gitRemote}:{gitTagPrefix}:{authorityKey}";

    internal static MsiVersionState? SelectLatestMsiVersionState(params MsiVersionState?[] candidates)
    {
        MsiVersionState? latest = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null)
                continue;

            if (latest is null || CompareMsiVersionStates(candidate, latest) > 0)
                latest = candidate;
        }

        return latest;
    }

    private static int CompareMsiVersionStates(MsiVersionState left, MsiVersionState right)
    {
        if (TryParseMsiVersion(left.Version, out var leftMajor, out var leftMinor, out var leftPatch)
            && TryParseMsiVersion(right.Version, out var rightMajor, out var rightMinor, out var rightPatch))
        {
            var major = leftMajor.CompareTo(rightMajor);
            if (major != 0) return major;
            var minor = leftMinor.CompareTo(rightMinor);
            if (minor != 0) return minor;
            return leftPatch.CompareTo(rightPatch);
        }

        return left.LastPatch.CompareTo(right.LastPatch);
    }

    private static void ThrowIfMsiVersionLineRegresses(
        MsiVersionState? previous,
        int major,
        int minor,
        string installerId)
    {
        if (previous is null
            || !TryParseMsiVersion(previous.Version, out var previousMajor, out var previousMinor, out _))
        {
            return;
        }

        if (major < previousMajor || (major == previousMajor && minor < previousMinor))
        {
            throw new InvalidOperationException(
                $"Installer '{installerId}' requests MSI version line '{major}.{minor}', but the authority " +
                $"already contains '{previous.Version}'. Increase Major/Minor instead of regressing the product version.");
        }
    }

    private static void ThrowIfMsiVersionRegresses(
        MsiVersionState? previous,
        int major,
        int minor,
        int patch,
        bool allowEqual,
        string installerId)
    {
        if (previous is null
            || !TryParseMsiVersion(previous.Version, out var previousMajor, out var previousMinor, out var previousPatch))
        {
            return;
        }

        var comparison = major.CompareTo(previousMajor);
        if (comparison == 0) comparison = minor.CompareTo(previousMinor);
        if (comparison == 0) comparison = patch.CompareTo(previousPatch);
        if (comparison < 0 || (comparison == 0 && !allowEqual))
        {
            throw new InvalidOperationException(
                $"Installer '{installerId}' resolved MSI version '{major}.{minor}.{patch}', but the authority " +
                $"already contains '{previous.Version}'. Increase the version line or patch cap instead of regressing or reusing a release identity.");
        }
    }

    internal static MsiVersionResolution ResolveMsiVersion(
        ILogger logger,
        DotNetPublishPlan plan,
        DotNetPublishInstallerPlan? installer,
        DotNetPublishStep step,
        IReadOnlyDictionary<string, MsiVersionState>? stateOverrides = null)
    {
        if (installer?.Versioning is null || !installer.Versioning.Enabled)
            return MsiVersionResolution.None();

        var v = installer.Versioning;
        var major = Clamp(v.Major, 0, 255);
        var minor = Clamp(v.Minor, 0, 255);
        var patchCap = Clamp(v.PatchCap, 1, 65535);

        var basePatch = ResolveMsiVersionSegments(v, ref major, ref minor);
        var patch = Clamp(basePatch, 0, patchCap);
        var propertyName = string.IsNullOrWhiteSpace(v.PropertyName) ? "ProductVersion" : v.PropertyName!.Trim();
        string? statePath = null;
        string? coordinationKey = null;
        string? authorityKey = null;
        string? gitRemote = null;
        string? gitTagPrefix = null;

        if (v.Monotonic)
        {
            var tokens = BuildMsiVersionTemplateTokens(plan, installer, step);
            statePath = ResolveMsiVersionStatePath(plan, installer, tokens);

            MsiVersionState? authorityState = null;
            if (v.Authority == DotNetPublishMsiVersionAuthorityKind.GitTags)
            {
                if (v.AllowOutputOverwrite)
                {
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' cannot combine Versioning.Authority=GitTags with " +
                        "Versioning.AllowOutputOverwrite. Shared release identities are immutable.");
                }

                var authorityTemplate = string.IsNullOrWhiteSpace(v.AuthorityKey)
                    ? installer.Id
                    : v.AuthorityKey!;
                authorityKey = NormalizeMsiGitRefPath(
                    ApplyTemplate(authorityTemplate, tokens),
                    "MSI version authority key");
                gitRemote = NormalizeMsiGitRemote(v.GitRemote);
                gitTagPrefix = NormalizeMsiGitRefPath(v.GitTagPrefix, "MSI version Git tag prefix", "powerforge-msi");
                coordinationKey = FormatMsiGitCoordinationKey(gitRemote, gitTagPrefix, authorityKey);
                authorityState = ReadMsiGitTagVersionState(
                    plan.ProjectRoot,
                    gitRemote,
                    gitTagPrefix,
                    authorityKey);
            }
            else
            {
                coordinationKey = statePath;
            }

            MsiVersionState? plannedState = null;
            var hasPlannedState = stateOverrides is not null
                                  && stateOverrides.TryGetValue(coordinationKey, out plannedState);
            var previous = SelectLatestMsiVersionState(
                plannedState,
                ReadMsiVersionState(statePath),
                authorityState);
            ThrowIfMsiVersionLineRegresses(previous, major, minor, installer.Id);
            if (!hasPlannedState
                && v.AllowOutputOverwrite
                && TryResolveReusableMsiPatch(previous, major, minor, patch, patchCap, out var reusablePatch))
            {
                patch = reusablePatch;
            }
            else if (ShouldBumpMsiPatch(previous, major, minor, patch))
            {
                if (previous!.LastPatch >= patchCap)
                {
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' cannot advance beyond MSI patch '{previous.LastPatch}' " +
                        $"because Versioning.PatchCap is '{patchCap}'. Increase the version line or patch cap.");
                }

                patch = previous.LastPatch + 1;
            }

            ThrowIfMsiVersionRegresses(
                previous,
                major,
                minor,
                patch,
                allowEqual: v.AllowOutputOverwrite,
                installer.Id);
        }

        if (patch >= patchCap && basePatch > patchCap)
        {
            logger.Warn(
                $"MSI version patch exceeded cap ({patchCap}) for installer '{installer.Id}'. " +
                $"Using capped patch value {patchCap}.");
        }

        var version = $"{major}.{minor}.{patch}";
        return new MsiVersionResolution(
            version,
            propertyName,
            patch,
            statePath,
            coordinationKey,
            v.Authority,
            authorityKey,
            gitRemote,
            gitTagPrefix);
    }

    internal static Dictionary<string, string> BuildMsiVersionTemplateTokens(
        DotNetPublishPlan plan,
        DotNetPublishInstallerPlan installer,
        DotNetPublishStep step)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["installer"] = installer.Id,
            ["target"] = step.TargetName ?? string.Empty,
            ["rid"] = step.Runtime ?? string.Empty,
            ["framework"] = step.Framework ?? string.Empty,
            ["style"] = step.Style?.ToString() ?? string.Empty,
            ["configuration"] = plan.Configuration ?? "Release"
        };

    internal static string ResolveMsiVersionStatePath(
        DotNetPublishPlan plan,
        DotNetPublishInstallerPlan installer,
        IReadOnlyDictionary<string, string> tokens)
    {
        var stateTemplate = string.IsNullOrWhiteSpace(installer.Versioning?.StatePath)
            ? "Artifacts/DotNetPublish/Msi/{installer}/version.state.json"
            : installer.Versioning!.StatePath!;
        var statePath = DotNetPublishPaths.ResolvePath(plan.ProjectRoot, ApplyTemplate(stateTemplate, tokens));

        if (!plan.AllowOutputOutsideProjectRoot)
            DotNetPublishPaths.EnsurePathWithinRoot(plan.ProjectRoot, statePath, $"Installer '{installer.Id}' version state path");

        return statePath;
    }

    internal static DotNetPublishMsiVersionPlan? FindResolvedMsiVersion(
        DotNetPublishPlan plan,
        string? installerId,
        string? targetName,
        string? framework,
        string? runtime,
        DotNetPublishStyle? style)
    {
        if (plan.MsiVersions is null || plan.MsiVersions.Count == 0 || !style.HasValue)
            return null;

        var key = BuildMsiVersionKey(installerId, targetName, framework, runtime, style.Value);
        return plan.MsiVersions.TryGetValue(key, out var version) ? version : null;
    }

    internal static string BuildMsiVersionKey(
        string? installerId,
        string? targetName,
        string? framework,
        string? runtime,
        DotNetPublishStyle style)
    {
        if (new[] { installerId, targetName, framework, runtime }
            .Any(static part => part?.Contains('|') == true))
            throw new ArgumentException("MSI version key components cannot contain '|'.");
        return string.Join(
            "|",
            installerId?.Trim() ?? string.Empty,
            targetName?.Trim() ?? string.Empty,
            framework?.Trim() ?? string.Empty,
            runtime?.Trim() ?? string.Empty,
            style.ToString());
    }

    internal static string BuildFourPartVersion(string version)
    {
        var parts = (version ?? string.Empty)
            .Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(static part => part.Trim())
            .Where(static part => part.Length > 0)
            .Take(4)
            .ToList();
        while (parts.Count < 4)
            parts.Add("0");

        return string.Join(".", parts);
    }

    private static int ResolveMsiVersionSegments(DotNetPublishMsiVersionOptions options, ref int major, ref int minor)
    {
        switch (options.Pattern)
        {
            case DotNetPublishMsiVersionPattern.UtcShortYearMonthDayMinute:
                var stamp = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(options.FloorDateUtc))
                {
                    var floor = ParseUtcDate(options.FloorDateUtc!);
                    if (floor > stamp)
                        stamp = floor;
                }

                major = Clamp(stamp.Year - 2000, 0, 255);
                minor = Clamp(stamp.Month, 0, 255);
                return (stamp.Day * 1440) + (stamp.Hour * 60) + stamp.Minute;
            case DotNetPublishMsiVersionPattern.FixedMajorMinorDatePatch:
            default:
                var floorDate = string.IsNullOrWhiteSpace(options.FloorDateUtc)
                    ? DateTime.UtcNow.Date
                    : ParseUtcDate(options.FloorDateUtc!);
                return DaysSince20000101(floorDate);
        }
    }

    internal static bool ShouldBumpMsiPatch(MsiVersionState? previous, int major, int minor, int patch)
    {
        if (previous is null || previous.LastPatch < patch)
            return false;

        if (TryParseMsiVersion(previous.Version, out var previousMajor, out var previousMinor, out _)
            && (previousMajor < major || (previousMajor == major && previousMinor < minor)))
        {
            return false;
        }

        return true;
    }

    private static bool TryResolveReusableMsiPatch(
        MsiVersionState? previous,
        int major,
        int minor,
        int candidatePatch,
        int patchCap,
        out int patch)
    {
        patch = candidatePatch;
        if (previous is null
            || !TryParseMsiVersion(previous.Version, out var previousMajor, out var previousMinor, out var previousPatch)
            || previousMajor != major
            || previousMinor != minor
            || previous.LastPatch != previousPatch
            || previousPatch < candidatePatch
            || previousPatch > patchCap)
        {
            return false;
        }

        patch = previousPatch;
        return true;
    }

    internal static bool TryParseMsiVersion(string? version, out int major, out int minor, out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;
        if (string.IsNullOrWhiteSpace(version))
            return false;

        var parts = version!.Split('.');
        return parts.Length >= 3
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out major)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minor)
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out patch);
    }

    private static DateTime ParseUtcDate(string value)
    {
        var formats = new[] { "yyyy-MM-dd", "yyyyMMdd" };
        if (DateTime.TryParseExact(
            value.Trim(),
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed))
        {
            return parsed.Date;
        }

        throw new InvalidOperationException($"Invalid MSI floor date '{value}'. Expected yyyy-MM-dd or yyyyMMdd.");
    }

    private static int DaysSince20000101(DateTime utcDate)
    {
        var floor = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var candidate = utcDate.Kind == DateTimeKind.Utc ? utcDate.Date : utcDate.ToUniversalTime().Date;
        return (int)(candidate - floor).TotalDays;
    }

    private static int Clamp(int value, int min, int max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    internal sealed class MsiVersionResolution
    {
        public string? Version { get; }
        public string? PropertyName { get; }
        public int? Patch { get; }
        public string? StatePath { get; }
        public string? CoordinationKey { get; }
        public DotNetPublishMsiVersionAuthorityKind Authority { get; }
        public string? AuthorityKey { get; }
        public string? GitRemote { get; }
        public string? GitTagPrefix { get; }

        public MsiVersionResolution(
            string? version,
            string? propertyName,
            int? patch,
            string? statePath,
            string? coordinationKey,
            DotNetPublishMsiVersionAuthorityKind authority,
            string? authorityKey,
            string? gitRemote,
            string? gitTagPrefix)
        {
            Version = version;
            PropertyName = propertyName;
            Patch = patch;
            StatePath = statePath;
            CoordinationKey = coordinationKey;
            Authority = authority;
            AuthorityKey = authorityKey;
            GitRemote = gitRemote;
            GitTagPrefix = gitTagPrefix;
        }

        public static MsiVersionResolution None()
            => new(
                version: null,
                propertyName: null,
                patch: null,
                statePath: null,
                coordinationKey: null,
                authority: DotNetPublishMsiVersionAuthorityKind.LocalFile,
                authorityKey: null,
                gitRemote: null,
                gitTagPrefix: null);
    }
}
