namespace PowerForge;

/// <summary>
/// Resolves required, approved and embedded module dependencies for <see cref="ModulePipelineRunner"/>,
/// installs build and feature tool dependencies, and analyzes binary conflicts between required modules.
/// </summary>
internal sealed partial class ModuleDependencyResolver
{
    private readonly ILogger _logger;
    private readonly IPowerShellRunner _powerShellRunner;
    private readonly IModuleDependencyMetadataProvider _moduleDependencyMetadataProvider;
    private readonly IModulePipelineHostedOperations _hostedOperations;

    internal ModuleDependencyResolver(
        ILogger logger,
        IPowerShellRunner powerShellRunner,
        IModuleDependencyMetadataProvider moduleDependencyMetadataProvider,
        IModulePipelineHostedOperations hostedOperations)
    {
        _logger = logger;
        _powerShellRunner = powerShellRunner;
        _moduleDependencyMetadataProvider = moduleDependencyMetadataProvider;
        _hostedOperations = hostedOperations;
    }
}
