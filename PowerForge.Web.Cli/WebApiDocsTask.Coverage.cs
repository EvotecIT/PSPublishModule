using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using PowerForge;
using PowerForge.Web;
using static PowerForge.Web.Cli.WebPipelineStepArgs;

namespace PowerForge.Web.Cli;

internal static partial class WebApiDocsTask
{
    internal static List<ApiDocsCoverageThreshold> GetApiDocsCoverageThresholds(JsonElement step)
    {
        var thresholds = new List<ApiDocsCoverageThreshold>();
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeSummaryPercent", "min-type-summary-percent", "types.summary.percent", "Type summary coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeRemarksPercent", "min-type-remarks-percent", "types.remarks.percent", "Type remarks coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeCodeExamplesPercent", "min-type-code-examples-percent", "types.codeExamples.percent", "Type code examples coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeRelatedContentPercent", "min-type-related-content-percent", "types.relatedContent.percent", "Type curated related-content coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minQuickStartRelatedContentPercent", "min-quick-start-related-content-percent", "types.quickStartRelatedContent.percent", "Quick start curated related-content coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minMemberSummaryPercent", "min-member-summary-percent", "members.summary.percent", "Member summary coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minMemberCodeExamplesPercent", "min-member-code-examples-percent", "members.codeExamples.percent", "Member code examples coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minMemberRelatedContentPercent", "min-member-related-content-percent", "members.relatedContent.percent", "Member curated related-content coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellSummaryPercent", "min-powershell-summary-percent", "powershell.summary.percent", "PowerShell command summary coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellRemarksPercent", "min-powershell-remarks-percent", "powershell.remarks.percent", "PowerShell command remarks coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellCodeExamplesPercent", "min-powershell-code-examples-percent", "powershell.codeExamples.percent", "PowerShell command code examples coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellAuthoredHelpCodeExamplesPercent", "min-powershell-authored-help-code-examples-percent", "powershell.authoredHelpCodeExamples.percent", "PowerShell authored-help code examples coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellImportedScriptCodeExamplesPercent", "min-powershell-imported-script-code-examples-percent", "powershell.importedScriptCodeExamples.percent", "PowerShell imported-script code examples coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellImportedScriptPlaybackMediaPercent", "min-powershell-imported-script-playback-media-percent", "powershell.importedScriptPlaybackMedia.percent", "PowerShell imported-script playback media coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellImportedScriptPlaybackMediaWithPosterPercent", "min-powershell-imported-script-playback-media-with-poster-percent", "powershell.importedScriptPlaybackMediaWithPoster.percent", "PowerShell imported-script playback media poster coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellParameterSummaryPercent", "min-powershell-parameter-summary-percent", "powershell.parameters.percent", "PowerShell parameter summary coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeSourcePathPercent", "min-type-source-path-percent", "source.types.path.percent", "Type source path coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minTypeSourceUrlPercent", "min-type-source-url-percent", "source.types.url.percent", "Type source URL coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minMemberSourcePathPercent", "min-member-source-path-percent", "source.members.path.percent", "Member source path coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minMemberSourceUrlPercent", "min-member-source-url-percent", "source.members.url.percent", "Member source URL coverage");
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellSourcePathPercent", "min-powershell-source-path-percent", "source.powershell.path.percent", "PowerShell command source path coverage", powerShellCommandMetric: true);
        AddCoverageMinPercentThreshold(thresholds, step, "minPowerShellSourceUrlPercent", "min-powershell-source-url-percent", "source.powershell.url.percent", "PowerShell command source URL coverage", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellGeneratedFallbackOnlyExamplePercent", "max-powershell-generated-fallback-only-example-percent", "powershell.generatedFallbackOnlyExamples.percent", "PowerShell generated-only fallback example percent", powerShellCommandMetric: true, formatAsPercent: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellGeneratedFallbackOnlyExampleCount", "max-powershell-generated-fallback-only-example-count", "powershell.generatedFallbackOnlyExamples.covered", "PowerShell generated-only fallback example count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellImportedScriptPlaybackMediaWithoutPosterCount", "max-powershell-imported-script-playback-media-without-poster-count", "powershell.importedScriptPlaybackMediaWithoutPoster.covered", "PowerShell imported-script playback media without poster count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellImportedScriptPlaybackMediaUnsupportedSidecarCount", "max-powershell-imported-script-playback-media-unsupported-sidecar-count", "powershell.importedScriptPlaybackMediaUnsupportedSidecars.covered", "PowerShell imported-script playback media with unsupported sidecars count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellImportedScriptPlaybackMediaOversizedAssetCount", "max-powershell-imported-script-playback-media-oversized-asset-count", "powershell.importedScriptPlaybackMediaOversizedAssets.covered", "PowerShell imported-script playback media with oversized assets count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellImportedScriptPlaybackMediaStaleAssetCount", "max-powershell-imported-script-playback-media-stale-asset-count", "powershell.importedScriptPlaybackMediaStaleAssets.covered", "PowerShell imported-script playback media with stale assets count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxQuickStartMissingRelatedContentCount", "max-quick-start-missing-related-content-count", "types.quickStartMissingRelatedContent.count", "Quick start types missing curated related content count");
        AddCoverageMaxThreshold(thresholds, step, "maxTypeSourceInvalidUrlCount", "max-type-source-invalid-url-count", "source.types.invalidUrl.count", "Type source invalid URL count");
        AddCoverageMaxThreshold(thresholds, step, "maxMemberSourceInvalidUrlCount", "max-member-source-invalid-url-count", "source.members.invalidUrl.count", "Member source invalid URL count");
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellSourceInvalidUrlCount", "max-powershell-source-invalid-url-count", "source.powershell.invalidUrl.count", "PowerShell command source invalid URL count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxTypeSourceUnresolvedTemplateCount", "max-type-source-unresolved-template-count", "source.types.unresolvedTemplateToken.count", "Type source unresolved template token count");
        AddCoverageMaxThreshold(thresholds, step, "maxMemberSourceUnresolvedTemplateCount", "max-member-source-unresolved-template-count", "source.members.unresolvedTemplateToken.count", "Member source unresolved template token count");
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellSourceUnresolvedTemplateCount", "max-powershell-source-unresolved-template-count", "source.powershell.unresolvedTemplateToken.count", "PowerShell command source unresolved template token count", powerShellCommandMetric: true);
        AddCoverageMaxThreshold(thresholds, step, "maxTypeSourceRepoMismatchHints", "max-type-source-repo-mismatch-hints", "source.types.repoMismatchHints.count", "Type source repo-mismatch hints");
        AddCoverageMaxThreshold(thresholds, step, "maxMemberSourceRepoMismatchHints", "max-member-source-repo-mismatch-hints", "source.members.repoMismatchHints.count", "Member source repo-mismatch hints");
        AddCoverageMaxThreshold(thresholds, step, "maxPowerShellSourceRepoMismatchHints", "max-powershell-source-repo-mismatch-hints", "source.powershell.repoMismatchHints.count", "PowerShell command source repo-mismatch hints", powerShellCommandMetric: true);
        return thresholds;
    }

