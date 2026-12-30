using System.Xml.Linq;

namespace PowerForge.Web;

/// <summary>Generates API documentation artifacts from XML docs.</summary>
public static partial class WebApiDocsGenerator
{
    /// <summary>Reads the related links that Get-Help lists for a command.</summary>
    private static void AppendPowerShellRelatedLinks(
        ApiTypeModel type,
        XElement command,
        XNamespace commandNs,
        XNamespace mamlNs)
    {
        foreach (var link in command.Elements(commandNs + "relatedLinks").Elements(mamlNs + "navigationLink"))
        {
            var item = BuildPowerShellLink(link.Element(mamlNs + "linkText")?.Value, link.Element(mamlNs + "uri")?.Value);
            if (item is not null)
                type.SeeAlso.Add(item);
        }
    }

    /// <summary>
    /// Points links at this reference once every command is known: a link that names one of its commands,
    /// or whose address is that command's page here, becomes the command. Links to the page itself are dropped.
    /// </summary>
    private static void ResolvePowerShellLinks(ApiDocModel apiDoc, string? baseUrl)
    {
        var names = apiDoc.Types.Values.ToDictionary(static type => type.Name, static type => type.Name, StringComparer.OrdinalIgnoreCase);
        var routes = apiDoc.Types.Values
            .GroupBy(static type => type.Slug, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First().Name, StringComparer.OrdinalIgnoreCase);
        var route = NormalizeApiRoute(baseUrl ?? "/api");
        string? host = null;
        if (IsExternal(route))
        {
            var address = new Uri(route);
            host = address.Authority;
            route = address.AbsolutePath;
        }
        var routePrefix = route.TrimEnd('/') + "/";
        foreach (var type in apiDoc.Types.Values.Where(static type => type.SeeAlso.Count > 0))
        {
            var resolved = type.SeeAlso
                .Select(item => ResolvePowerShellLink(item, names, routes, host, routePrefix))
                .Where(item => !item.Equals(type.Name, StringComparison.OrdinalIgnoreCase))
                // Names ignore case; addresses may differ only by it.
                .DistinctBy(static item => HrefTokenRegex.IsMatch(item) ? item : item.ToUpperInvariant())
                .ToArray();
            type.SeeAlso.Clear();
            type.SeeAlso.AddRange(resolved);
        }
    }

    private static string ResolvePowerShellLink(
        string item,
        IReadOnlyDictionary<string, string> names,
        IReadOnlyDictionary<string, string> routes,
        string? host,
        string routePrefix)
    {
        if (names.TryGetValue(item, out var name))
            return name;

        var token = HrefTokenRegex.Match(item);
        if (!token.Success)
            return item;
        if (names.TryGetValue(TryDecodeHrefToken(token.Groups["label"].Value), out name))
            return name;

        var path = TryDecodeHrefToken(token.Groups["url"].Value);
        if (IsExternal(path))
        {
            var address = new Uri(path);
            // The host only tells sites apart when the reference states its own.
            if (host is not null && !address.Authority.Equals(host, StringComparison.OrdinalIgnoreCase))
                return item;
            path = address.AbsolutePath;
        }
        path = path.Split('?', '#')[0];
        if (!path.StartsWith(routePrefix, StringComparison.OrdinalIgnoreCase))
            return item;
        return routes.TryGetValue(path[routePrefix.Length..].TrimEnd('/'), out name) ? name : item;
    }

    /// <summary>Builds one related link: a plain name when there is no address, otherwise a labelled link.</summary>
    private static string? BuildPowerShellLink(string? label, string? address)
    {
        // Double brackets mark this generator's own link tokens. A name that contains them becomes a token
        // without an address, which shows the name exactly as written.
        static string Name(string value) => value.Contains("[[", StringComparison.Ordinal) ? BuildHrefToken(" ", value) : value;
        var text = Normalize(label ?? string.Empty).TrimEnd(':').Trim();
        var url = address?.Trim() ?? string.Empty;
        var isWeb = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
        if (isWeb || url.StartsWith('/'))
        {
            if (text.Length == 0)
                text = isWeb && uri!.Scheme != "mailto" ? (uri.Host + uri.PathAndQuery).TrimEnd('/') : url;
            return BuildHrefToken(url, text);
        }

        // Without a web address the target is the help name itself, sometimes written as a file.
        var fileName = url.Split('/', '\\')[^1];
        foreach (var extension in new[] { ".md", ".markdown", ".help.txt" })
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return Name(fileName[..^extension.Length]);
        }
        if (AboutHelpNameRegex.IsMatch(url))
            return url;
        // Help sometimes puts a bare word here, so a relative address has to look like one.
        var isRelative = !url.Any(char.IsWhiteSpace) && IsSafeLinkTarget(url) &&
                         (url.Contains('/') || url.Contains('#') || GetUrlExtension(url) is ".html" or ".htm");
        if (isRelative)
            return BuildHrefToken(url, text.Length > 0 ? text : url);
        return text.Length > 0 ? Name(text) : null;
    }

    private static string RenderPowerShellRelatedLink(string item, Func<string, string> pageUrl, IReadOnlyDictionary<string, string> slugMap)
    {
        if (slugMap.TryGetValue(item, out var slug))
            return $"<a href=\"{System.Web.HttpUtility.HtmlAttributeEncode(pageUrl(slug))}\">{System.Web.HttpUtility.HtmlEncode(item)}</a>";

        var token = HrefTokenRegex.Match(item);
        return token.Success && token.Length == item.Length ? RenderHrefToken(token) : System.Web.HttpUtility.HtmlEncode(item);
    }
}
