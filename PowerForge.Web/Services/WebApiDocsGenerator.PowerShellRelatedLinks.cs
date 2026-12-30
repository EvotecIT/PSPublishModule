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
            if (item is not null && !type.SeeAlso.Contains(item, StringComparer.OrdinalIgnoreCase))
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
        var routePrefix = NormalizeApiRoute(baseUrl ?? "/api").TrimEnd('/') + "/";
        foreach (var type in apiDoc.Types.Values.Where(static type => type.SeeAlso.Count > 0))
        {
            var resolved = type.SeeAlso
                .Select(item => ResolvePowerShellLink(item, names, routes, routePrefix))
                .Where(item => !item.Equals(type.Name, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            type.SeeAlso.Clear();
            type.SeeAlso.AddRange(resolved);
        }
    }

    private static string ResolvePowerShellLink(
        string item,
        IReadOnlyDictionary<string, string> names,
        IReadOnlyDictionary<string, string> routes,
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
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            path = absolute.AbsolutePath;
        if (!path.StartsWith(routePrefix, StringComparison.OrdinalIgnoreCase))
            return item;
        return routes.TryGetValue(path[routePrefix.Length..].TrimEnd('/'), out name) ? name : item;
    }

    /// <summary>Builds one related link: a plain name when there is no address, otherwise a labelled link.</summary>
    private static string? BuildPowerShellLink(string? label, string? address)
    {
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
                return fileName[..^extension.Length];
        }
        if (AboutHelpNameRegex.IsMatch(url))
            return url;
        return text.Length > 0 ? text : null;
    }

    private static string RenderPowerShellRelatedLink(string item, string baseUrl, IReadOnlyDictionary<string, string> slugMap)
        => slugMap.TryGetValue(item, out var slug)
            ? $"<a href=\"{System.Web.HttpUtility.HtmlAttributeEncode(BuildDocsTypeUrl(baseUrl, slug))}\">{System.Web.HttpUtility.HtmlEncode(item)}</a>"
            : RenderLinkedText(item, baseUrl, slugMap);
}