    private static void AddCoverageMinPercentThreshold(
        List<ApiDocsCoverageThreshold> thresholds,
        JsonElement step,
        string primaryName,
        string aliasName,
        string metricPath,
        string label,
        bool powerShellCommandMetric = false)
    {
        var value = GetDouble(step, primaryName) ?? GetDouble(step, aliasName);
        if (!value.HasValue)
            return;

        if (value.Value is < 0 or > 100)
            throw new InvalidOperationException($"apidocs coverage threshold '{primaryName}' must be between 0 and 100.");

        thresholds.Add(new ApiDocsCoverageThreshold
        {
            Label = label,
            MetricPath = metricPath,
            TargetValue = value.Value,
            Comparison = ApiDocsCoverageComparison.Minimum,
            FormatAsPercent = true,
            SkipWhenNoPowerShellCommands = powerShellCommandMetric
        });
    }

    private static void AddCoverageMaxThreshold(
        List<ApiDocsCoverageThreshold> thresholds,
        JsonElement step,
        string primaryName,
        string aliasName,
        string metricPath,
        string label,
        bool powerShellCommandMetric = false,
        bool formatAsPercent = false)
    {
        var value = GetDouble(step, primaryName) ?? GetDouble(step, aliasName);
        if (!value.HasValue)
            return;

        if (value.Value < 0)
            throw new InvalidOperationException($"apidocs coverage threshold '{primaryName}' must be greater than or equal to 0.");
        if (formatAsPercent && value.Value > 100)
            throw new InvalidOperationException($"apidocs coverage threshold '{primaryName}' must be less than or equal to 100.");

        thresholds.Add(new ApiDocsCoverageThreshold
        {
            Label = label,
            MetricPath = metricPath,
            TargetValue = value.Value,
            Comparison = ApiDocsCoverageComparison.Maximum,
            FormatAsPercent = formatAsPercent,
            SkipWhenNoPowerShellCommands = powerShellCommandMetric
        });
    }

