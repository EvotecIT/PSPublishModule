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

        var cacheFile = Path.Combine(cacheRoot, "social-cards", ComputeSocialCardCacheKey(options) + ".png");
        if (File.Exists(cacheFile))
            return File.ReadAllBytes(cacheFile);

        var bytes = WebSocialCardGenerator.RenderPng(options);
        if (bytes is { Length: > 0 })
            WriteCacheFile(cacheFile, bytes);
        return bytes;
    }

    // The published file name leaves out some options, such as the card size, so the cache has its own key.
    private static string ComputeSocialCardCacheKey(WebSocialCardGenerator.SocialCardRenderOptions options)
    {
        var input = string.Join("|",
            typeof(WebSocialCardGenerator).Module.ModuleVersionId,
            typeof(MagickImage).Module.ModuleVersionId,
            WebSocialCardGenerator.GetPngRendererIdentity(),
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
