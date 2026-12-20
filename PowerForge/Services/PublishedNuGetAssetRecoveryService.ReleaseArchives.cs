using System.IO.Compression;

namespace PowerForge;

internal sealed partial class PublishedNuGetAssetRecoveryService
{
    // Index paths once per batch. Only the owner can contribute tools and analyzers.
    private static ILookup<string, string> IndexLibraries(
        IEnumerable<PackageRecoveryPlan> plans, CancellationToken token)
    {
        IEnumerable<(string Path, string Package)> Entries()
        {
            foreach (var plan in plans)
            {
                token.ThrowIfCancellationRequested();
                using var package = ZipFile.OpenRead(plan.PublishedPackagePath);
                foreach (var entry in package.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string path = NormalizeArchivePath(entry.FullName);
                    if (path.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
                        yield return (NormalizeArchivePath(path.Substring(4)), plan.PublishedPackagePath);
                }
            }
        }

        return Entries().ToLookup(e => e.Path, e => e.Package, StringComparer.OrdinalIgnoreCase);
    }

    private static void RewriteReleaseZipFromPublishedPackages(
        ILookup<string, string> libraries,
        string owningPublishedPackagePath,
        IReadOnlyDictionary<string, string> rebuiltPackagePaths,
        string releaseZipPath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(releaseZipPath))
            throw new FileNotFoundException(
                $"The rebuilt release ZIP required for recovery was not found: {releaseZipPath}",
                releaseZipPath);

        using var source = ZipFile.OpenRead(releaseZipPath);
        var sourceEntries = source.Entries
            .Where(static entry => !string.IsNullOrEmpty(entry.Name))
            .ToDictionary(
                entry => NormalizeArchivePath(entry.FullName),
                StringComparer.OrdinalIgnoreCase);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owningPublishedPackagePath };
        foreach (var path in sourceEntries.Keys)
            candidates.UnionWith(libraries[path]);
        var payload = ReadPublishedReleasePayload(
            candidates,
            MapRebuiltContentMatchedEntries(rebuiltPackagePaths[owningPublishedPackagePath], sourceEntries),
            owningPublishedPackagePath,
            sourceEntries,
            rebuiltPackagePaths);
#if NET8_0_OR_GREATER
        // Framework lacks ZipArchiveEntry.Crc32. Recreate entries there instead of
        // carrying forward checksums that cannot be verified.
        // Update buffers compressed entries in memory. Keep large archives on the streaming path.
        const long maxBufferedZipBytes = 128L * 1024 * 1024;
        if (new FileInfo(releaseZipPath).Length <= maxBufferedZipBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(releaseZipPath, destinationPath);
            using (var destination = ZipFile.Open(destinationPath, ZipArchiveMode.Update))
            {
                foreach (var pair in payload)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = sourceEntries[pair.Key];
                    var published = pair.Value;
                    if (entry.Length == published.Bytes.Length &&
                        entry.Crc32 == ~UpdateCrc(uint.MaxValue, published.Bytes, published.Bytes.Length) &&
                        ReadAllBytes(entry).SequenceEqual(published.Bytes))
                        continue;
                    destination.GetEntry(entry.FullName)!.Delete();
                    WriteEntry(destination, entry.FullName, published.Bytes, published.LastWriteTime, published.ExternalAttributes);
                }
            }
            ValidateReleaseZipPayload(destinationPath, payload);
            return;
        }