    internal static List<string> EvaluateApiDocsCoverageThresholds(
        string? coveragePath,
        IReadOnlyList<ApiDocsCoverageThreshold> thresholds,
        out string? headline)
    {
        headline = null;
        var failures = new List<string>();
        if (thresholds.Count == 0)
            return failures;

        if (string.IsNullOrWhiteSpace(coveragePath) || !File.Exists(coveragePath))
        {
            var message = "API docs coverage report not found; cannot evaluate coverage thresholds. Enable GenerateCoverageReport or set coverageReport path.";
            failures.Add(message);
            headline = message;
            return failures;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(coveragePath));
        var root = doc.RootElement;

        var commandCount = 0;
        if (TryGetJsonDoubleByPath(root, "powershell.commandCount", out var commandCountRaw))
            commandCount = (int)Math.Round(commandCountRaw);

        foreach (var threshold in thresholds)
        {
            if (threshold.SkipWhenNoPowerShellCommands && commandCount <= 0)
                continue;

            if (!TryGetJsonDoubleByPath(root, threshold.MetricPath, out var actual))
            {
                failures.Add($"{threshold.Label}: metric '{threshold.MetricPath}' is missing from coverage report.");
                continue;
            }

            if (threshold.Comparison == ApiDocsCoverageComparison.Minimum && actual + 0.0001 < threshold.TargetValue)
            {
                failures.Add($"{threshold.Label}: {FormatCoverageValue(actual, threshold.FormatAsPercent)} is below required {FormatCoverageValue(threshold.TargetValue, threshold.FormatAsPercent)}.");
            }
            else if (threshold.Comparison == ApiDocsCoverageComparison.Maximum && actual - threshold.TargetValue > 0.0001)
            {
                failures.Add($"{threshold.Label}: {FormatCoverageValue(actual, threshold.FormatAsPercent)} exceeds allowed {FormatCoverageValue(threshold.TargetValue, threshold.FormatAsPercent)}.");
            }
        }

        headline = failures.FirstOrDefault();
        return failures;
    }

    internal static string FormatCoverageValue(double value, bool asPercent)
    {
        return asPercent ? $"{value:0.##}%" : $"{value:0.##}";
    }

    internal static bool TryGetJsonDoubleByPath(JsonElement root, string path, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var current = root;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
                return false;
        }

        if (current.ValueKind == JsonValueKind.Number && current.TryGetDouble(out value))
            return true;
        if (current.ValueKind == JsonValueKind.String &&
            double.TryParse(current.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    internal sealed class ApiDocsCoverageThreshold
    {
        public string Label { get; init; } = string.Empty;
        public string MetricPath { get; init; } = string.Empty;
        public double TargetValue { get; init; }
        public ApiDocsCoverageComparison Comparison { get; init; } = ApiDocsCoverageComparison.Minimum;
        public bool FormatAsPercent { get; init; } = true;
        public bool SkipWhenNoPowerShellCommands { get; init; }
    }

    internal enum ApiDocsCoverageComparison
    {
        Minimum,
        Maximum
    }
}
