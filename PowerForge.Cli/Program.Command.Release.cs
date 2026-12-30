using PowerForge;
using PowerForge.Cli;
using PowerForge.ConsoleUi;
using System.Diagnostics;
using System.Text.Json;

internal static partial class Program
{
    private const string ReleaseUsageBase =
        "Usage: powerforge release [--config <release.json>] [--plan] [--validate] [--packages-only] [--module-only] [--tools-only] [--apple-action <Configured|Status|Doctor|Version|Archive|Rehearse|Upload|UploadExisting|Prepare|Screenshots|TestFlight|Advance|Ship|SubmitTestFlightReview|SubmitAppReview|Release|Cleanup>] [--apple-version <marketing-version-or-X-pattern>] [--apple-source-commit <sha>] [--apple-expected-plan-sha256 <sha256>] [--confirm-apple-action] [--apple-adopt-existing-build] [--apple-testflight-target <Name[,Name...]>] [--apple-app-store-target <Name[,Name...]>] [--apple-sync-screenshots] [--apple-submit-beta-review] [--apple-resume|--no-apple-resume] [--apple-wait|--no-apple-wait] [--apple-timeout-seconds <seconds>] [--apple-poll-seconds <seconds>] [--summary] [--configuration <Release|Debug>] [--module-framework <auto|net10.0|net8.0>] [--module-run-mode <Manifest|Documentation|Build|Publish>] [--module-timeout-seconds <seconds>] [--module-no-dotnet-build] [--module-version <version>] [--module-prerelease-tag <tag>] [--module-no-sign] [--module-sign] [--module-certificate-thumbprint <sha1>] [--module-sign-include-binaries|--module-no-sign-include-binaries] [--module-sign-include-internals|--module-no-sign-include-internals] [--module-sign-include-exe|--module-no-sign-include-exe] [--module-diagnostics-baseline <path>] [--module-diagnostics-baseline-generate|--module-no-diagnostics-baseline-generate] [--module-diagnostics-baseline-update|--module-no-diagnostics-baseline-update] [--module-fail-on-new-diagnostics|--module-no-fail-on-new-diagnostics] [--module-fail-on-diagnostics-severity <Warning|Error>] [--skip-workspace-validation] [--workspace-config <workspace.validation.json>] [--workspace-profile <name>] [--workspace-testimox-root <path>] [--workspace-enable-feature <name[,name...]>] [--workspace-disable-feature <name[,name...]>] [--publish-nuget] [--publish-project-github] [--publish-tool-github] [--submit-winget] [--skip-winget-submit] [--winget-submit-mode <Manifest|Update>] [--winget-tool-path <path>] [--winget-token-env <name>] [--winget-token-file <path>] [--winget-pr-title <text>] [--winget-open-browser] [--winget-replace [version]] [--winget-allow-interactive-auth] [--winget-timeout-seconds <seconds>] [--skip-restore] [--skip-build] [--output-root <path>] [--stage-root <path>] [--manifest-json <path>] [--allow-output-outside-project-root] [--allow-manifest-outside-project-root] [--checksums-path <path>] [--skip-release-checksums] [--keep-symbols] [--sign] [--sign-profile <name>] [--sign-tool-path <path>] [--sign-thumbprint <sha1>] [--sign-subject-name <name>] [--sign-on-missing-tool <Warn|Fail|Skip>] [--sign-on-failure <Warn|Fail|Skip>] [--sign-timeout-seconds <seconds>] [--sign-timestamp-url <url>] [--sign-description <text>] [--sign-url <url>] [--sign-csp <name>] [--sign-key-container <name>] [--package-sign-thumbprint <sha1>] [--package-sign-store <CurrentUser|LocalMachine>] [--package-sign-timestamp-url <url>] [--installer-property <Name=Value>] [--tool-output <Tool|Portable|Installer|Store>[,<...>]] [--skip-tool-output <...>] [--target <Name[,Name...]>] [--rid <Rid[,Rid...]>] [--framework <tfm[,tfm...]>] [--style <Portable|PortableCompat|PortableSize|SelfContained|FrameworkDependent|AotSpeed|AotSize>[,<...>]] [--flavor <SingleContained|SingleFx|Portable|Fx>[,<...>]] [--output json]";

    private const string ReleaseUsage = ReleaseUsageBase + " Tool-only version override: --release-version <x.y.z>." +
        "\n" + VerifyPublishedReleaseUsage;

    private static int CommandRelease(
        string[] filteredArgs,
        CliOptions cli,
        ILogger logger,
        string commandName = "release")
    {
        var argv = filteredArgs.Skip(1).ToArray();
        if (argv.FirstOrDefault() == "prepare-scoop")
            return CommandScoop(argv.Skip(1).ToArray(), logger);
        if (argv.FirstOrDefault() == "prepare-catalog")
            return CommandReleaseCatalog(argv.Skip(1).ToArray(), logger);
        if (argv.FirstOrDefault() == "catalog")
            return CommandCatalogUpdate(argv.Skip(1).ToArray(), logger);
        if (argv.FirstOrDefault() == "verify-published")
            return CommandVerifyPublishedRelease(argv.Skip(1).ToArray(), logger);
        var outputJson = IsJsonOutput(argv);
        if (argv.FirstOrDefault() is { } subcommand && !subcommand.StartsWith("-", StringComparison.Ordinal))
            return WriteReleaseError(outputJson, commandName, 2, $"Unknown release subcommand '{subcommand}'.", logger);
        if (argv.Any(a => a.Equals("-h", StringComparison.OrdinalIgnoreCase) || a.Equals("--help", StringComparison.OrdinalIgnoreCase)))
        {
            if (outputJson)
            {
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion,
                    Command = commandName,
                    Success = true,
                    ExitCode = 0,
                    Result = JsonSerializer.SerializeToElement(new { usage = ReleaseUsage })
                });
            }
            else
            {
                Console.WriteLine(ReleaseUsage);
            }

