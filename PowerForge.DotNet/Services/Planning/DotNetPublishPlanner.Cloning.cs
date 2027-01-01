namespace PowerForge;

internal static partial class DotNetPublishPlanner
{
    private static DotNetPublishStorePackage[] CloneStorePackages(DotNetPublishStorePackage[] storePackages)
    {
        return (storePackages ?? Array.Empty<DotNetPublishStorePackage>())
            .Where(i => i is not null)
            .Select(i => new DotNetPublishStorePackage
            {
                Id = i.Id,
                PrepareFromTarget = i.PrepareFromTarget,
                Runtimes = NormalizeStrings(i.Runtimes),
                Frameworks = NormalizeStrings(i.Frameworks),
                Styles = NormalizeStyles(i.Styles),
                PackagingProjectId = i.PackagingProjectId,
                PackagingProjectPath = i.PackagingProjectPath,
                OutputPath = i.OutputPath,
                ClearOutput = i.ClearOutput,
                BuildMode = i.BuildMode,
                Bundle = i.Bundle,
                GenerateAppInstaller = i.GenerateAppInstaller,
                AppInstaller = CloneAppInstallerOptions(i.AppInstaller),
                MsBuildProperties = i.MsBuildProperties is null
                    ? null
                    : new Dictionary<string, string>(i.MsBuildProperties, StringComparer.OrdinalIgnoreCase)
            })
            .ToArray();
    }

    private static DotNetPublishAppInstallerOptions? CloneAppInstallerOptions(DotNetPublishAppInstallerOptions? options)
    {
        if (options is null)
            return null;

        return new DotNetPublishAppInstallerOptions
        {
            Enabled = options.Enabled,
            Uri = options.Uri,
            HoursBetweenUpdateChecks = options.HoursBetweenUpdateChecks,
            ShowPrompt = options.ShowPrompt,
            UpdateBlocksActivation = options.UpdateBlocksActivation,
            AutomaticBackgroundTask = options.AutomaticBackgroundTask,
            ForceUpdateFromAnyVersion = options.ForceUpdateFromAnyVersion,
            UpdateUris = NormalizeUriStrings(options.UpdateUris),
            SchemaVersion = options.SchemaVersion
        };
    }

    private static DotNetPublishBundle[] CloneBundles(DotNetPublishBundle[] bundles)
    {
        return (bundles ?? Array.Empty<DotNetPublishBundle>())
            .Where(b => b is not null)
            .Select(b => new DotNetPublishBundle
            {
                Id = b.Id,
                PrepareFromTarget = b.PrepareFromTarget,
                Runtimes = NormalizeStrings(b.Runtimes),
                Frameworks = NormalizeStrings(b.Frameworks),
                Styles = NormalizeStyles(b.Styles),
                OutputPath = b.OutputPath,
                PrimarySubdirectory = b.PrimarySubdirectory,
                ClearOutput = b.ClearOutput,
                Zip = b.Zip,
                ZipPath = b.ZipPath,
                ZipNameTemplate = b.ZipNameTemplate,
                Includes = CloneBundleIncludes(b.Includes),
                CopyItems = CloneBundleCopyItems(b.CopyItems),
                ModuleIncludes = CloneBundleModuleIncludes(b.ModuleIncludes),
                GeneratedScripts = CloneBundleGeneratedScripts(b.GeneratedScripts),
                Scripts = CloneBundleScripts(b.Scripts),
                PostProcess = CloneBundlePostProcessOptions(b.PostProcess)
            })
            .ToArray();
    }

    private static DotNetPublishBundleInclude[] CloneBundleIncludes(DotNetPublishBundleInclude[] includes)
    {
        return (includes ?? Array.Empty<DotNetPublishBundleInclude>())
            .Where(i => i is not null)
            .Select(i => new DotNetPublishBundleInclude
            {
                Target = i.Target,
                Subdirectory = i.Subdirectory,
                Framework = i.Framework,
                Runtime = i.Runtime,
                Style = i.Style,
                Required = i.Required
            })
            .ToArray();
    }

    private static DotNetPublishBundleCopyItem[] CloneBundleCopyItems(DotNetPublishBundleCopyItem[] items)
    {
        return (items ?? Array.Empty<DotNetPublishBundleCopyItem>())
            .Where(i => i is not null)
            .Select(i => new DotNetPublishBundleCopyItem
            {
                SourcePath = i.SourcePath,
                DestinationPath = i.DestinationPath,
                Required = i.Required,
                ClearDestination = i.ClearDestination
            })
            .ToArray();
    }

