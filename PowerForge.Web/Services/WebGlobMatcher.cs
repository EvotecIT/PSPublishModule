using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace PowerForge.Web;

internal static class WebGlobMatcher
{
    private const int MaxCachedPatterns = 1024;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly ConcurrentDictionary<string, Regex> PatternCache = new(StringComparer.Ordinal);

    internal static bool IsMatch(string? pattern, string? value)
    {
        if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrWhiteSpace(value))
            return false;

        var normalizedPattern = pattern.Replace('\\', '/');
        var normalizedValue = value.Replace('\\', '/');

        // Automatic menus use one literal route per page, so these must not each cost a regex.
        if (normalizedPattern.AsSpan().IndexOfAny('*', '?') < 0)
            return string.Equals(normalizedPattern, normalizedValue, StringComparison.OrdinalIgnoreCase);

        if (!PatternCache.TryGetValue(normalizedPattern, out var regex))
        {
            regex = CreateRegex(normalizedPattern);
            if (PatternCache.Count >= MaxCachedPatterns)
                PatternCache.Clear();
            PatternCache[normalizedPattern] = regex;
        }

        return regex.IsMatch(normalizedValue);
    }

    private static Regex CreateRegex(string normalizedPattern)
    {
        var expression = "^" + Regex.Escape(normalizedPattern)
            .Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace(@"\*\*", ".*", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$";

        return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    }
}
