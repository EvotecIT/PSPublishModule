using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishStep CreateMsiPrepareStep(
        string projectRoot,
        string configuration,
        DotNetPublishInstallerPlan installer,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["installer"] = installer.Id,
            ["target"] = targetName,
            ["rid"] = combo.Runtime,
            ["framework"] = combo.Framework,
            ["style"] = combo.Style.ToString(),
            ["configuration"] = configuration
        };

        var stagingTemplate = string.IsNullOrWhiteSpace(installer.StagingPath)
            ? DefaultMsiPrepareStagingPathTemplate
            : installer.StagingPath!;
        var manifestTemplate = string.IsNullOrWhiteSpace(installer.ManifestPath)
            ? DefaultMsiPrepareManifestPathTemplate
            : installer.ManifestPath!;
        var harvestTemplate = string.IsNullOrWhiteSpace(installer.HarvestPath)
            ? DefaultMsiHarvestPathTemplate
            : installer.HarvestPath!;

        var stagingPath = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(stagingTemplate, tokens));
        var manifestPath = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(manifestTemplate, tokens));
        var harvestPath = installer.Harvest == DotNetPublishMsiHarvestMode.Auto
            ? DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(harvestTemplate, tokens))
            : null;
        var harvestDirectoryRefId = installer.Harvest == DotNetPublishMsiHarvestMode.Auto
            ? SanitizeWixIdentifier(
                string.IsNullOrWhiteSpace(installer.HarvestDirectoryRefId) ? "INSTALLFOLDER" : installer.HarvestDirectoryRefId!,
                "INSTALLFOLDER")
            : null;
        var defaultHarvestComponentGroupId = !string.IsNullOrWhiteSpace(installer.Authoring?.PayloadComponentGroupId)
            ? installer.Authoring!.PayloadComponentGroupId!
            : "Harvest_{installer}_{target}_{framework}_{rid}_{style}";
        var harvestComponentGroupId = installer.Harvest == DotNetPublishMsiHarvestMode.Auto
            ? SanitizeWixIdentifier(
                ApplyTemplate(
                    string.IsNullOrWhiteSpace(installer.HarvestComponentGroupId)
                        ? defaultHarvestComponentGroupId
                        : installer.HarvestComponentGroupId!,
                    tokens),
                "Harvest")
            : null;

        return new DotNetPublishStep
        {
            Key = $"msi.prepare:{installer.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.MsiPrepare,
            Title = "MSI prepare",
            InstallerId = installer.Id,
            BundleId = installer.PrepareFromBundleId,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            StagingPath = stagingPath,
            ManifestPath = manifestPath,
            HarvestPath = harvestPath,
            HarvestDirectoryRefId = harvestDirectoryRefId,
            HarvestComponentGroupId = harvestComponentGroupId,
            InstallerProjectPath = installer.InstallerProjectPath
        };
    }

    private static DotNetPublishStep CreateDebianPackageStep(
        string projectRoot,
        string configuration,
        DotNetPublishInstallerPlan installer,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        DotNetPublishDebianOptions debian = installer.Debian
            ?? throw new InvalidOperationException($"Debian installer '{installer.Id}' is missing package metadata.");
        string architecture = ResolveDebianArchitecture(combo.Runtime, debian.Architecture);
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["installer"] = installer.Id,
            ["target"] = targetName,
            ["rid"] = combo.Runtime,
            ["framework"] = combo.Framework,
            ["style"] = combo.Style.ToString(),
            ["configuration"] = configuration,
            ["version"] = debian.Version,
            ["package"] = debian.PackageName,
            ["architecture"] = architecture
        };
        string outputDirectoryTemplate = string.IsNullOrWhiteSpace(installer.OutputPath)
            ? Path.Combine("Artifacts", "DotNetPublish", "Installers", "{installer}", "{rid}")
            : installer.OutputPath!;
        string outputNameTemplate = string.IsNullOrWhiteSpace(installer.OutputName)
            ? "{package}_{version}_{architecture}.deb"
            : installer.OutputName!;
        string outputDirectory = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(outputDirectoryTemplate, tokens));
        string outputName = ApplyTemplate(outputNameTemplate, tokens);
        if (!outputName.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
            outputName += ".deb";
        if (!string.Equals(Path.GetFileName(outputName), outputName, StringComparison.Ordinal))
            throw new ArgumentException($"Debian installer '{installer.Id}' OutputName must be a file name, not a path.");

        return new DotNetPublishStep
        {
            Key = $"debian.package:{installer.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.DebianPackage,
            Title = "Build Debian package",
            InstallerId = installer.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            BundleId = installer.PrepareFromBundleId,
            InstallerOutputPath = Path.Combine(outputDirectory, outputName)
        };
    }

    private static DotNetPublishStep CreateMacAppPackageStep(
        string projectRoot,
        string configuration,
        DotNetPublishInstallerPlan installer,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        DotNetPublishMacAppOptions macApp = installer.MacApp
            ?? throw new InvalidOperationException($"MacApp installer '{installer.Id}' is missing package metadata.");
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["installer"] = installer.Id,
            ["target"] = targetName,
            ["rid"] = combo.Runtime,
            ["framework"] = combo.Framework,
            ["style"] = combo.Style.ToString(),
            ["configuration"] = configuration,
            ["version"] = macApp.Version,
            ["bundle"] = macApp.BundleName
        };
        string outputDirectoryTemplate = string.IsNullOrWhiteSpace(installer.OutputPath)
            ? Path.Combine("Artifacts", "DotNetPublish", "Installers", "{installer}", "{rid}")
            : installer.OutputPath!;
        string outputNameTemplate = string.IsNullOrWhiteSpace(installer.OutputName)
            ? "{bundle}-{version}-{rid}" + (macApp.AppStore ? ".pkg" : ".zip")
            : installer.OutputName!;
        string outputDirectory = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(outputDirectoryTemplate, tokens));
        string outputName = ApplyTemplate(outputNameTemplate, tokens);
        if (macApp.AppStore && !outputName.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Mac App Store installer '{installer.Id}' OutputName must end in .pkg.");
        if (!macApp.AppStore && !outputName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            outputName += ".zip";
        if (!string.Equals(Path.GetFileName(outputName), outputName, StringComparison.Ordinal))
            throw new ArgumentException($"MacApp installer '{installer.Id}' OutputName must be a file name, not a path.");

        return new DotNetPublishStep
        {
            Key = $"macapp.package:{installer.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.MacAppPackage,
            Title = "Build macOS app bundle",
            InstallerId = installer.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            BundleId = installer.PrepareFromBundleId,
            InstallerOutputPath = Path.Combine(outputDirectory, outputName)
        };
    }

    internal static string ResolveDebianArchitecture(string runtime, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured!.Trim();
        if (runtime.Equals("linux-x64", StringComparison.OrdinalIgnoreCase))
            return "amd64";
        if (runtime.Equals("linux-arm64", StringComparison.OrdinalIgnoreCase))
            return "arm64";
        if (runtime.Equals("linux-arm", StringComparison.OrdinalIgnoreCase))
            return "armhf";
        throw new ArgumentException($"Runtime '{runtime}' has no default Debian architecture; configure Debian.Architecture explicitly.");
    }

    private static DotNetPublishStep? CreateMsiBuildStep(
        DotNetPublishInstallerPlan installer,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        if (string.IsNullOrWhiteSpace(installer.InstallerProjectPath) && installer.Authoring is null)
            return null;

        return new DotNetPublishStep
        {
            Key = $"msi.build:{installer.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.MsiBuild,
            Title = "MSI build",
            InstallerId = installer.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            InstallerProjectPath = installer.InstallerProjectPath
        };
    }

    private static DotNetPublishStep? CreateMsiSignStep(
        DotNetPublishInstallerPlan installer,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        if (installer.Sign?.Enabled != true)
            return null;

        return new DotNetPublishStep
        {
            Key = $"msi.sign:{installer.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.MsiSign,
            Title = "MSI sign",
            InstallerId = installer.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style
        };
    }

    private static DotNetPublishStep CreateStorePackageStep(
        string projectRoot,
        string configuration,
        DotNetPublishStorePackagePlan storePackage,
        string targetName,
        DotNetPublishTargetCombination combo)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["storePackage"] = storePackage.Id,
            ["target"] = targetName,
            ["rid"] = combo.Runtime,
            ["framework"] = combo.Framework,
            ["style"] = combo.Style.ToString(),
            ["configuration"] = configuration
        };

        var outputTemplate = string.IsNullOrWhiteSpace(storePackage.OutputPath)
            ? DefaultStorePackageOutputPathTemplate
            : storePackage.OutputPath!;
        var outputPath = DotNetPublishPaths.ResolvePath(projectRoot, ApplyTemplate(outputTemplate, tokens));

        return new DotNetPublishStep
        {
            Key = $"store.package:{storePackage.Id}:{targetName}:{combo.Framework}:{combo.Runtime}:{combo.Style}",
            Kind = DotNetPublishStepKind.StorePackage,
            Title = "Store package",
            StorePackageId = storePackage.Id,
            TargetName = targetName,
            Framework = combo.Framework,
            Runtime = combo.Runtime,
            Style = combo.Style,
            StorePackageProjectPath = storePackage.PackagingProjectPath,
            StorePackageOutputPath = outputPath
        };
    }
}
