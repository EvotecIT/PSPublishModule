using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>Turns the body of a classic <c>about_*.help.txt</c> section into Markdown without losing its layout.</summary>
internal static partial class AboutTopicMarkdown
{
    private static readonly TimeSpan TextPatternTimeout = TimeSpan.FromSeconds(2);

    private static readonly Regex TableRulePattern = new(
        @"^\s*[-=]{2,}(?:\s+[-=]{2,})+\s*$", RegexOptions.CultureInvariant, TextPatternTimeout);

    private static readonly Regex UnderlinePattern = new(
        @"^\s*(?:-{3,}|={3,}|~{3,})\s*$", RegexOptions.CultureInvariant, TextPatternTimeout);

    private static readonly Regex FrontMatterFieldPattern = new(
        @"^[A-Za-z][\w.-]*(?: [\w.-]+)*\s*:", RegexOptions.CultureInvariant, TextPatternTimeout);

    private static readonly Regex ListMarkerPattern = new(
        @"^(?:[-*+]|\d{1,3}[.)])\s+", RegexOptions.CultureInvariant, TextPatternTimeout);

    // Characters that plain help text uses literally but Markdown would treat as markup.
    private static readonly Regex LiteralMarkupPattern = new(
        @"\\(?=[!-/:-@\[-`{-~])|<(?=[A-Za-z/!?])(?!https?://)|(?<!\*)\*(?!\*)",
        RegexOptions.CultureInvariant, TextPatternTimeout);

    /// <summary>True when a help text file was written as Markdown, which some modules ship under the classic name.</summary>
    private static bool IsMarkdownSource(IReadOnlyList<string> lines)
    {
        var text = lines.Select(static line => line.Trim('\uFEFF', ' ', '\t')).Where(static line => line.Length > 0).ToArray();
        if (text.Length == 0)
            return false;

        // Classic help can open with a separator line, so front matter needs its fields and closing line.
        if (text[0] == "---")
            return text.Length > 2 && FrontMatterFieldPattern.IsMatch(text[1]) && Array.IndexOf(text, "---", 2) > 0;
        return text[0].StartsWith("# ", StringComparison.Ordinal) || text[0].StartsWith("## ", StringComparison.Ordinal);
    }

    private static List<string> SkipLeadingSeparators(List<string> lines)
        => lines.SkipWhile(static line => string.IsNullOrWhiteSpace(line) || UnderlinePattern.IsMatch(line)).ToList();

    private static bool IsStandardSectionTitle(string title)
        => title.Trim().ToUpperInvariant() is
            "TOPIC" or "SHORT DESCRIPTION" or "LONG DESCRIPTION" or "EXAMPLES" or "NOTES" or "KEYWORDS" or "SEE ALSO";

    private static string? GetFirstMarkdownParagraph(string markdown)
    {
        var paragraph = SplitLines(RemoveYamlFrontMatter(markdown))
            .Select(static line => line.Trim())
            .SkipWhile(static line => line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
            .TakeWhile(static line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal));
        var text = string.Join(" ", paragraph);
        return text.Length == 0 ? null : text;
    }

    private static void AppendHelpTextBodyMarkdown(StringBuilder sb, string sectionTitle, List<string> lines)
    {
        var isExamplesSection = sectionTitle.Equals("EXAMPLES", StringComparison.OrdinalIgnoreCase);
        var index = 0;
        while (index < lines.Count)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                index++;
                continue;
            }

            var tableEnd = FindTableEnd(lines, index);
            if (tableEnd > index)
            {
                AppendFence(sb, "text", lines, index, tableEnd);
                index = tableEnd;
                continue;
            }

            var codeEnd = FindCodeEnd(lines, index, isExamplesSection);
            if (codeEnd > index)
            {
                AppendFence(sb, "powershell", lines, index, codeEnd);
                index = codeEnd;
                continue;
            }

