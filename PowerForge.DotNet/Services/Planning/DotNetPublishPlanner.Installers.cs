namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishInstallerPlan[] BuildInstallerPlans(
        IEnumerable<DotNetPublishInstaller>? installers,
        IEnumerable<DotNetPublishBundlePlan>? bundles,
        IEnumerable<DotNetPublishTargetPlan>? targets,
        IReadOnlyDictionary<string, string> projectCatalog,
        string projectRoot,
        IReadOnlyDictionary<string, DotNetPublishSignOptions>? signingProfiles)
    {
        var targetPlans = (targets ?? Array.Empty<DotNetPublishTargetPlan>())
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Name))
            .ToArray();
        var bundlePlans = (bundles ?? Array.Empty<DotNetPublishBundlePlan>())
            .Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Id))
            .ToArray();
        var targetNames = new HashSet<string>(
            targetPlans.Select(t => t.Name),
            StringComparer.OrdinalIgnoreCase);
        var targetMap = targetPlans.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var bundleMap = bundlePlans.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);

        var plans = new List<DotNetPublishInstallerPlan>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var installer in installers ?? Array.Empty<DotNetPublishInstaller>())
        {
            if (installer is null) continue;
            var id = (installer.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Installers[].Id is required.");
            if (id.Contains('|'))
                throw new ArgumentException($"Installer '{id}' ID cannot contain '|', which separates MSI version key components.");
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate installer ID detected: {id}");

            var sourceTarget = (installer.PrepareFromTarget ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(sourceTarget))
                throw new ArgumentException($"Installers['{id}'].PrepareFromTarget is required.");
            if (!targetNames.Contains(sourceTarget))
            {
                throw new ArgumentException(
                    $"Installer '{id}' references unknown PrepareFromTarget '{sourceTarget}'.");
            }

            var prepareFromBundleId = string.IsNullOrWhiteSpace(installer.PrepareFromBundleId)
                ? null
                : installer.PrepareFromBundleId!.Trim();
            if (!string.IsNullOrWhiteSpace(prepareFromBundleId))
            {
                if (!bundleMap.TryGetValue(prepareFromBundleId!, out var bundlePlan))
                    throw new ArgumentException($"Installer '{id}' references unknown PrepareFromBundleId '{prepareFromBundleId}'.");
                if (!string.Equals(bundlePlan.PrepareFromTarget, sourceTarget, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        $"Installer '{id}' PrepareFromBundleId '{prepareFromBundleId}' is bound to target '{bundlePlan.PrepareFromTarget}', not '{sourceTarget}'.");
                }
            }

            var runtimes = NormalizeStrings(installer.Runtimes);
            var frameworks = NormalizeStrings(installer.Frameworks);
            var styles = NormalizeStyles(installer.Styles);
            var sourceTargetPlan = targetMap[sourceTarget];
            var matchingCombinations = (sourceTargetPlan.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                .Where(combo => InstallerMatchesCombo(runtimes, frameworks, styles, combo))
                .ToArray();

            if (matchingCombinations.Length == 0)
            {
                throw new ArgumentException(
                    $"Installer '{id}' does not match any publish combination for target '{sourceTarget}'. " +
                    $"{BuildInstallerFilterSummary(runtimes, frameworks, styles)}");
            }

            DotNetPublishDebianOptions? debian = NormalizeDebianOptions(id, installer, matchingCombinations);
            DotNetPublishMacAppOptions? macApp = NormalizeMacAppOptions(id, installer, matchingCombinations);
            var authoring = CloneInstallerDefinition(installer.Authoring);
            var harvestComponentGroupId = string.IsNullOrWhiteSpace(installer.HarvestComponentGroupId)
                && installer.Harvest == DotNetPublishMsiHarvestMode.Auto
                && !string.IsNullOrWhiteSpace(authoring?.PayloadComponentGroupId)
                    ? authoring!.PayloadComponentGroupId
                    : installer.HarvestComponentGroupId;

            plans.Add(new DotNetPublishInstallerPlan
            {
                Id = id,
                Kind = installer.Kind,
                PrepareFromTarget = sourceTarget,
                PrepareFromBundleId = prepareFromBundleId,
                Runtimes = runtimes,
                Frameworks = frameworks,
                Styles = styles,
                StagingPath = installer.StagingPath,
                ManifestPath = installer.ManifestPath,
                OutputPath = installer.OutputPath,
                OutputName = installer.OutputName,
                InstallerProjectId = installer.InstallerProjectId,
                InstallerProjectPath = installer.Kind == DotNetPublishInstallerKind.Msi
                    ? ResolveInstallerProjectPath(id, installer, projectCatalog, projectRoot)
                    : null,
                Authoring = authoring,
                Harvest = installer.Harvest,
                HarvestPath = installer.HarvestPath,
                HarvestDirectoryRefId = installer.HarvestDirectoryRefId,
                HarvestComponentGroupId = harvestComponentGroupId,
                HarvestExcludePatterns = NormalizeStrings(installer.HarvestExcludePatterns),
                Versioning = NormalizeInstallerVersioning(id, installer.Versioning),
                MsBuildProperties = CloneDictionary(installer.MsBuildProperties),
                Sign = ResolvePlanSigningOptions(
                    projectRoot,
                    signingProfiles,
                    installer.SignProfile,
                    installer.Sign,
                    installer.SignOverrides,
                    $"Installer '{id}'"),
                ClientLicense = NormalizeInstallerClientLicense(id, installer.ClientLicense),
                Debian = debian,
                MacApp = macApp
            });
        }

        return plans.ToArray();
    }

    private static DotNetPublishDebianOptions? NormalizeDebianOptions(
        string installerId,
        DotNetPublishInstaller installer,
        IReadOnlyCollection<DotNetPublishTargetCombination> matchingCombinations)
    {
        if (installer.Kind != DotNetPublishInstallerKind.Debian)
        {
            if (installer.Debian is not null)
                throw new ArgumentException($"Installer '{installerId}' declares Debian metadata but Kind is not Debian.");
            return null;
        }

        if (installer.Debian is null)
            throw new ArgumentException($"Installer '{installerId}' requires Debian metadata.");
        if (matchingCombinations.Any(combo => !combo.Runtime.StartsWith("linux-", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Debian installer '{installerId}' may target only linux-* runtimes.");
        if (!string.IsNullOrWhiteSpace(installer.InstallerProjectId) ||
            !string.IsNullOrWhiteSpace(installer.InstallerProjectPath) ||
            installer.Authoring is not null ||
            installer.Harvest != DotNetPublishMsiHarvestMode.None ||
            installer.Versioning is not null ||
            installer.Sign is not null ||
            !string.IsNullOrWhiteSpace(installer.SignProfile) ||
            installer.SignOverrides is not null ||
            installer.ClientLicense is not null)
        {
            throw new ArgumentException(
                $"Debian installer '{installerId}' cannot use MSI authoring, harvest, versioning, signing, or client-license options.");
        }

        DotNetPublishDebianOptions result = CloneDebianOptions(installer.Debian)!;
        result.PackageName = (result.PackageName ?? string.Empty).Trim();
        result.Version = (result.Version ?? string.Empty).Trim();
        result.Maintainer = (result.Maintainer ?? string.Empty).Trim();
        result.Description = (result.Description ?? string.Empty).Trim();
        result.Executable = (result.Executable ?? string.Empty).Trim();
        result.CommandName = (result.CommandName ?? string.Empty).Trim();
        result.InstallDirectoryName = (result.InstallDirectoryName ?? string.Empty).Trim();
        result.Section = string.IsNullOrWhiteSpace(result.Section) ? "utils" : result.Section.Trim();
        result.Priority = string.IsNullOrWhiteSpace(result.Priority) ? "optional" : result.Priority.Trim();
        result.Architecture = NormalizeOptionalDebianText(result.Architecture);
        result.Depends = NormalizeOptionalDebianText(result.Depends);
        result.DesktopName = NormalizeOptionalDebianText(result.DesktopName);
        result.DesktopComment = NormalizeOptionalDebianText(result.DesktopComment);
        result.DesktopCategories = NormalizeOptionalDebianText(result.DesktopCategories);
        result.MimeTypes = NormalizeOptionalDebianText(result.MimeTypes);
        result.StartupWmClass = NormalizeOptionalDebianText(result.StartupWmClass);
        result.IconPath = NormalizeOptionalDebianText(result.IconPath);

        ValidateDebianToken(result.PackageName, "PackageName", installerId, allowPlusAndDot: true);
        ValidateDebianToken(result.CommandName, "CommandName", installerId, allowPlusAndDot: true);
        ValidateDebianToken(result.InstallDirectoryName, "InstallDirectoryName", installerId, allowPlusAndDot: true);
        ValidateRequiredDebianText(result.Version, "Version", installerId);
        ValidateRequiredDebianText(result.Maintainer, "Maintainer", installerId);
        ValidateRequiredDebianText(result.Description, "Description", installerId);
        ValidateRelativeDebianPath(result.Executable, "Executable", installerId);
        ValidateRequiredDebianText(result.Section, "Section", installerId);
        ValidateRequiredDebianText(result.Priority, "Priority", installerId);
        ValidateOptionalDebianText(result.Depends, "Depends", installerId);
        ValidateOptionalDebianText(result.DesktopName, "DesktopName", installerId);
        ValidateOptionalDebianText(result.DesktopComment, "DesktopComment", installerId);
        ValidateOptionalDebianText(result.DesktopCategories, "DesktopCategories", installerId);
        ValidateOptionalDebianText(result.MimeTypes, "MimeTypes", installerId);
        ValidateOptionalDebianText(result.StartupWmClass, "StartupWmClass", installerId);
        ValidateOptionalDebianText(result.IconPath, "IconPath", installerId);
        if (result.Architecture is not null)
            ValidateDebianToken(result.Architecture, "Architecture", installerId, allowPlusAndDot: false);
        if (result.IconSize <= 0 || result.IconSize > 4096)
            throw new ArgumentException($"Debian installer '{installerId}' IconSize must be between 1 and 4096.");
        if (result.IconPath is not null &&
            !Path.GetExtension(result.IconPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Debian installer '{installerId}' IconPath must reference a PNG file.");

        return result;
    }

    private static DotNetPublishMacAppOptions? NormalizeMacAppOptions(
        string installerId,
        DotNetPublishInstaller installer,
        IReadOnlyCollection<DotNetPublishTargetCombination> matchingCombinations)
    {
        if (installer.Kind != DotNetPublishInstallerKind.MacApp)
        {
            if (installer.MacApp is not null)
                throw new ArgumentException($"Installer '{installerId}' declares MacApp metadata but Kind is not MacApp.");
            return null;
        }

        if (installer.MacApp is null)
            throw new ArgumentException($"Installer '{installerId}' requires MacApp metadata.");
        if (matchingCombinations.Any(combo => !combo.Runtime.StartsWith("osx-", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"MacApp installer '{installerId}' may target only osx-* runtimes.");
        if (!string.IsNullOrWhiteSpace(installer.InstallerProjectId) ||
            !string.IsNullOrWhiteSpace(installer.InstallerProjectPath) ||
            installer.Authoring is not null ||
            installer.Harvest != DotNetPublishMsiHarvestMode.None ||
            installer.Versioning is not null ||
            installer.Sign is not null ||
            !string.IsNullOrWhiteSpace(installer.SignProfile) ||
            installer.SignOverrides is not null ||
            installer.ClientLicense is not null)
        {
            throw new ArgumentException(
                $"MacApp installer '{installerId}' cannot use MSI authoring, harvest, versioning, signing, or client-license options.");
        }

        DotNetPublishMacAppOptions result = CloneMacAppOptions(installer.MacApp)!;
        result.BundleIdentifier = (result.BundleIdentifier ?? string.Empty).Trim();
        result.BundleName = (result.BundleName ?? string.Empty).Trim();
        result.Version = (result.Version ?? string.Empty).Trim();
        result.BuildNumber = string.IsNullOrWhiteSpace(result.BuildNumber) ? "1" : result.BuildNumber.Trim();
        result.Executable = (result.Executable ?? string.Empty).Trim();
        result.IconPath = NormalizeOptionalMacText(result.IconPath);
        result.MinimumSystemVersion = string.IsNullOrWhiteSpace(result.MinimumSystemVersion) ? "13.0" : result.MinimumSystemVersion.Trim();
        result.Category = NormalizeOptionalMacText(result.Category);
        result.Copyright = NormalizeOptionalMacText(result.Copyright);
        result.CodesignIdentity = (result.CodesignIdentity ?? string.Empty).Trim();
        result.EntitlementsPath = NormalizeOptionalMacText(result.EntitlementsPath);
        result.DocumentExtensions = NormalizeStrings(result.DocumentExtensions)
            .Select(extension => extension.TrimStart('.').ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        ValidateRequiredMacText(result.BundleIdentifier, "BundleIdentifier", installerId);
        if (!result.BundleIdentifier.Contains('.') ||
            result.BundleIdentifier.Any(character => !(char.IsLetterOrDigit(character) || character is '.' or '-')))
            throw new ArgumentException($"MacApp installer '{installerId}' BundleIdentifier must be a reverse-DNS identifier.");
        ValidateRequiredMacText(result.BundleName, "BundleName", installerId);
        ValidateRequiredMacText(result.Version, "Version", installerId);
        ValidateRequiredMacText(result.BuildNumber, "BuildNumber", installerId);
        ValidateRequiredMacText(result.MinimumSystemVersion, "MinimumSystemVersion", installerId);
        ValidateRelativeMacPath(result.Executable, "Executable", installerId);
        ValidateOptionalMacText(result.IconPath, "IconPath", installerId);
        ValidateOptionalMacText(result.Category, "Category", installerId);
        ValidateOptionalMacText(result.Copyright, "Copyright", installerId);
        ValidateRequiredMacText(result.CodesignIdentity, "CodesignIdentity", installerId);
        MacAppPackageBuilder.ValidateMacAppExecutionBoundary(result, installerId);
        ValidateOptionalMacText(result.EntitlementsPath, "EntitlementsPath", installerId);
        foreach (string extension in result.DocumentExtensions)
        {
            if (extension.Length == 0 || extension.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
                throw new ArgumentException($"MacApp installer '{installerId}' DocumentExtensions contains invalid extension '{extension}'.");
        }
        if (result.IconPath is not null &&
            !Path.GetExtension(result.IconPath).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(result.IconPath).Equals(".icns", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"MacApp installer '{installerId}' IconPath must reference a PNG or ICNS file.");

        return result;
    }

    private static string? NormalizeOptionalMacText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private static void ValidateRequiredMacText(string value, string property, string installerId)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException($"MacApp installer '{installerId}' {property} is required and must be one line.");
    }

    private static void ValidateOptionalMacText(string? value, string property, string installerId)
    {
        if (value is not null && value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException($"MacApp installer '{installerId}' {property} must be one line.");
    }

    private static void ValidateRelativeMacPath(string value, string property, string installerId)
    {
        ValidateRequiredMacText(value, property, installerId);
        if (Path.IsPathRooted(value) || value.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Any(part => part == ".."))
            throw new ArgumentException($"MacApp installer '{installerId}' {property} must be a relative path without parent traversal.");
    }

    private static string? NormalizeOptionalDebianText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private static void ValidateRequiredDebianText(string value, string property, string installerId)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException($"Debian installer '{installerId}' {property} is required and must be one line.");
    }

    private static void ValidateOptionalDebianText(string? value, string property, string installerId)
    {
        if (value is not null && value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException($"Debian installer '{installerId}' {property} must be one line.");
    }

    private static void ValidateDebianToken(
        string value,
        string property,
        string installerId,
        bool allowPlusAndDot)
    {
        ValidateRequiredDebianText(value, property, installerId);
        bool valid = char.IsLower(value[0]) || char.IsDigit(value[0]);
        valid &= value.All(character =>
            char.IsLower(character) || char.IsDigit(character) || character == '-' ||
            (allowPlusAndDot && (character == '+' || character == '.')));
        if (!valid)
            throw new ArgumentException($"Debian installer '{installerId}' {property} contains unsupported characters.");
    }

    private static void ValidateRelativeDebianPath(string value, string property, string installerId)
    {
        ValidateRequiredDebianText(value, property, installerId);
        string normalized = value.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal) ||
            normalized.Split('/').Any(segment => segment.Length == 0 || segment == "." || segment == ".."))
        {
            throw new ArgumentException($"Debian installer '{installerId}' {property} must be a safe relative path.");
        }
    }

    private static bool InstallerMatchesCombo(
        DotNetPublishInstallerPlan installer,
        DotNetPublishTargetCombination combo)
    {
        return InstallerMatchesCombo(
            installer.Runtimes ?? Array.Empty<string>(),
            installer.Frameworks ?? Array.Empty<string>(),
            installer.Styles ?? Array.Empty<DotNetPublishStyle>(),
            combo);
    }

    internal static bool InstallerMatchesCombo(
        string[] runtimes,
        string[] frameworks,
        DotNetPublishStyle[] styles,
        DotNetPublishTargetCombination combo)
    {
        if (combo is null) return false;

        if ((runtimes?.Length ?? 0) > 0
            && !runtimes!.Any(runtime => string.Equals(runtime, combo.Runtime, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if ((frameworks?.Length ?? 0) > 0
            && !frameworks!.Any(framework => string.Equals(framework, combo.Framework, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if ((styles?.Length ?? 0) > 0 && !styles!.Contains(combo.Style))
            return false;

        return true;
    }

    private static string BuildInstallerFilterSummary(
        string[] runtimes,
        string[] frameworks,
        DotNetPublishStyle[] styles)
    {
        var parts = new List<string>();

        if (runtimes.Length > 0)
            parts.Add($"Runtimes=[{string.Join(", ", runtimes)}]");
        if (frameworks.Length > 0)
            parts.Add($"Frameworks=[{string.Join(", ", frameworks)}]");
        if (styles.Length > 0)
            parts.Add($"Styles=[{string.Join(", ", styles)}]");

        return parts.Count == 0
            ? "The source target may not produce any combinations."
            : $"Resolved filters: {string.Join("; ", parts)}";
    }

    private static string? ResolveInstallerProjectPath(
        string installerId,
        DotNetPublishInstaller installer,
        IReadOnlyDictionary<string, string> projectCatalog,
        string projectRoot)
    {
        var hasId = !string.IsNullOrWhiteSpace(installer.InstallerProjectId);
        var hasPath = !string.IsNullOrWhiteSpace(installer.InstallerProjectPath);

        if (!hasId && !hasPath) return null;

        string resolvedPath;
        if (hasPath)
        {
            resolvedPath = DotNetPublishPaths.ResolvePath(projectRoot, installer.InstallerProjectPath!);
        }
        else
        {
            var id = installer.InstallerProjectId!.Trim();
            if (!projectCatalog.TryGetValue(id, out var path) || string.IsNullOrWhiteSpace(path))
                throw new ArgumentException($"Installer '{installerId}' references unknown InstallerProjectId '{id}'.");
            resolvedPath = path;
        }

        if (!File.Exists(resolvedPath))
        {
            throw new FileNotFoundException(
                $"Installer project path not found for installer '{installerId}': {resolvedPath}",
                resolvedPath);
        }

        return resolvedPath;
    }

    private static DotNetPublishMsiVersionOptions? NormalizeInstallerVersioning(
        string installerId,
        DotNetPublishMsiVersionOptions? versioning)
    {
        var clone = CloneMsiVersionOptions(versioning);
        if (clone is null) return null;
        if (!clone.Enabled) return clone;

        clone.ReleaseGroup = string.IsNullOrWhiteSpace(clone.ReleaseGroup)
            ? null
            : clone.ReleaseGroup!.Trim();
        if (clone.ReleaseGroup is not null && (!clone.Monotonic || !clone.ApplyToPublish))
        {
            throw new ArgumentException(
                $"Installer '{installerId}' Versioning.ReleaseGroup requires Monotonic=true and ApplyToPublish=true.");
        }

        if (!Enum.IsDefined(typeof(DotNetPublishMsiVersionPattern), clone.Pattern))
            throw new ArgumentException($"Installer '{installerId}' Versioning.Pattern is not supported.");
        if (clone.Major < 0 || clone.Major > 255)
            throw new ArgumentException($"Installer '{installerId}' Versioning.Major must be between 0 and 255.");
        if (clone.Minor < 0 || clone.Minor > 255)
            throw new ArgumentException($"Installer '{installerId}' Versioning.Minor must be between 0 and 255.");
        if (clone.PatchCap < 1 || clone.PatchCap > 65535)
            throw new ArgumentException($"Installer '{installerId}' Versioning.PatchCap must be between 1 and 65535.");

        if (!string.IsNullOrWhiteSpace(clone.FloorDateUtc) && !TryParseUtcDate(clone.FloorDateUtc!, out _))
            throw new ArgumentException(
                $"Installer '{installerId}' Versioning.FloorDateUtc must be yyyy-MM-dd or yyyyMMdd.");

        if (string.IsNullOrWhiteSpace(clone.PropertyName))
            clone.PropertyName = "ProductVersion";
        else
            clone.PropertyName = clone.PropertyName!.Trim();
        clone.PublishProperties = NormalizeStrings(clone.PublishProperties);
        clone.AdditionalPublishTargets = NormalizeStrings(clone.AdditionalPublishTargets);

        return clone;
    }

    private static DotNetPublishMsiClientLicenseOptions? NormalizeInstallerClientLicense(
        string installerId,
        DotNetPublishMsiClientLicenseOptions? options)
    {
        var clone = CloneMsiClientLicenseOptions(options);
        if (clone is null) return null;
        if (!clone.Enabled) return clone;

        clone.ClientId = string.IsNullOrWhiteSpace(clone.ClientId)
            ? null
            : clone.ClientId!.Trim();
        clone.Path = string.IsNullOrWhiteSpace(clone.Path)
            ? null
            : clone.Path!.Trim();
        clone.PathTemplate = string.IsNullOrWhiteSpace(clone.PathTemplate)
            ? "Installer/Clients/{clientId}/{target}.txlic"
            : clone.PathTemplate!.Trim();
        clone.PropertyName = string.IsNullOrWhiteSpace(clone.PropertyName)
            ? "ClientLicensePath"
            : clone.PropertyName!.Trim();

        if (string.IsNullOrWhiteSpace(clone.Path) && string.IsNullOrWhiteSpace(clone.ClientId))
        {
            throw new ArgumentException(
                $"Installer '{installerId}' ClientLicense requires Path or ClientId when Enabled=true.");
        }

        return clone;
    }
}
