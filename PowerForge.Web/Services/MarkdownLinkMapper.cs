using OfficeIMO.Markdown;
using System.Net;
using System.Text;

namespace PowerForge.Web;

/// <summary>Maps Markdown navigation links when documentation is imported under different site routes.</summary>
public static class MarkdownLinkMapper
{
    /// <summary>
    /// Replaces configured root-relative directory prefixes in Markdown links, including used reference definitions.
    /// The longest matching prefix wins. Other source text, line endings, code and unrelated destinations are preserved.
    /// </summary>
    /// <param name="markdown">The original Markdown source.</param>
    /// <param name="mappings">Source and destination URL prefixes, each starting and ending with a slash.</param>
    /// <returns>The source with mapped link destinations, or the unchanged source when no links match.</returns>
    public static string Rewrite(string markdown, IReadOnlyDictionary<string, string> mappings)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(mappings);
        foreach (var mapping in mappings)
        {
            ValidatePrefix(mapping.Key);
            ValidatePrefix(mapping.Value);
        }
        if (mappings.Count == 0 || markdown.Length == 0)
            return markdown;

        var prefixes = mappings.OrderByDescending(static mapping => mapping.Key.Length).ToArray();
        return RewriteDestinations(markdown, (url, isImage, source) =>
        {
            if (isImage || url.StartsWith("//", StringComparison.Ordinal))
                return null;
            foreach (var prefix in prefixes)
            {
                if (!url.StartsWith(prefix.Key, StringComparison.Ordinal))
                    continue;
                // Keep literal suffixes verbatim. For an encoded prefix, serialize the decoded destination
                // through the owning Markdown escaper and HTML encoder so entities are not decoded twice.
                return source.StartsWith(prefix.Key, StringComparison.Ordinal)
                    ? EscapeDestination(prefix.Value) + source[prefix.Key.Length..]
                    : EscapeDestination(prefix.Value + url[prefix.Key.Length..]);
            }
            return null;
        });
    }

    /// <summary>
    /// Replaces link and image destinations with the values the resolver returns. Other source text, line endings
    /// and code are preserved.
    /// </summary>
    /// <param name="markdown">The original Markdown source.</param>
    /// <param name="resolve">Receives a decoded destination and whether it is an image; returns the new destination, or null to keep it.</param>
    /// <returns>The source with replaced destinations, or the unchanged source when nothing was replaced.</returns>
    public static string Rewrite(string markdown, Func<string, bool, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(resolve);
        return markdown.Length == 0 ? markdown : RewriteDestinations(markdown, (url, isImage, _) =>
            resolve(url, isImage) is { } destination ? EscapeDestination(destination) : null);
    }

    private static string RewriteDestinations(string markdown, Func<string, bool, string, string?> resolve)
    {
        // The reader removes a leading BOM when normalizing; retain it outside the parsed source.
        var sourceOffset = markdown[0] == '\uFEFF' ? 1 : 0;
        var parsed = MarkdownDocument.Parse(markdown[sourceOffset..], new MarkdownLoadOptions
        {
            PreserveTrivia = true,
            DefinitionLists = false,
            CaptureSyntaxTree = true
        }).ParseInfo ?? throw new InvalidOperationException("The Markdown reader did not keep the source map links are mapped with.");
        var visitor = new LinkVisitor(parsed, resolve);
        visitor.Visit(parsed.Document);
        if (visitor.Replacements.Count == 0)
            return markdown;

        var output = new StringBuilder(markdown);
        foreach (var replacement in visitor.Replacements.Values.OrderByDescending(static value => value.Start))
        {
            output.Remove(replacement.Start + sourceOffset, replacement.Length);
            output.Insert(replacement.Start + sourceOffset, replacement.Text);
        }
        return output.ToString();
    }

    private static void ValidatePrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix) || !prefix.StartsWith('/') || !prefix.EndsWith('/') ||
            prefix.StartsWith("//", StringComparison.Ordinal) || prefix.Any(static ch =>
                char.IsWhiteSpace(ch) || ch is '\\' or '?' or '#'))
            throw new ArgumentException("Markdown link mappings require root-relative directory prefixes starting and ending with '/', without query or fragment components.");
    }

    private sealed class LinkVisitor(MarkdownParseInfo parsed, Func<string, bool, string, string?> resolve) : MarkdownVisitor
    {
        internal Dictionary<int, Replacement> Replacements { get; } = new();

        protected override void VisitLinkInline(LinkInline link)
        {
            MapDestination(link.Url, link.UrlSourceSpan, isImage: false);
            base.VisitLinkInline(link);
        }

        protected override void VisitImageLinkInline(ImageLinkInline image)
        {
            MapDestination(image.ImageUrl, image.ImageUrlSourceSpan, isImage: true);
            MapDestination(image.Hyperlink, image.HyperlinkSourceSpan, isImage: false);
            base.VisitImageLinkInline(image);
        }

        protected override void VisitImageBlock(ImageBlock image)
        {
            MapDestination(image.Path, image.PathSourceSpan, isImage: true);
            MapDestination(image.Hyperlink, image.HyperlinkSourceSpan, isImage: false);
            base.VisitImageBlock(image);
        }

        protected override void VisitImageInline(ImageInline image)
        {
            MapDestination(image.Src, image.SrcSourceSpan, isImage: true);
            base.VisitImageInline(image);
        }

        private void MapDestination(string? url, MarkdownSourceSpan? span, bool isImage)
        {
            if (string.IsNullOrEmpty(url))
                return;
            var slice = default(MarkdownSourceSlice);
            var located = span.HasValue && parsed.TryCreateOriginalSourceSlice(span.Value, out slice);
            var destination = resolve(url, isImage, located ? slice.Text : string.Empty);
            if (destination is null)
                return;
            if (!located)
                throw new InvalidOperationException($"Cannot safely map Markdown link destination '{url}'.");
            var replacement = new Replacement(slice.StartOffset, slice.EndOffsetInclusive - slice.StartOffset + 1, destination);
            // A reference definition is written once, so its uses can't lead to different places.
            if (Replacements.TryGetValue(slice.StartOffset, out var other) && other != replacement)
                throw new InvalidOperationException($"A link and an image share the reference definition of '{url}' and need different addresses. Give each its own definition.");
            Replacements[slice.StartOffset] = replacement;
        }
    }

    private static string EscapeDestination(string destination) =>
        EscapeLinkDestination(WebUtility.HtmlEncode(destination).Replace(" ", "&#32;", StringComparison.Ordinal));

    // The characters OfficeIMO's Markdown writer escapes in a link destination (its escaper is internal since 3.6).
    private static string EscapeLinkDestination(string destination)
    {
        var escaped = new StringBuilder(destination.Length);
        foreach (var ch in destination)
        {
            if (ch is '\\' or '(' or ')' or '[' or ']' or '|')
                escaped.Append('\\');
            escaped.Append(ch);
        }
        return escaped.ToString();
    }

    private sealed record Replacement(int Start, int Length, string Text);
}
