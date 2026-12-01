using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private void ValidateDeliveryLayout(
        ArtefactType type,
        ArtefactConfiguration cfg,
        string outputRoot,
        string stagingPath,
        string moduleName,
        string moduleVersion,
        string? preRelease,
        IReadOnlyList<RequiredModuleReference> requiredModules,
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

        var destinationComparison = ResolveDeliveryLayoutPathComparison(type, cfg, outputRoot);
        var copyPlan = ResolveDeliveryCopyPlan(cfg, stagingPath, outputRoot, information, delivery,
            includeScriptFolders, finalizedPayloadFiles, destinationComparison);
        var moduleDirectories = GetDeliveryModuleDirectories(cfg, moduleName, modulesRoot, requiredRoot, requiredModules);
        ValidateDeliveryModuleCollisions(type, outputRoot, copyPlan, moduleDirectories, stagingPath, destinationComparison);
        foreach (var entry in copyPlan)
            ValidateScriptDestinationDoesNotTraverseReparsePoint(entry.DestinationPath, outputRoot, "Delivery artefact files");
        ValidateScriptDestinationDoesNotTraverseReparsePoint(outputRoot, outputRoot, "Delivery artefact output");
        ValidateScriptDestinationDoesNotTraverseReparsePoint(modulesRoot, outputRoot, "Delivery module directory");
        ValidateScriptDestinationDoesNotTraverseReparsePoint(requiredRoot, outputRoot, "Delivery dependency directory");
    }

    private static StringComparison? ResolveDeliveryLayoutPathComparison(ArtefactType type, ArtefactConfiguration cfg, string outputRoot)
    {
        if (type == ArtefactType.Packed)
            return GetArtefactPathComparison(PackedArtefactsTemporaryRoot);
        // A cleared output directory is recreated under its parent and inherits the parent's case rules.
        if (type == ArtefactType.Unpacked && cfg.DoNotClear != true)
        {
            string root = outputRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return GetArtefactPathComparison(Path.GetDirectoryName(root) ?? outputRoot);
        }
        return null;
    }

    private static string PackedArtefactsTemporaryRoot => Path.Combine(Path.GetTempPath(), "PowerForge", "artefacts");

    private List<(string Path, string Setting, string Parent)> GetDeliveryModuleDirectories(
        ArtefactConfiguration cfg, string moduleName, string modulesRoot, string requiredRoot,
        IReadOnlyList<RequiredModuleReference> requiredModules)
    {
        var directories = new List<(string Path, string Setting, string Parent)>
        {
            (Path.Combine(modulesRoot, moduleName), "ModulesPath", modulesRoot)
        };
        if (cfg.RequiredModules.Enabled == true)
        {
            foreach (var module in FilterRequiredModulesForArtefact(requiredModules, cfg.RequiredModules.ExcludeModuleName, logExclusions: false))
                directories.Add((Path.Combine(requiredRoot, module.ModuleName.Trim()), "RequiredModulesPath", requiredRoot));
        }
        return directories;
    }

    private static void ValidateDeliveryModuleCollisions(
        ArtefactType type, string artefactRoot, IReadOnlyList<ModulePackageCopyEntry> copyPlan,
        IReadOnlyList<(string Path, string Setting, string Parent)> moduleDirectories, string stagingPath,
        StringComparison? newLayoutComparison = null)
    {
        // The parent can be shared, but each built or bundled module owns its entire directory.
        foreach (var entry in copyPlan)
        {
            foreach (var module in moduleDirectories)
            {
                if (!IsSameOrBelowPath(entry.DestinationPath, module.Path, newLayoutComparison) &&
                    !IsSameOrBelowPath(module.Path, entry.DestinationPath, newLayoutComparison))
                    continue;

                throw new InvalidOperationException(
                    $"Delivery file '{DisplayRelativeDeliveryPath(stagingPath, entry.SourcePath)}' would be copied to " +
                    $"'{DisplayRelativeDeliveryPath(artefactRoot, entry.DestinationPath)}' in the {type} artefact, " +
                    $"which conflicts with module directory '{DisplayRelativeDeliveryPath(artefactRoot, module.Path)}' " +
                    $"({module.Setting} '{DisplayRelativeDeliveryPath(artefactRoot, module.Parent)}'). " +
                    "Use DeliveryMappings to move this file, or set DeliveryPath to a separate delivery folder.");
            }
        }
    }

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
        ArtefactType type,
        string stagingPath,
        string destinationRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles)
        => ResolveDeliveryCopyPlan(cfg, stagingPath, destinationRoot, information, delivery,
                includeScriptFolders, finalizedPayloadFiles, ResolveDeliveryLayoutPathComparison(type, cfg, destinationRoot))
            .Select(entry => entry.DestinationPath).ToArray();

    private static IReadOnlyList<ModulePackageCopyEntry> ResolveDeliveryCopyPlan(
        ArtefactConfiguration cfg,
        string stagingPath,
        string destinationRoot,
        InformationConfiguration? information,
        DeliveryOptionsConfiguration? delivery,
        bool includeScriptFolders,
        IReadOnlyList<string>? finalizedPayloadFiles,
        StringComparison? destinationComparison = null)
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
            return ResolveMappedDeliveryCopyPlan(cfg.DeliveryMappings, internalsRoot, deliveryRoot, destinationRoot, files, destinationComparison);
        return CreateModulePackageCopyPlan(internalsRoot, deliveryRoot, files, destinationComparison);
    }

    private static void CopyDeliveryFiles(IReadOnlyList<ModulePackageCopyEntry> copyPlan, List<ArtefactCopyEntry> copied)
    {
        foreach (var entry in copyPlan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(entry.DestinationPath)!);
            File.Copy(entry.SourcePath, entry.DestinationPath, overwrite: true);
            copied.Add(new ArtefactCopyEntry(entry.SourcePath, entry.DestinationPath, isDirectory: false));
        }
    }
}
