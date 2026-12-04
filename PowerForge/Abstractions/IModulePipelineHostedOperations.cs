using System.Collections.Generic;

namespace PowerForge;

internal interface IModulePipelineHostedOperations
{
    IReadOnlyList<ModuleDependencyInstallResult> EnsureDependenciesInstalled(
        ModuleDependency[] dependencies,
        ModuleSkipConfiguration? skipModules,
        bool force,
        string? repository,
        RepositoryCredential? credential,
        bool prerelease);

    DocumentationBuildResult BuildDocumentation(
        string moduleName,
        string stagingPath,
        string moduleManifestPath,
        DocumentationConfiguration documentation,
        BuildDocumentationConfiguration buildDocumentation,
        IModulePipelineProgressReporter progress,
        ModulePipelineStep? extractStep,
        ModulePipelineStep? writeStep,
        ModulePipelineStep? externalHelpStep);

    ModuleValidationReport ValidateModule(ModuleValidationSpec spec);

    void EnsureBinaryDependenciesValid(string moduleRoot, string powerShellEdition, string? modulePath, string? validationTarget, IReadOnlyDictionary<string, string[]>? optionalDependencies = null);

    ModuleTestSuiteResult RunModuleTestSuite(ModuleTestSuiteSpec spec);

    ModulePublishResult PublishModule(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        ModuleBuildResult buildResult,
        IReadOnlyList<ArtefactBuildResult> artefactResults,
        bool includeScriptFolders,
        Action? remotePublishAttempted,
        Action? remoteSideEffectObserved,
        Action<string, string>? finalizeRepositoryModule,
        IGitHubReleaseProgressReporter? gitHubProgress,
        Action<RepositoryPublishDiagnosticException>? uploadFailed = null,
        Action<string?>? galleryPayloadPrepared = null);

    ModulePipelineActionResult RunAction(
        ModulePipelineActionConfiguration action,
        ModulePipelineActionContext context,
        string contextPath,
        string projectRoot);

    void ValidateModuleImports(
        string manifestPath,
        ImportModuleEntry[] modules,
        bool importRequired,
        bool importSelf,
        bool verbose,
        ModuleImportValidationTarget[] targets,
        Action<string>? outputLineReceived = null);

    ModuleSigningResult SignModuleOutput(
        string moduleName,
        string rootPath,
        string[] packageFilePaths,
        string[] includePatterns,
        string[] excludeSubstrings,
        SigningOptionsConfiguration signing,
        Action<int, int, string>? progress = null);
}

internal interface IModulePipelinePublishPreflightOperations
{
    ModulePublishVersionPreflightResult ValidateModulePublishVersion(
        PublishConfiguration publish,
        ModulePipelinePlan plan,
        bool allowExistingExactVersion);
}

internal interface IModulePipelineSigningPreflightOperations
{
    void ValidateSigningCertificate(SigningOptionsConfiguration signing);
}

internal enum ModulePublishVersionPreflightResult
{
    Available,
    AlreadyPublished,
    AlreadyPublishedInPublicGallery,
    AlreadyPublishedWithoutVerifiedEndpoint
}
