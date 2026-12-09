using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using System.Text.Json;

namespace PowerForge;

public sealed partial class ModulePipelineRunner
{

    private void SyncGeneratedDocumentationToProjectRoot(ModulePipelinePlan plan, DocumentationBuildResult documentationResult)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (documentationResult is null) throw new ArgumentNullException(nameof(documentationResult));
        if (!documentationResult.Succeeded) return;
        if (plan.Documentation is null) return;
        if (plan.DocumentationBuild is null) return;

        var projectRoot = Path.GetFullPath(plan.ProjectRoot);

        var sourceDocs = documentationResult.DocsPath;
        if (string.IsNullOrWhiteSpace(sourceDocs) || !Directory.Exists(sourceDocs))
        {
            _logger.Warn("Documentation generation succeeded, but DocsPath does not exist; skipping project doc sync.");
            return;
        }

        var targetDocs = ModulePipelinePaths.ResolvePath(projectRoot, plan.Documentation.Path);     
        var targetReadme = ModulePipelinePaths.ResolvePath(projectRoot, plan.Documentation.PathReadme, optional: true);

        var fullTargetDocs = Path.GetFullPath(targetDocs).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullProjectRoot = projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullTargetDocs, fullProjectRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Documentation.Path resolves to the project root. Refusing to sync documentation to avoid overwriting project files. Set Documentation.Path to a folder (e.g. 'Docs').");

