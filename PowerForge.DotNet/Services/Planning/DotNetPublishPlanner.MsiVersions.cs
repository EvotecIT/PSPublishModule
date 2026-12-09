using System.Globalization;
using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static Dictionary<string, DotNetPublishMsiVersionPlan> ResolveMsiVersionPlans(
        ILogger logger,
        string projectRoot,
        bool allowOutputOutsideProjectRoot,
        string configuration,
        DotNetPublishInstallerPlan[] installers,
        IEnumerable<DotNetPublishTargetPlan> targets)
    {
        var versions = new Dictionary<string, DotNetPublishMsiVersionPlan>(StringComparer.OrdinalIgnoreCase);
        var probePlan = new DotNetPublishPlan
        {
            ProjectRoot = projectRoot,
            AllowOutputOutsideProjectRoot = allowOutputOutsideProjectRoot,
            Configuration = configuration
        };
        var plannedStates = new Dictionary<string, MsiVersionStateLedger.MsiVersionState>(MsiVersionCoordinationKeyComparer.Instance);
        var releaseGroups = new Dictionary<string, MsiReleaseGroupPlan>(StringComparer.OrdinalIgnoreCase);
        var authorityReleaseGroups = new List<MsiVersionAuthorityUsage>();
        var statePathAuthorities = new List<MsiVersionAuthorityUsage>();

        foreach (var target in targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            foreach (var combo in target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
            {
                foreach (var installer in installers.Where(i => string.Equals(i.PrepareFromTarget, target.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (installer.Versioning is not { Enabled: true, ApplyToPublish: true })
                        continue;

                    if (!InstallerMatchesCombo(installer, combo))
                        continue;

                    var step = new DotNetPublishStep
                    {
                        InstallerId = installer.Id,
                        TargetName = target.Name,
                        Framework = combo.Framework,
                        Runtime = combo.Runtime,
                        Style = combo.Style
                    };
                    var releaseGroup = string.IsNullOrWhiteSpace(installer.Versioning?.ReleaseGroup)
                        ? null
                        : installer.Versioning!.ReleaseGroup!.Trim();
                    var isFirstPlanForInstallerInReleaseGroup = false;
                    MsiVersionAuthority.MsiVersionResolution resolved;
                    if (string.IsNullOrWhiteSpace(releaseGroup))
                    {
                        resolved = MsiVersionAuthority.ResolveMsiVersion(logger, probePlan, installer, step, plannedStates);
                    }
                    else
                    {
                        var normalizedGroup = releaseGroup!;
                        var compatibility = BuildMsiReleaseGroupCompatibility(probePlan, installer, step);
                        if (releaseGroups.TryGetValue(normalizedGroup, out var existingGroup))
                        {
                            if (!existingGroup.Compatibility.Matches(compatibility))
                            {
                                throw new InvalidOperationException(
                                    $"Installer '{installer.Id}' cannot join MSI release group '{normalizedGroup}' because its " +
                                    $"version policy or resolved authority differs from installer '{existingGroup.InstallerId}'. " +
                                    "Use the same version line, state path, authority key, Git remote, tag prefix, patch cap, and overwrite policy for every installer in the group.");
                            }

                            resolved = existingGroup.Resolution;
                            isFirstPlanForInstallerInReleaseGroup = existingGroup.InstallerIds.Add(installer.Id);
                        }
                        else
                        {
                            resolved = MsiVersionAuthority.ResolveMsiVersion(logger, probePlan, installer, step, plannedStates);
                            releaseGroups[normalizedGroup] = new MsiReleaseGroupPlan(
                                installer.Id,
                                compatibility,
                                resolved);
                            isFirstPlanForInstallerInReleaseGroup = true;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(resolved.Version))
                        continue;

                    if (!string.IsNullOrWhiteSpace(resolved.CoordinationKey))
                    {
                        var authorityOwner = releaseGroup ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(resolved.StatePath))
                        {
                            var existingStatePath = statePathAuthorities.FirstOrDefault(usage => usage.MatchesStatePath(resolved.StatePath!));
                            if (existingStatePath is not null
                                && (!MsiVersionCoordinationKeyComparer.Instance.Equals(existingStatePath.CoordinationKey, resolved.CoordinationKey!)
                                    || !string.Equals(existingStatePath.ReleaseGroup, authorityOwner, StringComparison.OrdinalIgnoreCase)))
                            {
                                throw new InvalidOperationException(
                                    $"Installer '{installer.Id}' cannot use MSI version state path '{resolved.StatePath}' because it is already " +
                                    "assigned to a different version authority or ReleaseGroup. Use one canonical authority and ReleaseGroup per state path.");
                            }

                            if (existingStatePath is null)
                                statePathAuthorities.Add(new MsiVersionAuthorityUsage(resolved, authorityOwner));
                        }

                        var existingAuthority = authorityReleaseGroups.FirstOrDefault(usage => usage.Matches(resolved));
                        if (existingAuthority is not null
                            && !string.Equals(existingAuthority.ReleaseGroup, authorityOwner, StringComparison.OrdinalIgnoreCase)
                            && (!string.IsNullOrWhiteSpace(existingAuthority.ReleaseGroup) || !string.IsNullOrWhiteSpace(authorityOwner)))
                        {
                            throw new InvalidOperationException(
                                $"Installer '{installer.Id}' cannot use version authority '{resolved.CoordinationKey}' because it is already " +
                                $"assigned to {(string.IsNullOrWhiteSpace(existingAuthority.ReleaseGroup) ? "an ungrouped installer" : $"release group '{existingAuthority.ReleaseGroup}'")}. " +
                                "Every installer sharing an authority with a release group must use that same ReleaseGroup.");
                        }

                        if (existingAuthority is null)
                            authorityReleaseGroups.Add(new MsiVersionAuthorityUsage(resolved, authorityOwner));
                    }

                    var key = MsiVersionAuthority.BuildMsiVersionKey(installer.Id, target.Name, combo.Framework, combo.Runtime, combo.Style);
                    versions[key] = new DotNetPublishMsiVersionPlan
                    {
                        Version = resolved.Version!,
                        VersionPropertyName = resolved.PropertyName,
                        AssemblyVersion = MsiVersionAuthority.BuildFourPartVersion(resolved.Version!),
                        Patch = resolved.Patch,
                        StatePath = resolved.StatePath,
                        Authority = resolved.Authority,
                        AuthorityKey = resolved.AuthorityKey,
                        GitRemote = resolved.GitRemote,
                        GitTagPrefix = resolved.GitTagPrefix,
                        AuthorityWorkingDirectory = projectRoot,
                        AllowOutputOverwrite = installer.Versioning!.AllowOutputOverwrite
                    };

                    if (!string.IsNullOrWhiteSpace(resolved.CoordinationKey) && resolved.Patch.HasValue)
                    {
                        if (installer.Versioning!.AllowOutputOverwrite
                            && plannedStates.ContainsKey(resolved.CoordinationKey!)
                            && !isFirstPlanForInstallerInReleaseGroup)
                        {
                            throw new InvalidOperationException(
                                $"Installer '{installer.Id}' enables Versioning.AllowOutputOverwrite, but multiple publish " +
                                $"combinations resolve to the same state path or version authority '{resolved.CoordinationKey}'. Include one or more " +
                                "combination tokens such as {target}, {framework}, {rid}, or {style} in Versioning.StatePath " +
                                "or Versioning.AuthorityKey so every completed output has an authoritative version to reuse.");
                        }

                        var candidateState = new MsiVersionStateLedger.MsiVersionState
                        {
                            LastPatch = resolved.Patch.Value,
                            Version = resolved.Version!,
                            UpdatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                        };
                        plannedStates.TryGetValue(resolved.CoordinationKey!, out var currentState);
                        plannedStates[resolved.CoordinationKey!] = MsiVersionAuthority.SelectLatestMsiVersionState(currentState, candidateState)!;
                    }
                }
            }
        }

        AddAdditionalPublishTargetVersionPlans(versions, installers, targets);
        return versions;
    }

    private static void AddAdditionalPublishTargetVersionPlans(
        IDictionary<string, DotNetPublishMsiVersionPlan> versions,
        IEnumerable<DotNetPublishInstallerPlan> installers,
        IEnumerable<DotNetPublishTargetPlan>? targets)
    {
        DotNetPublishTargetPlan[] targetPlans = (targets ?? Array.Empty<DotNetPublishTargetPlan>()).ToArray();
        DotNetPublishInstallerPlan[] installerPlans = (installers ?? Array.Empty<DotNetPublishInstallerPlan>()).ToArray();
        var lookupPlan = new DotNetPublishPlan
        {
            MsiVersions = new Dictionary<string, DotNetPublishMsiVersionPlan>(versions, StringComparer.OrdinalIgnoreCase)
        };
        var companionVersions = new Dictionary<string, DotNetPublishMsiVersionPlan>(StringComparer.OrdinalIgnoreCase);
        foreach (DotNetPublishInstallerPlan installer in installerPlans)
        {
            DotNetPublishMsiVersionOptions? versioning = installer.Versioning;
            if (versioning is not { Enabled: true, ApplyToPublish: true } ||
                versioning.AdditionalPublishTargets.Length == 0)
                continue;

            foreach (string additionalTargetName in versioning.AdditionalPublishTargets)
            {
                DotNetPublishTargetPlan? sourceTarget = targetPlans.SingleOrDefault(target =>
                    string.Equals(target.Name, installer.PrepareFromTarget, StringComparison.OrdinalIgnoreCase));
                if (sourceTarget is null)
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' cannot share its release version because source publish target '{installer.PrepareFromTarget}' was not found.");
                DotNetPublishMsiVersionPlan[] sourcePlans = sourceTarget.Combinations
                    .Select(combination => MsiVersionAuthority.FindResolvedMsiVersion(
                        lookupPlan,
                        installer.Id,
                        installer.PrepareFromTarget,
                        combination.Framework,
                        combination.Runtime,
                        combination.Style))
                    .Where(source => source is not null)
                    .Select(source => source!)
                    .ToArray();
                if (sourcePlans.Length == 0)
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' cannot share its release version because its source publish target did not resolve a version plan.");
                DotNetPublishMsiVersionPlan source = sourcePlans[0];
                string? sourceCoordinationKey = MsiVersionAuthority.BuildMsiVersionCoordinationKey(source);
                if (sourcePlans.Skip(1).Any(candidate =>
                    !string.Equals(candidate.Version, source.Version, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(candidate.AssemblyVersion, source.AssemblyVersion, StringComparison.OrdinalIgnoreCase) ||
                    !MsiVersionCoordinationKeyComparer.Instance.Equals(
                        MsiVersionAuthority.BuildMsiVersionCoordinationKey(candidate),
                        sourceCoordinationKey)))
                {
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' source publish target resolves more than one release version or authority. " +
                        "Use one canonical version authority before sharing the version with additional publish targets.");
                }

                DotNetPublishTargetPlan? additionalTarget = targetPlans.SingleOrDefault(target =>
                    string.Equals(target.Name, additionalTargetName, StringComparison.OrdinalIgnoreCase));
                if (additionalTarget is null)
                    throw new InvalidOperationException(
                        $"Installer '{installer.Id}' references unknown additional publish target '{additionalTargetName}'.");

                foreach (DotNetPublishTargetCombination combination in additionalTarget.Combinations)
                {
                    DotNetPublishMsiVersionPlan[] primaryVersions = installerPlans
                        .Where(owner => owner.Versioning is { Enabled: true, ApplyToPublish: true } &&
                                        string.Equals(owner.PrepareFromTarget, additionalTarget.Name, StringComparison.OrdinalIgnoreCase))
                        .Select(owner => MsiVersionAuthority.FindResolvedMsiVersion(
                            lookupPlan,
                            owner.Id,
                            additionalTarget.Name,
                            combination.Framework,
                            combination.Runtime,
                            combination.Style))
                        .Where(primary => primary is not null)
                        .Select(primary => primary!)
                        .ToArray();
                    if (primaryVersions.Any(primary => !AreCompatibleMsiVersionPlans(primary, source)))
                    {
                        throw new InvalidOperationException(
                            $"Additional publish target '{additionalTarget.Name}' resolved conflicting release versions or authorities between its primary installer and a companion installer.");
                    }

                    string companionKey = string.Join("|", new[]
                    {
                        additionalTarget.Name,
                        combination.Framework,
                        combination.Runtime,
                        combination.Style.ToString()
                    });
                    if (companionVersions.TryGetValue(companionKey, out DotNetPublishMsiVersionPlan? companion) &&
                        !AreCompatibleMsiVersionPlans(companion, source))
                    {
                        throw new InvalidOperationException(
                            $"Additional publish target '{additionalTarget.Name}' resolved conflicting release versions or authorities across installers.");
                    }
                    companionVersions[companionKey] = source;

                    string key = MsiVersionAuthority.BuildMsiVersionKey(
                        installer.Id,
                        additionalTarget.Name,
                        combination.Framework,
                        combination.Runtime,
                        combination.Style);
                    if (versions.TryGetValue(key, out DotNetPublishMsiVersionPlan? existing) &&
                        !string.Equals(existing.Version, source.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            $"Additional publish target '{additionalTarget.Name}' resolved conflicting release versions.");
                    }

                    versions[key] = CloneMsiVersionPlan(source);
                }
            }
        }
    }

    private static bool AreCompatibleMsiVersionPlans(
        DotNetPublishMsiVersionPlan first,
        DotNetPublishMsiVersionPlan second)
        => string.Equals(first.Version, second.Version, StringComparison.OrdinalIgnoreCase)
           && string.Equals(first.AssemblyVersion, second.AssemblyVersion, StringComparison.OrdinalIgnoreCase)
           && MsiVersionCoordinationKeyComparer.Instance.Equals(
               MsiVersionAuthority.BuildMsiVersionCoordinationKey(first),
               MsiVersionAuthority.BuildMsiVersionCoordinationKey(second));

    private static DotNetPublishMsiVersionPlan CloneMsiVersionPlan(DotNetPublishMsiVersionPlan source) => new()
    {
        Version = source.Version,
        VersionPropertyName = source.VersionPropertyName,
        AssemblyVersion = source.AssemblyVersion,
        Patch = source.Patch,
        StatePath = source.StatePath,
        Authority = source.Authority,
        AuthorityKey = source.AuthorityKey,
        GitRemote = source.GitRemote,
        GitTagPrefix = source.GitTagPrefix,
        AuthorityWorkingDirectory = source.AuthorityWorkingDirectory,
        AllowOutputOverwrite = source.AllowOutputOverwrite
    };

    private static MsiReleaseGroupCompatibility BuildMsiReleaseGroupCompatibility(
        DotNetPublishPlan plan,
        DotNetPublishInstallerPlan installer,
        DotNetPublishStep step)
    {
        var versioning = installer.Versioning
            ?? throw new InvalidOperationException($"Installer '{installer.Id}' has no MSI version policy.");
        var tokens = MsiVersionAuthority.BuildMsiVersionTemplateTokens(plan, installer, step);
        var statePath = versioning.Monotonic
            ? MsiVersionAuthority.ResolveMsiVersionStatePath(plan, installer, tokens)
            : string.Empty;
        var authorityKey = versioning.Authority == DotNetPublishMsiVersionAuthorityKind.GitTags
            ? MsiVersionAuthority.NormalizeMsiGitRefPath(
                ApplyTemplate(
                    string.IsNullOrWhiteSpace(versioning.AuthorityKey) ? installer.Id : versioning.AuthorityKey!,
                    tokens),
                "MSI version authority key")
            : string.Empty;
        var remote = versioning.Authority == DotNetPublishMsiVersionAuthorityKind.GitTags
            ? MsiVersionAuthority.NormalizeMsiGitRemote(versioning.GitRemote)
            : string.Empty;
        var tagPrefix = versioning.Authority == DotNetPublishMsiVersionAuthorityKind.GitTags
            ? MsiVersionAuthority.NormalizeMsiGitRefPath(versioning.GitTagPrefix, "MSI version Git tag prefix", "powerforge-msi")
            : string.Empty;
        var floorDate = string.Empty;
        if (!string.IsNullOrWhiteSpace(versioning.FloorDateUtc))
        {
            if (!TryParseUtcDate(versioning.FloorDateUtc!, out var parsedFloorDate))
                throw new InvalidOperationException($"Invalid MSI floor date '{versioning.FloorDateUtc}'.");
            floorDate = parsedFloorDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var publishProperties = ResolvePublishVersionProperties(versioning)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);

        return new MsiReleaseGroupCompatibility(
            statePath,
            string.Join(
                "\n",
                versioning.Pattern,
                versioning.Major.ToString(CultureInfo.InvariantCulture),
                versioning.Minor.ToString(CultureInfo.InvariantCulture),
                floorDate,
                versioning.Monotonic,
                versioning.Authority,
                versioning.PatchCap.ToString(CultureInfo.InvariantCulture),
                versioning.AllowOutputOverwrite),
            authorityKey,
            remote,
            tagPrefix,
            versioning.PropertyName?.Trim() ?? "ProductVersion",
            string.Join(",", publishProperties));
    }

    private sealed class MsiReleaseGroupCompatibility
    {
        public string StatePath { get; }
        public string PolicyKey { get; }
        public string AuthorityKey { get; }
        public string GitRemote { get; }
        public string GitTagPrefix { get; }
        public string PropertyName { get; }
        public string PublishPropertiesKey { get; }

        public MsiReleaseGroupCompatibility(
            string statePath,
            string policyKey,
            string authorityKey,
            string gitRemote,
            string gitTagPrefix,
            string propertyName,
            string publishPropertiesKey)
        {
            StatePath = statePath;
            PolicyKey = policyKey;
            AuthorityKey = authorityKey;
            GitRemote = gitRemote;
            GitTagPrefix = gitTagPrefix;
            PropertyName = propertyName;
            PublishPropertiesKey = publishPropertiesKey;
        }

        public bool Matches(MsiReleaseGroupCompatibility other)
        {
            var leftComparison = PathComparison.ForPath(StatePath);
            var rightComparison = PathComparison.ForPath(other.StatePath);
            var pathComparison = leftComparison == StringComparison.Ordinal || rightComparison == StringComparison.Ordinal
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            return string.Equals(StatePath, other.StatePath, pathComparison)
                   && string.Equals(PolicyKey, other.PolicyKey, StringComparison.Ordinal)
                   && string.Equals(AuthorityKey, other.AuthorityKey, StringComparison.Ordinal)
                   && string.Equals(GitRemote, other.GitRemote, StringComparison.Ordinal)
                   && string.Equals(GitTagPrefix, other.GitTagPrefix, StringComparison.Ordinal)
                   && string.Equals(PropertyName, other.PropertyName, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(PublishPropertiesKey, other.PublishPropertiesKey, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class MsiReleaseGroupPlan
    {
        public string InstallerId { get; }
        public HashSet<string> InstallerIds { get; }
        public MsiReleaseGroupCompatibility Compatibility { get; }
        public MsiVersionAuthority.MsiVersionResolution Resolution { get; }

        public MsiReleaseGroupPlan(
            string installerId,
            MsiReleaseGroupCompatibility compatibility,
            MsiVersionAuthority.MsiVersionResolution resolution)
        {
            InstallerId = installerId;
            InstallerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { installerId };
            Compatibility = compatibility;
            Resolution = resolution;
        }
    }

    private sealed class MsiVersionAuthorityUsage
    {
        public DotNetPublishMsiVersionAuthorityKind Authority { get; }
        public string CoordinationKey { get; }
        public string ReleaseGroup { get; }
        public string? StatePath { get; }

        public MsiVersionAuthorityUsage(MsiVersionAuthority.MsiVersionResolution resolution, string releaseGroup)
        {
            Authority = resolution.Authority;
            CoordinationKey = resolution.CoordinationKey!;
            ReleaseGroup = releaseGroup;
            StatePath = resolution.StatePath;
        }

        public bool Matches(MsiVersionAuthority.MsiVersionResolution resolution)
        {
            if (Authority != resolution.Authority || string.IsNullOrWhiteSpace(resolution.CoordinationKey))
                return false;

            return MsiVersionCoordinationKeyComparer.Instance.Equals(CoordinationKey, resolution.CoordinationKey!);
        }

        public bool MatchesStatePath(string statePath)
        {
            if (string.IsNullOrWhiteSpace(StatePath))
                return false;

            var leftComparison = PathComparison.ForPath(StatePath!);
            var rightComparison = PathComparison.ForPath(statePath);
            var comparison = leftComparison == StringComparison.Ordinal || rightComparison == StringComparison.Ordinal
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            return string.Equals(StatePath, statePath, comparison);
        }
    }

    private sealed class MsiVersionCoordinationKeyComparer : IEqualityComparer<string>
    {
        public static MsiVersionCoordinationKeyComparer Instance { get; } = new();

        public bool Equals(string? left, string? right)
        {
            if (ReferenceEquals(left, right))
                return true;
            if (left is null || right is null)
                return false;

            var leftIsGit = left.StartsWith("git:", StringComparison.Ordinal);
            var rightIsGit = right.StartsWith("git:", StringComparison.Ordinal);
            if (leftIsGit || rightIsGit)
                return leftIsGit && rightIsGit && string.Equals(left, right, StringComparison.Ordinal);

            var leftComparison = PathComparison.ForPath(left);
            var rightComparison = PathComparison.ForPath(right);
            var comparison = leftComparison == StringComparison.Ordinal || rightComparison == StringComparison.Ordinal
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            return string.Equals(left, right, comparison);
        }

        public int GetHashCode(string value)
        {
            if (value.StartsWith("git:", StringComparison.Ordinal))
                return StringComparer.Ordinal.GetHashCode(value);

            return StringComparer.OrdinalIgnoreCase.GetHashCode(value);
        }
    }
}
