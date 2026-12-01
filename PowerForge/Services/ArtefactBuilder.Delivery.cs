using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private static void ValidateDeliveryLayout(
        ArtefactType type,
        ArtefactConfiguration cfg,
        string outputRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles)
    {
        if (!string.IsNullOrWhiteSpace(cfg.DeliveryPath) && cfg.Layout != ArtefactLayout.Delivery)
            throw new InvalidOperationException("DeliveryPath requires the Delivery layout.");
        if (cfg.DeliveryMappings is { Length: > 0 } && cfg.Layout != ArtefactLayout.Delivery)
            throw new InvalidOperationException("DeliveryMappings requires the Delivery layout.");
        if (cfg.Layout is null || cfg.Layout == ArtefactLayout.Module)
            return;
        if (cfg.Layout != ArtefactLayout.Delivery)
            throw new InvalidOperationException($"Unsupported artefact layout '{cfg.Layout}'.");
        if (type != ArtefactType.Packed && type != ArtefactType.Unpacked)
            throw new InvalidOperationException("Delivery layout is supported by Packed and Unpacked artefacts.");
        if (delivery?.Enable != true)
            throw new InvalidOperationException(
                "Delivery layout requires enabled delivery configuration. Enable New-ConfigurationDelivery (Delivery.Enable in JSON), or select the Module layout.");
        if (IsSameOrBelowPath(outputRoot, stagingPath) || IsSameOrBelowPath(stagingPath, outputRoot))
            throw new InvalidOperationException(
                $"Delivery artefact Path resolves to '{outputRoot}', which overlaps StagingPath '{stagingPath}'. " +
                "Choose an artefact Path outside staging that does not contain the staging directory.");

        // Both archive and folder bundles use relative module locations within their own root.
        ValidateDeliveryModulePath("RequiredModulesPath", cfg.RequiredModules.Path);
        ValidateDeliveryModulePath("ModulesPath", cfg.RequiredModules.ModulesPath);
        string requiredRoot = ArtefactLayoutPathResolver.ResolveRequiredModulesRootForUnpacked(
            cfg, outputRoot, moduleName, moduleVersion, preRelease);
        string modulesRoot = ArtefactLayoutPathResolver.ResolveModulesRootForUnpacked(
            cfg, outputRoot, requiredRoot, moduleName, moduleVersion, preRelease);
        ValidateResolvedDeliveryModulePath("RequiredModulesPath", cfg.RequiredModules.Path, requiredRoot, outputRoot);
        ValidateResolvedDeliveryModulePath("ModulesPath", cfg.RequiredModules.ModulesPath, modulesRoot, outputRoot);

        var copyPlan = ResolveDeliveryCopyPlan(cfg, stagingPath, outputRoot, information, delivery,
            includeScriptFolders, finalizedPayloadFiles);
        foreach (var entry in copyPlan)
        {
            // Delivery files must not overwrite the module or dependency namespace.
            bool conflictsWithModules = OverlapsDeliveryModulePath(entry.DestinationPath, modulesRoot);
            bool conflictsWithRequired = OverlapsDeliveryModulePath(entry.DestinationPath, requiredRoot);
            if (conflictsWithModules || conflictsWithRequired)
            {
                var reservedPaths = new List<string>(2);
                if (conflictsWithModules)
                    reservedPaths.Add($"ModulesPath '{DisplayRelativeDeliveryPath(outputRoot, modulesRoot)}'");
                if (conflictsWithRequired)
                    reservedPaths.Add($"RequiredModulesPath '{DisplayRelativeDeliveryPath(outputRoot, requiredRoot)}'");
                throw new InvalidOperationException(
                    $"Delivery file '{DisplayRelativeDeliveryPath(stagingPath, entry.SourcePath)}' would be copied to " +
                    $"'{DisplayRelativeDeliveryPath(outputRoot, entry.DestinationPath)}' in the {type} artefact, " +
                    $"which conflicts with the reserved {string.Join(" and ", reservedPaths)}. " +
                    "Set DeliveryPath to a separate folder for all delivery files, or use DeliveryMappings to give this file a different destination.");
            }
            ValidateScriptDestinationDoesNotTraverseReparsePoint(entry.DestinationPath, outputRoot, "Delivery artefact files");
        }
        ValidateScriptDestinationDoesNotTraverseReparsePoint(outputRoot, outputRoot, "Delivery artefact output");
        ValidateScriptDestinationDoesNotTraverseReparsePoint(modulesRoot, outputRoot, "Delivery module directory");
        ValidateScriptDestinationDoesNotTraverseReparsePoint(requiredRoot, outputRoot, "Delivery dependency directory");
    }

    private static bool OverlapsDeliveryModulePath(string file, string directory)
        => IsSameOrBelowPath(file, directory) || IsSameOrBelowPath(directory, file);

    private static string DisplayRelativeDeliveryPath(string root, string path)
        => FrameworkCompatibility.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static void ValidateDeliveryModulePath(string setting, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(PathValueResolver.NormalizeSeparators(path!)))
            throw new InvalidOperationException(
                $"Delivery {setting} '{path}' must be relative to the artefact root. Use a subdirectory such as 'Modules'.");
    }

    private static void ValidateResolvedDeliveryModulePath(string setting, string? path, string resolvedPath, string outputRoot)
    {
        if (!IsSameOrBelowPath(resolvedPath, outputRoot) ||
            string.Equals(Path.GetFullPath(resolvedPath), Path.GetFullPath(outputRoot), GetArtefactPathComparison(outputRoot)))
            throw new InvalidOperationException(
                $"Delivery {setting} '{path}' resolves to '{resolvedPath}'. It must name a subdirectory inside the artefact root '{outputRoot}'.");
    }

    internal static string[] ResolveDeliveryOutputPaths(
        ArtefactConfiguration cfg,
        string stagingPath,
        string destinationRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles)
        => ResolveDeliveryCopyPlan(cfg, stagingPath, destinationRoot, information, delivery,
                includeScriptFolders, finalizedPayloadFiles)
            .Select(entry => entry.DestinationPath).ToArray();

    private static IReadOnlyList<ModulePackageCopyEntry> ResolveDeliveryCopyPlan(
        ArtefactConfiguration cfg,
        string stagingPath,
        string destinationRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles)
    {
        if (cfg.Layout != ArtefactLayout.Delivery)
            return Array.Empty<ModulePackageCopyEntry>();

        string internalsPath = ArtefactLayoutPathResolver.NormalizeDeliveryInternalsPath(delivery?.InternalsPath);
        string internalsRoot = Path.GetFullPath(Path.Combine(stagingPath, PathValueResolver.NormalizeSeparators(internalsPath)));
        if (!IsSameOrBelowPath(internalsRoot, stagingPath) ||
            IsSameOrBelowPath(stagingPath, internalsRoot))
            throw new InvalidOperationException(
                $"Delivery InternalsPath '{internalsPath}' resolves to '{internalsRoot}'. It must name a subdirectory inside StagingPath '{stagingPath}'.");

        string[] files = ResolveModulePackageSourceFiles(stagingPath, information, delivery, includeScriptFolders, finalizedPayloadFiles)
            .Where(path => IsSameOrBelowPath(path, internalsRoot))
            .ToArray();
        if (files.Length == 0)
        {
            string detail = Directory.Exists(internalsRoot)
                ? "No files under that folder are in the finalized module package. Check staging exclusions and package file selection."
                : "That folder is missing from staging. Check InternalsPath and staging exclusions.";
            throw new InvalidOperationException(
                $"Delivery InternalsPath '{internalsPath}' resolves to '{internalsRoot}'. {detail}");
        }
        string deliveryRoot = ArtefactLayoutPathResolver.ResolveDeliveryRoot(cfg, destinationRoot);
        if (cfg.DeliveryMappings is { Length: > 0 })
            return ResolveMappedDeliveryCopyPlan(cfg.DeliveryMappings, internalsRoot, deliveryRoot, destinationRoot, files);
        return CreateModulePackageCopyPlan(internalsRoot, deliveryRoot, files);
    }

    private static void CopyDeliveryFiles(
        ArtefactConfiguration cfg,
        string stagingPath,
        string destinationRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles,
        List<ArtefactCopyEntry> copied)
    {
        foreach (var entry in ResolveDeliveryCopyPlan(cfg, stagingPath, destinationRoot, information, delivery,
                     includeScriptFolders, finalizedPayloadFiles))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(entry.DestinationPath)!);
            File.Copy(entry.SourcePath, entry.DestinationPath, overwrite: true);
            copied.Add(new ArtefactCopyEntry(entry.SourcePath, entry.DestinationPath, isDirectory: false));
        }
    }
}
