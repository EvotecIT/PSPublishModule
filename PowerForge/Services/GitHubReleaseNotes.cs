using System.Security.Cryptography;
using System.Text;

namespace PowerForge;

/// <summary>Prepares Markdown for GitHub release creation and subsequent notes-file edits.</summary>
public static class GitHubReleaseNotes
{
    /// <summary>Maximum release body length. UTF-16 counting is conservative for supplementary characters.</summary>
    public const int MaximumLength = 125000;

    /// <summary>Keep complete leading lines, link to the original when supplied and bind the omitted text to the release.</summary>
    public static string Prepare(string markdown, string? fullNotesUrl = null)
    {
        if (markdown is null) throw new ArgumentNullException(nameof(markdown));
        if (markdown.Length <= MaximumLength) return markdown;

        var message = "Release notes shortened for GitHub.";
        if (!string.IsNullOrWhiteSpace(fullNotesUrl))
        {
            if (!Uri.TryCreate(fullNotesUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0)
                throw new ArgumentException("Expected an HTTPS changelog URL without credentials.", nameof(fullNotesUrl));
            message += $" [Full changelog](<{url.AbsoluteUri}>).";
        }

        // A recovery must distinguish different changelogs even if their visible prefixes match.
        using var sha = SHA256.Create();
        var digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(markdown))).Replace("-", "");
        string header = $"{message}\n\n<!-- full-notes-sha256:{digest} -->\n\n";
        int budget = MaximumLength - header.Length;
        if (budget <= 0) throw new ArgumentException("Changelog URL is too long.", nameof(fullNotesUrl));

        int end = markdown.LastIndexOf('\n', budget - 1);
        // A single oversized paragraph still needs a useful preview.
        if (end < 0) end = char.IsHighSurrogate(markdown[budget - 1]) ? budget - 1 : budget;
        return header + markdown.Substring(0, end).TrimEnd();
    }
}
