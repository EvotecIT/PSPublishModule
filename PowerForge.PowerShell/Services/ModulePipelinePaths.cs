using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Path, text and script helpers shared by the module pipeline.
/// </summary>
internal static class ModulePipelinePaths
{
    internal static PowerShellRunResult RunScript(IPowerShellRunner runner, string scriptText, IReadOnlyList<string> args, TimeSpan timeout, bool preferPwsh = true)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PowerForge", "modulepipeline");
        Directory.CreateDirectory(tempDir);
        var scriptPath = Path.Combine(tempDir, $"modulepipeline_{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, scriptText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        try
        {
            return runner.Run(new PowerShellRunRequest(scriptPath, args, timeout, preferPwsh));
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* ignore */ }
        }
    }

    internal static IEnumerable<string> SplitLines(string? text)
        => (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

    internal static string BuildArtefactsReportPath(string projectRoot, string? reportFileName, string fallbackFileName)
    {
        var name = string.IsNullOrWhiteSpace(reportFileName) ? fallbackFileName : reportFileName!.Trim();
        var artefacts = Path.Combine(projectRoot, "Artefacts");
        Directory.CreateDirectory(artefacts);
        return Path.GetFullPath(Path.Combine(artefacts, name));
    }

    internal static string? AddFileNameSuffix(string? fileName, string suffix)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        var trimmedSuffix = (suffix ?? string.Empty).Trim().Trim('.');
        var trimmed = fileName!.Trim();
        if (string.IsNullOrWhiteSpace(trimmedSuffix)) return trimmed;

        var ext = Path.GetExtension(trimmed);
        if (string.IsNullOrWhiteSpace(ext)) return trimmed + "." + trimmedSuffix;

        var baseName = trimmed.Substring(0, trimmed.Length - ext.Length);
        return baseName + "." + trimmedSuffix + ext;
    }

    internal static string[] MergeExcludeDirectories(IEnumerable<string>? primary, IEnumerable<string>? extra)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in (primary ?? Array.Empty<string>()))
            if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim());
        foreach (var s in (extra ?? Array.Empty<string>()))
            if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim());
        return set.ToArray();
    }

    internal static void ValidateDeliveryPathConflicts(
        string projectRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IEnumerable<string>? excludedDirectories,
        DeliveryOptionsConfiguration? delivery,
        IReadOnlyList<ConfigurationArtefactSegment>? artefacts)
    {
        if (delivery is null || !delivery.Enable)
            return;

        var internalsPath = ArtefactLayoutPathResolver.NormalizeDeliveryInternalsPath(delivery.InternalsPath);

        var deliveryRoot = ResolveProjectRelativePath(projectRoot, internalsPath);
        var conflicts = new List<string>();
        AddDeliveryExcludedDirectoryConflict(conflicts, projectRoot, deliveryRoot, internalsPath, excludedDirectories);
        AddDeliveryArtefactOverlapConflicts(conflicts, projectRoot, moduleName, moduleVersion, preRelease, deliveryRoot, internalsPath, artefacts);

        if (conflicts.Count == 0)
            return;

        throw new InvalidOperationException(
            "Delivery configuration is unsafe:" + Environment.NewLine +
            string.Join(Environment.NewLine, conflicts.Select(static message => "- " + message)));
    }

    internal static void ValidateSignedScriptArtefactLayouts(
        bool signModule,
        string projectRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<ConfigurationArtefactSegment>? artefacts)
    {
        if (!signModule || artefacts is null)
            return;

        foreach (ConfigurationArtefactSegment artefact in artefacts.Where(static item => item is not null))
        {
            if (artefact.ArtefactType != ArtefactType.Script)
                continue;

            ArtefactConfiguration cfg = artefact.Configuration ?? new ArtefactConfiguration();
            string outputRoot = ArtefactLayoutPathResolver.ResolveOutputRoot(
                cfg.Path,
                projectRoot,
                moduleName,
                moduleVersion,
                preRelease,
                artefact.ArtefactType);
            ArtefactLayoutPathResolver.ValidateFinalizedScriptLayout(
                cfg,
                outputRoot,
                moduleName,
                moduleVersion,
                preRelease);
        }
    }

    private static void AddDeliveryExcludedDirectoryConflict(
        List<string> conflicts,
        string projectRoot,
        string deliveryRoot,
        string configuredInternalsPath,
        IEnumerable<string>? excludedDirectories)
    {
        var excluded = new HashSet<string>(
            (excludedDirectories ?? Array.Empty<string>())
                .Where(static item => !string.IsNullOrWhiteSpace(item))
                .Select(static item => item.Trim()),
            StringComparer.OrdinalIgnoreCase);

        if (excluded.Count == 0)
            return;

        if (!IsSameOrChildPath(projectRoot, deliveryRoot))
            return;

        // ModuleBuildPipeline excludes directories by folder name anywhere in the tree, not only at the root.
        var relativePath = ProjectTextInspection.ComputeRelativePath(projectRoot, deliveryRoot);

        var conflictingSegments = GetPathSegments(relativePath)
            .Where(excluded.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (conflictingSegments.Length == 0)
            return;

        conflicts.Add(
            $"Delivery.InternalsPath '{configuredInternalsPath}' resolves to '{deliveryRoot}' and uses excluded directory name(s): {string.Join(", ", conflictingSegments)}. " +
            "Build staging skips those directory names via Build.ExcludeDirectories, so delivery content may not be copied into the built module. " +
            "Rename the folder or remove it from ExcludeDirectories if you intend to package it.");
    }

    private static void AddDeliveryArtefactOverlapConflicts(
        List<string> conflicts,
        string projectRoot,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        string deliveryRoot,
        string configuredInternalsPath,
        IReadOnlyList<ConfigurationArtefactSegment>? artefacts)
    {
        if (artefacts is null || artefacts.Count == 0)
            return;

        var warnedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var artefact in artefacts.Where(static item => item is not null))
        {
            var cfg = artefact.Configuration ?? new ArtefactConfiguration();
            var outputRoot = ArtefactLayoutPathResolver.ResolveOutputRoot(
                cfg.Path,
                projectRoot,
                moduleName,
                moduleVersion,
                preRelease,
                artefact.ArtefactType);

            AddPathOverlapConflict(
                conflicts,
                warnedScopes,
                deliveryRoot,
                configuredInternalsPath,
                outputRoot,
                $"artefact output root for '{artefact.ArtefactType}'");

            if (artefact.ArtefactType is not (ArtefactType.Unpacked or ArtefactType.Script))
                continue;

            var requiredModulesRoot = ArtefactLayoutPathResolver.ResolveRequiredModulesRootForUnpacked(
                cfg,
                outputRoot,
                moduleName,
                moduleVersion,
                preRelease);

            if (cfg.RequiredModules.Enabled == true)
            {
                AddPathOverlapConflict(
                    conflicts,
                    warnedScopes,
                    deliveryRoot,
                    configuredInternalsPath,
                    requiredModulesRoot,
                    $"required modules root for '{artefact.ArtefactType}'");
            }

            var modulesRoot = ArtefactLayoutPathResolver.ResolveModulesRootForUnpacked(
                cfg,
                outputRoot,
                requiredModulesRoot,
                moduleName,
                moduleVersion,
                preRelease);

            AddPathOverlapConflict(
                conflicts,
                warnedScopes,
                deliveryRoot,
                configuredInternalsPath,
                modulesRoot,
                $"module copy root for '{artefact.ArtefactType}'");
        }
    }

    private static void AddPathOverlapConflict(
        List<string> conflicts,
        HashSet<string> warnedScopes,
        string deliveryRoot,
        string configuredInternalsPath,
        string candidatePath,
        string candidateLabel)
    {
        if (!DoPathsOverlap(deliveryRoot, candidatePath))
            return;

        var key = candidateLabel + "|" + Path.GetFullPath(candidatePath);
        if (!warnedScopes.Add(key))
            return;

        conflicts.Add(
            $"Delivery.InternalsPath '{configuredInternalsPath}' resolves to '{deliveryRoot}' and overlaps {candidateLabel} '{Path.GetFullPath(candidatePath)}'. " +
            "Keep delivery source content and artefact outputs in separate trees to avoid packaging previous artefact outputs or clearing part of the same source tree during artefact creation.");
    }

    private static string ResolveProjectRelativePath(string projectRoot, string configuredPath)
    {
        var normalized = NormalizeConfiguredPathValue(configuredPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return Path.GetFullPath(projectRoot);

        return Path.IsPathRooted(normalized)
            ? Path.GetFullPath(normalized)
            : Path.GetFullPath(Path.Combine(projectRoot, normalized));
    }

    private static string NormalizeConfiguredPathValue(string? value)
        => (value ?? string.Empty).Trim().Trim('"');

    private static string[] GetPathSegments(string path)
    {
        var normalized = (path ?? string.Empty)
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Trim();

        // Paths are normalized through Path.GetFullPath before we compute a relative path,
        // so dot-dot segments are already resolved away when this helper runs.
        return normalized
            .Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries)
            .Where(static segment => !string.Equals(segment, ".", StringComparison.Ordinal))
            .ToArray();
    }

    internal static bool DoPathsOverlap(string pathA, string pathB)
    {
        var comparison = GetPathComparison(pathA, pathB);
        return PathContainment.IsWithin(pathA, pathB, comparison: comparison) ||
               PathContainment.IsWithin(pathB, pathA, comparison: comparison);
    }

    internal static bool IsSameOrChildPath(string rootPath, string candidatePath)
        => PathContainment.IsWithin(rootPath, candidatePath, comparison: GetPathComparison(rootPath, candidatePath));

    internal static StringComparison GetPathComparison(string pathA, string pathB)
        => PathComparison.ForPath(pathA) == StringComparison.OrdinalIgnoreCase ||
           PathComparison.ForPath(pathB) == StringComparison.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    internal static string GetRelativePathFromDirectory(string root, string path)
    {
        if (SamePath(root, path))
            return ".";

        var rootUri = new Uri(EnsureTrailingSeparator(root));
        var pathUri = new Uri(path);
        var relative = Uri.UnescapeDataString(rootUri.MakeRelativeUri(pathUri).ToString())
            .Replace('/', Path.DirectorySeparatorChar);

        return string.IsNullOrWhiteSpace(relative) ? "." : relative;
    }

    private static string EnsureTrailingSeparator(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        return path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
               path.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    internal static void RemoveEmptyDirectories(string root)
    {
        if (!Directory.Exists(root))
            return;

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static path => path.Length))
        {
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                continue;

            Directory.Delete(directory);
        }
    }

    internal static bool SamePath(string left, string right)
        => string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    internal static string GetRelativePath(string root, string file)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullFile = Path.GetFullPath(file);
        var prefix = fullRoot + Path.DirectorySeparatorChar;

        return fullFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? fullFile.Substring(prefix.Length)
            : Path.GetFileName(fullFile) ?? fullFile;
    }

    internal static string ResolvePath(string baseDir, string path, bool optional = false)
    {
        var p = (path ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(p)) return optional ? string.Empty : Path.GetFullPath(baseDir);
        if (Path.IsPathRooted(p)) return Path.GetFullPath(p);
        return Path.GetFullPath(Path.Combine(baseDir, p));
    }

    internal static void DirectoryCopy(string sourceDir, string destDir)
    {
        var source = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dest = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Source directory not found: {source}");

        Directory.CreateDirectory(dest);

        var sourcePrefix = source + Path.DirectorySeparatorChar;
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(dir);
            var rel = full.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(sourcePrefix.Length)
                : Path.GetFileName(full) ?? full;
            Directory.CreateDirectory(Path.Combine(dest, rel));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            var rel = full.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(sourcePrefix.Length)
                : Path.GetFileName(full) ?? full;

            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(full, target, overwrite: true);
        }
    }
}
