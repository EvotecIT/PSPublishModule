using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class DotNetRepositoryReleaseService
{
    /// <summary>
    /// Publishes pack-tool projects into the staging folders that <c>dotnet pack</c> reads, so the packages carry
    /// the files that are signed there. A RID-specific tool gets one build and publish per runtime identifier, because
    /// <c>dotnet pack --no-build</c> has no per-runtime output to publish from. With <paramref name="ridSpecificToolsOnly"/>
    /// only those tools are prepared; RID-neutral tools keep packing from their build output.
    /// </summary>
    private static bool TryPreparePackToolPublishOutputs(
        IReadOnlyList<DotNetRepositoryProjectResult> projects,
        DotNetRepositoryReleaseSpec spec,
        string? packageOutputPath,
        ILogger logger,
        bool ridSpecificToolsOnly,
        out TimeSpan duration,
        out string error,
        out HashSet<DotNetRepositoryProjectResult> onlyPackToolProjects)
    {
        duration = TimeSpan.Zero;
        error = string.Empty;
        onlyPackToolProjects = new HashSet<DotNetRepositoryProjectResult>();
        var configuration = string.IsNullOrWhiteSpace(spec.Configuration) ? "Release" : spec.Configuration.Trim();
        var packProperties = CreatePackToolStagingGlobalProperties(packageOutputPath);
        // Only overlap no-build publish calls after proving independent build and publish outputs.
        var limit = spec.ToolPublishParallelism ?? (Environment.ProcessorCount >= 4 ? 2 : 1);
        var plans = new List<PackToolPublishPlan>();

        foreach (var project in projects)
        {
            var runtimeIdentifiers = project.ToolPackageRuntimeIdentifiers;
            if (ridSpecificToolsOnly && runtimeIdentifiers.Count == 0)
                continue;

            var onlyPackToolFrameworks = true;
            var hasPackToolFramework = false;
            var workingDirectory = Path.GetDirectoryName(project.CsprojPath) ?? string.Empty;
            foreach (var targetFramework in ResolveConfiguredTargetFrameworks(
                         project.CsprojPath,
                         workingDirectory,
                         configuration,
                         project.ProjectName,
                         logger))
            {
                if (!TryReadPackToolProperty(
                        project,
                        workingDirectory,
                        configuration,
                        targetFramework,
                        packProperties,
                        "PackAsTool",
                        logger,
                        ref duration,
                        out var packAsToolValue,
                        out error))
                {
                    return false;
                }

                if (!bool.TryParse(packAsToolValue?.Trim(), out var packAsTool) || !packAsTool)
                {
                    onlyPackToolFrameworks = false;
                    continue;
                }

                if (runtimeIdentifiers.Count == 0 &&
                    !TryRejectUnsupportedRidSpecificPackTool(
                        project,
                        workingDirectory,
                        configuration,
                        targetFramework,
                        packProperties,
                        logger,
                        ref duration,
                        out error))
                {
                    return false;
                }

                foreach (var runtimeIdentifier in runtimeIdentifiers.Count == 0 ? new string?[] { null } : runtimeIdentifiers.ToArray<string?>())
                {
                    var planProperties = CreatePackToolRuntimeProperties(packProperties, runtimeIdentifier);
                    const string paths = "PublishDir,OutputPath,OutDir,IntermediateOutputPath,ArtifactsPath,PackageOutputPath";
                    var evaluated = TryEvaluateCleanupProperties(project, workingDirectory, configuration,
                        targetFramework, null, paths, logger, out var properties, out var elapsed, out error, planProperties);
                    duration += elapsed;
                    if (!evaluated)
                        return false;

                    properties.TryGetValue("PublishDir", out var publishDirectory);
                    if (string.IsNullOrWhiteSpace(publishDirectory))
                    {
                        error = $"Unable to resolve the pack-tool publish output for {project.ProjectName}{FormatRuntimeIdentifierSuffix(runtimeIdentifier)}.";
                        return false;
                    }

                    var resolvedPublishDirectory = ResolveProjectPath(workingDirectory, publishDirectory!);
                    if (!TryValidatePackToolPublishDirectory(
                            project,
                            workingDirectory,
                            properties,
                            resolvedPublishDirectory,
                            out error))
                    {
                        return false;
                    }

                    var isolated = false;
                    if (limit > 1 && runtimeIdentifier != null && runtimeIdentifiers.Count > 1 &&
                        HasIsolatedToolPaths(workingDirectory, configuration, targetFramework, runtimeIdentifier, properties))
                    {
                        // Build has different global properties. A shared build output must be consumed
                        // before the next build can overwrite it, even when PublishDir is unique.
                        isolated = TryEvaluateCleanupProperties(project, workingDirectory, configuration,
                            targetFramework, null, paths, logger, out var buildPaths, out elapsed, out _,
                            CreatePackToolRuntimeBuildProperties(runtimeIdentifier)) &&
                            HasIsolatedToolPaths(workingDirectory, configuration, targetFramework, runtimeIdentifier, buildPaths);
                        duration += elapsed;
                    }

                    plans.Add(new PackToolPublishPlan(
                        project,
                        workingDirectory,
                        targetFramework,
                        resolvedPublishDirectory,
                        runtimeIdentifier,
                        planProperties, isolated));
                }

                hasPackToolFramework = true;
            }

            if (onlyPackToolFrameworks && hasPackToolFramework)
                onlyPackToolProjects.Add(project);
        }

        if (!TryValidateDistinctPackToolPublishDirectories(plans, out error))
            return false;

        var watch = Stopwatch.StartNew();
        try
        {
            for (var start = 0; start < plans.Count;)
            {
                var first = plans[start];
                var count = 1;
                while (first.Isolated && count < limit && start + count < plans.Count)
                {
                    var next = plans[start + count];
                    if (!next.Isolated || next.Project != first.Project || next.TargetFramework != first.TargetFramework)
                        break;
                    count++;
                }

                for (var i = 0; i < count; i++)
                {
                    ActiveCancellationToken.Value.ThrowIfCancellationRequested();
                    if (!TryBuildToolRuntime(plans[start + i], configuration, logger, out error))
                        return false;
                }

                if (count > 1)
                    logger.Info($"Staging {first.Project.ProjectName} runtimes {start + 1}-{start + count}/{plans.Count} concurrently (limit {limit}).");
                var failure = count == 1
                    ? PublishToolRuntime(first, configuration, logger)
                    : ResolveProjectPlanningItems(logger, $"Preparing {first.Project.ProjectName}", count,
                        (index, log) => PublishToolRuntime(plans[start + index], configuration, log),
                        static (_, _, _) => { }, ActiveCancellationToken.Value, count, "runtime(s)")
                        .FirstOrDefault(static message => message != null);
                if (failure != null)
                {
                    error = failure;
                    return false;
                }
                start += count;
            }
        }
        finally
        {
            duration += watch.Elapsed;
        }
        return true;
    }

    private static bool TryBuildToolRuntime(PackToolPublishPlan plan, string configuration, ILogger logger, out string error)
    {
        if (!TryValidateNoReparsePoints(plan.PublishDirectory, out error))
            return false;
        try
        {
            if (Directory.Exists(plan.PublishDirectory))
                Directory.Delete(plan.PublishDirectory, recursive: true);
        }
        catch (Exception ex)
        {
            error = $"Unable to clean the pack-tool publish output for {plan.Project.ProjectName} at {plan.PublishDirectory}. {ex.Message}";
            return false;
        }

        var target = plan.Project.ProjectName + FormatRuntimeIdentifierSuffix(plan.RuntimeIdentifier);
        if (plan.RuntimeIdentifier is not null)
        {
            // The release build is RID-neutral. Build this runtime's tool assembly without the pack-only
            // NoBuild switch, then publish it with exactly the properties the pack evaluates.
            var buildExitCode = RunDotnetForPackTool(
                "build",
                plan.Project.CsprojPath,
                plan.WorkingDirectory,
                configuration,
                plan.TargetFramework,
                CreatePackToolRuntimeBuildProperties(plan.RuntimeIdentifier),
                noBuild: false,
                target,
                logger,
                out var buildStdErr,
                out var buildStdOut,
                out _);
            if (buildExitCode != 0)
            {
                error = $"dotnet build staging failed for {target} (exit {buildExitCode}). {SummarizeProcessFailureOutput(buildStdErr, buildStdOut)}".Trim();
                return false;
            }
        }

        return true;
    }

    private static string? PublishToolRuntime(PackToolPublishPlan plan, string configuration, ILogger logger)
    {
        var target = plan.Project.ProjectName + FormatRuntimeIdentifierSuffix(plan.RuntimeIdentifier);
        var exitCode = RunDotnetForPackTool(
            "publish",
            plan.Project.CsprojPath,
            plan.WorkingDirectory,
            configuration,
            plan.TargetFramework,
            plan.GlobalProperties,
            noBuild: true,
            target,
            logger,
            out var stdErr,
            out var stdOut,
            out var publishDuration);
        if (exitCode != 0)
        {
            return $"dotnet publish staging failed for {target} (exit {exitCode}). {SummarizeProcessFailureOutput(stdErr, stdOut)}".Trim();
        }

        if (!Directory.Exists(plan.PublishDirectory))
        {
            return $"The pack-tool publish output for {target} was not created at {plan.PublishDirectory}.";
        }

        logger.Success($"{target}: prepared clean pack-tool publish output in {OperationDisplay.FormatDuration(publishDuration)}.");
        return null;
    }

    // Only overlap the standard SDK layout. Distinct PublishDir values alone do not
    // prevent two ReadyToRun compilations from writing the same intermediate files.
    internal static bool HasIsolatedToolPaths(string root, string configuration, string? framework,
        string rid, IReadOnlyDictionary<string, string> paths)
    {
        if (!IsSegment(configuration) || !IsSegment(framework) || !IsSegment(rid))
            return false;

        var output = Path.Combine(root, "bin", configuration, framework!, rid);
        var intermediate = Path.Combine(root, "obj", configuration, framework!, rid);
        return Matches("OutputPath", output) && Matches("OutDir", output) &&
               Matches("IntermediateOutputPath", intermediate) &&
               Matches("PublishDir", Path.Combine(output, "publish")) &&
               TryValidateNoReparsePoints(output, out _) && TryValidateNoReparsePoints(intermediate, out _);

        bool Matches(string property, string expected) =>
            paths.TryGetValue(property, out var value) && !string.IsNullOrWhiteSpace(value) &&
            string.Equals(ResolveProjectPath(root, value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(expected), StringComparison.Ordinal);

        static bool IsSegment(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value != "." && value != ".." &&
            value!.All(static ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_') && !value!.EndsWith(".", StringComparison.Ordinal);
    }

    private static IReadOnlyDictionary<string, string> CreatePackToolStagingGlobalProperties(string? packageOutputPath = null)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["_IsPacking"] = "true",
            ["NoBuild"] = "true",
            ["BuildProjectReferences"] = "false"
        };
        if (!string.IsNullOrWhiteSpace(packageOutputPath))
            properties["PackageOutputPath"] = Path.GetFullPath(packageOutputPath!);
        return properties;
    }

    private static bool TryReadPackToolProperty(
        DotNetRepositoryProjectResult project,
        string workingDirectory,
        string configuration,
        string? targetFramework,
        IReadOnlyDictionary<string, string> globalProperties,
        string propertyName,
        ILogger logger,
        ref TimeSpan duration,
        out string? value,
        out string error)
    {
        var exitCode = RunDotnetMsBuildGetProperty(
            project.CsprojPath,
            workingDirectory,
            configuration,
            targetFramework,
            null,
            globalProperties,
            propertyName,
            project.ProjectName,
            logger,
            out value,
            out var stdErr,
            out var stdOut,
            out var propertyDuration);
        duration += propertyDuration;
        if (exitCode == 0)
        {
            error = string.Empty;
            return true;
        }

        error = $"Unable to evaluate {propertyName} for {project.ProjectName}. {SummarizeProcessFailureOutput(stdErr, stdOut)}".Trim();
        return false;
    }

    private static bool TryRejectUnsupportedRidSpecificPackTool(
        DotNetRepositoryProjectResult project,
        string workingDirectory,
        string configuration,
        string? targetFramework,
        IReadOnlyDictionary<string, string> globalProperties,
        ILogger logger,
        ref TimeSpan duration,
        out string error)
    {
        foreach (var propertyName in new[] { "RuntimeIdentifier", "CreateRidSpecificToolPackages" })
        {
            if (!TryReadPackToolProperty(
                    project,
                    workingDirectory,
                    configuration,
                    targetFramework,
                    globalProperties,
                    propertyName,
                    logger,
                    ref duration,
                    out var value,
                    out error))
            {
                return false;
            }

            var hasRidSpecificValue = string.Equals(propertyName, "RuntimeIdentifier", StringComparison.Ordinal)
                ? !string.IsNullOrWhiteSpace(value)
                : bool.TryParse(value?.Trim(), out var enabled) && enabled;
            if (!hasRidSpecificValue)
                continue;

            // RID-specific tools that list ToolPackageRuntimeIdentifiers (or RuntimeIdentifiers) are prepared per
            // runtime. A tool fixed to one RuntimeIdentifier, or a NativeAOT tool that packs each runtime separately,
            // has no runtime list to prepare.
            error = $"{project.ProjectName} packs a RID-specific tool without a ToolPackageRuntimeIdentifiers or RuntimeIdentifiers list. Pack-tool staging supports RID-neutral tools and tools that list their runtimes.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidatePackToolPublishDirectory(
        DotNetRepositoryProjectResult project,
        string workingDirectory,
        Dictionary<string, string> properties,
        string publishDirectory,
        out string error)
    {
        var allowedRoots = new List<string>();
        foreach (var name in new[] { "OutputPath", "IntermediateOutputPath", "ArtifactsPath", "PackageOutputPath" })
        {
            if (properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                allowedRoots.Add(ResolveProjectPath(workingDirectory, value));
        }

        if (!TryValidateNoReparsePoints(publishDirectory, out error))
        {
            error = $"The pack-tool publish output for {project.ProjectName} cannot be cleaned safely. {error}";
            return false;
        }

        string? containingRoot = null;
        foreach (var allowedRoot in allowedRoots.OrderByDescending(static root => root.Length))
        {
            if (!TryResolveFileSystemPathComparison(allowedRoot, out var comparison, out error))
            {
                error = $"The pack-tool publish output for {project.ProjectName} cannot be cleaned safely. {error}";
                return false;
            }

            if (PathContainment.IsWithin(allowedRoot, publishDirectory, PathRootMatch.ExcludeRoot, comparison))
            {
                containingRoot = allowedRoot;
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(containingRoot))
        {
            error = $"The pack-tool publish output for {project.ProjectName} must be contained by its evaluated output, intermediate, artifacts, or package output directory before PowerForge can clean it: {publishDirectory}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateDistinctPackToolPublishDirectories(
        IReadOnlyList<PackToolPublishPlan> plans,
        out string error)
    {
        for (var index = 0; index < plans.Count; index++)
        {
            for (var siblingIndex = index + 1; siblingIndex < plans.Count; siblingIndex++)
            {
                var left = plans[index];
                var right = plans[siblingIndex];
                if (!TryPackToolPathsOverlap(
                        left.PublishDirectory,
                        right.PublishDirectory,
                        out var overlap,
                        out error))
                {
                    return false;
                }

                if (!overlap)
                {
                    continue;
                }

                error = $"Pack-tool publish outputs must not overlap: {left.Project.ProjectName} ({left.PublishDirectory}) and {right.Project.ProjectName} ({right.PublishDirectory}).";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateNoReparsePoints(string publishDirectory, out string error)
    {
        try
        {
            var fullPath = Path.GetFullPath(publishDirectory);
            var current = Path.GetPathRoot(fullPath) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                error = $"The path traverses a linked filesystem root: {current}";
                return false;
            }

            var relativePath = fullPath.Substring(current.Length);
            foreach (var segment in relativePath.Split(
                         new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (!Directory.Exists(current) && !File.Exists(current))
                    continue;
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0)
                    continue;

                error = $"The path traverses a linked file or directory: {current}";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"The path could not be inspected: {ex.Message}";
            return false;
        }
    }

    /// <summary>Determines whether two staging paths overlap using the case semantics of their actual filesystems.</summary>
    internal static bool TryPackToolPathsOverlap(string left, string right, out bool overlap, out string error)
    {
        overlap = false;
        if (!TryResolveFileSystemPathComparison(left, out var leftComparison, out error) ||
            !TryResolveFileSystemPathComparison(right, out var rightComparison, out error))
        {
            return false;
        }

        overlap = PathContainment.IsWithin(right, left, comparison: leftComparison) ||
                  PathContainment.IsWithin(left, right, comparison: leftComparison) ||
                  PathContainment.IsWithin(right, left, comparison: rightComparison) ||
                  PathContainment.IsWithin(left, right, comparison: rightComparison);
        error = string.Empty;
        return true;
    }

    private static bool TryResolveFileSystemPathComparison(
        string path,
        out StringComparison comparison,
        out string error)
    {
        comparison = StringComparison.Ordinal;
        string? probePath = null;
        try
        {
            var probeDirectory = Path.GetFullPath(path);
            while (!Directory.Exists(probeDirectory))
            {
                var parent = Directory.GetParent(probeDirectory);
                if (parent is null)
                {
                    error = $"Unable to find an existing directory for filesystem case-sensitivity validation: {path}";
                    return false;
                }

                probeDirectory = parent.FullName;
            }

            var probeName = $".powerforge-case-probe-{Guid.NewGuid():N}-a";
            probePath = Path.Combine(probeDirectory, probeName);
            var alternatePath = Path.Combine(
                probeDirectory,
                probeName.Substring(0, probeName.Length - 1) + "A");
            using (File.Open(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                comparison = File.Exists(alternatePath)
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
            }
        }
        catch (Exception ex)
        {
            error = $"Unable to determine filesystem case sensitivity for {path}. {ex.Message}";
            return false;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(probePath))
            {
                try
                {
                    File.Delete(probePath);
                }
                catch
                {
                    // The staging cleanup remains fail-closed through the existence check below.
                }
            }
        }

        if (File.Exists(probePath))
        {
            error = $"Unable to remove the filesystem case-sensitivity probe for {path}: {probePath}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string ResolveProjectPath(string workingDirectory, string value)
    {
        var normalized = value.Trim().Trim('"');
        return Path.IsPathRooted(normalized)
            ? Path.GetFullPath(normalized)
            : Path.GetFullPath(Path.Combine(workingDirectory, normalized));
    }

    private static int RunDotnetForPackTool(
        string verb,
        string csproj,
        string workingDirectory,
        string configuration,
        string? targetFramework,
        IReadOnlyDictionary<string, string> globalProperties,
        bool noBuild,
        string projectName,
        ILogger logger,
        out string stdErr,
        out string stdOut,
        out TimeSpan duration)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };
        ProcessStartInfoEncoding.TryApplyUtf8(psi);

        var args = new List<string>
        {
            verb,
            csproj,
            "--configuration",
            configuration,
            "--no-restore"
        };
        if (noBuild)
            args.Add("--no-build");
        if (!string.IsNullOrWhiteSpace(targetFramework))
        {
            args.Add("--framework");
            args.Add(targetFramework!.Trim());
        }
        foreach (var property in globalProperties)
            args.Add($"-p:{property.Key}={EscapeMsBuildPropertyValue(property.Value)}");
        args.Add(PackagingPropertyArgument);

#if NET472
        psi.Arguments = BuildWindowsArgumentString(args);
#else
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
#endif

        var exitCode = RunProcessWithHeartbeat(
            psi,
            logger,
            elapsed => $"{projectName}: dotnet {verb} staging still running ({OperationDisplay.FormatDuration(elapsed)} elapsed).",
            out stdErr,
            out stdOut,
            out duration);
        LogProcessOutput(logger, projectName, $"dotnet {verb} staging", stdOut, stdErr);
        return exitCode;
    }

    private sealed class PackToolPublishPlan
    {
        internal PackToolPublishPlan(
            DotNetRepositoryProjectResult project,
            string workingDirectory,
            string? targetFramework,
            string publishDirectory,
            string? runtimeIdentifier,
            IReadOnlyDictionary<string, string> globalProperties,
            bool isolated)
        {
            Isolated = isolated;
            Project = project;
            WorkingDirectory = workingDirectory;
            TargetFramework = targetFramework;
            PublishDirectory = publishDirectory;
            RuntimeIdentifier = runtimeIdentifier;
            GlobalProperties = globalProperties;
        }

        internal bool Isolated { get; }

        internal DotNetRepositoryProjectResult Project { get; }

        internal string WorkingDirectory { get; }

        internal string? TargetFramework { get; }

        internal string PublishDirectory { get; }

        internal string? RuntimeIdentifier { get; }

        internal IReadOnlyDictionary<string, string> GlobalProperties { get; }
    }
}
