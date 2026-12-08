namespace PowerForge;

/// <summary>
/// Turns display names into single path segments for staged release entries.
/// </summary>
internal static class StageEntryNames
{
    internal static string Sanitize(string value)
    {
        var normalized = value.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return string.Empty;

        foreach (var invalid in Path.GetInvalidFileNameChars())
            normalized = normalized.Replace(invalid, '-');

        return normalized
            .Replace(Path.DirectorySeparatorChar, '-')
            .Replace(Path.AltDirectorySeparatorChar, '-');
    }
}