            index = AppendProse(sb, lines, index, isExamplesSection);
        }
    }

    private static int FindTableEnd(List<string> lines, int start)
    {
        var end = start;
        var hasRule = false;
        while (end < lines.Count && !string.IsNullOrWhiteSpace(lines[end]))
        {
            hasRule |= TableRulePattern.IsMatch(lines[end]);
            end++;
        }

        return hasRule ? end : start;
    }

    private static int FindCodeEnd(List<string> lines, int start, bool isExamplesSection)
    {
        if (!StartsCode(lines, start, isExamplesSection))
            return start;

        var indent = CountLeadingSpaces(lines[start]);
        var end = start + 1;
        while (end < lines.Count)
        {
            if (string.IsNullOrWhiteSpace(lines[end]))
            {
                // A blank line ends the block unless the script is still open; deeper text alone can be its explanation.
                var next = end + 1;
                while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next]))
                    next++;
                if (next >= lines.Count || CountLeadingSpaces(lines[next]) <= indent || !IsScriptOpen(lines, start, end))
                    break;
                end = next + 1;
                continue;
            }

            if (CountLeadingSpaces(lines[end]) <= indent &&
                !ContinuesOnNextLine(lines[end - 1]) &&
                !StartsCode(lines, end, isExamplesSection))
                break;
            end++;
        }

        return end;
    }

    private static bool StartsCode(List<string> lines, int index, bool isExamplesSection)
    {
        var trimmed = lines[index].Trim();
        if (IsHelpTextCodeLine(lines[index]) || (isExamplesSection && IsExampleCodeLine(trimmed)))
            return true;

        // A comment belongs to the command under it.
        return isExamplesSection &&
               trimmed.StartsWith("#", StringComparison.Ordinal) &&
               index + 1 < lines.Count &&
               !string.IsNullOrWhiteSpace(lines[index + 1]) &&
               StartsCode(lines, index + 1, isExamplesSection);
    }

    private static bool IsScriptOpen(List<string> lines, int start, int end)
    {
        var text = string.Join("\n", lines.Skip(start).Take(end - start));
        return text.Count(static ch => ch is '{' or '(') > text.Count(static ch => ch is '}' or ')') ||
               ContinuesOnNextLine(text);
    }

    private static bool ContinuesOnNextLine(string line)
    {
        var trimmed = line.TrimEnd();
        return trimmed.Length > 0 && trimmed[trimmed.Length - 1] is '|' or '`' or '{' or '(' or ',';
    }

    private static void AppendFence(StringBuilder sb, string language, List<string> lines, int start, int end)
    {
        var indent = lines
            .Skip(start)
            .Take(end - start)
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .Min(CountLeadingSpaces);
        sb.AppendLine("```" + language);
        for (var index = start; index < end; index++)
            sb.AppendLine(RemoveIndent(lines[index], indent));
        sb.AppendLine("```");
        sb.AppendLine();
    }

    private static string RemoveIndent(string line, int columns)
    {
        var expanded = line.TrimEnd();
        var position = 0;
        while (position < expanded.Length && columns > 0 && (expanded[position] == ' ' || expanded[position] == '\t'))
        {
            columns -= expanded[position] == '\t' ? 4 : 1;
            position++;
        }

        return expanded.Substring(position);
    }

    private static int AppendProse(StringBuilder sb, List<string> lines, int start, bool isExamplesSection)
    {
        var index = start;
        while (index < lines.Count &&
               !string.IsNullOrWhiteSpace(lines[index]) &&
               (index == start || !StartsCode(lines, index, isExamplesSection)))
        {
            var line = lines[index];
            var hasNext = index + 1 < lines.Count && !string.IsNullOrWhiteSpace(lines[index + 1]);
            if (hasNext && UnderlinePattern.IsMatch(lines[index + 1]))
            {
                sb.AppendLine();
                sb.AppendLine("### " + EscapeProse(line.Trim()));
                sb.AppendLine();
                index += 2;
                continue;
            }

            var text = EscapeProse(line.Trim());
            if (!hasNext || StartsCode(lines, index + 1, isExamplesSection))
            {
                sb.AppendLine(text);
                index++;
                continue;
            }

            var step = CountLeadingSpaces(lines[index + 1]) - CountLeadingSpaces(line);
            var listItem = ListMarkerPattern.IsMatch(line.Trim());
            var nextListItem = ListMarkerPattern.IsMatch(lines[index + 1].Trim());
            if (step >= 2 && !listItem && !nextListItem)
                sb.AppendLine(text + "\\"); // A term with its explanation indented below it.
            else
                sb.AppendLine(text);
            if (step <= -2 && !nextListItem)
                sb.AppendLine(); // The next term, or text after an indented block.
            index++;
        }

        sb.AppendLine();
        return index;
    }

    /// <summary>Keeps characters literal that plain text means literally, such as <c>&lt;Name&gt;</c>, <c>*.evtx</c> or <c>\\server</c>.</summary>
    private static string EscapeProse(string text)
    {
        var marker = ListMarkerPattern.Match(text);
        var prefix = marker.Success ? marker.Value : string.Empty;
        var body = text.Substring(prefix.Length);
        var escaped = new StringBuilder(prefix);
        if (prefix.Length == 0 && body.Length > 0 && (body[0] == '#' || body[0] == '>'))
            escaped.Append('\\');

        // Text between backticks is already code in Markdown, so only the parts around it are escaped.
        var parts = body.Split('`');
        for (var index = 0; index < parts.Length; index++)
        {
            if (index > 0)
                escaped.Append('`');
            var isCode = index % 2 == 1 && index < parts.Length - 1;
            escaped.Append(isCode ? parts[index] : LiteralMarkupPattern.Replace(parts[index], @"\$0"));
        }

        return escaped.ToString();
    }
}