        var fullSourceDocs = Path.GetFullPath(sourceDocs).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!ModulePipelinePaths.SamePath(fullSourceDocs, fullTargetDocs))
        {
            PruneStaleGeneratedMarkdown(sourceDocs, fullTargetDocs);
            ModulePipelinePaths.DirectoryCopy(sourceDocs, fullTargetDocs);
        }

        if (!string.IsNullOrWhiteSpace(documentationResult.ReadmePath) &&
            File.Exists(documentationResult.ReadmePath) &&
            !string.IsNullOrWhiteSpace(targetReadme))
        {
            var destDir = Path.GetDirectoryName(Path.GetFullPath(targetReadme));
            if (!string.IsNullOrWhiteSpace(destDir))
                Directory.CreateDirectory(destDir);
            if (!ModulePipelinePaths.SamePath(documentationResult.ReadmePath, targetReadme))
                File.Copy(documentationResult.ReadmePath, targetReadme, overwrite: true);
        }

        if (plan.DocumentationBuild.GenerateExternalHelp &&
            (plan.DocumentationBuild.SyncExternalHelpToProjectRoot ||
             plan.GateMode == ConfigurationGateMode.Documentation) &&
            documentationResult.ExternalHelpFilePaths.Count > 0)
        {
            var existingHelpFiles = documentationResult.ExternalHelpFilePaths
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Select(Path.GetFullPath)
                .ToArray();
            if (existingHelpFiles.Length == 0) return;

            var externalHelpDir = Path.GetDirectoryName(existingHelpFiles[0]);
            var stagingRoot = string.IsNullOrWhiteSpace(externalHelpDir)
                ? string.Empty
                : Directory.GetParent(externalHelpDir)?.FullName ?? string.Empty;
            DocumentationExternalHelpAliasWriter.PruneGeneratedAliases(
                projectRoot,
                plan.ModuleName,
                Path.GetFileName(documentationResult.ExternalHelpFilePath));

            foreach (var sourceHelpFile in existingHelpFiles)
            {
                var relativeHelpPath = string.IsNullOrWhiteSpace(stagingRoot)
                    ? Path.GetFileName(sourceHelpFile)
                    : ModulePipelinePaths.GetRelativePath(stagingRoot, sourceHelpFile);
                var targetHelpFile = Path.Combine(projectRoot, relativeHelpPath);
                var targetHelpDirectory = Path.GetDirectoryName(targetHelpFile);
                if (!string.IsNullOrWhiteSpace(targetHelpDirectory) &&
                    DocumentationExternalHelpAliasWriter.PathTraversesDirectoryReparsePoint(
                        projectRoot,
                        targetHelpDirectory))
                    continue;
                if (!string.IsNullOrWhiteSpace(targetHelpDirectory))
                    Directory.CreateDirectory(targetHelpDirectory);
                if (DocumentationExternalHelpAliasWriter.IsReparsePoint(targetHelpFile))
                    continue;
                if (DocumentationExternalHelpAliasWriter.IsGeneratedAlias(sourceHelpFile) &&
                    !DocumentationExternalHelpAliasWriter.CanWriteGeneratedAlias(targetHelpFile, plan.ModuleName))
                    continue;
                if (!ModulePipelinePaths.SamePath(sourceHelpFile, targetHelpFile))
                    File.Copy(sourceHelpFile, targetHelpFile, overwrite: true);
            }
        }

        _logger.Success($"Updated project documentation at '{targetDocs}'.");
    }

    private static DocumentationConfiguration NormalizeDocumentationForStaging(ModulePipelinePlan plan, string stagingPath)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (plan.Documentation is null) throw new ArgumentException("Plan does not contain documentation configuration.", nameof(plan));
        if (string.IsNullOrWhiteSpace(stagingPath)) throw new ArgumentException("StagingPath is required.", nameof(stagingPath));

        return new DocumentationConfiguration
        {
            Path = NormalizeProjectPathForStaging(plan.ProjectRoot, plan.Documentation.Path, rejectProjectRoot: true),
            PathReadme = NormalizeProjectPathForStaging(plan.ProjectRoot, plan.Documentation.PathReadme, rejectProjectRoot: false)
        };
    }

    private static string NormalizeProjectPathForStaging(string projectRoot, string configuredPath, bool rejectProjectRoot)
    {
        var value = (configuredPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            if (rejectProjectRoot)
                throw new InvalidOperationException("Documentation.Path resolves to the project root. Refusing to build documentation to avoid overwriting project files. Set Documentation.Path to a folder (e.g. 'Docs').");

            return value;
        }

        try
        {
            var fullProjectRoot = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(fullProjectRoot, value))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (rejectProjectRoot && ModulePipelinePaths.SamePath(fullProjectRoot, fullPath))
                throw new InvalidOperationException("Documentation.Path resolves to the project root. Refusing to build documentation to avoid overwriting project files. Set Documentation.Path to a folder (e.g. 'Docs').");

            if (!Path.IsPathRooted(value) || !ModulePipelinePaths.IsSameOrChildPath(fullProjectRoot, fullPath))
                return value;

            return ModulePipelinePaths.GetRelativePathFromDirectory(fullProjectRoot, fullPath);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            return value;
        }
    }

    private void PruneStaleGeneratedMarkdown(string sourceDocs, string targetDocs)
    {
        var source = Path.GetFullPath(sourceDocs).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var target = Path.GetFullPath(targetDocs).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!Directory.Exists(target))
            return;

        var sourceFiles = new HashSet<string>(
            Directory.EnumerateFiles(source, "*.md", SearchOption.AllDirectories)
                .Select(file => ModulePipelinePaths.GetRelativePath(source, file)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(target, "*.md", SearchOption.AllDirectories))
        {
            var relativePath = ModulePipelinePaths.GetRelativePath(target, file);
            if (sourceFiles.Contains(relativePath))
                continue;
            if (!IsGeneratedDocumentationMarkdown(file))
                continue;

            try
            {
                File.Delete(file);
            }
            catch (Exception ex)
            {
                _logger.Warn($"Failed to remove stale generated documentation file '{file}'. Error: {ex.Message}");
            }
        }

        ModulePipelinePaths.RemoveEmptyDirectories(target);
    }

    private static bool IsGeneratedDocumentationMarkdown(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            var text = ReadMarkdownHeader(path);
            return text.Contains("external help file:", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("generated: true", StringComparison.OrdinalIgnoreCase) ||
                   (text.Contains("Module Name:", StringComparison.OrdinalIgnoreCase) &&
                    text.Contains("schema:", StringComparison.OrdinalIgnoreCase)) ||
                   (text.Contains("topic:", StringComparison.OrdinalIgnoreCase) &&
                    text.Contains("schema: 1.0.0", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static string ReadMarkdownHeader(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[2048];
        var read = reader.Read(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }
}