    private static DotNetPublishBundleModuleInclude[] CloneBundleModuleIncludes(DotNetPublishBundleModuleInclude[] modules)
    {
        return (modules ?? Array.Empty<DotNetPublishBundleModuleInclude>())
            .Where(m => m is not null)
            .Select(m => new DotNetPublishBundleModuleInclude
            {
                ModuleName = m.ModuleName,
                SourcePath = m.SourcePath,
                DestinationPath = m.DestinationPath,
                Required = m.Required,
                ClearDestination = m.ClearDestination
            })
            .ToArray();
    }

    private static DotNetPublishBundleGeneratedScript[] CloneBundleGeneratedScripts(DotNetPublishBundleGeneratedScript[] scripts)
    {
        return (scripts ?? Array.Empty<DotNetPublishBundleGeneratedScript>())
            .Where(s => s is not null)
            .Select(s => new DotNetPublishBundleGeneratedScript
            {
                TemplatePath = s.TemplatePath,
                Template = s.Template,
                OutputPath = s.OutputPath,
                Tokens = CloneDictionary(s.Tokens),
                Overwrite = s.Overwrite,
                SignProfile = s.SignProfile,
                Sign = DotNetPublishSigningProfileResolver.CloneSignOptions(s.Sign),
                SignOverrides = DotNetPublishSigningProfileResolver.CloneSignPatch(s.SignOverrides)
            })
            .ToArray();
    }

    private static DotNetPublishBundleScript[] CloneBundleScripts(DotNetPublishBundleScript[] scripts)
    {
        return (scripts ?? Array.Empty<DotNetPublishBundleScript>())
            .Where(s => s is not null)
            .Select(s => new DotNetPublishBundleScript
            {
                Path = s.Path,
                Arguments = NormalizeStrings(s.Arguments),
                WorkingDirectory = s.WorkingDirectory,
                TimeoutSeconds = s.TimeoutSeconds,
                PreferPwsh = s.PreferPwsh,
                Required = s.Required
            })
            .ToArray();
    }

    private static DotNetPublishCommandHook[] CloneCommandHooks(DotNetPublishCommandHook[]? hooks)
    {
        return (hooks ?? Array.Empty<DotNetPublishCommandHook>())
            .Where(h => h is not null)
            .Select(h => new DotNetPublishCommandHook
            {
                Id = h.Id,
                Phase = h.Phase,
                Command = h.Command,
                Arguments = NormalizeArguments(h.Arguments),
                WorkingDirectory = h.WorkingDirectory,
                Environment = CloneDictionary(h.Environment),
                GeneratedOutputs = NormalizeStrings(h.GeneratedOutputs),
                TimeoutSeconds = h.TimeoutSeconds,
                Required = h.Required,
                Targets = NormalizeStrings(h.Targets),
                Runtimes = NormalizeStrings(h.Runtimes),
                Frameworks = NormalizeStrings(h.Frameworks),
                Styles = NormalizeStyles(h.Styles)
            })
            .ToArray();
    }

    private static DotNetPublishBenchmarkGate[] CloneBenchmarkGates(DotNetPublishBenchmarkGate[]? gates)
    {
        return (gates ?? Array.Empty<DotNetPublishBenchmarkGate>())
            .Where(g => g is not null)
            .Select(g => new DotNetPublishBenchmarkGate
            {
                Id = g.Id,
                Enabled = g.Enabled,
                SourcePath = g.SourcePath,
                BaselinePath = g.BaselinePath,
                BaselineMode = g.BaselineMode,
                FailOnNew = g.FailOnNew,
                RelativeTolerance = g.RelativeTolerance,
                AbsoluteToleranceMs = g.AbsoluteToleranceMs,
                OnRegression = g.OnRegression,
                OnMissingMetric = g.OnMissingMetric,
                Metrics = CloneBenchmarkMetrics(g.Metrics)
            })
            .ToArray();
    }

    private static DotNetPublishBenchmarkMetric[] CloneBenchmarkMetrics(DotNetPublishBenchmarkMetric[]? metrics)
    {
        return (metrics ?? Array.Empty<DotNetPublishBenchmarkMetric>())
            .Where(m => m is not null)
            .Select(m => new DotNetPublishBenchmarkMetric
            {
                Name = m.Name,
                Source = m.Source,
                Path = m.Path,
                Pattern = m.Pattern,
                Group = m.Group,
                Aggregation = m.Aggregation,
                Required = m.Required
            })
            .ToArray();
    }

