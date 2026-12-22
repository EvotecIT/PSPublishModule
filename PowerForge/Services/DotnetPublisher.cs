using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Runs 'dotnet publish' for given frameworks and returns publish directories.
/// </summary>
public sealed partial class DotnetPublisher
{
    // Microsoft.Common targets append this list to RemoveProperties for every project-reference traversal.
    private const string ProjectReferenceVersionProperties = "%3BVersion%3BAssemblyVersion%3BFileVersion";
    private readonly ILogger _logger;
    private readonly Dictionary<string, string> _projectAssetsFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _customAfterMicrosoftCommonTargets = new(StringComparer.OrdinalIgnoreCase);

    internal string? GetProjectAssetsFile(string framework)
        => _projectAssetsFiles.TryGetValue(framework, out string? path) ? path : null;

    /// <summary>
    /// Creates a new publisher that will log build output to the provided <paramref name="logger"/>.
    /// </summary>
    public DotnetPublisher(ILogger logger) => _logger = logger;

    /// <summary>
    /// Runs <c>dotnet publish</c> for each target framework and returns a map of TFM to publish directory.
    /// </summary>
    /// <param name="projectPath">Path to the SDK-style project file to publish.</param>
    /// <param name="configuration">Build configuration (e.g., Release).</param>
    /// <param name="frameworks">Target frameworks to publish (e.g., net472, net8.0, net10.0).</param>
    /// <param name="version">Version to stamp into the published assemblies.</param>
    /// <returns>Dictionary mapping TFM to the publish output directory.</returns>
    public IReadOnlyDictionary<string, string> Publish(string projectPath, string configuration, IEnumerable<string> frameworks, string version)
        => Publish(projectPath, configuration, frameworks, version, artifactsRoot: null);

    /// <summary>
    /// Runs <c>dotnet publish</c> for each target framework and returns a map of TFM to publish directory.
    /// When <paramref name="artifactsRoot"/> is provided, build outputs (bin/obj) are redirected there to avoid file locking issues.
    /// </summary>
    /// <param name="projectPath">Path to the SDK-style project file to publish.</param>
    /// <param name="configuration">Build configuration (e.g., Release).</param>
    /// <param name="frameworks">Target frameworks to publish (e.g., net472, net8.0, net10.0).</param>
    /// <param name="version">Version to stamp into the published assemblies.</param>
    /// <param name="artifactsRoot">Optional root folder for build artifacts (bin/obj/publish).</param>
    /// <returns>Dictionary mapping TFM to the publish output directory.</returns>
    public IReadOnlyDictionary<string, string> Publish(
        string projectPath,
        string configuration,
        IEnumerable<string> frameworks,
        string version,
        string? artifactsRoot)
        => Publish(projectPath, configuration, frameworks, version, artifactsRoot, restoreSources: null);

    /// <summary>
    /// Runs <c>dotnet publish</c> for each target framework and returns a map of TFM to publish directory.
    /// When <paramref name="artifactsRoot"/> is provided, build outputs (bin/obj/publish) are redirected there to avoid file locking issues.
    /// </summary>
    /// <param name="projectPath">Path to the SDK-style project file to publish.</param>
    /// <param name="configuration">Build configuration (e.g., Release).</param>
    /// <param name="frameworks">Target frameworks to publish (e.g., net472, net8.0, net10.0).</param>
    /// <param name="version">Version to stamp into the published assemblies.</param>
    /// <param name="artifactsRoot">Optional root folder for build artifacts (bin/obj/publish).</param>
    /// <param name="restoreSources">Additional NuGet restore sources appended to normal project restore sources.</param>
    /// <returns>Dictionary mapping TFM to the publish output directory.</returns>
    public IReadOnlyDictionary<string, string> Publish(
        string projectPath,
        string configuration,
        IEnumerable<string> frameworks,
        string version,
        string? artifactsRoot,
        IEnumerable<string>? restoreSources)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new FileNotFoundException($"Project file not found: {projectPath}");

        projectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(projectPath))
            throw new FileNotFoundException($"Project file not found: {projectPath}");

        _projectAssetsFiles.Clear();
        _customAfterMicrosoftCommonTargets.Clear();

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var projDir = Path.GetDirectoryName(projectPath)!;

        var useIsolatedArtifacts = !string.IsNullOrWhiteSpace(artifactsRoot);
        string? artifacts = null;
        if (useIsolatedArtifacts)
        {
            artifacts = Path.GetFullPath(artifactsRoot!.Trim().Trim('"'));
            Directory.CreateDirectory(artifacts);
            Directory.CreateDirectory(Path.Combine(artifacts, "publish"));
        }

        var requestedFrameworks = (frameworks ?? Array.Empty<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        if (!isWindows)
        {
            var skipped = requestedFrameworks.Where(IsNetFrameworkTfm).ToArray();
            if (skipped.Length > 0)
            {
                foreach (var tfm in skipped)
                    _logger.Warn($"Skipping '{tfm}' publish on non-Windows (classic .NET Framework targets require Windows).");

                requestedFrameworks.RemoveAll(IsNetFrameworkTfm);
            }
        }

        if (requestedFrameworks.Count == 0)
            throw new InvalidOperationException("No supported frameworks were provided for dotnet publish.");

        var maxCpuCountArgument = isWindows ? "/m:1" : "-m:1";
        var maps = useIsolatedArtifacts
            ? ReadFrameworkMaps(projectPath, requestedFrameworks, configuration, artifacts!)
            : null;
        foreach (var tfm in requestedFrameworks)
        {
            var publishDir = useIsolatedArtifacts
                ? Path.Combine(artifacts!, "publish", tfm)
                : Path.Combine(projDir, "bin", configuration, tfm, "publish");
            var existingPathMap = maps?[tfm];
            var args = BuildPublishArguments(
                projectPath,
                version,
                configuration,
                tfm,
                useIsolatedArtifacts,
                artifacts,
                maxCpuCountArgument,
                publishDir,
                restoreSources,
                existingPathMap);
            RunDotnet(projDir, args, tfm, "publish");

            if (!Directory.Exists(publishDir))
                throw new DirectoryNotFoundException($"Publish directory not found: {publishDir}");

            result[tfm] = publishDir;
        }

        return result;
    }

    internal static IReadOnlyList<string> BuildPublishArguments(
        string projectPath,
        string version,
        string configuration,
        string tfm,
        bool useIsolatedArtifacts,
        string? artifacts,
        string maxCpuCountArgument,
        string publishDir,
        IEnumerable<string>? restoreSources,
        string? existingPathMap)
    {
        var args = new List<string>
        {
            "publish",
            projectPath,
            "--configuration", configuration,
            "-nologo",
            "--verbosity", "minimal",
            $"-p:Version={version}",
            $"-p:AssemblyVersion={version}",
            $"-p:FileVersion={version}",
            $"-p:_GlobalPropertiesToRemoveFromProjectReferences={ProjectReferenceVersionProperties}",
            "--framework", tfm
        };

        AppendSharedBuildArguments(
            args,
            useIsolatedArtifacts,
            artifacts,
            maxCpuCountArgument,
            restoreSources,
            existingPathMap);
        if (useIsolatedArtifacts)
        {
            args.Add("--output");
            args.Add(publishDir);
        }

        return args;
    }

    private static void AppendSharedBuildArguments(
        List<string> args,
        bool useIsolatedArtifacts,
        string? artifacts,
        string maxCpuCountArgument,
        IEnumerable<string>? restoreSources,
        string? existingPathMap)
    {
        var normalizedSources = NormalizeRestoreSources(restoreSources);
        if (normalizedSources.Length > 0)
            args.Add($"-p:RestoreAdditionalProjectSources={MsBuildCommandLine.BuildListPropertyValue(normalizedSources)}");

        if (useIsolatedArtifacts)
        {
            args.Add("-p:UseArtifactsOutput=true");
            args.Add($"-p:ArtifactsPath={artifacts}");
            args.Add("-p:ContinuousIntegrationBuild=true");
            var artifactPathMap = $"{artifacts}=/_/PowerForge/artifacts";
            var pathMap = string.IsNullOrWhiteSpace(existingPathMap)
                ? artifactPathMap
                : $"{existingPathMap!.Trim().TrimEnd(',')},{artifactPathMap}";
            args.Add($"-p:PathMap={pathMap.Replace(",", "%2C")}");
            // Centralized artifacts output can make parallel project-reference builds race on generated files.
            // Serializing MSBuild trades speed for deterministic module binary publishes.
            args.Add(maxCpuCountArgument);
        }
    }

    internal Dictionary<string, string> ReadFrameworkMaps(string projectPath, IEnumerable<string> frameworks,
        Func<string, string?, ProjectBuildContext> read, string? configuration = null, string? artifacts = null)
    {
        // One configuration and isolated artifacts root. Finish the snapshot before restore can change imports.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var cache = new Dictionary<string, ProjectBuildContext>(Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int hits = 0;
        ProjectBuildContext Evaluate(string path, string? framework)
        {
            var key = path + "\0" + framework;
            if (cache.TryGetValue(key, out var context))
            {
                hits++;
                return context;
            }
            return cache[key] = read(path, framework);
        }
        var result = frameworks.ToDictionary(tfm => tfm, tfm => ReadProjectGraphPathMap(projectPath, tfm, Evaluate, configuration, artifacts),
            StringComparer.OrdinalIgnoreCase);
        _logger.Info($"MSBuild project graph: {cache.Count} evaluations, {hits} reused in {watch.Elapsed.TotalSeconds:F1}s.");
        return result;
    }

    private string ReadProjectGraphPathMap(string projectPath, string configuration, string tfm, string artifacts)
        => ReadFrameworkMaps(projectPath, new[] { tfm }, configuration, artifacts)[tfm];

    internal Dictionary<string, string> ReadFrameworkMaps(string projectPath, IEnumerable<string> frameworks,
        string configuration, string artifacts)
    {
        using var session = new EvaluationSession(this, projectPath, configuration, artifacts);
        return ReadFrameworkMaps(projectPath, frameworks, session.Read, configuration, artifacts);
    }

    private string ReadProjectGraphPathMap(string projectPath, string tfm, Func<string, string?, ProjectBuildContext> read, string? configuration, string? artifacts)
    {
        var projectQueue = new Queue<ProjectEvaluationRequest>();
        var visitedEvaluations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pathMaps = new List<string>();
        var generated = new List<string>();
        var seenPathMaps = new HashSet<string>(StringComparer.Ordinal);
        projectQueue.Enqueue(new ProjectEvaluationRequest(Path.GetFullPath(projectPath), tfm));

        while (projectQueue.Count > 0)
        {
            var request = projectQueue.Dequeue();
            var evaluationKey = $"{request.ProjectPath}|{request.TargetFramework ?? string.Empty}";
            if (!visitedEvaluations.Add(evaluationKey))
                continue;

            var evaluation = read(request.ProjectPath, request.TargetFramework);
            if (string.Equals(request.ProjectPath, Path.GetFullPath(projectPath), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(request.TargetFramework, tfm, StringComparison.OrdinalIgnoreCase))
            {
                _projectAssetsFiles[tfm] = evaluation.ProjectAssetsFile;
                _customAfterMicrosoftCommonTargets[tfm] = evaluation.CustomAfterMicrosoftCommonTargets;
            }
            // A single-target reference declares its framework during the first evaluation.
            var evaluatedFramework = request.TargetFramework ??
                (evaluation.TargetFrameworks.Count == 0 ? evaluation.TargetFramework : null);
            if (configuration != null && artifacts != null && string.Equals(evaluatedFramework, tfm, StringComparison.OrdinalIgnoreCase) &&
                GeneratedSourceMap(request.ProjectPath, tfm, configuration, artifacts, evaluation) is { } mapping)
                generated.Add(mapping);
            var pathMap = evaluation.PathMap.Trim().TrimEnd(',');
            if (!string.IsNullOrWhiteSpace(pathMap) && seenPathMaps.Add(pathMap))
                pathMaps.Add(pathMap);

            if (request.TargetFramework == null)
            {
                foreach (var targetFramework in evaluation.TargetFrameworks)
                {
                    projectQueue.Enqueue(new ProjectEvaluationRequest(
                        request.ProjectPath,
                        targetFramework));
                }
            }

            foreach (var projectReference in evaluation.ProjectReferences)
            {
                // Referenced projects choose their own target framework. Evaluate their
                // project-declared framework(s) instead of forcing the entry project's TFM.
                projectQueue.Enqueue(new ProjectEvaluationRequest(projectReference, null));
            }
        }

        // Never take precedence over a custom mapping from a different reference.
        if (pathMaps.Count == 1 && generated.Count > 0) pathMaps.InsertRange(0, generated);
        return string.Join(",", pathMaps);
    }

    private ProjectBuildContext ReadProjectBuildContext(
        string projectPath,
        string configuration,
        string? tfm,
        string artifacts)
    {
        var args = new List<string>
        {
            "msbuild",
            projectPath,
            "-nologo",
            "-verbosity:quiet",
            "-getProperty:PathMap",
            "-getProperty:TargetFrameworks",
            "-getProperty:TargetFramework",
            "-getProperty:ProjectAssetsFile",
            "-getProperty:IntermediateOutputPath",
            "-getProperty:AppendTargetFrameworkToOutputPath",
            "-getProperty:CustomAfterMicrosoftCommonTargets",
            "-getItem:ProjectReference",
            $"-p:Configuration={configuration}",
            "-p:UseArtifactsOutput=true",
            $"-p:ArtifactsPath={artifacts}",
            "-p:ContinuousIntegrationBuild=true"
        };
        if (!string.IsNullOrWhiteSpace(tfm))
            args.Add($"-p:TargetFramework={tfm}");

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ProcessStartInfoEncoding.TryApplyUtf8(psi);
        DotNetProcessLifetime.DisableBuildServerReuse(psi);

#if NET472
        psi.Arguments = BuildWindowsArgumentString(args);
#else
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
#endif

        var (exitCode, stdout, stderr) = RunCaptured(
            psi,
            $"dotnet msbuild evaluation of {Path.GetFileName(projectPath)} ({tfm ?? "project-declared frameworks"})");
        if (exitCode == 0)
        {
            return ParseProjectBuildContext(projectPath, stdout);
        }

        _logger.Error(
            $"dotnet msbuild could not evaluate PathMap/project references for {projectPath} " +
            $"({tfm ?? "project-declared frameworks"}): " +
            $"{stderr}\n{stdout}");
        throw new InvalidOperationException(
            $"dotnet msbuild could not evaluate PathMap/project references for {projectPath} " +
            $"({tfm ?? "project-declared frameworks"}, exit {exitCode})");
    }

    private static ProjectBuildContext ParseProjectBuildContext(string projectPath, string stdout)
    {
        var jsonStart = stdout.IndexOf('{');
        var jsonEnd = stdout.LastIndexOf('}');
        if (jsonStart < 0 || jsonEnd < jsonStart)
        {
            throw new InvalidOperationException(
                $"dotnet msbuild returned an invalid PathMap/project-reference evaluation for {projectPath}.");
        }

        using var document = JsonDocument.Parse(
            stdout.Substring(jsonStart, jsonEnd - jsonStart + 1));
        var root = document.RootElement;
        var pathMap = root
            .GetProperty("Properties")
            .GetProperty("PathMap")
            .GetString() ?? string.Empty;
        var targetFrameworks = root
            .GetProperty("Properties")
            .GetProperty("TargetFrameworks")
            .GetString() ?? string.Empty;
        var projectReferences = new List<string>();
        if (root.GetProperty("Items").TryGetProperty("ProjectReference", out var references))
        {
            foreach (var reference in references.EnumerateArray())
            {
                if (reference.TryGetProperty("FullPath", out var fullPath) &&
                    !string.IsNullOrWhiteSpace(fullPath.GetString()))
                {
                    projectReferences.Add(Path.GetFullPath(fullPath.GetString()!));
                }
            }
        }

        var declaredTargetFrameworks = string.IsNullOrWhiteSpace(targetFrameworks)
            ? Array.Empty<string>()
            : targetFrameworks
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(static framework => framework.Trim())
                .Where(static framework => framework.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        string assetsFile = root.GetProperty("Properties").TryGetProperty("ProjectAssetsFile", out JsonElement assets)
            ? assets.GetString() ?? string.Empty
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(assetsFile) && !Path.IsPathRooted(assetsFile))
            assetsFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectPath)!, assetsFile));
        var customAfterTargets = root.GetProperty("Properties").TryGetProperty("CustomAfterMicrosoftCommonTargets", out JsonElement customAfter)
            ? customAfter.GetString() ?? string.Empty
            : string.Empty;
        var intermediate = root.GetProperty("Properties").TryGetProperty("IntermediateOutputPath", out JsonElement output)
            ? output.GetString() ?? string.Empty
            : string.Empty;
        var appendFramework = !root.GetProperty("Properties").TryGetProperty("AppendTargetFrameworkToOutputPath", out var append) ||
            !string.Equals(append.GetString(), "false", StringComparison.OrdinalIgnoreCase);
        var target = root.GetProperty("Properties").TryGetProperty("TargetFramework", out var framework)
            ? framework.GetString() : null;
        return new ProjectBuildContext(pathMap, projectReferences, declaredTargetFrameworks, assetsFile, customAfterTargets, intermediate, appendFramework, target);
    }

    private sealed class ProjectEvaluationRequest
    {
        internal ProjectEvaluationRequest(string projectPath, string? targetFramework)
        {
            ProjectPath = projectPath;
            TargetFramework = targetFramework;
        }

        internal string ProjectPath { get; }

        internal string? TargetFramework { get; }
    }

    internal sealed class ProjectBuildContext
    {
        internal ProjectBuildContext(
            string pathMap,
            IReadOnlyList<string> projectReferences,
            IReadOnlyList<string> targetFrameworks,
            string projectAssetsFile,
            string customAfterMicrosoftCommonTargets,
            string intermediateOutputPath = "",
            bool appendFramework = true,
            string? targetFramework = null)
        {
            TargetFramework = targetFramework;
            AppendFramework = appendFramework;
            IntermediateOutputPath = intermediateOutputPath;
            PathMap = pathMap;
            ProjectReferences = projectReferences;
            TargetFrameworks = targetFrameworks;
            ProjectAssetsFile = projectAssetsFile;
            CustomAfterMicrosoftCommonTargets = customAfterMicrosoftCommonTargets;
        }

        internal string PathMap { get; }
        internal string IntermediateOutputPath { get; }
        internal bool AppendFramework { get; }
        internal string? TargetFramework { get; }

        internal IReadOnlyList<string> ProjectReferences { get; }

        internal IReadOnlyList<string> TargetFrameworks { get; }
        internal string ProjectAssetsFile { get; }
        internal string CustomAfterMicrosoftCommonTargets { get; }
    }

    private void RunDotnet(string workingDirectory, IReadOnlyList<string> args, string tfm, string phase)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ProcessStartInfoEncoding.TryApplyUtf8(psi);
        DotNetProcessLifetime.DisableBuildServerReuse(psi);
        using var publish = new PublishArguments(args);