            return 0;
        }

        var planOnly = argv.Any(a => a.Equals("--plan", StringComparison.OrdinalIgnoreCase) || a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase));
        var validateOnly = argv.Any(a => a.Equals("--validate", StringComparison.OrdinalIgnoreCase));
        var packagesOnly = argv.Any(a => a.Equals("--packages-only", StringComparison.OrdinalIgnoreCase));
        var moduleOnly = argv.Any(a => a.Equals("--module-only", StringComparison.OrdinalIgnoreCase));
        var toolsOnly = argv.Any(a => a.Equals("--tools-only", StringComparison.OrdinalIgnoreCase));

        var scopedCount = (packagesOnly ? 1 : 0) + (moduleOnly ? 1 : 0) + (toolsOnly ? 1 : 0);
        if (scopedCount > 1)
        {
            return WriteReleaseError(outputJson, commandName, 2, "Use at most one of --packages-only, --module-only, or --tools-only.", logger);
        }

        var configPath = TryGetOptionValue(argv, "--config");
        if (string.IsNullOrWhiteSpace(configPath))
            configPath = FindDefaultReleaseConfig(Directory.GetCurrentDirectory());

        if (string.IsNullOrWhiteSpace(configPath))
        {
            if (outputJson)
            {
                WriteJson(new CliJsonEnvelope
                {
                    SchemaVersion = OutputSchemaVersion,
                    Command = commandName,
                    Success = false,
                    ExitCode = 2,
                    Error = "Missing --config and no default release config found."
                });
                return 2;
            }

            Console.WriteLine(ReleaseUsage);
            return 2;
        }

        PowerForgeReleaseSpec? specForRedaction = null;
        try
        {
            var loaded = LoadPowerForgeReleaseSpecWithPath(configPath);
            var spec = loaded.Value;
            specForRedaction = spec;
            var fullConfigPath = loaded.FullPath;

            var request = BuildReleaseRequestFromArgs(argv, fullConfigPath, planOnly, validateOnly, packagesOnly, moduleOnly, toolsOnly);
            var brief = commandName == "apple-release" && argv.Contains("--brief", StringComparer.OrdinalIgnoreCase);
            request.AppleSummaryOnly |= brief;
            var interactive = !request.AppleSummaryOnly && PipelineConsoleUi.ShouldUseInteractiveView(outputJson, cli);
            var (cmdLogger, logBuffer) = CreateCommandLogger(outputJson, cli, logger);

            var service = new PowerForgeReleaseService(
                cmdLogger,
                DotNetAssemblySigningCallbackFactory.Create(cmdLogger),
                DotNetAssemblySigningCallbackFactory.CreatePreflight(cmdLogger));
            var watch = Stopwatch.StartNew();
            var result = interactive
                ? PowerForgeReleaseConsoleUi.RunInteractive(
                    spec,
                    request,
                    progress =>
                    {
                        request.Progress = progress;
                        return service.Execute(spec, request);
                    })
                : RunWithStatus(outputJson, cli, "Running unified release workflow", () => service.Execute(spec, request), value => value.Success);
            watch.Stop();
            var exitCode = result.Success ? 0 : 1;

            if (outputJson)
            {
                var sensitiveValues = CollectReleaseCredentialMetadata(spec, result);
                RedactReleaseCredentialMetadata(spec, result);
                var compactResult = brief && result.AppleReceipt is { } receipt && !request.PlanOnly
                    ? CliJson.SerializeToElement(AppleReleaseBrief.From(receipt), CliJson.Context.AppleReleaseBrief)
                    : request.AppleSummaryOnly
                        ? CreateAppleSummaryElement(result, request)
                        : CliJson.SerializeToElement(result, CliJson.Context.PowerForgeReleaseResult);
                WriteJson(
                    new CliJsonEnvelope
                    {
                        SchemaVersion = OutputSchemaVersion,
                        Command = commandName,
                        Success = result.Success,
                        ExitCode = exitCode,
                        Error = result.ErrorMessage,
                        Config = "release",
                        ConfigPath = fullConfigPath,
                        Spec = request.AppleSummaryOnly ? null : CliJson.SerializeToElement(spec, CliJson.Context.PowerForgeReleaseSpec),
                        Result = compactResult,
                        Logs = request.AppleSummaryOnly ? null : LogsToJsonElement(logBuffer)
                    },
                    redactOutput: text => RedactReleaseCredentialJson(text, sensitiveValues));
                return exitCode;
            }

            if (interactive)
            {
                PowerForgeReleaseConsoleUi.WriteSummary(result, watch.Elapsed);
                return exitCode;
            }

            if (!result.Success)
            {
                cmdLogger.Error(result.ErrorMessage ?? "Release workflow failed.");
                return exitCode;
            }

            if (request.AppleSummaryOnly && result.AppleReceipt is not null)
            {
                WriteAppleReceiptSummary(cmdLogger, result.AppleReceipt);
                return exitCode;
            }

            if (result.Packages is not null)
            {
                var release = result.Packages.Result.Release;
                var packageCount = release?.Projects?.Count(project => project.IsPackable) ?? 0;
                cmdLogger.Success($"Packages: {(planOnly || validateOnly ? "planned" : "completed")} ({packageCount} project(s)).");
                if (!string.IsNullOrWhiteSpace(result.Packages.PlanOutputPath))
                    cmdLogger.Info($"Package plan: {result.Packages.PlanOutputPath}");
            }

            if (spec.Module is not null)
            {
                var moduleAssetCount = result.ModulePlan?.ArtifactPaths?.Length ?? result.ModuleAssets?.Length ?? 0;
                cmdLogger.Success($"Module: {(planOnly || validateOnly ? "planned" : "completed")} ({moduleAssetCount} asset path(s)).");
                if (result.ModulePlan is not null)
                {
                    var moduleSource = result.ModulePlan.ConfigPath ?? result.ModulePlan.ScriptPath;
                    if (!string.IsNullOrWhiteSpace(moduleSource))
                        cmdLogger.Info($"Module config: {moduleSource}");
                    if (!string.IsNullOrWhiteSpace(result.ModulePlan.ModuleVersion))
                        cmdLogger.Info($"Module version override: {result.ModulePlan.ModuleVersion}");
                    if (!string.IsNullOrWhiteSpace(result.ModulePlan.PreReleaseTag))
                        cmdLogger.Info($"Module prerelease tag: {result.ModulePlan.PreReleaseTag}");
                }
                if (result.Module is not null && !string.IsNullOrWhiteSpace(result.Module.Executable))
                    cmdLogger.Info($"Module host: {result.Module.Executable}");
            }

            if (result.WorkspaceValidationPlan is not null)
            {
                var stepCount = result.WorkspaceValidationPlan.Steps?.Length ?? 0;
                cmdLogger.Success($"Workspace validation: {(planOnly || validateOnly ? "planned" : "completed")} ({stepCount} step(s)).");
            }

            if (result.ToolPlan is not null)
            {
                var comboCount = result.ToolPlan.Targets.Sum(target => target.Combinations?.Length ?? 0);
                cmdLogger.Success($"Tools: {(planOnly || validateOnly ? "planned" : "completed")} ({comboCount} combination(s)).");
            }

            if (result.DotNetToolPlan is not null)
            {
                var stepCount = result.DotNetToolPlan.Steps?.Length ?? 0;
                var targetCount = result.DotNetToolPlan.Targets?.Length ?? 0;
                cmdLogger.Success($"Tools (DotNetPublish): {(planOnly || validateOnly ? "planned" : "completed")} ({stepCount} step(s), {targetCount} target(s)).");
                if (!string.IsNullOrWhiteSpace(result.DotNetToolPlan.Outputs?.ManifestJsonPath))
                    cmdLogger.Info($"Manifest: {result.DotNetToolPlan.Outputs.ManifestJsonPath}");
            }

            if (!string.IsNullOrWhiteSpace(result.ReleaseManifestPath))
                cmdLogger.Info($"Release manifest: {result.ReleaseManifestPath}");
            if (!string.IsNullOrWhiteSpace(result.ReleaseChecksumsPath))
                cmdLogger.Info($"Release checksums: {result.ReleaseChecksumsPath}");
            foreach (var manifest in result.WingetManifests)
                cmdLogger.Info($"Winget manifest: {manifest.PackageIdentifier} {manifest.PackageVersion} -> {manifest.ManifestPath}");
            if (result.WingetSubmissionPlan is not null && result.WingetSubmissionPlan.Enabled)
            {
                cmdLogger.Success($"Winget submission: {(result.WingetSubmission?.Succeeded == true ? "completed" : "planned")} ({result.WingetSubmissionPlan.Entries.Length} package(s)).");
                foreach (var entry in result.WingetSubmissionPlan.Entries)
                    cmdLogger.Info($" -> {result.WingetSubmissionPlan.ToolPath} {string.Join(" ", entry.RedactedArguments)}");
            }

            if (result.Tools is not null)
            {
                foreach (var artefact in result.Tools.Artefacts)
                {
                    cmdLogger.Info($" -> {artefact.Target} {artefact.Framework} {artefact.Runtime} {artefact.Flavor}: {artefact.OutputPath}");
                    if (!string.IsNullOrWhiteSpace(artefact.ZipPath))
                        cmdLogger.Info($"    zip: {artefact.ZipPath}");
                }

                foreach (var manifest in result.Tools.ManifestPaths)
                    cmdLogger.Info($"Manifest: {manifest}");
            }

            if (result.DotNetTools is not null)
            {
                foreach (var artefact in result.DotNetTools.Artefacts ?? Array.Empty<DotNetPublishArtefactResult>())
                {
                    var label = artefact.Category == DotNetPublishArtefactCategory.Bundle && !string.IsNullOrWhiteSpace(artefact.BundleId)
                        ? $"{artefact.Target} [{artefact.BundleId}]"
                        : artefact.Target;
                    cmdLogger.Info($" -> {label} {artefact.Framework} {artefact.Runtime} {artefact.Style}: {artefact.OutputDir}");
                    if (!string.IsNullOrWhiteSpace(artefact.ZipPath))
                        cmdLogger.Info($"    zip: {artefact.ZipPath}");
                }

                foreach (var built in result.DotNetTools.MsiBuilds ?? Array.Empty<DotNetPublishMsiBuildResult>())
                {
                    foreach (var output in built.OutputFiles ?? Array.Empty<string>())
                        cmdLogger.Info($"    msi: {output}");
                }

                foreach (var store in result.DotNetTools.StorePackages ?? Array.Empty<DotNetPublishStorePackageResult>())
                {
                    foreach (var output in store.OutputFiles ?? Array.Empty<string>())
                        cmdLogger.Info($"    store: {output}");
                    foreach (var output in store.UploadFiles ?? Array.Empty<string>())
                        cmdLogger.Info($"    store upload: {output}");
                    foreach (var output in store.SymbolFiles ?? Array.Empty<string>())
                        cmdLogger.Info($"    store symbols: {output}");
                }

                if (!string.IsNullOrWhiteSpace(result.DotNetTools.ManifestJsonPath))
                    cmdLogger.Info($"Manifest: {result.DotNetTools.ManifestJsonPath}");
                if (!string.IsNullOrWhiteSpace(result.DotNetTools.ChecksumsPath))
                    cmdLogger.Info($"Checksums: {result.DotNetTools.ChecksumsPath}");
                if (!string.IsNullOrWhiteSpace(result.DotNetTools.RunReportPath))
                    cmdLogger.Info($"Run report: {result.DotNetTools.RunReportPath}");
                if (!string.IsNullOrWhiteSpace(result.DotNetTools.RunReportMarkdownPath))
                    cmdLogger.Info($"Run report Markdown: {result.DotNetTools.RunReportMarkdownPath}");
            }

            if (result.AppleAppPlan is not null)
            {
                var appCount = result.AppleAppPlan.Apps?.Length ?? 0;
                var uploadLabel = result.AppleAppPlan.Upload ? "upload enabled" : "upload disabled";
                cmdLogger.Success($"Apple apps: {(planOnly || validateOnly ? "planned" : "completed")} ({appCount} app(s), {uploadLabel}).");
                foreach (var app in result.AppleAppPlan.Apps ?? Array.Empty<PowerForgeAppleAppReleaseTargetPlan>())
                {
                    cmdLogger.Info($" -> {app.Name} {app.Platform}: {app.ArchivePath}");
                    if (result.AppleAppPlan.Upload)
                        cmdLogger.Info($"    export: {app.ExportPath}");
                }
            }

            foreach (var release in result.ToolGitHubReleases)
            {
                if (release.Success)
                    cmdLogger.Info($"GitHub release -> {release.Target} {release.TagName} {release.ReleaseUrl}");
                else
                    cmdLogger.Warn($"GitHub release failed for {release.Target}: {release.ErrorMessage}");
            }

            return exitCode;
        }
        catch (Exception ex)
        {
            return WriteReleaseError(
                outputJson,
                commandName,
                ex is AppleReleaseLeaseContentionException or AppleReleaseGateClosedException { BeforeMutation: true } ? AppleReleaseLeaseContentionException.ExitCode : 1,
                RedactReleaseCredentialText(ex.Message, CollectReleaseCredentialMetadata(specForRedaction, null)),
                logger, ex is AppleReleaseLeaseContentionException ? "AppleAppLeaseBusy" :
                    ex is AppleReleaseGateClosedException { BeforeMutation: true } ? "AppleMutationGateClosed" : null);
        }
    }

    private static int WriteReleaseError(bool outputJson, string command, int exitCode, string message, ILogger logger, string? errorCode = null)
    {
        if (outputJson)
        {
            WriteJson(new CliJsonEnvelope
            {
                SchemaVersion = OutputSchemaVersion,
                Command = command,
                Success = false,
                ExitCode = exitCode,
                Error = message,
                ErrorCode = errorCode
            });
            return exitCode;
        }

        logger.Error(message);
        return exitCode;
    }

    private static void WriteAppleReceiptSummary(ILogger logger, PowerForgeAppleReleaseReceipt receipt)
    {
        logger.Success($"Apple {receipt.Action}: {(receipt.Success ? "complete" : "failed")}");
        foreach (var target in receipt.Targets)
        {
            logger.Info(
                $" -> {target.Name} {target.Platform}/{target.DistributionRoute} {target.Version} ({target.Build}): " +
                $"build={target.BuildProcessingState ?? "not found"}, " +
                $"distribution={target.DistributionState ?? "not found"}, " +
                $"testflight={target.TestFlightExternalState ?? target.TestFlightInternalState ?? "not available"}");
            if (target.Governance is not null)
                logger.Info($"    governance: drift={target.Governance.DriftCount}, blocked={target.Governance.BlockedCount}, converged={target.Governance.IsConverged}");
        }
        if (receipt.Cleanup.RemovedPaths.Length > 0)
            logger.Info($"Cleanup: {receipt.Cleanup.RemovedPaths.Length} path(s), {receipt.Cleanup.ReclaimedBytes} byte(s) reclaimed.");
        if (!string.IsNullOrWhiteSpace(receipt.ReceiptPath))
            logger.Info($"Receipt: {receipt.ReceiptPath}");
        foreach (var action in receipt.NextActions.Take(5))
            logger.Info($"Next: {action}");
        foreach (var diagnostic in receipt.Diagnostics.Take(5))
            logger.Warn($"{diagnostic.Code}: {diagnostic.Summary} Next: {diagnostic.Action}");
    }

    internal static PowerForgeReleaseRequest BuildReleaseRequestFromArgs(
        string[] argv,
        string fullConfigPath,
        bool planOnly,
        bool validateOnly,
        bool packagesOnly,
        bool moduleOnly,
        bool toolsOnly,
        PowerForgeReleaseRequest? defaults = null)
    {
        var flavors = ParseCsvOptionValues(argv, "--flavor")
            .Select(ParsePowerForgeToolReleaseFlavor)
            .Distinct()
            .ToArray();
        var toolOutputs = ParseCsvOptionValues(argv, "--tool-output")
            .Select(ParsePowerForgeReleaseToolOutputKind)
            .Distinct()
            .ToArray();
        var skipToolOutputs = ParseCsvOptionValues(argv, "--skip-tool-output")
            .Select(ParsePowerForgeReleaseToolOutputKind)
            .Distinct()
            .ToArray();
        var styles = ParseCsvOptionValues(argv, "--style")
            .Select(ParseDotNetPublishStyle)
            .Distinct()
            .ToArray();

        var request = defaults ?? new PowerForgeReleaseRequest();
        request.ConfigPath = fullConfigPath;
        request.PlanOnly = planOnly;
        request.ValidateOnly = validateOnly;
        request.PackagesOnly = packagesOnly;
        request.ModuleOnly = moduleOnly;
        request.ToolsOnly = request.ToolsOnly || toolsOnly;
        request.AppleAction = ParseAppleReleaseAction(TryGetOptionValue(argv, "--apple-action"));
        request.AppleMarketingVersion = ChooseString(request.AppleMarketingVersion, TryGetOptionValue(argv, "--apple-version"));
        request.AppleSourceCommit = ChooseString(request.AppleSourceCommit, TryGetOptionValue(argv, "--apple-source-commit"));
        request.RequireImmutableAppleSourceSnapshot = request.RequireImmutableAppleSourceSnapshot ||
                                                      !string.IsNullOrWhiteSpace(request.AppleSourceCommit);
        request.AppleExpectedPlanSha256 = ChooseString(request.AppleExpectedPlanSha256, TryGetOptionValue(argv, "--apple-expected-plan-sha256"));
        var appleShipTestFlightTargets = ParseCsvOptionValues(argv, "--apple-testflight-target");
        if (appleShipTestFlightTargets.Length > 0)
            request.AppleShipTestFlightTargets = appleShipTestFlightTargets;
        var appleShipAppStoreTargets = ParseCsvOptionValues(argv, "--apple-app-store-target");
        if (appleShipAppStoreTargets.Length > 0)
            request.AppleShipAppStoreTargets = appleShipAppStoreTargets;
        request.AppleShipReuseRemoteScreenshots = !argv.Any(a =>
            a.Equals("--apple-sync-screenshots", StringComparison.OrdinalIgnoreCase));
        request.AppleShipSubmitBetaReview = argv.Any(a =>
            a.Equals("--apple-submit-beta-review", StringComparison.OrdinalIgnoreCase));
        request.AppleContinue = argv.Contains("--apple-continue", StringComparer.OrdinalIgnoreCase);
        request.AppleReplaceReview = TryGetOptionValue(argv, "--apple-replace-review");
        var selectors = argv.Count(a => a.Equals("--apple-replace-review", StringComparison.OrdinalIgnoreCase));
        if (selectors > 1 || (selectors == 1 && string.IsNullOrWhiteSpace(request.AppleReplaceReview)))
            throw new InvalidOperationException("Specify one --apple-replace-review version:build:submissionId.");
        request.AppleConfirmReplacement = argv.Contains("--confirm-apple-replacement", StringComparer.OrdinalIgnoreCase);
        request.AppleActionConfirmed = argv.Any(a => a.Equals("--confirm-apple-action", StringComparison.OrdinalIgnoreCase));
        request.AppleAdoptExistingBuild = argv.Any(a => a.Equals("--apple-adopt-existing-build", StringComparison.OrdinalIgnoreCase));
        request.AppleResume = ResolveBooleanOverride(argv, "--apple-resume", "--no-apple-resume", request.AppleResume);
        request.AppleWaitForProcessing = ResolveBooleanOverride(argv, "--apple-wait", "--no-apple-wait", request.AppleWaitForProcessing);
        request.AppleSummaryOnly = argv.Any(a => a.Equals("--summary", StringComparison.OrdinalIgnoreCase));
        request.AppleResolveTargetIdentities = argv.Any(a =>
            a.Equals("--apple-resolve-target-identities", StringComparison.OrdinalIgnoreCase));
        if (TryParsePositiveInt(TryGetOptionValue(argv, "--apple-timeout-seconds"), out var appleTimeoutSeconds))
            request.AppleProcessingTimeoutSeconds = appleTimeoutSeconds;
        if (TryParsePositiveInt(TryGetOptionValue(argv, "--apple-poll-seconds"), out var applePollSeconds))
            request.ApplePollIntervalSeconds = applePollSeconds;

        request.SkipWorkspaceValidation = request.SkipWorkspaceValidation || argv.Any(a => a.Equals("--skip-workspace-validation", StringComparison.OrdinalIgnoreCase));
        request.SkipRestore = request.SkipRestore || argv.Any(a => a.Equals("--skip-restore", StringComparison.OrdinalIgnoreCase));
        request.SkipBuild = request.SkipBuild || argv.Any(a => a.Equals("--skip-build", StringComparison.OrdinalIgnoreCase));
        request.SkipReleaseChecksums = request.SkipReleaseChecksums || argv.Any(a => a.Equals("--skip-release-checksums", StringComparison.OrdinalIgnoreCase));

        request.PublishNuget = ChooseBool(request.PublishNuget, argv.Any(a => a.Equals("--publish-nuget", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.PublishProjectGitHub = ChooseBool(request.PublishProjectGitHub, argv.Any(a => a.Equals("--publish-project-github", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.PublishToolGitHub = ChooseBool(request.PublishToolGitHub, argv.Any(a => a.Equals("--publish-tool-github", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.SubmitWinget = ChooseBool(request.SubmitWinget, ResolveWingetSubmitOverride(argv));
        request.ModuleNoDotnetBuild = ChooseBool(request.ModuleNoDotnetBuild, argv.Any(a => a.Equals("--module-no-dotnet-build", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.ModuleNoSign = ChooseBool(request.ModuleNoSign, argv.Any(a => a.Equals("--module-no-sign", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.ModuleSignModule = ChooseBool(request.ModuleSignModule, argv.Any(a => a.Equals("--module-sign", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.ModuleSignIncludeBinaries = ResolveBooleanOverride(argv, "--module-sign-include-binaries", "--module-no-sign-include-binaries", request.ModuleSignIncludeBinaries);
        request.ModuleSignIncludeInternals = ResolveBooleanOverride(argv, "--module-sign-include-internals", "--module-no-sign-include-internals", request.ModuleSignIncludeInternals);
        request.ModuleSignIncludeExe = ResolveBooleanOverride(argv, "--module-sign-include-exe", "--module-no-sign-include-exe", request.ModuleSignIncludeExe);
        request.ModuleGenerateDiagnosticsBaseline = ResolveBooleanOverride(argv, "--module-diagnostics-baseline-generate", "--module-no-diagnostics-baseline-generate", request.ModuleGenerateDiagnosticsBaseline);
        request.ModuleUpdateDiagnosticsBaseline = ResolveBooleanOverride(argv, "--module-diagnostics-baseline-update", "--module-no-diagnostics-baseline-update", request.ModuleUpdateDiagnosticsBaseline);
        request.ModuleFailOnNewDiagnostics = ResolveBooleanOverride(argv, "--module-fail-on-new-diagnostics", "--module-no-fail-on-new-diagnostics", request.ModuleFailOnNewDiagnostics);
        request.KeepSymbols = ChooseBool(request.KeepSymbols, argv.Any(a => a.Equals("--keep-symbols", StringComparison.OrdinalIgnoreCase)) ? true : null);
        request.EnableSigning = ChooseBool(request.EnableSigning, argv.Any(a => a.Equals("--sign", StringComparison.OrdinalIgnoreCase)) ? true : null);

        request.Configuration = ChooseString(request.Configuration, TryGetOptionValue(argv, "--configuration"));
        request.ReleaseVersion = ChooseString(request.ReleaseVersion, TryGetOptionValue(argv, "--release-version"));
        var moduleFramework = TryGetOptionValue(argv, "--module-framework");
        if (!string.IsNullOrWhiteSpace(moduleFramework))
            request.ModuleFramework = ParseModuleFramework(moduleFramework);
        var moduleRunMode = TryGetOptionValue(argv, "--module-run-mode");
        if (!string.IsNullOrWhiteSpace(moduleRunMode))
            request.ModuleRunMode = ParseConfigurationGateMode(moduleRunMode);
        request.WorkspaceConfigPath = ChooseString(request.WorkspaceConfigPath, TryGetOptionValue(argv, "--workspace-config"));
        request.WorkspaceProfile = ChooseString(request.WorkspaceProfile, TryGetOptionValue(argv, "--workspace-profile"));
        request.WorkspaceTestimoXRoot = ChooseString(request.WorkspaceTestimoXRoot, TryGetOptionValue(argv, "--workspace-testimox-root"));
        request.OutputRoot = ChooseString(request.OutputRoot, TryGetOptionValue(argv, "--output-root"));
        request.StageRoot = ChooseString(request.StageRoot, TryGetOptionValue(argv, "--stage-root"));
        request.ModuleVersion = ChooseString(request.ModuleVersion, TryGetOptionValue(argv, "--module-version"));
        request.ModulePreReleaseTag = ChooseString(request.ModulePreReleaseTag, TryGetOptionValue(argv, "--module-prerelease-tag"));
        request.ModuleCertificateThumbprint = ChooseString(request.ModuleCertificateThumbprint, TryGetOptionValue(argv, "--module-certificate-thumbprint"));
        request.ModuleDiagnosticsBaselinePath = ChooseString(request.ModuleDiagnosticsBaselinePath, TryGetOptionValue(argv, "--module-diagnostics-baseline"));
        request.ModuleFailOnDiagnosticsSeverity = ChooseString(request.ModuleFailOnDiagnosticsSeverity, TryGetOptionValue(argv, "--module-fail-on-diagnostics-severity"));
        if (!string.IsNullOrWhiteSpace(request.ModuleFailOnDiagnosticsSeverity) &&
            !request.ModuleFailOnDiagnosticsSeverity.Equals("Warning", StringComparison.OrdinalIgnoreCase) &&
            !request.ModuleFailOnDiagnosticsSeverity.Equals("Error", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid value for --module-fail-on-diagnostics-severity. Expected Warning or Error.");
        }
        if (TryParsePositiveInt(TryGetOptionValue(argv, "--module-timeout-seconds"), out var moduleTimeoutSeconds))
            request.ModuleTimeoutSeconds = moduleTimeoutSeconds;
        request.ManifestJsonPath = ChooseString(request.ManifestJsonPath, TryGetOptionValue(argv, "--manifest-json"));
        request.ChecksumsPath = ChooseString(request.ChecksumsPath, TryGetOptionValue(argv, "--checksums-path"));
        request.SignProfile = ChooseString(request.SignProfile, TryGetOptionValue(argv, "--sign-profile"));
        request.SignToolPath = ChooseString(request.SignToolPath, TryGetOptionValue(argv, "--sign-tool-path"));
        request.SignThumbprint = ChooseString(request.SignThumbprint, TryGetOptionValue(argv, "--sign-thumbprint"));
        request.SignSubjectName = ChooseString(request.SignSubjectName, TryGetOptionValue(argv, "--sign-subject-name"));
        request.SignTimestampUrl = ChooseString(request.SignTimestampUrl, TryGetOptionValue(argv, "--sign-timestamp-url"));
        request.SignDescription = ChooseString(request.SignDescription, TryGetOptionValue(argv, "--sign-description"));
        request.SignUrl = ChooseString(request.SignUrl, TryGetOptionValue(argv, "--sign-url"));
        request.SignCsp = ChooseString(request.SignCsp, TryGetOptionValue(argv, "--sign-csp"));
        request.SignKeyContainer = ChooseString(request.SignKeyContainer, TryGetOptionValue(argv, "--sign-key-container"));
        if (TryParsePositiveInt(TryGetOptionValue(argv, "--sign-timeout-seconds"), out var signTimeoutSeconds))
            request.SignTimeoutSeconds = signTimeoutSeconds;
        request.PackageSignThumbprint = ChooseString(request.PackageSignThumbprint, TryGetOptionValue(argv, "--package-sign-thumbprint"));
        request.PackageSignStore = ChooseString(request.PackageSignStore, TryGetOptionValue(argv, "--package-sign-store"));
        request.PackageSignTimestampUrl = ChooseString(request.PackageSignTimestampUrl, TryGetOptionValue(argv, "--package-sign-timestamp-url"));
        request.WingetSubmitToolPath = ChooseString(request.WingetSubmitToolPath, TryGetOptionValue(argv, "--winget-tool-path"));
        request.WingetSubmitTokenEnvName = ChooseString(request.WingetSubmitTokenEnvName, TryGetOptionValue(argv, "--winget-token-env"));
        request.WingetSubmitTokenFilePath = ChooseString(request.WingetSubmitTokenFilePath, TryGetOptionValue(argv, "--winget-token-file"));
        request.WingetSubmitPrTitle = ChooseString(request.WingetSubmitPrTitle, TryGetOptionValue(argv, "--winget-pr-title"));
        request.WingetSubmitNoOpen = ChooseBool(request.WingetSubmitNoOpen, argv.Any(a => a.Equals("--winget-open-browser", StringComparison.OrdinalIgnoreCase)) ? false : null);
        request.WingetSubmitReplace = ChooseBool(request.WingetSubmitReplace, TryGetOptionalOptionValue(argv, "--winget-replace", out var wingetReplaceVersion) ? true : null);
        request.WingetSubmitReplaceVersion = ChooseString(request.WingetSubmitReplaceVersion, wingetReplaceVersion);
        request.WingetSubmitAllowInteractiveAuthentication = ChooseBool(
            request.WingetSubmitAllowInteractiveAuthentication,
            argv.Any(a => a.Equals("--winget-allow-interactive-auth", StringComparison.OrdinalIgnoreCase)) ? true : null);
        var wingetSubmitModeValue = TryGetOptionValue(argv, "--winget-submit-mode");
        if (!string.IsNullOrWhiteSpace(wingetSubmitModeValue))
            request.WingetSubmitMode = ParseWingetSubmissionMode(wingetSubmitModeValue);
        if (TryParsePositiveInt(TryGetOptionValue(argv, "--winget-timeout-seconds"), out var wingetTimeoutSeconds))
            request.WingetSubmitTimeoutSeconds = wingetTimeoutSeconds;

        if (TryParseDotNetPublishPolicyMode(TryGetOptionValue(argv, "--sign-on-missing-tool")) is { } signOnMissingTool)
            request.SignOnMissingTool = signOnMissingTool;
        if (TryParseDotNetPublishPolicyMode(TryGetOptionValue(argv, "--sign-on-failure")) is { } signOnFailure)
            request.SignOnFailure = signOnFailure;

        var workspaceEnableFeatures = ParseCsvOptionValues(argv, "--workspace-enable-feature");
        if (workspaceEnableFeatures.Length > 0)
            request.WorkspaceEnableFeatures = workspaceEnableFeatures;
        var workspaceDisableFeatures = ParseCsvOptionValues(argv, "--workspace-disable-feature");
        if (workspaceDisableFeatures.Length > 0)
            request.WorkspaceDisableFeatures = workspaceDisableFeatures;
        var targets = ParseCsvOptionValues(argv, "--target");
        if (targets.Length > 0)
            request.Targets = targets;
        var runtimes = ParseCsvOptionValues(argv, "--rid", "--runtime");
        if (runtimes.Length > 0)
            request.Runtimes = runtimes;
        var frameworks = ParseCsvOptionValues(argv, "--framework");
        if (frameworks.Length > 0)
            request.Frameworks = frameworks;
        if (styles.Length > 0)
            request.Styles = styles;
        if (flavors.Length > 0)
            request.Flavors = flavors;
        if (toolOutputs.Length > 0)
            request.ToolOutputs = toolOutputs;
        if (skipToolOutputs.Length > 0)
            request.SkipToolOutputs = skipToolOutputs;

        var installerProperties = ParseKeyValueOptions(argv, "--installer-property")
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.OrdinalIgnoreCase);
        if (installerProperties.Count > 0)
            request.InstallerMsBuildProperties = installerProperties;

        return request;
    }

    private static PowerForgeAppleReleaseAction ParseAppleReleaseAction(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return PowerForgeAppleReleaseAction.Configured;
        if (Enum.TryParse<PowerForgeAppleReleaseAction>(value, ignoreCase: true, out var action)
            && Enum.IsDefined(typeof(PowerForgeAppleReleaseAction), action))
            return action;
        throw new ArgumentException($"Unknown Apple release action '{value}'.");
    }

    private static ConfigurationGateMode ParseConfigurationGateMode(string value)
    {
        if (Enum.TryParse<ConfigurationGateMode>(value, ignoreCase: true, out var mode) &&
            Enum.IsDefined(typeof(ConfigurationGateMode), mode))
        {
            return mode;
        }

        throw new ArgumentException($"Unknown module run mode '{value}'.");
    }

    private static string ParseModuleFramework(string value)
    {
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";
        if (value.Equals("net10.0", StringComparison.OrdinalIgnoreCase))
            return "net10.0";
        if (value.Equals("net8.0", StringComparison.OrdinalIgnoreCase))
            return "net8.0";

        throw new ArgumentException($"Unknown module framework '{value}'.");
    }

    private static JsonElement CreateAppleSummaryElement(
        PowerForgeReleaseResult result,
        PowerForgeReleaseRequest request)
    {
        if (result.AppleReceipt is not null && !request.PlanOnly)
            return CliJson.SerializeToElement(result.AppleReceipt, CliJson.Context.PowerForgeAppleReleaseReceipt);
        if (result.AppleAppPlan is null)
            return CliJson.SerializeToElement(result, CliJson.Context.PowerForgeReleaseResult);

        var plan = result.AppleAppPlan;
        var enabledSteps = new List<string>();
        var versionCheckpoint = plan.Action == PowerForgeAppleReleaseAction.Ship &&
                                plan.ShipPhase == PowerForgeAppleShipPhase.VersionCheckpoint;
        if (versionCheckpoint)
        {
            enabledSteps.Add("versionCheckpoint");
        }
        else
        {
            AddEnabledStep(enabledSteps, plan.Archive, "archive");
            AddEnabledStep(enabledSteps, plan.Rehearse, "localExportValidation");
            AddEnabledStep(enabledSteps, plan.Upload, "upload");
            AddEnabledStep(enabledSteps, plan.PrepareDistribution, "prepareDistribution");
            AddEnabledStep(enabledSteps, plan.SelectBuildForDistribution, "selectBuild");
            AddEnabledStep(enabledSteps, plan.SyncMetadata, "syncMetadata");
            AddEnabledStep(enabledSteps, plan.SyncAppInfo, "syncAppInfo");
            AddEnabledStep(enabledSteps, plan.SyncScreenshots, "syncScreenshots");
            AddEnabledStep(enabledSteps, plan.CheckGovernance, "checkGovernance");
            AddEnabledStep(enabledSteps, plan.CheckReleaseReadiness, "checkReadiness");
            AddEnabledStep(enabledSteps, plan.DistributeTestFlight, "testFlight");
            AddEnabledStep(enabledSteps, plan.SubmitTestFlightBetaReview, "submitTestFlightReview");
            AddEnabledStep(enabledSteps, plan.SubmitForReview, "submitAppReview");
            AddEnabledStep(enabledSteps, plan.ReleaseApprovedVersion, "release");
        }
        if (plan.Action == PowerForgeAppleReleaseAction.Status)
            enabledSteps.Add("status");
        if (plan.Action == PowerForgeAppleReleaseAction.Doctor)
            enabledSteps.Add("doctor");
        if (plan.Action == PowerForgeAppleReleaseAction.Version)
            enabledSteps.Add("version");
        if (plan.Action == PowerForgeAppleReleaseAction.Advance)
            enabledSteps.Add("stopBeforeReview");
        if (plan.Action == PowerForgeAppleReleaseAction.Cleanup)
            enabledSteps.Add("cleanup");

        var summary = new AppleReleaseCliPlanSummary
        {
            Action = plan.Action,
            PlanOnly = request.PlanOnly,
            ValidateOnly = request.ValidateOnly,
            ReceiptPath = Path.GetRelativePath(
                plan.ProjectRoot,
                request.PlanOnly ? plan.PlanReceiptPath : plan.ReceiptPath).Replace('\\', '/'),
            PlanSha256 = result.AppleReceipt?.PlanSha256,
            Resume = plan.Automation.Resume,
            AdoptExistingBuild = plan.AdoptExistingBuild,
            ShipPhase = plan.ShipPhase,
            Replacement = plan.ShipRun?.Replacement,
            ReuseRemoteScreenshots = plan.ShipReuseRemoteScreenshots,
            WaitForProcessing = plan.Automation.WaitForProcessing,
            ProcessingTimeoutSeconds = plan.Automation.ProcessingTimeoutSeconds,
            PollIntervalSeconds = plan.Automation.PollIntervalSeconds,
            EnabledSteps = enabledSteps.ToArray(),
            RequiresConfirmation = RequiresAppleActionConfirmation(plan) || plan.AdoptExistingBuild,
            Targets = plan.Apps.Select(app => new AppleReleaseCliTargetSummary
            {
                Name = app.Name,
                Platform = app.Platform,
                DistributionRoute = app.DistributionRoute,
                ProductRole = app.ProductRole,
                ParentTarget = app.ParentTarget,
                Capabilities = app.Capabilities,
                TestFlightPolicy = app.TestFlightPolicy,
                ShipToTestFlight = app.ShipToTestFlight,
                ShipToAppStoreReview = app.ShipToAppStoreReview,
                BundleId = app.BundleId,
                AppId = app.AppStoreConnectAppId,
                AppIdDiscovered = app.AppStoreConnectAppIdDiscovered,
                Scheme = app.Scheme,
                MarketingVersion = AppleReleaseCoordinator.IsExplicitAppleVersionObservation(plan, app)
                    ? plan.ObservedMarketingVersion : result.AppleReceipt?.Versioning?.MarketingVersion ?? app.MarketingVersion,
                BuildNumber = AppleReleaseCoordinator.IsExplicitAppleVersionObservation(plan, app)
                    ? null : result.AppleReceipt?.Versioning?.BuildNumber ?? app.BuildNumber,
                GenerateProjectIfMissing = app.GenerateProjectIfMissing
            }).ToArray()
        };
        return CliJson.SerializeToElement(summary, CliJson.Context.AppleReleaseCliPlanSummary);
    }

    private static void AddEnabledStep(List<string> steps, bool enabled, string name)
    {
        if (enabled)
            steps.Add(name);
    }

    private static bool RequiresAppleActionConfirmation(PowerForgeAppleReleasePlan plan)
        => (plan.Action == PowerForgeAppleReleaseAction.Configured &&
            (plan.SubmitTestFlightBetaReview ||
             plan.SubmitForReview ||
             plan.ReleaseApprovedVersion ||
             (plan.SyncScreenshots && plan.ReplaceScreenshots))) ||
           plan.Action == PowerForgeAppleReleaseAction.SubmitTestFlightReview ||
           plan.Action == PowerForgeAppleReleaseAction.Advance ||
           plan.Action == PowerForgeAppleReleaseAction.Ship ||
           plan.Action == PowerForgeAppleReleaseAction.Version ||
           plan.Action == PowerForgeAppleReleaseAction.SubmitAppReview ||
           plan.Action == PowerForgeAppleReleaseAction.Release ||
           (plan.Action == PowerForgeAppleReleaseAction.Screenshots && plan.ReplaceScreenshots);

    private static bool? ResolveBooleanOverride(
        string[] argv,
        string enabledOption,
        string disabledOption,
        bool? current)
    {
        var enabled = argv.Any(value => value.Equals(enabledOption, StringComparison.OrdinalIgnoreCase));
        var disabled = argv.Any(value => value.Equals(disabledOption, StringComparison.OrdinalIgnoreCase));
        if (enabled && disabled)
            throw new ArgumentException($"Use only one of {enabledOption} or {disabledOption}.");
        return enabled ? true : disabled ? false : current;
    }

    private static bool? ResolveWingetSubmitOverride(string[] argv)
    {
        if (argv.Any(a => a.Equals("--skip-winget-submit", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (argv.Any(a => a.Equals("--submit-winget", StringComparison.OrdinalIgnoreCase)))
            return true;
        return null;
    }

    private static bool TryGetOptionalOptionValue(string[] argv, string optionName, out string? value)
    {
        value = null;
        for (var i = 0; i < argv.Length; i++)
        {
            if (!argv[i].Equals(optionName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal))
                value = argv[i + 1];
            return true;
        }

        return false;
    }

    private static bool TryParsePositiveInt(string? value, out int result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new ArgumentException($"Expected a positive integer, got '{value}'.");
        result = parsed;
        return true;
    }

    private static string? ChooseString(string? currentValue, string? overrideValue)
        => string.IsNullOrWhiteSpace(overrideValue) ? currentValue : overrideValue;

    private static bool? ChooseBool(bool? currentValue, bool? overrideValue)
        => overrideValue.HasValue ? overrideValue : currentValue;

    private static PowerForgeToolReleaseFlavor ParsePowerForgeToolReleaseFlavor(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Flavor must not be empty.", nameof(value));

        if (Enum.TryParse(raw, ignoreCase: true, out PowerForgeToolReleaseFlavor flavor))
            return flavor;

        throw new ArgumentException(
            $"Unknown tool release flavor: {raw}. Expected one of: {string.Join(", ", Enum.GetNames(typeof(PowerForgeToolReleaseFlavor)))}",
            nameof(value));
    }

    private static PowerForgeReleaseToolOutputKind ParsePowerForgeReleaseToolOutputKind(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Tool output kind must not be empty.", nameof(value));

        if (Enum.TryParse(raw, ignoreCase: true, out PowerForgeReleaseToolOutputKind kind))
            return kind;

        throw new ArgumentException(
            $"Unknown tool output kind: {raw}. Expected one of: {string.Join(", ", Enum.GetNames(typeof(PowerForgeReleaseToolOutputKind)))}",
            nameof(value));
    }

    private static DotNetPublishPolicyMode? TryParseDotNetPublishPolicyMode(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (Enum.TryParse(raw, ignoreCase: true, out DotNetPublishPolicyMode mode))
            return mode;

        throw new ArgumentException(
            $"Unknown dotnet publish policy mode: {raw}. Expected one of: {string.Join(", ", Enum.GetNames(typeof(DotNetPublishPolicyMode)))}",
            nameof(value));
    }

    private static PowerForgeWingetSubmissionMode ParseWingetSubmissionMode(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("Winget submit mode must not be empty.", nameof(value));

        if (Enum.TryParse(raw, ignoreCase: true, out PowerForgeWingetSubmissionMode mode))
            return mode;

        throw new ArgumentException(
            $"Unknown Winget submit mode: {raw}. Expected one of: {string.Join(", ", Enum.GetNames(typeof(PowerForgeWingetSubmissionMode)))}",
            nameof(value));
    }

}
