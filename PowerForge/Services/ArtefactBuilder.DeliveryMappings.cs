using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    // Mappings operate on the finalized package inventory, never on arbitrary repository files.
    // This is also the plan consumed by preflight, promotion and packed signing metadata.
    private static IReadOnlyList<ModulePackageCopyEntry> ResolveMappedDeliveryCopyPlan(
        IReadOnlyList<ArtefactCopyMapping> mappings,
        string internalsRoot,
        string deliveryRoot,
        string artefactRoot,
        IReadOnlyList<string> packagedFiles,
        StringComparison? outputComparison)
    {
        var plan = new List<ModulePackageCopyEntry>();
        var sourceComparison = GetArtefactPathComparison(internalsRoot);
        var destinationComparison = outputComparison ?? GetArtefactPathComparison(deliveryRoot);
        var comparer = destinationComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var destinations = new Dictionary<string, ModulePackageCopyEntry>(comparer);
        var directories = new Dictionary<string, ModulePackageCopyEntry>(comparer);
        foreach (var mapping in mappings)
        {
            if (mapping is null)
                throw new InvalidOperationException("DeliveryMappings must not contain null entries.");
            string source = ResolveDeliveryMappingPath(internalsRoot, mapping.Source, "Source");
            string destination = ResolveDeliveryMappingPath(deliveryRoot, mapping.Destination, "Destination");
            bool isFile = File.Exists(source);
            bool isDirectory = Directory.Exists(source);
            if (!isFile && !isDirectory)
                throw new InvalidOperationException($"Delivery mapping source does not exist: '{mapping.Source}'.");

            var selected = packagedFiles.Where(file => isFile
                ? string.Equals(file, source, sourceComparison)
                : IsSameOrBelowPath(file, source)).ToArray();
            if (selected.Length == 0)
                throw new InvalidOperationException($"Delivery mapping source contains no packaged delivery files: '{mapping.Source}'.");
            if (isFile && (PathValueResolver.Clean(mapping.Destination).EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
                           string.Equals(destination, Path.GetFullPath(deliveryRoot), destinationComparison)))
                throw new InvalidOperationException(
                    $"Delivery mapping Source '{mapping.Source}' is a file. Destination '{mapping.Destination}' must include a file name.");

            foreach (string file in selected)
            {
                string target = isFile ? destination : Path.GetFullPath(Path.Combine(destination, ComputeRelativePath(source, file)));
                var entry = new ModulePackageCopyEntry(file, target);
                if (destinations.TryGetValue(target, out var previous) || directories.TryGetValue(target, out previous))
                    throw DescribeDeliveryMappingCollision(internalsRoot, artefactRoot, previous, entry, target);
                for (string? parent = Path.GetDirectoryName(target); parent is not null && IsSameOrBelowPath(parent, deliveryRoot, destinationComparison); parent = Path.GetDirectoryName(parent))
                {
                    if (destinations.TryGetValue(parent, out previous))
                        throw DescribeDeliveryMappingCollision(internalsRoot, artefactRoot, previous, entry, parent);
                    if (!directories.ContainsKey(parent))
                        directories.Add(parent, entry);
                }
                destinations.Add(target, entry);
                plan.Add(entry);
            }
        }
        return plan;
    }

    private static InvalidOperationException DescribeDeliveryMappingCollision(
        string internalsRoot, string artefactRoot, ModulePackageCopyEntry first, ModulePackageCopyEntry second, string conflictPath)
        => new InvalidOperationException(
            $"DeliveryMappings conflict at bundle path '{DisplayRelativeDeliveryPath(artefactRoot, conflictPath)}'. " +
            $"Source '{DisplayRelativeDeliveryPath(internalsRoot, first.SourcePath)}' maps to '{DisplayRelativeDeliveryPath(artefactRoot, first.DestinationPath)}'. " +
            $"Source '{DisplayRelativeDeliveryPath(internalsRoot, second.SourcePath)}' maps to '{DisplayRelativeDeliveryPath(artefactRoot, second.DestinationPath)}'. " +
            "Choose destinations that do not reuse the same file path or place a file where a directory is needed.");

    private static string ResolveDeliveryMappingPath(string root, string? configuredPath, string field)
    {
        string path = PathValueResolver.Clean(configuredPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"Delivery mapping {field} is required; use dot for the root.");
        if (path != "." && (Path.IsPathRooted(path) || path.Split(Path.DirectorySeparatorChar)
                .Where(static segment => segment.Length > 0).Any(segment => !ArtefactLayoutPathResolver.IsPortableFileName(segment))))
            throw new InvalidOperationException($"Delivery mapping {field} must be a literal relative path without parent traversal or wildcards.");
        string resolved = Path.GetFullPath(Path.Combine(root, path));
        if (!IsSameOrBelowPath(resolved, root))
            throw new InvalidOperationException($"Delivery mapping {field} must stay inside its delivery root.");
        return resolved;
    }
}