    private static DotNetPublishMsiVersionOptions? CloneMsiVersionOptions(DotNetPublishMsiVersionOptions? versioning)
    {
        if (versioning is null) return null;
        return new DotNetPublishMsiVersionOptions
        {
            ReleaseGroup = versioning.ReleaseGroup,
            Enabled = versioning.Enabled,
            Pattern = versioning.Pattern,
            Major = versioning.Major,
            Minor = versioning.Minor,
            FloorDateUtc = versioning.FloorDateUtc,
            Monotonic = versioning.Monotonic,
            StatePath = versioning.StatePath,
            Authority = versioning.Authority,
            AuthorityKey = versioning.AuthorityKey,
            GitRemote = versioning.GitRemote,
            GitTagPrefix = versioning.GitTagPrefix,
            PropertyName = versioning.PropertyName,
            ApplyToPublish = versioning.ApplyToPublish,
            PublishProperties = versioning.PublishProperties?.ToArray() ?? Array.Empty<string>(),
            AdditionalPublishTargets = versioning.AdditionalPublishTargets?.ToArray() ?? Array.Empty<string>(),
            PatchCap = versioning.PatchCap,
            AllowOutputOverwrite = versioning.AllowOutputOverwrite
        };
    }

    private static Dictionary<string, string>? CloneDictionary(Dictionary<string, string>? values)
    {
        if (values is null || values.Count == 0)
            return null;

        return new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
    }

    private static DotNetPublishMsiClientLicenseOptions? CloneMsiClientLicenseOptions(DotNetPublishMsiClientLicenseOptions? options)
    {
        if (options is null) return null;
        return new DotNetPublishMsiClientLicenseOptions
        {
            Enabled = options.Enabled,
            ClientId = options.ClientId,
            Path = options.Path,
            PathTemplate = options.PathTemplate,
            PropertyName = options.PropertyName,
            OnMissingFile = options.OnMissingFile
        };
    }

    private static DotNetPublishMatrix CloneMatrix(DotNetPublishMatrix matrix)
    {
        matrix ??= new DotNetPublishMatrix();
        return new DotNetPublishMatrix
        {
            Runtimes = NormalizeStrings(matrix.Runtimes),
            Frameworks = NormalizeStrings(matrix.Frameworks),
            Styles = NormalizeStyles(matrix.Styles),
            Include = CloneMatrixRules(matrix.Include),
            Exclude = CloneMatrixRules(matrix.Exclude)
        };
    }

    private static DotNetPublishMatrixRule[] CloneMatrixRules(DotNetPublishMatrixRule[] rules)
    {
        return (rules ?? Array.Empty<DotNetPublishMatrixRule>())
            .Where(r => r is not null)
            .Select(r => new DotNetPublishMatrixRule
            {
                Targets = NormalizeStrings(r.Targets),
                Runtime = r.Runtime,
                Framework = r.Framework,
                Style = r.Style
            })
            .ToArray();
    }

    internal static DotNetPublishTarget[] CloneTargets(DotNetPublishTarget[] targets)
    {
        return (targets ?? Array.Empty<DotNetPublishTarget>())
            .Where(t => t is not null)
            .Select(t => new DotNetPublishTarget
            {
                Name = t.Name,
                ProjectId = t.ProjectId,
                ProjectPath = t.ProjectPath,
                Kind = t.Kind,
                // Preserve invalid input for the shared matrix admission check.
                SupportedRuntimes = t.SupportedRuntimes?.ToArray()!,
                Publish = new DotNetPublishPublishOptions
                {
                    Style = t.Publish?.Style ?? DotNetPublishStyle.Portable,
                    Styles = (t.Publish?.Styles ?? Array.Empty<DotNetPublishStyle>()).ToArray(),
                    Framework = t.Publish?.Framework ?? string.Empty,
                    Frameworks = (t.Publish?.Frameworks ?? Array.Empty<string>()).ToArray(),
                    Runtimes = (t.Publish?.Runtimes ?? Array.Empty<string>()).ToArray(),
                    OutputPath = t.Publish?.OutputPath,
                    UseStaging = t.Publish?.UseStaging ?? true,
                    ClearOutput = t.Publish?.ClearOutput ?? true,
                    Slim = t.Publish?.Slim ?? true,
                    KeepSymbols = t.Publish?.KeepSymbols ?? false,
                    KeepDocs = t.Publish?.KeepDocs ?? false,
                    PruneReferences = t.Publish?.PruneReferences ?? true,
                    Zip = t.Publish?.Zip ?? false,
                    ZipPath = t.Publish?.ZipPath,
                    ZipNameTemplate = t.Publish?.ZipNameTemplate,
                    RenameTo = t.Publish?.RenameTo,
                    ExecutableIdentity = t.Publish?.ExecutableIdentity,
                    ReadyToRun = t.Publish?.ReadyToRun,
                    MsBuildProperties = t.Publish?.MsBuildProperties is null
                        ? null
                        : new Dictionary<string, string>(t.Publish.MsBuildProperties, StringComparer.OrdinalIgnoreCase),
                    StyleOverrides = CloneStyleOverrides(t.Publish?.StyleOverrides),
                    Sign = DotNetPublishSigningProfileResolver.CloneSignOptions(t.Publish?.Sign),
                    SignProfile = t.Publish?.SignProfile,
                    SignOverrides = DotNetPublishSigningProfileResolver.CloneSignPatch(t.Publish?.SignOverrides),
                    Service = CloneServicePackageOptions(t.Publish?.Service),
                    State = CloneStatePreservationOptions(t.Publish?.State),
                    Components = CloneComponentOptions(t.Publish?.Components)
                }
            })
            .ToArray();
    }

