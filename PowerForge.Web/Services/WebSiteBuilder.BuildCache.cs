using System.Security.Cryptography;
using System.Text.Json;
using ImageMagick;

namespace PowerForge.Web;

/// <summary>Reuse of rendered output between builds when <c>Cache.Enabled</c> is set.</summary>
public static partial class WebSiteBuilder
{
    private static readonly object SocialCardWriteLock = new();

    /// <summary>
    /// Returns the card from the build cache, or renders and stores it. Cards that may use remote images are
    /// always rendered, because the image behind an address can change without any change in the site.
    /// </summary>
    private static byte[]? RenderSocialCardPng(WebSocialCardGenerator.SocialCardRenderOptions options)
    {
        var cacheRoot = BuildRenderCacheScope.Value?.CacheRoot;
        if (string.IsNullOrWhiteSpace(cacheRoot) || options.AllowRemoteMediaFetch)
            return WebSocialCardGenerator.RenderPng(options);

        var cacheFile = Path.Combine(cacheRoot, "social-cards", ComputeSocialCardCacheKey(options) + ".card");
        if (ReadCachedCard(cacheFile) is { } cached)
            return cached;

        var bytes = WebSocialCardGenerator.RenderPng(options);
        if (bytes is { Length: > 0 })
            WriteCacheFile(cacheFile, [.. SHA256.HashData(bytes), .. bytes]);
        return bytes;
    }

    /// <summary>
    /// Reads an entry, which is a SHA-256 checksum followed by the image. A restored or copied cache can hold
    /// damaged files, and those must not end up on the site.
    /// </summary>
    private static byte[]? ReadCachedCard(string path)
    {
        byte[] content;
        try
        {
            if (!File.Exists(path))
                return null;
            content = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The build can do without the cache, so an entry it may not read is the same as no entry.
            return null;
        }

        ReadOnlySpan<byte> entry = content;
        if (entry.Length <= SHA256.HashSizeInBytes)
            return null;

        var image = entry[SHA256.HashSizeInBytes..];
        return SHA256.HashData(image).AsSpan().SequenceEqual(entry[..SHA256.HashSizeInBytes]) ? image.ToArray() : null;
    }

    // The published file name leaves out some options, such as the card size, so the cache has its own key.
    private static string ComputeSocialCardCacheKey(WebSocialCardGenerator.SocialCardRenderOptions options)
    {
        var input = string.Join("|",
            typeof(WebSocialCardGenerator).Module.ModuleVersionId,
            typeof(MagickImage).Module.ModuleVersionId,
            WebSocialCardGenerator.GetPngRendererIdentity(),
            // Font stacks resolve to what is installed, and a cache can be restored on another machine.
            WebSocialCardGenerator.InstalledFontsFingerprint,
            JsonSerializer.Serialize(options));
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    /// <summary>Writes through a temporary file, so a page rendering at the same time never reads half an entry.</summary>
    private static void WriteCacheFile(string path, byte[] content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache may be read-only, or another page may be using the same entry; the build doesn't depend on it.
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
