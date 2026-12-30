using System.Text.RegularExpressions;

namespace PowerForge.Web;

public static partial class WebLlmsGenerator
{
    // Builds choose these on the command line, which overrides any value the project assigns.
    private static readonly HashSet<string> CallerSelectedPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Configuration", "Platform"
    };

    // Each target framework or runtime build passes these in, so they aren't empty just because no file sets them.
    private static readonly HashSet<string> InnerBuildPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "TargetFramework", "RuntimeIdentifier"
    };

    // MSBuild and the SDK set properties with these prefixes before they import Directory.Build.props.
    private static readonly string[] SdkPropertyPrefixes =
    {
        "MSBuild", "UsingMicrosoftNETSdk", "UsingNETSdk", "Import", "DirectoryBuildProps", "_DirectoryBuildProps",
        "CustomAfterDirectoryBuildProps"
    };

    private static readonly Regex MsBuildConditionProperty = new(
        @"\$\(\s*(?<name>[A-Za-z_][\w-]*)(?:\.(?<method>StartsWith|EndsWith|Contains)\(\s*(?<quote>['""`])(?<argument>[^'""`$@%]*)\k<quote>\s*\))?\s*\)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <param name="condition">The MSBuild condition, or null when there is none.</param>
    /// <param name="properties">Properties assigned so far.</param>
    /// <param name="result">Whether the condition holds.</param>
    /// <param name="assignedProperty">
    /// The property the condition guards. It reads as empty in its own default, <c>'$(Name)' == ''</c>, when nothing
    /// assigned it earlier.
    /// </param>
    /// <returns>False when the condition can't be decided from the visible project files.</returns>
    private static bool TryEvaluateSimpleMsBuildCondition(
        string? condition,
        MsBuildPropertySet properties,
        out bool result,
        string? assignedProperty = null)
    {
        if (string.IsNullOrWhiteSpace(condition))
        {
            result = true;
            return true;
        }

        var expanded = MsBuildConditionProperty.Replace(condition, match =>
        {
            var name = match.Groups["name"].Value;
            if (!TryGetConditionPropertyValue(name, properties, assignedProperty, out var value))
                return match.Value;
            if (!match.Groups["method"].Success)
                return value;
            // MSBuild decodes escapes such as %2E before it calls the method.
            if (value.Contains('%'))
                return match.Value;

            var argument = match.Groups["argument"].Value;
            var holds = match.Groups["method"].Value.ToUpperInvariant() switch
            {
                "STARTSWITH" => value.StartsWith(argument, StringComparison.Ordinal),
                "ENDSWITH" => value.EndsWith(argument, StringComparison.Ordinal),
                _ => value.Contains(argument, StringComparison.Ordinal)
            };
            return holds ? "true" : "false";
        });

        return MsBuildConditionEvaluator.TryEvaluateSimpleMsBuildBooleanExpression(expanded, out result);
    }

    private static bool TryGetConditionPropertyValue(
        string name,
        MsBuildPropertySet properties,
        string? assignedProperty,
        out string value)
    {
        value = string.Empty;
        if (properties.ConditionalNames.Contains(name) || CallerSelectedPropertyNames.Contains(name))
            return false;
        if (properties.Values.TryGetValue(name, out var assigned))
        {
            value = assigned;
            // A quote would change where the operand ends once the value is written into the condition.
            return !value.Contains("$(", StringComparison.Ordinal) && value.IndexOfAny(['\'', '"']) < 0;
        }

        return properties.UnseenPropertiesAreEmpty &&
               (string.Equals(name, assignedProperty, StringComparison.OrdinalIgnoreCase) ||
                properties.SkippedNames.Contains(name)) &&
               !InnerBuildPropertyNames.Contains(name) &&
               !SdkPropertyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) &&
               !HasEnvironmentValue(name);
    }

    // MSBuild reads environment variables as properties and ignores the case of their names on every platform.
    private static bool HasEnvironmentValue(string name)
        => Environment.GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>()
            .Any(variable => string.Equals((string)variable.Key, name, StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrEmpty((string?)variable.Value));
}
