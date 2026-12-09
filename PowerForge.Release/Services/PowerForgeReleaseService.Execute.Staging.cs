namespace PowerForge;

internal sealed partial class PowerForgeReleaseService
{
    /// <summary>Starts the deferred Apple archive checkpoint. Returns false when the release must stop.</summary>
    private bool StartDeferredAppleCheckpoint(ReleaseExecutionContext context)
    {
        var request = context.Request;
        var spec = context.Spec;
        var result = context.Result;
        var explicitAppleAction = context.ExplicitAppleAction;
        var applePlan = context.ApplePlan;

        var deferConfiguredAppleMutation = applePlan is not null &&
                                           !request.PlanOnly &&
                                           !request.ValidateOnly &&
                                           !request.CheckpointAppleApps &&
                                           !explicitAppleAction &&
                                           HasAfterStagingValidation(spec, result) &&
                                           AppleReleaseCoordinator.HasConfiguredAppleRemoteMutation(applePlan);
        PowerForgeAppleAppReleaseResult[]? deferredAppleCheckpointResults = null;
        string? deferredApplePlanSha256 = null;
        var deferredAppleCheckpointStarted = false;
        if (deferConfiguredAppleMutation && applePlan!.Archive)
        {
            deferredAppleCheckpointStarted = true;
            if (!_apple.BeginDeferredAppleArchiveCheckpoint(applePlan, request, result))
                return false;

            deferredAppleCheckpointResults = result.AppleApps;
            deferredApplePlanSha256 = result.AppleReceipt?.PlanSha256 ?? throw new InvalidOperationException(
                "The deferred Apple archive checkpoint did not produce an exact approved plan SHA-256.");
        }

        context.DeferConfiguredAppleMutation = deferConfiguredAppleMutation;
        context.DeferredAppleCheckpointResults = deferredAppleCheckpointResults;
        context.DeferredApplePlanSha256 = deferredApplePlanSha256;
        context.DeferredAppleCheckpointStarted = deferredAppleCheckpointStarted;
        return true;
    }

    /// <summary>Runs the Apple release plan when its remote mutation is not deferred. Returns false when the release must stop.</summary>
    private bool RunReleaseApplePlan(ReleaseExecutionContext context)
    {
        var request = context.Request;
        var result = context.Result;
        var applePlan = context.ApplePlan;
        var deferConfiguredAppleMutation = context.DeferConfiguredAppleMutation;

        if (applePlan is not null &&
            !request.PlanOnly &&
            !request.ValidateOnly &&
            (!request.CheckpointAppleApps || applePlan.Archive) &&
            !deferConfiguredAppleMutation &&
            !_apple.ExecuteAppleReleasePlan(
                applePlan,
                request,
                result,
                checkpointAppleApps: request.CheckpointAppleApps || deferConfiguredAppleMutation))
        {
            return false;
        }

        return true;
    }

    /// <summary>Stages the release outputs and runs after-staging validation. Returns false when the release must stop.</summary>
    private bool StageReleaseOutputs(ReleaseExecutionContext context)
    {
        var spec = context.Spec;
        var request = context.Request;
        var result = context.Result;
        var configDirectory = context.ConfigDirectory;
        var explicitAppleAction = context.ExplicitAppleAction;
        var sharedReleaseVersion = context.SharedReleaseVersion;
        var nativeArchives = context.NativeArchives;
        var runModule = context.RunModule;
        var runPackages = context.RunPackages;
        var willRunTools = context.WillRunTools;
        var deferredAppleCheckpointStarted = context.DeferredAppleCheckpointStarted;

        if (!request.PlanOnly && !request.ValidateOnly && !explicitAppleAction)
        {
            ValidatePostBuildSourceState(request);
            PopulateReleaseOutputs(spec, request, configDirectory, result, sharedReleaseVersion, nativeArchives);
            result.ToolGitHubReleasePlans = PowerForgeWingetReleaseOutputs.BuildToolGitHubReleasePlans(spec, result);
            GenerateWingetOutputs(spec, request, configDirectory, result);
            PowerForgeWingetReleaseOutputs.IncludeWingetOutputsInReleaseAssets(result);
            PowerForgeReleaseManifestWriter.RewriteReleaseSummaryFiles(result);
            if (!request.DeferAfterStagingValidation &&
                !ExecuteAfterStagingValidations(
                    spec,
                    request,
                    configDirectory,
                    result,
                    sharedReleaseVersion,
                    moduleSelected: runModule,
                    packagesSelected: runPackages || result.ModulePlan?.IncludesProjectPackages == true,
                    toolsSelected: willRunTools,
                    includePublishOnly: result.PublishesFromSelectedLanes))
            {
                if (deferredAppleCheckpointStarted)
                {
                    request.Progress?.PhaseFailed(
                        PowerForgeReleaseProgressPhase.AppleApps,
                        "Remote Apple mutation was blocked because staged-release validation failed.");
                }
                return false;
            }
        }

        return true;
    }

    /// <summary>Runs the deferred Apple remote mutation after validation. Returns false when the release must stop.</summary>
    private bool RunDeferredAppleMutation(ReleaseExecutionContext context)
    {
        var request = context.Request;
        var result = context.Result;
        var applePlan = context.ApplePlan;
        var deferConfiguredAppleMutation = context.DeferConfiguredAppleMutation;
        var deferredApplePlanSha256 = context.DeferredApplePlanSha256;
        var deferredAppleCheckpointResults = context.DeferredAppleCheckpointResults;
        var deferredAppleCheckpointStarted = context.DeferredAppleCheckpointStarted;

        if (deferConfiguredAppleMutation)
        {
            if (!ValidateReleaseValidationIntegrityBeforePublication(
                    request,
                    result,
                    PowerForgeReleaseProgressPhase.AppleApps) ||
                !_apple.ExecuteAppleReleasePlan(
                    applePlan!,
                    request,
                    result,
                    checkpointAppleApps: false,
                    expectedPlanSha256: deferredApplePlanSha256,
                    checkpointResults: deferredAppleCheckpointResults,
                    startProgress: !deferredAppleCheckpointStarted))
            {
                return false;
            }
        }

        return true;
    }
}
