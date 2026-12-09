namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    internal static DotNetPublishInstallerPlan? ResolveInstallerPlan(DotNetPublishPlan plan, string installerId)
    {
        return (plan.Installers ?? Array.Empty<DotNetPublishInstallerPlan>())
            .FirstOrDefault(entry => string.Equals(entry.Id, installerId, StringComparison.OrdinalIgnoreCase));
    }

    internal static string? ResolveInstallerSourceBundleId(
        DotNetPublishPlan plan,
        string installerId,
        string? stepBundleId)
    {
        if (!string.IsNullOrWhiteSpace(stepBundleId))
            return stepBundleId!.Trim();

        var installer = (plan.Installers ?? Array.Empty<DotNetPublishInstallerPlan>())
            .FirstOrDefault(entry => string.Equals(entry.Id, installerId, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(installer?.PrepareFromBundleId)
            ? null
            : installer!.PrepareFromBundleId!.Trim();
    }

    internal static DotNetPublishArtefactResult? ResolveInstallerSourceArtefact(
        IReadOnlyList<DotNetPublishArtefactResult> artefacts,
        string target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string? bundleId)
    {
        return (artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
            .LastOrDefault(a =>
                string.Equals(a.Target, target, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Framework, framework, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Runtime, runtime, StringComparison.OrdinalIgnoreCase)
                && a.Style == style
                && string.Equals(a.BundleId, bundleId, StringComparison.OrdinalIgnoreCase)
                && (bundleId is null
                    ? a.Category == DotNetPublishArtefactCategory.Publish
                    : a.Category == DotNetPublishArtefactCategory.Bundle));
    }
}
