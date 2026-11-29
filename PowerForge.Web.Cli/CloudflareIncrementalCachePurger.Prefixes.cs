namespace PowerForge.Web.Cli;

internal static partial class CloudflareIncrementalCachePurger
{
    /// <summary>Builds validated directory prefixes without allowing an implicit hostname purge.</summary>
    internal static Uri[] ResolveOverflowPrefixes(string baseUrl, IEnumerable<string>? paths)
    {
        var prefixes = (paths ?? Array.Empty<string>())
            .Select(path => ResolveOverflowPrefix(baseUrl, path))
            .DistinctBy(prefix => prefix.AbsolutePath, StringComparer.Ordinal)
            .OrderBy(prefix => prefix.AbsolutePath, StringComparer.Ordinal)
            .ToArray();
        if (prefixes.Length > CloudflareCachePurger.MaxPrefixTargets)
            throw new InvalidDataException($"Cloudflare.PurgeOverflowPrefixes supports at most {CloudflareCachePurger.MaxPrefixTargets} directories.");
        return prefixes;
    }

    private static Uri ResolveOverflowPrefix(string baseUrl, string path)
    {
        var value = (path ?? string.Empty).Trim();
        var directory = value.Trim('/');
        var segments = directory.Split('/');
        if (value.StartsWith("//", StringComparison.Ordinal) || value.EndsWith("//", StringComparison.Ordinal) ||
            segments.Any(segment => segment.Length == 0 || segment is "." or ".." ||
                segment.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '.' and not '-' and not '_')))
        {
            throw new InvalidDataException(
                $"Cloudflare purge prefix '{path}' must name a site-relative directory using URL-safe path segments.");
        }

        var prefix = new Uri(ResolveAlwaysPurgeUrl(baseUrl, directory + "/"), UriKind.Absolute);
        if (!prefix.IsDefaultPort || prefix.AbsolutePath.Count(character => character == '/') > 31)
            throw new InvalidDataException($"Cloudflare purge prefix '{path}' exceeds the supported Cloudflare prefix scope.");
        return prefix;
    }

    private static (string[] Prefixes, string[] Urls) PlanOverflowPurge(
        Uri[] prefixes, string[] urls, IReadOnlySet<string> explicitUrls)
    {
        var selected = new HashSet<Uri>();
        var remaining = new List<string>();
        foreach (var url in urls)
        {
            var path = new Uri(url, UriKind.Absolute).AbsolutePath;
            var prefix = explicitUrls.Contains(url)
                ? null
                : Array.Find(prefixes, candidate => path.StartsWith(candidate.AbsolutePath, StringComparison.Ordinal));
            if (prefix is null)
                remaining.Add(url);
            else
                selected.Add(prefix);
        }

        return (
            prefixes.Where(selected.Contains).Select(prefix => prefix.IdnHost + prefix.AbsolutePath).ToArray(),
            remaining.ToArray());
    }
}
