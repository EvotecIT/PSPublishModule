using System.Collections.Generic;

namespace PowerForge;

/// <summary>
/// Planned execution details computed from a <see cref="ModulePipelineSpec"/> and its configuration segments.
/// </summary>
public sealed class ModulePipelinePlan
{
    internal bool ReleaseCheckpoint { get; set; }
    internal bool UseLocalVersioning { get; set; }
    internal string? SourceRevision { get; set; }
    internal bool SourceDirty { get; set; }
    internal bool RequireCleanReleaseSource { get; set; }
    internal bool RequireReleaseSourceUnchanged { get; set; }
    internal bool GenerateReleaseProvenance { get; set; }
    internal string? SourceRepositoryUrl { get; set; }
    internal string[] SourceInputPaths { get; set; } = Array.Empty<string>();
    internal string[] SourceRootPaths { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Module name resolved for the pipeline.
    /// </summary>
    public string ModuleName { get; }

    /// <summary>
    /// Source/project root directory used for staging.
    /// </summary>
    public string ProjectRoot { get; }

    /// <summary>
    /// Git commit captured before build execution, when the source is a Git checkout.
    /// This is source context; working-tree changes and build-owned version updates may also be included.
    /// </summary>
    public string? SourceCommitSha { get; internal set; }

    /// <summary>
    /// Version input provided by configuration (can be an X-pattern like <c>2.0.X</c>).
    /// </summary>
    public string ExpectedVersion { get; }

    /// <summary>
    /// Resolved version after stepping.
    /// </summary>
    public string ResolvedVersion { get; internal set; }

    /// <summary>
    /// Optional prerelease tag (used for token replacements).
    /// </summary>
    public string? PreRelease { get; internal set; }

    /// <summary>
    /// Manifest configuration resolved from <c>Manifest</c> segments (last-wins).
    /// </summary>
    public ManifestConfiguration? Manifest { get; }

    /// <summary>
    /// Final build spec used by the module build pipeline staging step.
    /// </summary>
    public ModuleBuildSpec BuildSpec { get; }

    /// <summary>
    /// Resolved source .csproj path for the module's .NET project, even when build execution skips binary publish.
    /// </summary>
    public string? ResolvedCsprojPath { get; }

    /// <summary>
    /// When true, the pipeline updates the source .csproj version to the resolved module version before staging.
    /// </summary>
    public bool SyncNETProjectVersion { get; }

    /// <summary>
    /// Compatible PowerShell editions requested by configuration (used for manifest patching and install root derivation).
    /// </summary>
    public string[] CompatiblePSEditions { get; }

    /// <summary>
    /// Required module entries requested by configuration (used for manifest patching).
    /// </summary>
    public RequiredModuleReference[] RequiredModules { get; }

    /// <summary>
    /// External module dependencies (PSData.ExternalModuleDependencies).
    /// </summary>
    public string[] ExternalModuleDependencies { get; }

    /// <summary>
    /// Required modules that should be packaged into artefacts when enabled (excludes ExternalModule dependencies).
    /// </summary>
    public RequiredModuleReference[] RequiredModulesForPackaging { get; }

    /// <summary>
    /// Module dependencies bundled under Internals/Modules and imported explicitly by path.
    /// </summary>
    public RequiredModuleReference[] EmbeddedModules { get; }

    /// <summary>
    /// Optional information configuration (include/exclude patterns) used for artefact packaging.
    /// </summary>
    public InformationConfiguration? Information { get; }

    /// <summary>
    /// Optional documentation configuration (docs folder + readme path).       
    /// </summary>
    public DocumentationConfiguration? Documentation { get; }

    /// <summary>
    /// Optional delivery metadata configuration (Internals bundle information and generated install/update commands).
    /// </summary>
    public DeliveryOptionsConfiguration? Delivery { get; }

    /// <summary>
    /// Optional documentation build configuration (enable/clean/tool).
    /// </summary>
    public BuildDocumentationConfiguration? DocumentationBuild { get; }

    /// <summary>
    /// Optional compatibility validation settings.
    /// </summary>
    public CompatibilitySettings? CompatibilitySettings { get; }

    /// <summary>
    /// Optional file consistency validation settings.
    /// </summary>
    public FileConsistencySettings? FileConsistencySettings { get; }

    /// <summary>
    /// Optional module validation settings.
    /// </summary>
    public ModuleValidationSettings? ValidationSettings { get; }

    /// <summary>
    /// Optional formatting configuration.
    /// </summary>
    public ConfigurationFormattingSegment? Formatting { get; }

    /// <summary>
    /// Optional import-modules configuration (self/required modules).
    /// </summary>
    public ImportModulesConfiguration? ImportModules { get; }

    /// <summary>
    /// Placeholder replacement entries applied to the merged PSM1.
    /// </summary>
    public PlaceHolderReplacement[] PlaceHolders { get; }

    /// <summary>
    /// Placeholder options (skip built-in replacements).
    /// </summary>
    public PlaceHolderOptionConfiguration? PlaceHolderOption { get; }

    /// <summary>
    /// Command module dependencies to write into the manifest.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> CommandModuleDependencies { get; }

    /// <summary>
    /// TestsAfterMerge configurations to execute.
    /// </summary>
    public TestConfiguration[] TestsAfterMerge { get; }

    /// <summary>
    /// Lifecycle actions to execute at stable pipeline context points.
    /// </summary>
    public ConfigurationActionSegment[] Actions { get; }

    /// <summary>
    /// External asset bundles prepared before source staging.
    /// </summary>
    public ConfigurationExternalAssetSegment[] ExternalAssets { get; }

    /// <summary>
    /// Apple app release targets to prepare before staging the build.
    /// </summary>
    public ConfigurationAppleAppSegment[] AppleApps { get; }

    /// <summary>
    /// Xcode project version updates to apply before staging the build.
    /// </summary>
    public ConfigurationXcodeProjectVersionSegment[] XcodeProjectVersions { get; }

    /// <summary>
    /// Existing project-build JSON package lanes coordinated by the module pipeline.
    /// </summary>
    public ConfigurationProjectBuildSegment[] ProjectBuilds { get; }

    /// <summary>
    /// Inline package-build lanes coordinated by the module pipeline.
    /// </summary>
    public ConfigurationPackageBuildSegment[] PackageBuilds { get; }

    /// <summary>
    /// Optional repo-level release coordination settings.
    /// </summary>
    public ConfigurationReleaseSegment? Release { get; }

    internal ReleaseChangelogConfiguration? Changelog { get; set; }
    internal string[] ChangelogRecoveryPaths { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true, module sources should be merged into a single PSM1 (legacy: BuildModule.Merge).
    /// </summary>
    public bool MergeModule { get; }

    /// <summary>
    /// When true, merge missing functions from approved modules into the PSM1 (legacy: BuildModule.MergeMissing).
    /// </summary>
    public bool MergeMissing { get; }

    /// <summary>
    /// When true, skips legacy relative path normalization during merge.
    /// </summary>
    public bool DoNotAttemptToFixRelativePaths { get; }

    /// <summary>
    /// Approved module names that can be used as function donors during merge.
    /// </summary>
    public string[] ApprovedModules { get; }

    /// <summary>Concrete source policies used internally to resolve approved module donors.</summary>
    internal string[] HelperModules { get; set; } = Array.Empty<string>();
    internal ApprovedModuleResolution[] ApprovedModuleResolutions { get; set; } = Array.Empty<ApprovedModuleResolution>();

    /// <summary>Internal source policies for declared required and embedded module dependencies.</summary>
    internal ModuleDependencySourceResolution[] DependencySourceResolutions { get; set; } = Array.Empty<ModuleDependencySourceResolution>();

    /// <summary>
    /// Optional ModuleSkip configuration (ignored modules/functions when validating merge dependencies).
    /// </summary>
    public ModuleSkipConfiguration? ModuleSkip { get; }

    /// <summary>
    /// When true, code-signing is requested for the built module output (legacy: BuildModule.SignMerged).
    /// </summary>
    public bool SignModule { get; }

    /// <summary>
    /// Optional signing options (certificate selection and include/exclude patterns).
    /// </summary>
    public SigningOptionsConfiguration? Signing { get; }

    /// <summary>
    /// Publish configuration segments enabled for this pipeline run.
    /// </summary>
    public ConfigurationPublishSegment[] Publishes { get; }

    /// <summary>
    /// Optional high-level run gate that constrained this plan.
    /// </summary>
    public ConfigurationGateMode? GateMode { get; }

    /// <summary>
    /// Artefact configuration segments enabled for this pipeline run.
    /// </summary>
    public ConfigurationArtefactSegment[] Artefacts { get; }

    /// <summary>
    /// When true, installs the module after building.
    /// </summary>
    public bool InstallEnabled { get; }

    /// <summary>
    /// Installation strategy used when installing.
    /// </summary>
    public InstallationStrategy InstallStrategy { get; }

    /// <summary>
    /// Number of versions to keep per module root when installing.
    /// </summary>
    public int InstallKeepVersions { get; }

    /// <summary>
    /// Destination module roots used for install. When empty, defaults are used by the installer.
    /// </summary>
    public string[] InstallRoots { get; }

    /// <summary>
    /// Controls how legacy flat installs should be handled during install.
    /// </summary>
    public LegacyFlatModuleHandling InstallLegacyFlatHandling { get; }

    /// <summary>
    /// Version folder names that should be preserved during pruning.
    /// </summary>
    public string[] InstallPreserveVersions { get; }

    /// <summary>
    /// When true, installs missing module dependencies before running the build.
    /// </summary>
    public bool InstallMissingModules { get; }

    /// <summary>
    /// When true, forces dependency install even if already present.
    /// </summary>
    public bool InstallMissingModulesForce { get; }

    /// <summary>
    /// When true, allows prerelease versions during dependency installation.
    /// </summary>
    public bool InstallMissingModulesPrerelease { get; }

    /// <summary>
    /// Repository name to use when installing missing dependencies.
    /// </summary>
    public string? InstallMissingModulesRepository { get; }

    /// <summary>
    /// Credential used when installing missing dependencies.
    /// </summary>
    public RepositoryCredential? InstallMissingModulesCredential { get; }

    /// <summary>
    /// When true, the staging directory was generated by the pipeline (not explicitly provided).
    /// </summary>
    public bool StagingWasGenerated { get; }

    /// <summary>
    /// When true, the pipeline should delete the generated staging folder after a successful run.
    /// </summary>
    public bool DeleteGeneratedStagingAfterRun { get; }

    /// <summary>
    /// Creates a new plan instance.
    /// </summary>
    public ModulePipelinePlan(
        string moduleName,
        string projectRoot,
        string expectedVersion,
        string resolvedVersion,
        string? preRelease,
        ManifestConfiguration? manifest,
        ModuleBuildSpec buildSpec,
        string? resolvedCsprojPath,
        bool syncNETProjectVersion,
        string[] compatiblePSEditions,
        RequiredModuleReference[] requiredModules,
        string[] externalModuleDependencies,
        RequiredModuleReference[] requiredModulesForPackaging,
        InformationConfiguration? information,
        DocumentationConfiguration? documentation,
        DeliveryOptionsConfiguration? delivery,
        BuildDocumentationConfiguration? documentationBuild,
        CompatibilitySettings? compatibilitySettings,
        FileConsistencySettings? fileConsistencySettings,
        ModuleValidationSettings? validationSettings,
        ConfigurationFormattingSegment? formatting,
        ImportModulesConfiguration? importModules,
        PlaceHolderReplacement[] placeHolders,
        PlaceHolderOptionConfiguration? placeHolderOption,
        IReadOnlyDictionary<string, string[]> commandModuleDependencies,
        TestConfiguration[] testsAfterMerge,
        ConfigurationActionSegment[] actions,
        bool mergeModule,
        bool mergeMissing,
        bool doNotAttemptToFixRelativePaths,
        string[] approvedModules,
        ModuleSkipConfiguration? moduleSkip,
        bool signModule,
        SigningOptionsConfiguration? signing,
        ConfigurationPublishSegment[] publishes,
        ConfigurationArtefactSegment[] artefacts,
        bool installEnabled,
        InstallationStrategy installStrategy,
        int installKeepVersions,
        string[] installRoots,
        LegacyFlatModuleHandling installLegacyFlatHandling,
        string[] installPreserveVersions,
        bool installMissingModules,
        bool installMissingModulesForce,
        bool installMissingModulesPrerelease,
        string? installMissingModulesRepository,
        RepositoryCredential? installMissingModulesCredential,
        bool stagingWasGenerated,
        bool deleteGeneratedStagingAfterRun)
        : this(
            moduleName,
            projectRoot,
            expectedVersion,
            resolvedVersion,
            preRelease,
            manifest,
            buildSpec,
            resolvedCsprojPath,
            syncNETProjectVersion,
            compatiblePSEditions,
            requiredModules,
            externalModuleDependencies,
            requiredModulesForPackaging,
            information,
            documentation,
            delivery,
            documentationBuild,
            compatibilitySettings,
            fileConsistencySettings,
            validationSettings,
            formatting,
            importModules,
            placeHolders,
            placeHolderOption,
            commandModuleDependencies,
            testsAfterMerge,
            actions,
            Array.Empty<ConfigurationAppleAppSegment>(),
            Array.Empty<ConfigurationXcodeProjectVersionSegment>(),
            Array.Empty<ConfigurationProjectBuildSegment>(),
            Array.Empty<ConfigurationPackageBuildSegment>(),
            null,
            mergeModule,
            mergeMissing,
            doNotAttemptToFixRelativePaths,
            approvedModules,
            moduleSkip,
            signModule,
            signing,
            publishes,
            artefacts,
            installEnabled,
            installStrategy,
            installKeepVersions,
            installRoots,
            installLegacyFlatHandling,
            installPreserveVersions,
            installMissingModules,
            installMissingModulesForce,
            installMissingModulesPrerelease,
            installMissingModulesRepository,
            installMissingModulesCredential,
            stagingWasGenerated,
            deleteGeneratedStagingAfterRun,
            gateMode: null)
    {
    }

    /// <summary>
    /// Creates a new plan instance.
    /// </summary>
    public ModulePipelinePlan(
        string moduleName,
        string projectRoot,
        string expectedVersion,
        string resolvedVersion,
        string? preRelease,
        ManifestConfiguration? manifest,
        ModuleBuildSpec buildSpec,
        string? resolvedCsprojPath,
        bool syncNETProjectVersion,
        string[] compatiblePSEditions,
        RequiredModuleReference[] requiredModules,
        string[] externalModuleDependencies,
        RequiredModuleReference[] requiredModulesForPackaging,
        InformationConfiguration? information,
        DocumentationConfiguration? documentation,
        DeliveryOptionsConfiguration? delivery,
        BuildDocumentationConfiguration? documentationBuild,
        CompatibilitySettings? compatibilitySettings,
        FileConsistencySettings? fileConsistencySettings,
        ModuleValidationSettings? validationSettings,
        ConfigurationFormattingSegment? formatting,
        ImportModulesConfiguration? importModules,
        PlaceHolderReplacement[] placeHolders,
        PlaceHolderOptionConfiguration? placeHolderOption,
        IReadOnlyDictionary<string, string[]> commandModuleDependencies,
        TestConfiguration[] testsAfterMerge,
        ConfigurationActionSegment[] actions,
        ConfigurationAppleAppSegment[] appleApps,
        ConfigurationXcodeProjectVersionSegment[] xcodeProjectVersions,
        ConfigurationProjectBuildSegment[] projectBuilds,
        ConfigurationPackageBuildSegment[] packageBuilds,
        ConfigurationReleaseSegment? release,
        bool mergeModule,
        bool mergeMissing,
        bool doNotAttemptToFixRelativePaths,
        string[] approvedModules,
        ModuleSkipConfiguration? moduleSkip,
        bool signModule,
        SigningOptionsConfiguration? signing,
        ConfigurationPublishSegment[] publishes,
        ConfigurationArtefactSegment[] artefacts,
        bool installEnabled,
        InstallationStrategy installStrategy,
        int installKeepVersions,
        string[] installRoots,
        LegacyFlatModuleHandling installLegacyFlatHandling,
        string[] installPreserveVersions,
        bool installMissingModules,
        bool installMissingModulesForce,
        bool installMissingModulesPrerelease,
        string? installMissingModulesRepository,
        RepositoryCredential? installMissingModulesCredential,
        bool stagingWasGenerated,
        bool deleteGeneratedStagingAfterRun)
        : this(
            moduleName,
            projectRoot,
            expectedVersion,
            resolvedVersion,
            preRelease,
            manifest,
            buildSpec,
            resolvedCsprojPath,
            syncNETProjectVersion,
            compatiblePSEditions,
            requiredModules,
            externalModuleDependencies,
            requiredModulesForPackaging,
            information,
            documentation,
            delivery,
            documentationBuild,
            compatibilitySettings,
            fileConsistencySettings,
            validationSettings,
            formatting,
            importModules,
            placeHolders,
            placeHolderOption,
            commandModuleDependencies,
            testsAfterMerge,
            actions,
            appleApps,
            xcodeProjectVersions,
            projectBuilds,
            packageBuilds,
            release,
            mergeModule,
            mergeMissing,
            doNotAttemptToFixRelativePaths,
            approvedModules,
            moduleSkip,
            signModule,
            signing,
            publishes,
            artefacts,
            installEnabled,
            installStrategy,
            installKeepVersions,
            installRoots,
            installLegacyFlatHandling,
            installPreserveVersions,
            installMissingModules,
            installMissingModulesForce,
            installMissingModulesPrerelease,
            installMissingModulesRepository,
            installMissingModulesCredential,
            stagingWasGenerated,
            deleteGeneratedStagingAfterRun,
            embeddedModules: null,
            gateMode: null)
    {
    }

    /// <summary>
    /// Creates a new plan instance.
    /// </summary>
    public ModulePipelinePlan(
        string moduleName,
        string projectRoot,
        string expectedVersion,
        string resolvedVersion,
        string? preRelease,
        ManifestConfiguration? manifest,
        ModuleBuildSpec buildSpec,
        string? resolvedCsprojPath,
        bool syncNETProjectVersion,
        string[] compatiblePSEditions,
        RequiredModuleReference[] requiredModules,
        string[] externalModuleDependencies,
        RequiredModuleReference[] requiredModulesForPackaging,
        InformationConfiguration? information,
        DocumentationConfiguration? documentation,
        DeliveryOptionsConfiguration? delivery,
        BuildDocumentationConfiguration? documentationBuild,
        CompatibilitySettings? compatibilitySettings,
        FileConsistencySettings? fileConsistencySettings,
        ModuleValidationSettings? validationSettings,
        ConfigurationFormattingSegment? formatting,
        ImportModulesConfiguration? importModules,
        PlaceHolderReplacement[] placeHolders,
        PlaceHolderOptionConfiguration? placeHolderOption,
        IReadOnlyDictionary<string, string[]> commandModuleDependencies,
        TestConfiguration[] testsAfterMerge,
        ConfigurationActionSegment[] actions,
        ConfigurationAppleAppSegment[] appleApps,
        ConfigurationXcodeProjectVersionSegment[] xcodeProjectVersions,
        ConfigurationProjectBuildSegment[] projectBuilds,
        ConfigurationPackageBuildSegment[] packageBuilds,
        ConfigurationReleaseSegment? release,
        bool mergeModule,
        bool mergeMissing,
        bool doNotAttemptToFixRelativePaths,
        string[] approvedModules,
        ModuleSkipConfiguration? moduleSkip,
        bool signModule,
        SigningOptionsConfiguration? signing,
        ConfigurationPublishSegment[] publishes,
        ConfigurationArtefactSegment[] artefacts,
        bool installEnabled,
        InstallationStrategy installStrategy,
        int installKeepVersions,
        string[] installRoots,
        LegacyFlatModuleHandling installLegacyFlatHandling,
        string[] installPreserveVersions,
        bool installMissingModules,
        bool installMissingModulesForce,
        bool installMissingModulesPrerelease,
        string? installMissingModulesRepository,
        RepositoryCredential? installMissingModulesCredential,
        bool stagingWasGenerated,
        bool deleteGeneratedStagingAfterRun,
        RequiredModuleReference[]? embeddedModules = null,
        ConfigurationGateMode? gateMode = null,
        ConfigurationExternalAssetSegment[]? externalAssets = null)
    {
        ModuleName = moduleName;
        ProjectRoot = projectRoot;
        ExpectedVersion = expectedVersion;
        ResolvedVersion = resolvedVersion;
        PreRelease = preRelease;
        Manifest = manifest;
        BuildSpec = buildSpec;
        ResolvedCsprojPath = resolvedCsprojPath;
        SyncNETProjectVersion = syncNETProjectVersion;
        CompatiblePSEditions = compatiblePSEditions;
        RequiredModules = requiredModules;
        ExternalModuleDependencies = externalModuleDependencies ?? Array.Empty<string>();
        RequiredModulesForPackaging = requiredModulesForPackaging;
        EmbeddedModules = embeddedModules ?? Array.Empty<RequiredModuleReference>();
        Information = information;
        Documentation = documentation;
        Delivery = delivery;
        DocumentationBuild = documentationBuild;
        CompatibilitySettings = compatibilitySettings;
        FileConsistencySettings = fileConsistencySettings;
        ValidationSettings = validationSettings;
        Formatting = formatting;
        ImportModules = importModules;
        PlaceHolders = placeHolders ?? Array.Empty<PlaceHolderReplacement>();
        PlaceHolderOption = placeHolderOption;
        CommandModuleDependencies = commandModuleDependencies ?? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        TestsAfterMerge = testsAfterMerge ?? Array.Empty<TestConfiguration>();
        Actions = actions ?? Array.Empty<ConfigurationActionSegment>();
        ExternalAssets = externalAssets ?? Array.Empty<ConfigurationExternalAssetSegment>();
        AppleApps = appleApps ?? Array.Empty<ConfigurationAppleAppSegment>();
        XcodeProjectVersions = xcodeProjectVersions ?? Array.Empty<ConfigurationXcodeProjectVersionSegment>();
        ProjectBuilds = projectBuilds ?? Array.Empty<ConfigurationProjectBuildSegment>();
        PackageBuilds = packageBuilds ?? Array.Empty<ConfigurationPackageBuildSegment>();
        Release = release;
        MergeModule = mergeModule;
        MergeMissing = mergeMissing;
        DoNotAttemptToFixRelativePaths = doNotAttemptToFixRelativePaths;
        ApprovedModules = approvedModules ?? Array.Empty<string>();
        ModuleSkip = moduleSkip;
        SignModule = signModule;
        Signing = signing;
        Publishes = publishes ?? Array.Empty<ConfigurationPublishSegment>();
        GateMode = gateMode;
        Artefacts = artefacts;
        InstallEnabled = installEnabled;
        InstallStrategy = installStrategy;
        InstallKeepVersions = installKeepVersions;
        InstallRoots = installRoots;
        InstallLegacyFlatHandling = installLegacyFlatHandling;
        InstallPreserveVersions = installPreserveVersions ?? Array.Empty<string>();
        InstallMissingModules = installMissingModules;
        InstallMissingModulesForce = installMissingModulesForce;
        InstallMissingModulesPrerelease = installMissingModulesPrerelease;
        InstallMissingModulesRepository = installMissingModulesRepository;
        InstallMissingModulesCredential = installMissingModulesCredential;
        StagingWasGenerated = stagingWasGenerated;
        DeleteGeneratedStagingAfterRun = deleteGeneratedStagingAfterRun;
    }
}
