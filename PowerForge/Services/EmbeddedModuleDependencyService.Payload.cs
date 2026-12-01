namespace PowerForge;

internal sealed partial class EmbeddedModuleDependencyService
{
    private static HashSet<string> ReadEmbeddedPayloadPaths(string manifestPath, string modulesRoot)
    {
        var paths = new HashSet<string>(FileSystemPathSafety.ExistingPathComparer);
        if (!File.Exists(manifestPath))
            return paths;

        foreach (var entry in ValidateDependencyEntries(ReadManifest(manifestPath)))
        {
            string expected = ResolveEmbeddedPayloadRelativePath(entry.Name, entry.Version);
            if (!string.Equals(FromPortableRelativePath(entry.RelativePath), expected, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Embedded dependency manifest '{manifestPath}' has an unexpected path '{entry.RelativePath}' for '{entry.Name}'. Its existing payload cannot be replaced safely.");
            string path = Path.Combine(modulesRoot, expected);
            FileSystemPathSafety.RejectReparsePoints(path, modulesRoot, "Previously embedded dependency");
            if (!paths.Add(path))
                throw new InvalidOperationException(
                    $"Embedded dependency manifest '{manifestPath}' lists '{entry.RelativePath}' more than once.");
        }
        return paths;
    }

    private static string ResolveEmbeddedPayloadRelativePath(string moduleName, string? version)
    {
        if (!ArtefactLayoutPathResolver.IsPortableFileName(moduleName) ||
            (!string.IsNullOrWhiteSpace(version) && !ArtefactLayoutPathResolver.IsPortableFileName(version!)))
            throw new InvalidOperationException(
                $"Embedded dependency '{moduleName}' version '{version}' must resolve to a module name and an optional version directory.");
        return string.IsNullOrWhiteSpace(version) ? moduleName : Path.Combine(moduleName, version!);
    }

    private static void RemoveEmbeddedPayloadPaths(IEnumerable<string> paths, string modulesRoot)
    {
        foreach (string path in paths)
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);

            string parent = Path.GetDirectoryName(path)!;
            if (!string.Equals(parent, modulesRoot, StringComparison.Ordinal))
                RemoveEmptyEmbeddedDirectory(parent);
        }
    }

    private static void RemoveEmptyEmbeddedDirectory(string path)
    {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }
}
