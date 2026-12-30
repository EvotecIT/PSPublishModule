using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerForge;

public sealed partial class AppleAppArchiveService
{
    // Inspect only Xcode's compiled App Intent description keys. Names, phrases,
    // comments and ordinary UI strings can legitimately mention Siri.
    private static void ValidateAppIntentDescriptions(FileInfo metadata)
    {
        using var stream = metadata.OpenRead();
        try
        {
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("actions", out var actions) ||
                actions.ValueKind != JsonValueKind.Object)
                return;

            foreach (var action in actions.EnumerateObject())
            {
                if (action.Value.ValueKind != JsonValueKind.Object ||
                    !action.Value.TryGetProperty("descriptionMetadata", out var description) ||
                    description.ValueKind != JsonValueKind.Object ||
                    !description.TryGetProperty("descriptionText", out var text) ||
                    text.ValueKind != JsonValueKind.Object ||
                    !text.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String)
                    continue;

                if (Regex.IsMatch(key.GetString()!, @"\bSiri\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    throw new InvalidOperationException(
                        $"Invalid Siri Support: App Intent description for '{action.Name}' in '{metadata.FullName}' contains 'Siri'. " +
                        "Correct the description and its localizations before export.");
            }
        }
        catch (JsonException)
        {
            // Xcode owns this undocumented format. Do not reject another encoding as a policy violation.
        }
    }
}