    private static DotNetPublishComponentOptions? CloneComponentOptions(DotNetPublishComponentOptions? options)
        => options is null
            ? null
            : new DotNetPublishComponentOptions
            {
                ComponentListPath = options.ComponentListPath,
                LicensesPath = options.LicensesPath,
                LicenseTexts = options.LicenseTexts is null
                    ? null
                    : new Dictionary<string, string>(options.LicenseTexts, StringComparer.OrdinalIgnoreCase)
            };

    private static Dictionary<string, DotNetPublishStyleOverride>? CloneStyleOverrides(
        Dictionary<string, DotNetPublishStyleOverride>? overrides)
    {
        if (overrides is null || overrides.Count == 0)
            return null;

        var clone = new Dictionary<string, DotNetPublishStyleOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in overrides)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null)
                continue;

            clone[kv.Key.Trim()] = new DotNetPublishStyleOverride
            {
                MsBuildProperties = kv.Value.MsBuildProperties is null
                    ? null
                    : new Dictionary<string, string>(kv.Value.MsBuildProperties, StringComparer.OrdinalIgnoreCase)
            };
        }

        return clone.Count == 0 ? null : clone;
    }

    private static DotNetPublishServicePackageOptions? CloneServicePackageOptions(DotNetPublishServicePackageOptions? service)
    {
        if (service is null) return null;
        return new DotNetPublishServicePackageOptions
        {
            ServiceName = service.ServiceName,
            DisplayName = service.DisplayName,
            Description = service.Description,
            ExecutablePath = service.ExecutablePath,
            Arguments = service.Arguments,
            GenerateInstallScript = service.GenerateInstallScript,
            GenerateUninstallScript = service.GenerateUninstallScript,
            GenerateRunOnceScript = service.GenerateRunOnceScript,
            Lifecycle = CloneServiceLifecycleOptions(service.Lifecycle),
            Recovery = CloneServiceRecoveryOptions(service.Recovery),
            ConfigBootstrap = CloneConfigBootstrapRules(service.ConfigBootstrap),
            FileCleanup = CloneServiceFileCleanupOptions(service.FileCleanup),
            DelayedAutoStart = service.DelayedAutoStart,
            Deployment = CloneServiceDeploymentOptions(service.Deployment)
        };
    }

    private static DotNetPublishServiceDeploymentOptions? CloneServiceDeploymentOptions(DotNetPublishServiceDeploymentOptions? deployment)
    {
        if (deployment is null) return null;
        var folder = deployment.ProtectedFolder;
        return new DotNetPublishServiceDeploymentOptions
        {
            InstallPath = string.IsNullOrWhiteSpace(deployment.InstallPath) ? null : deployment.InstallPath!.Trim(),
            ProtectedFolder = folder is null
                ? null
                : new DotNetPublishServiceProtectedFolderOptions
                {
                    ReadAccess = NormalizeStrings(folder.ReadAccess),
                    WritablePaths = NormalizeStrings(folder.WritablePaths),
                    // Arguments keep their order and repetitions.
                    WritablePathsCommand = folder.WritablePathsCommand?.ToArray() ?? Array.Empty<string>()
                }
        };
    }

    private static DotNetPublishServiceFileCleanupOptions? CloneServiceFileCleanupOptions(DotNetPublishServiceFileCleanupOptions? cleanup)
    {
        if (cleanup is null) return null;
        return new DotNetPublishServiceFileCleanupOptions
        {
            Enabled = cleanup.Enabled,
            BackupPath = string.IsNullOrWhiteSpace(cleanup.BackupPath) ? null : cleanup.BackupPath!.Trim(),
            ProtectedPaths = NormalizeStrings(cleanup.ProtectedPaths),
            LegacyFiles = NormalizeStrings(cleanup.LegacyFiles)
        };
    }

    private static DotNetPublishStatePreservationOptions? CloneStatePreservationOptions(DotNetPublishStatePreservationOptions? state)
    {
        if (state is null) return null;
        return new DotNetPublishStatePreservationOptions
        {
            Enabled = state.Enabled,
            StoragePath = state.StoragePath,
            ClearStorage = state.ClearStorage,
            OnMissingSource = state.OnMissingSource,
            OnRestoreFailure = state.OnRestoreFailure,
            Rules = CloneStateRules(state.Rules)
        };
    }

    private static DotNetPublishStateRule[] CloneStateRules(DotNetPublishStateRule[]? rules)
    {
        return (rules ?? Array.Empty<DotNetPublishStateRule>())
            .Where(r => r is not null)
            .Select(r => new DotNetPublishStateRule
            {
                SourcePath = r.SourcePath,
                DestinationPath = r.DestinationPath,
                Overwrite = r.Overwrite
            })
            .ToArray();
    }

    private static DotNetPublishServiceLifecycleOptions? CloneServiceLifecycleOptions(DotNetPublishServiceLifecycleOptions? lifecycle)
    {
        if (lifecycle is null) return null;
        return new DotNetPublishServiceLifecycleOptions
        {
            Enabled = lifecycle.Enabled,
            Mode = lifecycle.Mode,
            StopIfExists = lifecycle.StopIfExists,
            DeleteIfExists = lifecycle.DeleteIfExists,
            Install = lifecycle.Install,
            Start = lifecycle.Start,
            Verify = lifecycle.Verify,
            StopTimeoutSeconds = lifecycle.StopTimeoutSeconds,
            HealthChecks = CloneServiceHealthChecks(lifecycle.HealthChecks),
            WhatIf = lifecycle.WhatIf,
            OnUnsupportedPlatform = lifecycle.OnUnsupportedPlatform,
            OnExecutionFailure = lifecycle.OnExecutionFailure
        };
    }

    private static DotNetPublishServiceHealthCheck[] CloneServiceHealthChecks(DotNetPublishServiceHealthCheck[]? checks)
    {
        return (checks ?? Array.Empty<DotNetPublishServiceHealthCheck>())
            .Where(check => check is not null)
            .Select(check => new DotNetPublishServiceHealthCheck
            {
                Id = check.Id,
                Uri = check.Uri,
                ExpectedStatusCode = check.ExpectedStatusCode,
                JsonPath = check.JsonPath,
                ExpectedValue = check.ExpectedValue,
                TimeoutSeconds = check.TimeoutSeconds,
                PollIntervalMilliseconds = check.PollIntervalMilliseconds,
                OnFailure = check.OnFailure
            })
            .ToArray();
    }

    private static DotNetPublishServiceRecoveryOptions? CloneServiceRecoveryOptions(DotNetPublishServiceRecoveryOptions? recovery)
    {
        if (recovery is null) return null;
        return new DotNetPublishServiceRecoveryOptions
        {
            Enabled = recovery.Enabled,
            ResetPeriodSeconds = recovery.ResetPeriodSeconds,
            RestartDelaySeconds = recovery.RestartDelaySeconds,
            RestartDelaySequenceSeconds = recovery.RestartDelaySequenceSeconds?.ToArray() ?? Array.Empty<int>(),
            ApplyToNonCrashFailures = recovery.ApplyToNonCrashFailures,
            OnFailure = recovery.OnFailure
        };
    }

    private static DotNetPublishConfigBootstrapRule[] CloneConfigBootstrapRules(DotNetPublishConfigBootstrapRule[]? rules)
    {
        return (rules ?? Array.Empty<DotNetPublishConfigBootstrapRule>())
            .Where(r => r is not null)
            .Select(r => new DotNetPublishConfigBootstrapRule
            {
                SourcePath = r.SourcePath,
                DestinationPath = r.DestinationPath,
                Overwrite = r.Overwrite,
                OnMissingSource = r.OnMissingSource
            })
            .ToArray();
    }
}
