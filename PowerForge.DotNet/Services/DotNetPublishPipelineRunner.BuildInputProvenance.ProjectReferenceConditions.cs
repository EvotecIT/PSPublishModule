using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private static IReadOnlyDictionary<string, string> BuildTargetTimeConditionProperties(
        IReadOnlyDictionary<string, string> evaluatedProperties,
        IReadOnlyList<PreprocessedProjectPropertyDefinition> runtimePropertyDefinitions)
    {
        if (runtimePropertyDefinitions.Count == 0)
            return evaluatedProperties;

        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> property in evaluatedProperties)
            properties[property.Key] = property.Value;
        foreach (PreprocessedProjectPropertyDefinition definition in runtimePropertyDefinitions)
        {
            string propertyName = definition.Element.Name.LocalName;
            if (IsDefinitelyInactiveMsBuildElement(
                    definition.Element,
                    properties,
                    definition.DefiningProjectPath))
                continue;

            if (!IsDefinitelyActiveMsBuildElement(
                    definition.Element,
                    properties,
                    definition.DefiningProjectPath) ||
                !TryExpandTargetTimePropertyValue(definition.Element.Value, properties, out string? value))
            {
                properties.Remove(propertyName);
                continue;
            }

            properties[propertyName] = value!;
        }
        return properties;
    }

    private static bool TryExpandTargetTimePropertyValue(
        string value,
        IReadOnlyDictionary<string, string> properties,
        out string? expanded)
    {
        expanded = Regex.Replace(
            value,
            @"\$\(([A-Za-z_][A-Za-z0-9_.-]*)\)",
            match => properties.TryGetValue(match.Groups[1].Value, out string? propertyValue)
                ? propertyValue
                : match.Value,
            RegexOptions.CultureInvariant);
        if (expanded.IndexOf("$(", StringComparison.Ordinal) >= 0 ||
            expanded.IndexOf("@(", StringComparison.Ordinal) >= 0 ||
            expanded.IndexOf("%(", StringComparison.Ordinal) >= 0 ||
            !TryUnescapeMsBuildLiteral(expanded, out string? unescaped))
        {
            expanded = null;
            return false;
        }
        expanded = unescaped;
        return true;
    }

    private static IReadOnlyDictionary<string, string> ReadEvaluatedProjectReferenceConditionProperties(
        ProjectEvaluationRequest request,
        IReadOnlyCollection<string> propertyDefinitionPaths)
    {
        string[] propertyNames = ReadProjectReferenceConditionPropertyNames(
            propertyDefinitionPaths.Append(request.ProjectPath));
        return ReadEvaluatedProjectProperties(request, propertyNames);
    }

    private static IReadOnlyDictionary<string, string> ReadEvaluatedProjectProperties(
        ProjectEvaluationRequest request,
        IReadOnlyCollection<string> propertyNames)
    {
        if (propertyNames.Count == 0)
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var commonArguments = new List<string>
        {
            "msbuild",
            request.ProjectPath,
            "-nologo",
            "-verbosity:quiet"
        };
        if (request.Configuration is not null)
            commonArguments.Add("-p:Configuration=" + EscapeMsBuildPropertyValue(request.Configuration));
        if (request.HasExplicitTargetFramework)
            commonArguments.Add("-p:TargetFramework=" + EscapeMsBuildPropertyValue(request.TargetFramework));
        foreach (KeyValuePair<string, string> property in request.GlobalProperties.OrderBy(
                     entry => entry.Key,
                     StringComparer.OrdinalIgnoreCase))
        {
            if (property.Key.Equals("Configuration", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            commonArguments.Add("-p:" + property.Key + "=" + EscapeMsBuildPropertyValue(property.Value));
        }
        try
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] propertyBatch in BuildEvaluatedPropertyQueryBatches(
                         commonArguments,
                         propertyNames))
            {
                string[] arguments = commonArguments
                    .Concat(new[] { "-getProperty:MSBuildProjectFullPath" })
                    .Concat(propertyBatch.Select(propertyName => "-getProperty:" + propertyName))
                    .ToArray();
                var process = RunBuildInputEvaluationProcess(
                    "dotnet",
                    Path.GetDirectoryName(request.ProjectPath)!,
                    arguments,
                    request.EnvironmentVariables,
                    TimeSpan.FromMinutes(2));
                if (process.ExitCode != 0 || process.TimedOut)
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                int jsonStart = process.StdOut.IndexOf('{');
                int jsonEnd = process.StdOut.LastIndexOf('}');
                if (jsonStart < 0 || jsonEnd < jsonStart)
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                using JsonDocument document = JsonDocument.Parse(
                    process.StdOut.Substring(jsonStart, jsonEnd - jsonStart + 1));
                if (!document.RootElement.TryGetProperty("Properties", out JsonElement properties))
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (string propertyName in propertyBatch)
                {
                    string? value = ReadItemText(properties, propertyName);
                    if (value is not null)
                        result[propertyName] = value;
                }
            }
            return result;
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static string[][] BuildEvaluatedPropertyQueryBatches(
        IReadOnlyCollection<string> commonArguments,
        IEnumerable<string> propertyNames,
        int maximumCommandLength = 24000)
    {
        int commonLength = commonArguments.Sum(argument => argument.Length + 3) +
                           "-getProperty:MSBuildProjectFullPath".Length + 3;
        var batches = new List<string[]>();
        var current = new List<string>();
        int currentLength = commonLength;
        foreach (string propertyName in propertyNames
                     .Where(name => !string.IsNullOrWhiteSpace(name))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            int argumentLength = "-getProperty:".Length + propertyName.Length + 3;
            if (current.Count > 0 && currentLength + argumentLength > maximumCommandLength)
            {
                batches.Add(current.ToArray());
                current.Clear();
                currentLength = commonLength;
            }
            current.Add(propertyName);
            currentLength += argumentLength;
        }
        if (current.Count > 0)
            batches.Add(current.ToArray());
        return batches.ToArray();
    }

    private static void AddConditionPropertyNames(string condition, ISet<string> names)
    {
        foreach (Match match in Regex.Matches(
                     condition,
                     @"\$\(([A-Za-z_][A-Za-z0-9_.-]*)\)",
                     RegexOptions.CultureInvariant))
        {
            names.Add(match.Groups[1].Value);
        }
    }

    private static bool IsDefinitelyInactiveMsBuildElement(
        XElement element,
        IReadOnlyDictionary<string, string> evaluatedProperties,
        string? definingProjectPath = null)
    {
        foreach (XAttribute condition in element.AncestorsAndSelf()
                     .Select(candidate => candidate.Attribute("Condition"))
                     .OfType<XAttribute>())
        {
            string conditionValue = definingProjectPath is null
                ? condition.Value
                : ExpandMsBuildThisFileProperties(condition.Value, definingProjectPath);
            if (TryEvaluateSimpleMsBuildCondition(conditionValue, evaluatedProperties, out bool active) && !active)
                return true;
        }

        foreach (XElement branch in element.AncestorsAndSelf()
                     .Where(candidate =>
                         candidate.Name.LocalName.Equals("When", StringComparison.OrdinalIgnoreCase) ||
                         candidate.Name.LocalName.Equals("Otherwise", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (string whenCondition in branch.ElementsBeforeSelf()
                         .Where(candidate => candidate.Name.LocalName.Equals(
                             "When",
                             StringComparison.OrdinalIgnoreCase))
                         .Select(candidate => candidate.Attribute("Condition")?.Value)
                         .Where(value => !string.IsNullOrWhiteSpace(value))!)
            {
                string conditionValue = definingProjectPath is null
                    ? whenCondition
                    : ExpandMsBuildThisFileProperties(whenCondition, definingProjectPath);
                if (TryEvaluateSimpleMsBuildCondition(conditionValue, evaluatedProperties, out bool selected) && selected)
                    return true;
            }
        }

        return false;
    }

    private static bool IsDefinitelyActiveMsBuildElement(
        XElement element,
        IReadOnlyDictionary<string, string> evaluatedProperties,
        string? definingProjectPath = null)
    {
        foreach (XAttribute condition in element.AncestorsAndSelf()
                     .Select(candidate => candidate.Attribute("Condition"))
                     .OfType<XAttribute>())
        {
            string conditionValue = definingProjectPath is null
                ? condition.Value
                : ExpandMsBuildThisFileProperties(condition.Value, definingProjectPath);
            if (!TryEvaluateSimpleMsBuildCondition(conditionValue, evaluatedProperties, out bool active) ||
                !active)
            {
                return false;
            }
        }

        foreach (XElement branch in element.AncestorsAndSelf()
                     .Where(candidate =>
                         candidate.Name.LocalName.Equals("When", StringComparison.OrdinalIgnoreCase) ||
                         candidate.Name.LocalName.Equals("Otherwise", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (string whenCondition in branch.ElementsBeforeSelf()
                         .Where(candidate => candidate.Name.LocalName.Equals(
                             "When",
                             StringComparison.OrdinalIgnoreCase))
                         .Select(candidate => candidate.Attribute("Condition")?.Value)
                         .Where(value => !string.IsNullOrWhiteSpace(value))!)
            {
                string conditionValue = definingProjectPath is null
                    ? whenCondition
                    : ExpandMsBuildThisFileProperties(whenCondition, definingProjectPath);
                if (!TryEvaluateSimpleMsBuildCondition(conditionValue, evaluatedProperties, out bool selected) ||
                    selected)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryEvaluateSimpleMsBuildCondition(
        string condition,
        IReadOnlyDictionary<string, string> evaluatedProperties,
        out bool result)
    {
        string expanded = Regex.Replace(
            condition,
            @"\$\(([A-Za-z_][A-Za-z0-9_.-]*)\)",
            match => evaluatedProperties.TryGetValue(match.Groups[1].Value, out string? value)
                ? value
                : match.Value,
            RegexOptions.CultureInvariant);
        return TryEvaluateSimpleMsBuildBooleanExpression(expanded, out result);
    }
}
