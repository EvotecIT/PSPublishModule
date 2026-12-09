using System.Text;
using System.Text.Json;

namespace PowerForge;

/// <summary>
/// Writes the unified release manifest and checksum files and builds release asset entries.
/// </summary>
internal static partial class PowerForgeReleaseManifestWriter
{
    internal static void RewriteReleaseSummaryFiles(PowerForgeReleaseResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.ReleaseManifestPath))
            WriteReleaseManifest(result, result.ReleaseManifestPath!);
        if (!string.IsNullOrWhiteSpace(result.ReleaseChecksumsPath))
            WriteReleaseChecksums(result, result.ReleaseChecksumsPath!);
    }

    private static object? BuildPackageManifestSection(ProjectBuildHostExecutionResult? packages)
    {
        var release = packages?.Result.Release;
        if (release is null)
            return null;

        return new
        {
            release.ResolvedVersion,
            PublishedPackages = release.PublishedPackages.ToArray(),
            Projects = release.Projects.Select(project => new
            {
                project.ProjectName,
                project.PackageId,
                project.NewVersion,
                Packages = project.Packages.ToArray(),
                SymbolPackages = project.SymbolPackages.ToArray(),
                project.ReleaseZipPath
            }).ToArray()
        };
    }

    internal static void WriteReleaseManifest(PowerForgeReleaseResult result, string manifestPath)
    {
        var manifest = new
        {
            schemaVersion = 1,
            createdUtc = DateTime.UtcNow.ToString("o"),
            configPath = result.ConfigPath,
            assets = result.ReleaseAssets,
            assetEntries = result.ReleaseAssetEntries.Select(entry => new
            {
                entry.Path,
                category = entry.Category.ToString(),
                entry.Source,
                entry.Target,
                entry.PackageId,
                entry.Version,
                entry.Runtime,
                entry.Framework,
                entry.Style,
                entry.BundleId,
                entry.RelativeStagePath,
                entry.StagedPath
            }).ToArray(),
            module = BuildModuleManifestSection(result.ModulePlan, result.Module, result.ModuleAssets),
            packages = BuildPackageManifestSection(result.Packages),
            legacyTools = BuildLegacyToolsManifestSection(result.Tools),
            dotNetTools = BuildDotNetToolsManifestSection(result.DotNetTools),
            appleApps = BuildAppleAppsManifestSection(result.AppleAppPlan, result.AppleApps),
            githubReleases = result.ToolGitHubReleases,
            unifiedGithubRelease = result.UnifiedGitHubRelease
        };

        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        var json = JsonSerializer.Serialize(manifest, PowerForgeJson.Report) + Environment.NewLine;
        File.WriteAllText(manifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static object? BuildAppleAppsManifestSection(
        PowerForgeAppleReleasePlan? plan,
        PowerForgeAppleAppReleaseResult[] results)
    {
        if (plan is null && (results is null || results.Length == 0))
            return null;

        return new
        {
            plan = plan is null ? null : new
            {
                plan.ProjectRoot,
                Action = plan.Action.ToString(),
                ShipPhase = plan.ShipPhase?.ToString(),
                plan.ShipTestFlightTargets,
                plan.ShipAppStoreTargets,
                plan.ShipReuseRemoteScreenshots,
                plan.Configuration,
                plan.Archive,
                plan.Upload,
                plan.SyncScreenshots,
                plan.SyncMetadata,
                plan.SyncAppInfo,
                plan.CheckGovernance,
                plan.PrepareDistribution,
                plan.SelectBuildForDistribution,
                plan.AllowUnprocessedDistributionBuild,
                plan.ScreenshotConfigPath,
                plan.ScreenshotConfigPaths,
                plan.MetadataConfigPath,
                plan.MetadataConfigPaths,
                plan.AppInfoConfigPath,
                plan.AppInfoConfigPaths,
                plan.GovernanceConfigPath,
                plan.GovernanceConfigPaths,
                plan.ReplaceScreenshots,
                plan.CheckReleaseReadiness,
                plan.DistributeTestFlight,
                plan.TestFlightBetaGroupIds,
                plan.TestFlightBetaGroupNames,
                TestFlightTesterCount = plan.TestFlightTesterEmails.Length,
                plan.CreateMissingTestFlightTesters,
                plan.AllowUnprocessedTestFlightBuild,
                plan.SubmitTestFlightBetaReview,
                plan.SubmitForReview,
                plan.AllowUnselectedReviewBuild,
                plan.AllowUnprocessedReviewBuild,
                plan.SkipReviewReadinessCheck,
                plan.AllowReviewSubmissionWhenNotReady,
                plan.ReleaseApprovedVersion,
                plan.AllowNonPendingDeveloperRelease,
                plan.XcodeBuildExecutable,
                plan.AllowProvisioningUpdates,
                plan.ManageAppVersionAndBuildNumber,
                plan.UploadSymbols,
                plan.GenerateAppStoreInformation,
                plan.SigningStyle,
                AppStoreConnectApiKeyConfigured = !string.IsNullOrWhiteSpace(plan.AppStoreConnectApiKeyPath),
                apps = plan.Apps.Select(app => new
                {
                    app.Name,
                    app.BundleId,
                    Platform = app.Platform.ToString(),
                    ArchiveVariant = app.ArchiveVariant.ToString(),
                    app.AppStoreConnectAppId,
                    app.ProjectPath,
                    app.IsWorkspace,
                    app.Scheme,
                    app.Configuration,
                    app.Destination,
                    app.ArchivePath,
                    app.ExportPath,
                    app.TeamId,
                    app.Upload,
                    app.ShipToTestFlight,
                    app.ShipToAppStoreReview,
                    app.VersionUpdateRequested,
                    app.MarketingVersion,
                    app.BuildNumber,
                    BuildNumberPolicy = app.BuildNumberPolicy.ToString()
                }).ToArray()
            },
            results = (results ?? Array.Empty<PowerForgeAppleAppReleaseResult>()).Select(result => new
            {
                app = result.Plan.Name,
                result.Success,
                result.ErrorMessage,
                versionUpdate = result.VersionUpdate is null ? null : new
                {
                    result.VersionUpdate.ProjectFilePath,
                    result.VersionUpdate.Changed,
                    result.VersionUpdate.WhatIf,
                    before = new
                    {
                        result.VersionUpdate.Before.MarketingVersion,
                        result.VersionUpdate.Before.BuildNumber
                    },
                    after = new
                    {
                        result.VersionUpdate.After.MarketingVersion,
                        result.VersionUpdate.After.BuildNumber
                    }
                },
                archive = result.Archive is null ? null : new
                {
                    result.Archive.ArchivePath,
                    result.Archive.Destination,
                    result.Archive.Succeeded,
                    ExitCode = result.Archive.ProcessResult.ExitCode
                },
                upload = result.Upload is null ? null : new
                {
                    result.Upload.ArchivePath,
                    result.Upload.ExportPath,
                    result.Upload.ExportOptionsPlistPath,
                    result.Upload.Succeeded,
                    ExitCode = result.Upload.ProcessResult.ExitCode
                },
                distribution = result.Distribution is null ? null : new
                {
                    result.Distribution.AppId,
                    result.Distribution.VersionString,
                    result.Distribution.BuildNumber,
                    Platform = result.Distribution.Platform.ToString(),
                    VersionId = result.Distribution.Version?.Id,
                    BuildId = result.Distribution.Build?.Id,
                    result.Distribution.CreatedVersion,
                    result.Distribution.SelectedBuild,
                    result.Distribution.PreviousBuildId,
                    ScreenshotSetCount = result.Distribution.ScreenshotResults.Length > 0
                        ? result.Distribution.ScreenshotResults.Sum(static value => value.ScreenshotSets.Length)
                        : result.Distribution.Screenshots?.ScreenshotSets.Length ?? 0,
                    ScreenshotLocales = result.Distribution.ScreenshotResults.Select(static value => value.Localization.Locale).ToArray(),
                    MetadataUpdatedFields = result.Distribution.MetadataResults.SelectMany(static value => value.UpdatedFields).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    AppInfoMetadataUpdatedFields = result.Distribution.AppInfoMetadataResults
                        .SelectMany(metadata => metadata.UpdatedFields)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray(),
                    ReadinessReady = result.Distribution.Readiness?.IsReady,
                    ReadinessChecks = result.Distribution.Readiness?.Checks.Select(check => new
                    {
                        check.Name,
                        check.Passed,
                        check.Message
                    }).ToArray(),
                    result.Distribution.Messages
                },
                testFlight = result.TestFlight is null ? null : new
                {
                    BuildId = result.TestFlight.Build.Id,
                    BuildNumber = result.TestFlight.Build.Version,
                    BetaGroups = result.TestFlight.BetaGroups.Select(group => new
                    {
                        group.Id,
                        group.Name,
                        group.PublicLinkEnabled
                    }).ToArray(),
                    TesterCount = result.TestFlight.Testers.Length,
                    result.TestFlight.Messages
                },
                testFlightBetaReviewSubmission = result.TestFlightBetaReviewSubmission is null ? null : new
                {
                    result.TestFlightBetaReviewSubmission.AppId,
                    result.TestFlightBetaReviewSubmission.VersionString,
                    result.TestFlightBetaReviewSubmission.BuildNumber,
                    Platform = result.TestFlightBetaReviewSubmission.Platform.ToString(),
                    BuildId = result.TestFlightBetaReviewSubmission.Build.Id,
                    SubmissionId = result.TestFlightBetaReviewSubmission.Submission.Id,
                    result.TestFlightBetaReviewSubmission.Submission.BetaReviewState,
                    result.TestFlightBetaReviewSubmission.Submission.SubmittedDate,
                    result.TestFlightBetaReviewSubmission.Messages
                },
                reviewSubmission = result.ReviewSubmission is null ? null : new
                {
                    result.ReviewSubmission.AppId,
                    result.ReviewSubmission.VersionString,
                    result.ReviewSubmission.BuildNumber,
                    Platform = result.ReviewSubmission.Platform.ToString(),
                    VersionId = result.ReviewSubmission.Version.Id,
                    BuildId = result.ReviewSubmission.Build?.Id,
                    ReviewSubmissionId = result.ReviewSubmission.ReviewSubmission.Id,
                    result.ReviewSubmission.ReviewSubmission.IsSubmitted,
                    result.ReviewSubmission.ReviewSubmission.State,
                    ReviewSubmissionItemId = result.ReviewSubmission.ReviewSubmissionItem?.Id,
                    ReadinessReady = result.ReviewSubmission.Readiness?.IsReady,
                    result.ReviewSubmission.Messages
                },
                versionRelease = result.VersionRelease is null ? null : new
                {
                    result.VersionRelease.AppId,
                    result.VersionRelease.VersionString,
                    Platform = result.VersionRelease.Platform.ToString(),
                    VersionId = result.VersionRelease.Version.Id,
                    result.VersionRelease.Version.AppStoreState,
                    result.VersionRelease.Version.AppVersionState,
                    ReleaseRequestId = result.VersionRelease.ReleaseRequest.Id,
                    result.VersionRelease.Messages
                }
            }).ToArray()
        };
    }

    internal static void WriteReleaseChecksums(PowerForgeReleaseResult result, string checksumsPath)
    {
        var checksumInputs = new List<string>(result.ReleaseAssets);
        if (!string.IsNullOrWhiteSpace(result.ReleaseManifestPath) && File.Exists(result.ReleaseManifestPath))
            checksumInputs.Add(result.ReleaseManifestPath!);

        var uniqueChecksumInputs = checksumInputs
            .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string fullChecksumsPath = Path.GetFullPath(checksumsPath);
        string? checksumInputCollision = uniqueChecksumInputs.FirstOrDefault(path =>
            string.Equals(Path.GetFullPath(path), fullChecksumsPath, StringComparison.OrdinalIgnoreCase));
        if (checksumInputCollision is not null)
        {
            throw new InvalidOperationException(
                $"Unified release checksum destination collides with release input '{checksumInputCollision}'.");
        }

        string[] collidingAssetNames = uniqueChecksumInputs
            .Concat(new[] { fullChecksumsPath })
            .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key ?? string.Empty)
            .ToArray();
        if (collidingAssetNames.Length > 0)
        {
            throw new InvalidOperationException(
                "Unified GitHub release assets must have unique file names before checksums are written: " +
                string.Join(", ", collidingAssetNames));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullChecksumsPath)!);
        var lines = uniqueChecksumInputs
            .Select(path => $"{PowerForgeReleaseService.ComputeSha256(path!)} *{Path.GetFileName(path!)}")
            .ToArray();
        File.WriteAllLines(fullChecksumsPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static object? BuildLegacyToolsManifestSection(PowerForgeToolReleaseResult? tools)
    {
        if (tools is null)
            return null;

        return new
        {
            Artefacts = tools.Artefacts,
            tools.ManifestPaths
        };
    }

    private static object? BuildDotNetToolsManifestSection(DotNetPublishResult? tools)
    {
        if (tools is null)
            return null;

        return new
        {
            tools.ManifestJsonPath,
            tools.ManifestTextPath,
            tools.ChecksumsPath,
            tools.RunReportPath,
            tools.RunReportMarkdownPath,
            tools.Artefacts,
            tools.MsiBuilds,
            tools.StorePackages
        };
    }

    private static object? BuildModuleManifestSection(
        PowerForgeModuleReleasePlanSummary? modulePlan,
        ModuleBuildHostExecutionResult? module,
        string[]? moduleAssets)
    {
        var assets = (moduleAssets ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();

        if (modulePlan is null && module is null && assets.Length == 0)
            return null;

        return new
        {
            plan = modulePlan,
            module?.Succeeded,
            module?.ExitCode,
            duration = module?.Duration,
            module?.Executable,
            Assets = assets
        };
    }
}