#if NET472
        psi.Arguments = BuildWindowsArgumentString(publish.Values);
#else
        foreach (var arg in publish.Values)
            psi.ArgumentList.Add(arg);
#endif

        var (exitCode, stdout, stderr) = RunCaptured(psi, $"dotnet {phase} ({tfm})");
        if (exitCode == 0)
            return;

        _logger.Error($"dotnet {phase} failed for {tfm}: {stderr}\n{stdout}");
        throw new InvalidOperationException($"dotnet {phase} failed for {tfm} (exit {exitCode})");
    }

    /// <summary>
    /// Runs the process while draining stdout and stderr concurrently, so a full stderr pipe cannot block the
    /// child, and reports a heartbeat so long publishes and evaluations never look hung.
    /// </summary>
    private (int ExitCode, string StdOut, string StdErr) RunCaptured(ProcessStartInfo psi, string label)
    {
        using var heartbeat = OperationHeartbeat.Start(_logger, label);
        using var process = Process.Start(psi)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static string[] NormalizeRestoreSources(IEnumerable<string>? restoreSources)
        => (restoreSources ?? Array.Empty<string>())
            .Where(static source => !string.IsNullOrWhiteSpace(source))
            .Select(static source => source.Trim().Trim('"'))
            .Where(static source => !string.IsNullOrWhiteSpace(source))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool IsNetFrameworkTfm(string tfm)
    {
        if (string.IsNullOrWhiteSpace(tfm)) return false;
        var value = tfm.Trim();
        if (!value.StartsWith("net", StringComparison.OrdinalIgnoreCase)) return false;

        // net472/net48/etc are classic .NET Framework TFMs and do not include a dot.
        var suffix = value.Substring(3);
        if (suffix.Length == 0 || suffix.Contains('.')) return false;
        if (!suffix.All(char.IsDigit)) return false;
        if (!int.TryParse(suffix, out var n)) return false;
        return n > 0 && n < 500;
    }

#if NET472
    private static string BuildWindowsArgumentString(IEnumerable<string> arguments)
        => string.Join(" ", arguments.Select(EscapeWindowsArgument));

    // Based on .NET's internal ProcessStartInfo quoting behavior for Windows CreateProcess.
    private static string EscapeWindowsArgument(string arg)
    {
        if (arg is null) return "\"\"";
        if (arg.Length == 0) return "\"\"";

        bool needsQuotes = arg.Any(ch => char.IsWhiteSpace(ch) || ch == '"');
        if (!needsQuotes) return arg;

        var sb = new System.Text.StringBuilder();
        sb.Append('"');

        int backslashCount = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashCount++;
                continue;
            }

            if (ch == '"')
            {
                sb.Append('\\', backslashCount * 2 + 1);
                sb.Append('"');
                backslashCount = 0;
                continue;
            }

            if (backslashCount > 0)
            {
                sb.Append('\\', backslashCount);
                backslashCount = 0;
            }

            sb.Append(ch);
        }

        if (backslashCount > 0)
            sb.Append('\\', backslashCount * 2);

        sb.Append('"');
        return sb.ToString();
    }
#endif

}
