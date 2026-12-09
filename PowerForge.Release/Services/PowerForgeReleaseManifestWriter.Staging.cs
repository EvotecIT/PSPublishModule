namespace PowerForge;

internal static partial class PowerForgeReleaseManifestWriter
{
    internal static IEnumerable<PowerForgeReleaseAssetEntry> StageReleaseAssets(
        IEnumerable<PowerForgeReleaseAssetEntry> assetEntries,
        string stageRoot,
        PowerForgeReleaseStagingOptions? stagingOptions,
        string? manifestPath,
        string? checksumsPath)
    {
        var options = stagingOptions ?? new PowerForgeReleaseStagingOptions();
        PowerForgeReleaseAssetEntry[] entries = assetEntries.ToArray();
        var plannedEntries = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Path))
            .Select(entry =>
            {
                string sourcePath = entry.Path;
                bool sourceIsFile = File.Exists(sourcePath);
                bool sourceIsDirectory = !sourceIsFile && Directory.Exists(sourcePath);
                if (!sourceIsFile && !sourceIsDirectory)
                    return null;

                string categoryDirectory = ResolveStageDirectory(options, entry.Category);
                string relativeStagePath = ResolveDetachedPortableEvidenceStagePath(entry, entries, options) ?? Path.Combine(
                    categoryDirectory,
                    GetStageEntryName(entry, sourceIsDirectory, options));
                string sourceFullPath = Path.GetFullPath(sourcePath);
                string destinationFullPath = Path.GetFullPath(Path.Combine(stageRoot, relativeStagePath));
                entry.RelativeStagePath = relativeStagePath.Replace('\\', '/');
                entry.StagedPath = destinationFullPath;
                return new
                {
                    Asset = entry,
                    SourceFullPath = sourceFullPath,
                    DestinationFullPath = destinationFullPath,
                    SourceIsFile = sourceIsFile
                };
            })
            .Where(entry => entry is not null)
            .ToArray();

        StringComparison sourcePathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        for (int firstIndex = 0; firstIndex < plannedEntries.Length; firstIndex++)
        {
            var first = plannedEntries[firstIndex]!;
            for (int secondIndex = firstIndex + 1; secondIndex < plannedEntries.Length; secondIndex++)
            {
                var second = plannedEntries[secondIndex]!;
                if (string.Equals(first.SourceFullPath, second.SourceFullPath, sourcePathComparison) &&
                    string.Equals(
                        first.DestinationFullPath,
                        second.DestinationFullPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!ReleasePathsOverlap(first.DestinationFullPath, second.DestinationFullPath))
                {
                    continue;
                }

                throw new InvalidOperationException(
                    $"Release staging destination collision between '{first.DestinationFullPath}' and " +
                    $"'{second.DestinationFullPath}'. Distinct sources: '{first.SourceFullPath}', " +
                    $"'{second.SourceFullPath}'.");
            }
        }
        ValidateReleaseOutputDestinations(entries, manifestPath, checksumsPath);

        Directory.CreateDirectory(stageRoot);
        foreach (var plannedEntry in plannedEntries)
        {
            if (plannedEntry is null || string.Equals(
                    plannedEntry.SourceFullPath,
                    plannedEntry.DestinationFullPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(plannedEntry.DestinationFullPath)!);
            if (plannedEntry.SourceIsFile)
            {
                if (plannedEntry.Asset.Source == PowerForgeReleaseService.NativePowerForgeArchiveSource)
                    PowerForgeReleaseService.StageNativePowerForgeArchive(plannedEntry.Asset, plannedEntry.SourceFullPath, plannedEntry.DestinationFullPath);
                else
                    File.Copy(plannedEntry.SourceFullPath, plannedEntry.DestinationFullPath, overwrite: true);
            }
            else
            {
                if (Directory.Exists(plannedEntry.DestinationFullPath))
                    Directory.Delete(plannedEntry.DestinationFullPath, recursive: true);
                PowerForgeReleaseService.CopyDirectory(plannedEntry.SourceFullPath, plannedEntry.DestinationFullPath);
            }
        }

        foreach (var entry in entries)
        {
            var stagedSha256 = !string.IsNullOrWhiteSpace(entry.StagedPath) && File.Exists(entry.StagedPath)
                ? PowerForgeReleaseService.ComputeSha256(entry.StagedPath!)
                : null;
            if (entry.Source == PowerForgeReleaseService.NativePowerForgeArchiveSource)
                PowerForgeReleaseService.VerifyNativePowerForgeStagingDigest(entry, stagedSha256);
            if (stagedSha256 is not null)
                entry.StagedSha256 = stagedSha256;
        }

        return entries;
    }

    internal static void ValidateReleaseOutputDestinations(
        IReadOnlyCollection<PowerForgeReleaseAssetEntry> assetEntries,
        string? manifestPath,
        string? checksumsPath)
    {
        string[] generatedOutputPaths = new[] { manifestPath, checksumsPath }
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path!))
            .ToArray();
        if (generatedOutputPaths.Length > 1 && string.Equals(
                generatedOutputPaths[0],
                generatedOutputPaths[1],
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Release manifest and checksum outputs resolve to the same destination '{generatedOutputPaths[0]}'.");
        }

        foreach (string generatedOutputPath in generatedOutputPaths)
        {
            PowerForgeReleaseAssetEntry? collision = assetEntries.FirstOrDefault(entry =>
                (!string.IsNullOrWhiteSpace(entry.Path) &&
                 ReleasePathsOverlap(Path.GetFullPath(entry.Path), generatedOutputPath)) ||
                (!string.IsNullOrWhiteSpace(entry.StagedPath) &&
                 ReleasePathsOverlap(Path.GetFullPath(entry.StagedPath!), generatedOutputPath)));
            if (collision is null)
            {
                continue;
            }

            throw new InvalidOperationException(
                $"Generated release output destination '{generatedOutputPath}' collides with staged asset " +
                $"source '{Path.GetFullPath(collision.Path)}'.");
        }
    }

    internal static bool ReleasePathsOverlap(string firstPath, string secondPath)
    {
        string first = Path.GetFullPath(firstPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string second = Path.GetFullPath(secondPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string firstPrefix = first + Path.DirectorySeparatorChar;
        string secondPrefix = second + Path.DirectorySeparatorChar;
        return first.StartsWith(secondPrefix, StringComparison.OrdinalIgnoreCase) ||
               second.StartsWith(firstPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveStageDirectory(PowerForgeReleaseStagingOptions options, PowerForgeReleaseAssetCategory category)
    {
        return category switch
        {
            PowerForgeReleaseAssetCategory.Module => NormalizeStageSegment(options.ModulesPath, "modules"),
            PowerForgeReleaseAssetCategory.Package => NormalizeStageSegment(options.PackagesPath, "nuget"),
            PowerForgeReleaseAssetCategory.Portable => NormalizeStageSegment(options.PortablePath, "portable"),
            PowerForgeReleaseAssetCategory.Installer => NormalizeStageSegment(options.InstallerPath, "installer"),
            PowerForgeReleaseAssetCategory.Store => NormalizeStageSegment(options.StorePath, "store"),
            PowerForgeReleaseAssetCategory.Tool => NormalizeStageSegment(options.ToolsPath, "tools"),
            PowerForgeReleaseAssetCategory.Metadata => NormalizeStageSegment(options.MetadataPath, "metadata"),
            _ => NormalizeStageSegment(options.OtherPath, "assets")
        };
    }

    private static string NormalizeStageSegment(string? value, string fallback)
    {
        var trimmed = (value ?? string.Empty).Trim().Trim('\\', '/');
        return string.IsNullOrWhiteSpace(trimmed) ? fallback : trimmed;
    }

    private static string GetStageEntryName(
        PowerForgeReleaseAssetEntry entry,
        bool isDirectory,
        PowerForgeReleaseStagingOptions options)
    {
        var sourcePath = entry.Path;
        var defaultName = !isDirectory
            ? Path.GetFileName(sourcePath)
            : Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var template = ResolveStageNameTemplate(options, entry.Category);
        if (string.IsNullOrWhiteSpace(template))
        {
            if (entry.Category == PowerForgeReleaseAssetCategory.Metadata &&
                string.Equals(entry.Source, "DotNetPublish", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(defaultName, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return "DotNetPublish." + defaultName;
            }
            return defaultName;
        }

        var extension = isDirectory ? string.Empty : Path.GetExtension(sourcePath);
        var fileNameWithoutExtension = isDirectory
            ? defaultName
            : Path.GetFileNameWithoutExtension(sourcePath);
        var name = template!
            .Replace("{FileName}", defaultName)
            .Replace("{FileNameWithoutExtension}", fileNameWithoutExtension)
            .Replace("{Extension}", extension)
            .Replace("{Category}", entry.Category.ToString())
            .Replace("{Source}", entry.Source ?? string.Empty)
            .Replace("{Target}", entry.Target ?? string.Empty)
            .Replace("{PackageId}", entry.PackageId ?? string.Empty)
            .Replace("{Version}", entry.Version ?? string.Empty)
            .Replace("{Runtime}", entry.Runtime ?? string.Empty)
            .Replace("{Framework}", entry.Framework ?? string.Empty)
            .Replace("{Style}", entry.Style ?? string.Empty)
            .Replace("{BundleId}", entry.BundleId ?? string.Empty);
        name = StageEntryNames.Sanitize(name);

        if (!isDirectory && !string.IsNullOrWhiteSpace(extension) && string.IsNullOrWhiteSpace(Path.GetExtension(name)))
            name += extension;

        return string.IsNullOrWhiteSpace(name) ? defaultName : name;
    }

    private static string? ResolveStageNameTemplate(PowerForgeReleaseStagingOptions options, PowerForgeReleaseAssetCategory category)
    {
        return category switch
        {
            PowerForgeReleaseAssetCategory.Module => options.ModulesNameTemplate,
            PowerForgeReleaseAssetCategory.Package => options.PackagesNameTemplate,
            PowerForgeReleaseAssetCategory.Portable => options.PortableNameTemplate,
            PowerForgeReleaseAssetCategory.Installer => options.InstallerNameTemplate,
            PowerForgeReleaseAssetCategory.Store => options.StoreNameTemplate,
            PowerForgeReleaseAssetCategory.Tool => options.ToolsNameTemplate,
            PowerForgeReleaseAssetCategory.Metadata => options.MetadataNameTemplate,
            _ => options.OtherNameTemplate
        };
    }
}
