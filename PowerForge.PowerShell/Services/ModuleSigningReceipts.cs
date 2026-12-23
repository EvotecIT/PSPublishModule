using System.Text.Json;

namespace PowerForge;

/// <summary>Bind the module host's unsigned inputs to verified, timestamped outputs for subsequent package signing.</summary>
internal sealed class ModuleSigningReceipts
{
    private readonly Dictionary<string, string> inputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SigningCheckpoint? checkpoint;
    private readonly SignedFileCache? current;
    private readonly string thumbprint;
    private readonly string policy;

    private static string Policy(string thumbprint, SigningOptionsConfiguration signing) =>
        AuthenticodeSigningService.WindowsPolicy(thumbprint.ToUpperInvariant(), "SHA256", "All",
            "http://timestamp.digicert.com", SigningRecoverySettings.Timestamp(signing.TimestampFallbackUrl),
            signing.OverwriteSigned == true);

    internal static byte[]? PackageInventory(IEnumerable<SignedFileCache> caches, string thumbprint,
        SigningOptionsConfiguration signing)
    {
        string requested = Policy(thumbprint, signing);
        var inventory = caches.SelectMany(cache => cache.Snapshot(requested))
            .Where(item => File.Exists(item.Path))
            .Distinct()
            .Select(item => new { key = item.Key, path = item.Path, digest = item.Hash }).ToArray();
        return inventory.Length == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(inventory);
    }

    internal ModuleSigningReceipts(string? directory, string root, string[] paths, string thumbprint,
        SigningOptionsConfiguration signing, SignedFileCache? current = null)
    {
        this.current = current;
        if (!string.IsNullOrWhiteSpace(directory)) checkpoint = new SigningCheckpoint(directory!);
        this.thumbprint = thumbprint.ToUpperInvariant();
        policy = Policy(this.thumbprint, signing);
        string prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        foreach (var item in paths)
        {
            string extension = Path.GetExtension(item).ToLowerInvariant();
            if (extension is not (".dll" or ".exe")) continue;
            string path = Path.GetFullPath(Path.Combine(prefix, item));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    inputs[path] = extension + SignedFileCache.Digest(path);
            }
            // The signing host decides which files are mandatory. Never authorize
            // reuse for an input that was unavailable before its selection.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void LoadPersisted(SignedFileCache cache)
    {
        if (checkpoint == null) return;
        foreach (var input in inputs.Values.Distinct(StringComparer.Ordinal))
        {
            string key = CacheKey(input);
            if (checkpoint.Read(key) is not { } entry) continue;
            if (SignedFileCache.Digest(entry.Path) != entry.Hash)
                throw new InvalidDataException("Module signing checkpoint payload changed: " + entry.Path);
            cache.Remember(key, entry.Path, entry.Hash);
        }
    }

    private string CacheKey(string input) => policy + "|" + input.Substring(0, 4) + "|" + input.Substring(4);

    internal void Save(ModuleSigningResult result, JsonElement receipts)
    {
        if (!result.Success || !string.Equals(result.CertificateThumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected certificate or failed module signing receipt.");
        var verified = new HashSet<string>(result.VerifiedFilePaths, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in receipts.EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            if (!inputs.TryGetValue(path, out var key)) continue;
            string signed = entry.GetProperty("digest").GetString()!;
            if (entry.GetProperty("key").GetString() != key || !verified.Contains(path) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || SignedFileCache.Digest(path) != signed)
                throw new InvalidDataException("Module signing receipt changed: " + path);
            // SignedFileCache rechecks the digest, certificate and timestamp on both
            // the temporary copy and the destination before accepting a cache hit.
            checkpoint?.Save(CacheKey(key), path, signed);
            current?.Remember(CacheKey(key), path, signed);
        }
    }
}