#endif
        var matched = new Dictionary<string, PublishedPackageEntry>(StringComparer.OrdinalIgnoreCase);
        using (var destination = ZipFile.Open(destinationPath, ZipArchiveMode.Create))
        {
            var buffer = new byte[81920];
            foreach (var entry in source.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalizedName = NormalizeArchivePath(entry.FullName);
                if (!string.IsNullOrEmpty(entry.Name) && payload.TryGetValue(normalizedName, out var published))
                {
                    WriteEntry(destination, entry.FullName, published.Bytes, published.LastWriteTime, published.ExternalAttributes);
                    matched[normalizedName] = published;
                    continue;
                }

                CopyEntry(entry, destination, buffer);
            }
        }

        ValidateReleaseZipPayload(destinationPath, matched);
    }

    private static IReadOnlyDictionary<string, PublishedPackageEntry> ReadPublishedReleasePayload(
        IEnumerable<string> packagePaths,
        IReadOnlyDictionary<string, string> contentMatchedPaths,
        string? owningPackagePath = null,
        IReadOnlyDictionary<string, ZipArchiveEntry>? releaseEntries = null,
        IReadOnlyDictionary<string, string>? rebuiltPackagePaths = null)
    {
        var payload = new Dictionary<string, PublishedPackageEntry>(StringComparer.OrdinalIgnoreCase);
        var normalizedOwner = string.IsNullOrWhiteSpace(owningPackagePath)
            ? null
            : Path.GetFullPath(owningPackagePath);
        var orderedPackagePaths = packagePaths
            .Select(Path.GetFullPath)
            .OrderBy(path => string.Equals(path, normalizedOwner, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToArray();
        foreach (var packagePath in orderedPackagePaths)
        {
            var isOwner = string.Equals(packagePath, normalizedOwner, StringComparison.OrdinalIgnoreCase);
            using var package = ZipFile.OpenRead(packagePath);
            if (isOwner)
                ReadPublishedContentMatchedPayload(package, packagePath, contentMatchedPaths, payload);
            foreach (var entry in package.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;
                var name = NormalizeArchivePath(entry.FullName);
                if (!isOwner && normalizedOwner is not null &&
                    name.StartsWith("tools/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var releasePath = MapPublishedPackageEntryToReleasePath(name);
                if (releasePath is null)
                    continue;
                if (releaseEntries is not null && !releaseEntries.ContainsKey(releasePath))
                    continue;
                var published = new PublishedPackageEntry(
                    ReadAllBytes(entry),
                    entry.LastWriteTime,
                    entry.ExternalAttributes,
                    packagePath);
                if (payload.TryGetValue(releasePath, out var existing))
                {
                    if (existing.Bytes.SequenceEqual(published.Bytes))
                        continue;
                    if (normalizedOwner is not null &&
                        string.Equals(
                            existing.SourcePackagePath,
                            normalizedOwner,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        // The owner is read first so its same-path payload stays
                        // authoritative even when several dependencies disagree.
                        continue;
                    }
                    if (isOwner &&
                        !string.Equals(
                            existing.SourcePackagePath,
                            packagePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        // A release ZIP belongs to one package. When that package carries a
                        // same-path payload of its own, its published bytes are authoritative
                        // for that ZIP. Runtime packages can legitimately ship a library with
                        // the same path but different bytes from the standalone library package.
                        payload[releasePath] = published;
                        continue;
                    }
                    if (releaseEntries is not null &&
                        rebuiltPackagePaths is not null &&
                        TrySelectPublishedDependencyEntry(
                            releasePath,
                            releaseEntries[releasePath],
                            existing,
                            published,
                            rebuiltPackagePaths,
                            out var selected))
                    {
                        payload[releasePath] = selected;
                        continue;
                    }
                    throw new InvalidOperationException(
                        $"Published NuGet packages contain conflicting library payload '{releasePath}'.");
                }
                payload.Add(releasePath, published);
            }
        }

        if (payload.Count == 0)
            throw new InvalidOperationException("Published NuGet package contains no library, tool, or analyzer payload for release ZIP recovery.");
        return payload;
    }

    private static void ReadPublishedContentMatchedPayload(
        ZipArchive package,
        string packagePath,
        IReadOnlyDictionary<string, string> contentMatchedPaths,
        Dictionary<string, PublishedPackageEntry> payload)
    {
        foreach (var item in contentMatchedPaths)
        {
            var entry = package.GetEntry(item.Key)
                ?? throw new InvalidOperationException($"Published package is missing rebuilt payload '{item.Key}'.");
            var published = new PublishedPackageEntry(ReadAllBytes(entry), entry.LastWriteTime, entry.ExternalAttributes, packagePath);
            if (payload.TryGetValue(item.Value, out var existing))
            {
                if (!existing.Bytes.SequenceEqual(published.Bytes))
                    throw new InvalidOperationException($"Published packages contain conflicting release payload '{item.Value}'.");
                continue;
            }
            payload.Add(item.Value, published);
        }
    }

    private static Dictionary<string, string> MapRebuiltContentMatchedEntries(
        string rebuiltPackagePath,
        IReadOnlyDictionary<string, ZipArchiveEntry> releaseEntries)
    {
        var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var package = ZipFile.OpenRead(rebuiltPackagePath);
        foreach (var entry in package.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) ||
                !entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = NormalizeArchivePath(entry.FullName);
            if (!IsContentMatchedPayload(name))
                continue;
            var fileName = Path.GetFileName(name);
            var rebuiltBytes = ReadAllBytes(entry);
            // Analyzer paths and custom tools/ layouts (such as tools/loader/Core) don't name the
            // release ZIP's target framework folder. Match the rebuilt bytes before replacing an entry.
            var matches = releaseEntries
                .Where(pair => string.Equals(Path.GetFileName(pair.Key), fileName, StringComparison.OrdinalIgnoreCase) &&
                               ReadAllBytes(pair.Value).SequenceEqual(rebuiltBytes))
                .Take(2)
                .ToArray();
            if (matches.Length > 1)
                throw new InvalidOperationException($"Rebuilt payload '{name}' matches multiple release ZIP entries.");
            if (matches.Length == 1)
                mapped.Add(entry.FullName, matches[0].Key);
        }
        return mapped;
    }

    private static bool IsContentMatchedPayload(string name) =>
        name.StartsWith("analyzers/dotnet/", StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith("tools/", StringComparison.OrdinalIgnoreCase) &&
         MapPublishedPackageEntryToReleasePath(name) is null);

    private static bool TrySelectPublishedDependencyEntry(
        string releasePath,
        ZipArchiveEntry releaseEntry,
        PublishedPackageEntry existing,
        PublishedPackageEntry candidate,
        IReadOnlyDictionary<string, string> rebuiltPackagePaths,
        out PublishedPackageEntry selected)
    {
        selected = existing;
        if (!rebuiltPackagePaths.TryGetValue(existing.SourcePackagePath, out var existingRebuiltPackagePath) ||
            !rebuiltPackagePaths.TryGetValue(candidate.SourcePackagePath, out var candidateRebuiltPackagePath) ||
            !TryReadPackagePayloadEntry(existingRebuiltPackagePath, releasePath, out var existingRebuiltBytes) ||
            !TryReadPackagePayloadEntry(candidateRebuiltPackagePath, releasePath, out var candidateRebuiltBytes))
        {
            return false;
        }

        var releaseBytes = ReadAllBytes(releaseEntry);
        var existingMatches = releaseBytes.SequenceEqual(existingRebuiltBytes);
        var candidateMatches = releaseBytes.SequenceEqual(candidateRebuiltBytes);
        if (existingMatches == candidateMatches)
            return false;

        selected = candidateMatches ? candidate : existing;
        return true;
    }

    private static bool TryReadPackagePayloadEntry(
        string packagePath,
        string releasePath,
        out byte[] bytes)
    {
        using var package = ZipFile.OpenRead(packagePath);
        foreach (var entry in package.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            var mappedPath = MapPublishedPackageEntryToReleasePath(NormalizeArchivePath(entry.FullName));
            if (!string.Equals(mappedPath, releasePath, StringComparison.OrdinalIgnoreCase))
                continue;
            bytes = ReadAllBytes(entry);
            return true;
        }

        bytes = [];
        return false;
    }

    private static string? MapPublishedPackageEntryToReleasePath(string name)
    {
        if (name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
            return NormalizeArchivePath(name.Substring("lib/".Length));

        if (!name.StartsWith("tools/", StringComparison.OrdinalIgnoreCase))
            return null;
        var segments = name.Split('/');
        if (segments.Length < 4 ||
            !string.Equals(segments[2], "any", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (segments.Length == 4 &&
            string.Equals(segments[3], "DotnetToolSettings.xml", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return NormalizeArchivePath(string.Join("/", segments.Skip(1).Take(1).Concat(segments.Skip(3))));
    }

#if NET8_0_OR_GREATER
    private static readonly uint[] ZipCrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320u : 0u);
        return value;
    }).ToArray();

    private static uint UpdateCrc(uint crc, byte[] buffer, int count)
    {
        for (int i = 0; i < count; i++)
            crc = (crc >> 8) ^ ZipCrcTable[(crc ^ buffer[i]) & 255];
        return crc;
    }
#endif

    private static void ValidateReleaseZipPayload(
        string releaseZipPath,
        IReadOnlyDictionary<string, PublishedPackageEntry> payload)
    {
        using var archive = ZipFile.OpenRead(releaseZipPath);
        var entries = archive.Entries
            .Where(static entry => !string.IsNullOrEmpty(entry.Name))
            .ToDictionary(
                entry => NormalizeArchivePath(entry.FullName),
                StringComparer.OrdinalIgnoreCase);
#if NET8_0_OR_GREATER
        // Deflate can decode successfully even when the stored checksum is wrong.
        var buffer = new byte[81920];
        foreach (var entry in entries)
        {
            if (payload.ContainsKey(entry.Key)) continue;
            CopyVerifiedEntry(entry.Value, Stream.Null, buffer);
        }
#endif
        foreach (var item in payload)
        {
            if (!entries.TryGetValue(item.Key, out var entry) || !ReadAllBytes(entry).SequenceEqual(item.Value.Bytes))
            {
                throw new InvalidOperationException(
                    $"Recovered release ZIP '{releaseZipPath}' does not match published package payload '{item.Key}'.");
            }
        }
    }

    private static string NormalizeArchivePath(string name)
    {
        var normalized = name.Replace('\\', '/');
        var segments = normalized.Split('/');
        if (string.IsNullOrWhiteSpace(normalized) ||
            normalized.StartsWith("/", StringComparison.Ordinal) ||
            normalized.Contains(':') ||
            segments.Any(segment =>
                string.IsNullOrEmpty(segment) ||
                string.Equals(segment, ".", StringComparison.Ordinal) ||
                string.Equals(segment, "..", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"Published package contains unsafe archive path '{name}'.");
        }
        return normalized;
    }

    internal static void CopyVerifiedEntry(ZipArchiveEntry source, Stream output, byte[] buffer)
    {
        using var input = source.Open();
#if NET8_0_OR_GREATER
        uint crc = uint.MaxValue;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            crc = UpdateCrc(crc, buffer, count);
            output.Write(buffer, 0, count);
        }
        if (~crc != source.Crc32)
            throw new InvalidDataException($"Invalid ZIP checksum for '{source.FullName}'.");
#else
        input.CopyTo(output);
#endif
    }

    private static void CopyEntry(ZipArchiveEntry source, ZipArchive destination, byte[] buffer)
    {
        var target = destination.CreateEntry(source.FullName, CompressionLevel.Optimal);
        target.LastWriteTime = source.LastWriteTime;
        target.ExternalAttributes = source.ExternalAttributes;
        if (string.IsNullOrEmpty(source.Name))
            return;
        using var output = target.Open();
        CopyVerifiedEntry(source, output, buffer);
    }

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        byte[] bytes,
        DateTimeOffset lastWriteTime,
        int externalAttributes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = lastWriteTime;
        entry.ExternalAttributes = externalAttributes;
        using var output = entry.Open();
        output.Write(bytes, 0, bytes.Length);
    }

    private static byte[] ReadAllBytes(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        using var memory = new MemoryStream();
        input.CopyTo(memory);
        return memory.ToArray();
    }

    private sealed class PublishedPackageEntry
    {
        internal PublishedPackageEntry(
            byte[] bytes,
            DateTimeOffset lastWriteTime,
            int externalAttributes,
            string sourcePackagePath)
        {
            Bytes = bytes;
            LastWriteTime = lastWriteTime;
            ExternalAttributes = externalAttributes;
            SourcePackagePath = sourcePackagePath;
        }

        internal byte[] Bytes { get; }

        internal DateTimeOffset LastWriteTime { get; }

        internal int ExternalAttributes { get; }

        internal string SourcePackagePath { get; }

    }
}
