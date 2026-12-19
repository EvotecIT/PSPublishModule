using System.IO.Compression;
using System.Security.Cryptography;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    private static bool TryRunFreshReleaseBuild(
        DotNetRepositoryProjectResult project,
        string configuration,
        ILogger logger,
        out TimeSpan duration,
        out string error)
    {
        var projectDirectory = Path.GetDirectoryName(project.CsprojPath) ?? string.Empty;
        if (!TryRemoveStalePrimaryPackageOutputs(
                project,
                configuration,
                logger,
                out _,
                out var removedIntermediatePrimaryOutput,
                out var cleanupDuration,
                out error))
        {
            duration = cleanupDuration;
            return false;
        }

        logger.Info($"{project.ProjectName}: building fresh assemblies before no-build pack...");
        if (!removedIntermediatePrimaryOutput)
            logger.Info($"{project.ProjectName}: no primary intermediate output was removed; using a non-incremental safety build.");
        var exitCode = RunDotnetBuild(
            project.CsprojPath,
            projectDirectory,
            configuration,
            project.ProjectName,
            logger,
            forceNonIncremental: !removedIntermediatePrimaryOutput,
            out var standardError,
            out var standardOutput,
            out duration);
        duration += cleanupDuration;
        if (exitCode != 0)
        {
            error = $"dotnet build failed for {project.ProjectName} (exit {exitCode}). {SummarizeProcessFailureOutput(standardError, standardOutput)}".Trim();
            return false;
        }

        logger.Success($"{project.ProjectName}: fresh release build completed in {OperationDisplay.FormatDuration(duration)}.");
        error = string.Empty;
        return true;
    }

    internal static bool TryValidatePackagePayloads(
        IReadOnlyList<DotNetRepositoryProjectResult> projects,
        DotNetRepositoryReleaseSpec spec,
        IReadOnlyList<string> packagePaths,
        ILogger logger,
        out string error,
        bool usePreparedToolPublishOutput,
        string? packageOutputPath)
    {
        // All packing is finished. Each worker reads its own archives and compares them against
        // the fresh build outputs. Report failures in project order regardless of completion order.
        var errors = ResolveProjectPlanningItems<string?>(
            logger, "Verifying package payloads", projects.Count,
            (index, projectLogger) =>
            {
                var project = projects[index];
                var packages = FilterPackages(packagePaths, project, project.NewVersion!);
                return TryValidateProjectPackagePayloads(project, spec, packages, projectLogger, out var failure,
                    usePreparedToolPublishOutput, packageOutputPath)
                    ? null
                    : string.IsNullOrEmpty(failure) ? $"Invalid package payload for {project.ProjectName}." : failure;
            },
            static (_, _, _) => { }, ActiveCancellationToken.Value,
            spec.PackageValidationParallelism ?? Math.Min(8, GetProjectPlanningMaxDegree(projects.Count)));
        error = errors.FirstOrDefault(message => message != null) ?? string.Empty;
        return error.Length == 0;
    }

    /// <summary>
    /// Validates package assembly payloads for one project without requiring build output for metadata-only packages.
    /// </summary>
    internal static bool TryValidateProjectPackagePayloads(
        DotNetRepositoryProjectResult project,
        DotNetRepositoryReleaseSpec spec,
        IReadOnlyList<string> packagePaths,
        ILogger logger,
        out string error,
        bool usePreparedToolPublishOutput = false,
        string? packageOutputPath = null)
    {
        error = string.Empty;
        if (packagePaths.Count == 0)
            return true;

        var projectDirectory = Path.GetDirectoryName(project.CsprojPath) ?? string.Empty;
        var configuration = string.IsNullOrWhiteSpace(spec.Configuration) ? "Release" : spec.Configuration.Trim();
        var assemblyNames = ResolveAssemblyNames(project.CsprojPath, project.ProjectName, projectDirectory, configuration, logger);
        var payloadNames = new HashSet<string>(
            assemblyNames.SelectMany(static name => new[] { name + ".dll", name + ".exe" }),
            StringComparer.OrdinalIgnoreCase);
        if (payloadNames.Count == 0)
            return true;

        var packagesWithPayloads = new List<string>();
        foreach (var packagePath in packagePaths)
        {
            if (!TryCountPackagePayloads(packagePath, payloadNames, out var payloadCount, out error))
            {
                error = $"{project.ProjectName}: package payload provenance validation failed. {error}";
                return false;
            }

            if (payloadCount == 0)
                logger.Verbose($"{project.ProjectName}: package {Path.GetFileName(packagePath)} contains no primary lib/runtime assembly payload to verify.");
            else
                packagesWithPayloads.Add(packagePath);
        }

        if (packagesWithPayloads.Count == 0)
            return true;

        var outputDirectories = ResolveBuildOutputDirectories(
            project.CsprojPath,
            projectDirectory,
            configuration,
            project.ProjectName,
            logger,
            payloadNames.ToArray());
        // Separately timestamped signatures can differ across the build and
        // prepared-publish copies. Include only staging freshly prepared by this
        // pack operation, evaluated with the same PackageOutputPath as packing.
        var packToolIntermediateAssemblies = ResolvePackToolIntermediateAssemblyPaths(
            project.CsprojPath,
            projectDirectory,
            configuration,
            project.ProjectName,
            logger,
            payloadNames.ToArray(),
            usePreparedToolPublishOutput,
            packageOutputPath,
            toolRuntimeIdentifiers: project.ToolPackageRuntimeIdentifiers);
        var outputHashes = BuildOutputHashLookup(outputDirectories, payloadNames, packToolIntermediateAssemblies);

        foreach (var packagePath in packagesWithPayloads)
        {
            if (!TryValidatePackagePayload(packagePath, payloadNames, outputHashes, out var validatedPayloads, out error))
            {
                error = $"{project.ProjectName}: package payload provenance validation failed. {error}";
                return false;
            }

            if (validatedPayloads > 0)
                logger.Success($"{project.ProjectName}: verified {validatedPayloads} package payload(s) against the fresh release build in {Path.GetFileName(packagePath)}.");
        }

        return true;
    }

    /// <summary>
    /// Verifies primary runtime assemblies in a NuGet package against hashes from the release build outputs.
    /// </summary>
    internal static bool TryValidatePackagePayload(
        string packagePath,
        HashSet<string> payloadNames,
        IReadOnlyDictionary<string, HashSet<string>> outputHashes,
        out int validatedPayloads,
        out string error)
    {
        validatedPayloads = 0;
        error = string.Empty;

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            foreach (var entry in archive.Entries.Where(IsRuntimePackagePayload))
            {
                var fileName = Path.GetFileName(entry.FullName);
                if (!payloadNames.Contains(fileName))
                    continue;

                if (!outputHashes.TryGetValue(fileName, out var expectedHashes) || expectedHashes.Count == 0)
                {
                    error = $"No fresh build output was found for packaged payload '{entry.FullName}' in {Path.GetFileName(packagePath)}.";
                    return false;
                }

                using var stream = entry.Open();
                var packageHash = ComputePackagePayloadSha256(stream);
                if (!expectedHashes.Contains(packageHash))
                {
                    error = $"Packaged payload '{entry.FullName}' in {Path.GetFileName(packagePath)} does not match any freshly rebuilt output.";
                    return false;
                }

                validatedPayloads++;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not inspect {Path.GetFileName(packagePath)}: {ex.Message}";
            return false;
        }
    }

    private static bool TryCountPackagePayloads(
        string packagePath,
        HashSet<string> payloadNames,
        out int payloadCount,
        out string error)
    {
        payloadCount = 0;
        error = string.Empty;

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            payloadCount = archive.Entries.Count(entry =>
                IsRuntimePackagePayload(entry) && payloadNames.Contains(Path.GetFileName(entry.FullName)));
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not inspect {Path.GetFileName(packagePath)}: {ex.Message}";
            return false;
        }
    }

    private static Dictionary<string, HashSet<string>> BuildOutputHashLookup(
        IEnumerable<string> outputDirectories,
        HashSet<string> payloadNames,
        IEnumerable<string>? additionalFiles = null)
    {
        var hashes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in outputDirectories
                     .Where(Directory.Exists)
                     .Select(Path.GetFullPath)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                AddBuildOutputHash(hashes, payloadNames, path);
            }
        }

        if (additionalFiles is not null)
        {
            foreach (var path in additionalFiles.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
                AddBuildOutputHash(hashes, payloadNames, path);
        }

        return hashes;
    }

    private static void AddBuildOutputHash(
        IDictionary<string, HashSet<string>> hashes,
        HashSet<string> payloadNames,
        string path)
    {
        var fileName = Path.GetFileName(path);
        if (!payloadNames.Contains(fileName))
            return;

        if (!hashes.TryGetValue(fileName, out var fileHashes))
        {
            fileHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            hashes[fileName] = fileHashes;
        }

        using var stream = File.OpenRead(path);
        fileHashes.Add(ComputePackagePayloadSha256(stream));
    }

    private static string?[] ResolveConfiguredTargetFrameworks(
        string csproj,
        string workingDirectory,
        string configuration,
        string projectName,
        ILogger logger)
    {
        foreach (var propertyName in new[] { "TargetFrameworks", "TargetFramework" })
        {
            var exitCode = RunDotnetMsBuildGetProperty(
                csproj,
                workingDirectory,
                configuration,
                null,
                propertyName,
                projectName,
                logger,
                out var value,
                out _,
                out _,
                out _);
            if (exitCode != 0 || string.IsNullOrWhiteSpace(value) || value!.IndexOf("$(", StringComparison.Ordinal) >= 0)
                continue;

            var evaluatedFrameworks = value!
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(static framework => framework.Trim())
                .Where(static framework => framework.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (evaluatedFrameworks.Length > 0)
                return evaluatedFrameworks.Cast<string?>().ToArray();
        }

        var declaredFrameworks = ReadTargetFrameworks(csproj)
            .Where(static framework => !string.IsNullOrWhiteSpace(framework))
            .Select(static framework => framework!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (declaredFrameworks.Length > 0)
            return declaredFrameworks.Cast<string?>().ToArray();

        return new string?[] { null };
    }

    private static bool IsRuntimePackagePayload(ZipArchiveEntry entry)
    {
        var segments = entry.FullName.Replace('\\', '/').Split('/');
        if (segments.Length >= 3 && string.Equals(segments[0], "lib", StringComparison.OrdinalIgnoreCase))
            return true;

        if (segments.Length >= 4 && string.Equals(segments[0], "tools", StringComparison.OrdinalIgnoreCase))
            return true;

        return segments.Length >= 5 &&
               string.Equals(segments[0], "runtimes", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(segments[2], "lib", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputePackagePayloadSha256(Stream stream)
    {
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty);
    }
}
