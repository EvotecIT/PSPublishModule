using static PowerForge.ReleaseToolPlanner;

namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    internal static bool ShouldRunToolsForProgress(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request)
    {
        if (spec.Tools is null || request.ModuleOnly || request.PackagesOnly || request.AppleOnly)
            return false;

        var selectedTargets = NormalizeStrings(request.Targets);
        if (selectedTargets.Length == 0 || spec.AppleApps is null || request.SkipAppleApps || request.ToolsOnly)
            return true;

        var appleMatches = ResolveAppleTargetMatches(spec.AppleApps, selectedTargets);
        if (appleMatches.Length == 0)
            return true;

        string[] toolMatches;
        if (UsesDotNetToolWorkflow(spec.Tools))
        {
            ApplyDotNetPublishProfileOverride(spec.Tools);
            toolMatches = ResolveOptionalDotNetToolTargetMatches(spec.Tools.DotNetPublish, selectedTargets);
            if (toolMatches.Length == 0 &&
                DotNetToolsConfigExists(spec.Tools, request.ConfigPath) &&
                AppleTargetSelectionUsesNameOrScheme(spec.AppleApps, selectedTargets))
            {
                toolMatches = ResolveDotNetToolTargetMatches(
                    LoadDotNetToolsSpec(spec.Tools, request.ConfigPath).Spec,
                    selectedTargets);
            }
        }
        else
        {
            toolMatches = ResolveLegacyToolTargetMatches(spec.Tools, selectedTargets);
        }

        return ShouldRunSectionForTargets(selectedTargets, toolMatches, true, appleMatches);
    }

    internal static bool ShouldRunAppleAppsForProgress(
        PowerForgeReleaseSpec spec,
        PowerForgeReleaseRequest request)
    {
        if (spec.AppleApps is null ||
            request.SkipAppleApps ||
            request.ModuleOnly ||
            request.PackagesOnly ||
            request.ToolsOnly)
        {
            return false;
        }

        var selectedTargets = NormalizeStrings(request.Targets);
        return selectedTargets.Length == 0 || ResolveAppleTargetMatches(spec.AppleApps, selectedTargets).Length > 0;
    }
}
