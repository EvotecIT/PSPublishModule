using System.IO;

namespace PowerForge;

internal sealed class ModuleBuildWorkflowService
{
    private readonly Func<ModulePipelineSpec, ModulePipelinePlan> _planPipeline;
    private readonly Func<ModulePipelineSpec, ModulePipelinePlan, ModulePipelineResult> _runPipeline;
    private readonly Func<ModulePipelineSpec, ModulePipelinePlan, string, ModulePipelineResult>? _runInteractive;
    private readonly Action<ModulePipelineResult> _writeSummary;

    public ModuleBuildWorkflowService(
        ILogger logger,
        Func<ModulePipelineSpec, ModulePipelinePlan>? planPipeline = null,
        Func<ModulePipelineSpec, ModulePipelinePlan, ModulePipelineResult>? runPipeline = null,
        Func<ModulePipelineSpec, ModulePipelinePlan, string, ModulePipelineResult>? runInteractive = null,
        Action<ModulePipelineResult>? writeSummary = null)
    {
        if (logger is null)
            throw new ArgumentNullException(nameof(logger));

        _planPipeline = planPipeline ?? (spec => new ModulePipelineRunner(logger).Plan(spec));
        _runPipeline = runPipeline ?? ((spec, plan) => new ModulePipelineRunner(logger).Run(
            spec,
            plan,
            ModulePipelineProgressProtocol.CreateReporterFromEnvironment(plan)));
        _runInteractive = runInteractive;
        _writeSummary = writeSummary ?? (_ => { });
    }

    public ModulePipelineResult PrepareManifest(PowerForgeModuleMetadataRequest request)
    {
        var prepared = new ModuleBuildPreparationService().Prepare(new ModuleBuildPreparationRequest
        {
            ParameterSetName = "Config",
            ConfigPath = request.ConfigPath,
            ExpectedConfigurationHash = request.ExpectedConfigurationHash,
            RunMode = ConfigurationGateMode.Manifest,
            ModuleVersion = request.Version,
            StagingPath = request.StagingPath,
            NoSign = true,
            NoSignWasBound = true,
            SkipInstall = true,
            IncludeModulePublishing = false,
            IncludeProjectPackages = false,
            CurrentPath = Path.GetDirectoryName(request.ConfigPath)!,
            ResolvePath = Path.GetFullPath
        });
        prepared.PipelineSpec.Build.PreparedSourceManifestPath = request.PreparedManifestPath;
        var workflow = Execute(prepared, interactive: false, prepared.ConfigLabel);
        return workflow.Result ?? throw workflow.Error ?? new InvalidOperationException("Module manifest preparation failed.");
    }

    public ModuleBuildWorkflowResult Execute(ModuleBuildPreparedContext context, bool interactive, string configLabel)
    {
        if (context is null)
            throw new ArgumentNullException(nameof(context));
        if (context.PipelineSpec is null)
            throw new ArgumentException("Prepared pipeline spec is required.", nameof(context));

        ModulePipelinePlan? plan = null;
        var usedInteractiveView = false;

        try
        {
            plan = _planPipeline(context.PipelineSpec);
            usedInteractiveView = interactive && _runInteractive is not null;
            var result = usedInteractiveView
                ? _runInteractive!(context.PipelineSpec, plan, configLabel)
                : _runPipeline(context.PipelineSpec, plan);

            ModulePipelineProgressProtocol.ReportArtefactOutputsFromEnvironment(result.ArtefactResults);
            _writeSummary(result);
            return new ModuleBuildWorkflowResult
            {
                Succeeded = true,
                UsedInteractiveView = usedInteractiveView,
                Plan = plan,
                Result = result
            };
        }
        catch (Exception ex) when (plan is not null || ex is ReleasePreflightException)
        {
            var policyFailure = ex as ModulePipelineDiagnosticsPolicyException;
            var wrotePolicySummary = false;
            if (policyFailure is not null)
            {
                try
                {
                    _writeSummary(policyFailure.Result);
                    wrotePolicySummary = true;
                }
                catch
                {
                    wrotePolicySummary = false;
                }
            }

            return new ModuleBuildWorkflowResult
            {
                Succeeded = false,
                UsedInteractiveView = usedInteractiveView,
                WrotePolicySummary = wrotePolicySummary,
                Plan = plan,
                PolicyFailure = policyFailure,
                Error = ex
            };
        }
    }
}
