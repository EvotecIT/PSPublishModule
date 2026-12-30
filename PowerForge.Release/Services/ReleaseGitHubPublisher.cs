using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

/// <summary>
/// Publishes unified, legacy tool and DotNet tool releases to GitHub, including verified registry-asset recovery.
/// </summary>
internal sealed partial class ReleaseGitHubPublisher
{
    private readonly ILogger _logger;
    private readonly Func<GitHubReleasePublishRequest, CancellationToken, GitHubReleasePublishResult> _publishGitHubRelease;
    private readonly Func<string, string, IEnumerable<string>, CancellationToken, string[]>? _restorePublishedNuGetAssets;
    private readonly Func<string, string, string, IEnumerable<string>, CancellationToken, string[]>? _restorePublishedModuleAssets;
    private readonly Func<string, string, string, string, GitHubReleaseVersionOccupancy> _probeGitHubReleaseVersion;
    private readonly Func<PowerForgeReleaseSpec, PowerForgeReleaseRequest, PowerForgeReleaseResult, string, string?, IEnumerable<string>, bool> _validateRecoveredGitHubAssets;

    internal ReleaseGitHubPublisher(
        ILogger logger,
        Func<GitHubReleasePublishRequest, CancellationToken, GitHubReleasePublishResult> publishGitHubRelease,
        Func<string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedNuGetAssets,
        Func<string, string, string, IEnumerable<string>, CancellationToken, string[]>? restorePublishedModuleAssets,
        Func<string, string, string, string, GitHubReleaseVersionOccupancy> probeGitHubReleaseVersion,
        Func<PowerForgeReleaseSpec, PowerForgeReleaseRequest, PowerForgeReleaseResult, string, string?, IEnumerable<string>, bool> validateRecoveredGitHubAssets)
    {
        _logger = logger;
        _publishGitHubRelease = publishGitHubRelease;
        _restorePublishedNuGetAssets = restorePublishedNuGetAssets;
        _restorePublishedModuleAssets = restorePublishedModuleAssets;
        _probeGitHubReleaseVersion = probeGitHubReleaseVersion;
        _validateRecoveredGitHubAssets = validateRecoveredGitHubAssets;
    }

    internal static string[] IndependentDraftAssets(PowerForgeReleaseGitHubOptions options,
        PowerForgeReleaseResult result, PowerForgeReleaseRequest request)
    {
        if (!options.RecoverPublishedRegistryAssetsBeforeGitHubRelease || !options.RequirePublishedNuGetAssets ||
            !options.RequirePublishedModuleAssets || options.IsDraft || options.IsPreRelease ||
            options.ReuseExistingRelease || options.ReplaceExistingAssets || options.ExpectedExistingReleaseId.HasValue ||
            options.RequireExpectedExistingRelease || options.RequirePublishedStableRelease ||
            !IsExactGitCommitSha(options.Commitish) ||
            !string.Equals(request.ExpectedSourceRevision, options.Commitish, StringComparison.OrdinalIgnoreCase) ||
            result.ReleaseValidationIntegrity is null)
            return [];

        var files = new HashSet<string>(result.ReleaseAssets, StringComparer.Ordinal);
        return result.ReleaseAssetEntries.Where(e =>
                e.Category is PowerForgeReleaseAssetCategory.Portable or PowerForgeReleaseAssetCategory.Tool &&
                e.StagedPath != null && files.Contains(e.StagedPath) &&
                e.IsFinalPackageOutput && string.IsNullOrEmpty(e.PackageId) &&
                e.Source is ReleaseToolPlanner.NativePowerForgeArchiveSource or "DotNetPublish" or "LegacyTools" &&
                result.ReleaseValidationIntegrity.Hashes.TryGetValue(e.StagedPath, out var digest) &&
                digest.Length == 64 && digest.All(Uri.IsHexDigit) &&
                string.Equals(e.StagedSha256, digest, StringComparison.OrdinalIgnoreCase) &&
                !e.StagedPath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) &&
                !e.StagedPath.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase) &&
                !result.ReleaseAssets.Any(p => p.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetFileNameWithoutExtension(p) + ".zip", Path.GetFileName(e.StagedPath), StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.StagedPath!).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal PowerForgeUnifiedGitHubReleaseResult PublishUnifiedGitHubRelease(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        PowerForgeReleaseResult result,
        string? sharedReleaseVersion,
        PowerForgeReleaseRequest request)
    {
        var cancellationToken = request.CancellationToken;
        var gitHub = spec.GitHub ?? throw new InvalidOperationException("Unified GitHub release options were not configured.");
        var recoveryConfigurationError = IsVerifiedGitHubRecoveryRequested(gitHub)
            ? GetVerifiedGitHubRecoveryConfigurationError(gitHub)
            : null;
        if (recoveryConfigurationError is not null)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = recoveryConfigurationError
            };
        }
        var version = ResolveUnifiedReleaseVersion(gitHub, result, sharedReleaseVersion);
        if (string.IsNullOrWhiteSpace(version))
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Unable to resolve a shared release version for unified GitHub publishing."
            };
        }

        var resolved = ResolveUnifiedGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return resolved.Error;

        string[] recoveredPublishedNuGetAssets = [], recoveredPublishedPackageReleaseZips = [], recoveredPublishedModuleAssets = [];
        PowerForgeUnifiedGitHubReleaseResult? Recover(CancellationToken verificationToken)
        {
            var recoveryError = RestorePublishedNuGetAssetsForGitHubRecovery(
                spec,
                gitHub,
                result,
                resolved.Owner ?? string.Empty,
                resolved.Repository ?? string.Empty,
                version!,
                verificationToken,
                out recoveredPublishedNuGetAssets,
                out recoveredPublishedPackageReleaseZips);
            if (recoveryError is not null)
                return recoveryError;

            recoveryError = RestorePublishedModuleAssetsForGitHubRecovery(
                gitHub,
                result,
                resolved.Owner ?? string.Empty,
                resolved.Repository ?? string.Empty,
                version!,
                verificationToken,
                out recoveredPublishedModuleAssets);
            if (recoveryError is not null)
                return recoveryError;
            if (recoveredPublishedNuGetAssets.Length > 0 ||
                recoveredPublishedPackageReleaseZips.Length > 0 ||
                recoveredPublishedModuleAssets.Length > 0)
            {
                try
                {
                    var restoredPaths = recoveredPublishedNuGetAssets.Concat(recoveredPublishedPackageReleaseZips)
                        .Concat(recoveredPublishedModuleAssets);
                    if (!_validateRecoveredGitHubAssets(spec, request, result, configDirectory, sharedReleaseVersion, restoredPaths))
                    {
                        return new PowerForgeUnifiedGitHubReleaseResult { Success = false, ErrorMessage = result.ErrorMessage };
                    }
                }
                catch (Exception exception) when (!verificationToken.IsCancellationRequested)
                {
                    return new PowerForgeUnifiedGitHubReleaseResult { Success = false, ErrorMessage = exception.Message };
                }
            }
            return null;
        }

        // Tool archives do not depend on registry countersignatures. Never
        // overlap existing-release recovery, package ZIPs, or summary files.
        var independent = IndependentDraftAssets(gitHub, result, request);
        bool registryVerified = independent.Length == 0;
        if (independent.Length == 0 && Recover(cancellationToken) is { } failure)
            return failure;

        // The staging manifest also covers local configuration, reports and catalog
        // inputs. Only the final payloads and their detached evidence belong on a tool draft.
        bool standalone = PowerForgeReleaseService.UsesStandaloneToolDraft(spec, request);
        var payloads = standalone
            ? result.ReleaseAssetEntries.Where(entry => entry.IsFinalPackageOutput)
                .Select(entry => entry.StagedPath ?? entry.Path).ToArray()
            : result.ReleaseAssets;
        if (standalone && payloads.Length == 0)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "No final tool outputs were available for the draft."
            };
        }
        var expectedAssets = payloads
            .Concat(new[]
            {
                result.ReleaseManifestPath,
                result.ReleaseChecksumsPath
            })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => path!)
            .ToArray();
        var missingAssets = expectedAssets
            .Where(static path => !File.Exists(path))
            .ToArray();
        if (missingAssets.Length > 0)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "Checkpointed unified GitHub release assets are missing: " +
                               string.Join(", ", missingAssets)
            };
        }

        var duplicateAssetNames = expectedAssets
            .GroupBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .ToArray();
        if (duplicateAssetNames.Length > 0)
        {
            var collisions = duplicateAssetNames
                .Select(group => $"{group.Key}: {string.Join(", ", group)}");
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "Unified GitHub release assets must have unique file names: " +
                               string.Join("; ", collisions)
            };
        }

        var assets = expectedAssets;
        if (assets.Length == 0)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                Success = false,
                ErrorMessage = "No staged release assets were available for unified GitHub publishing."
            };
        }

        var tagTemplate = string.IsNullOrWhiteSpace(gitHub.TagTemplate)
            ? "v{Version}"
            : gitHub.TagTemplate!;
        var releaseNameTemplate = string.IsNullOrWhiteSpace(gitHub.ReleaseNameTemplate)
            ? "{Repository} {Version}"
            : gitHub.ReleaseNameTemplate!;
        var tagName = ApplyUnifiedGitHubTemplate(tagTemplate, resolved.Repository!, version!);
        var releaseName = ApplyUnifiedGitHubTemplate(releaseNameTemplate, resolved.Repository!, version!);

        try
        {
            if (string.Equals(gitHub.Commitish, "HEAD", StringComparison.Ordinal))
                throw new InvalidOperationException("GitHub.Commitish HEAD requires a verified DotNet publish source checkout before publishing.");
            var commitish = ResolveBuiltReleaseCommitish(gitHub, result);
            var publishResult = _publishGitHubRelease(
                new GitHubReleasePublishRequest
                {
                    Owner = resolved.Owner!,
                    Repository = resolved.Repository!,
                    Token = resolved.Token!,
                    TagName = tagName,
                    ReleaseName = releaseName,
                    Commitish = commitish,
                    ExpectedTagCommitSha = GitObjectId.IsFull(commitish) ? commitish : null,
                    GenerateReleaseNotes = gitHub.GenerateReleaseNotes,
                    IsDraft = gitHub.IsDraft,
                    IsPreRelease = gitHub.IsPreRelease,
                    ReuseExistingReleaseOnConflict = gitHub.ReuseExistingRelease,
                    RequireExpectedExistingRelease = gitHub.RequireExpectedExistingRelease,
                    ExpectedExistingReleaseId = gitHub.ExpectedExistingReleaseId,
                    RequirePublishedStableRelease = gitHub.RequirePublishedStableRelease,
                    ReplaceExistingAssets = gitHub.ReuseExistingRelease && gitHub.ReplaceExistingAssets,
                    AssetFilePaths = assets,
                    IndependentDraftAssets = independent,
                    CompleteRegistryVerification = independent.Length == 0 ? null : token =>
                    {
                        if (Recover(token) is { } error)
                            throw new InvalidOperationException(error.ErrorMessage ?? "Registry verification failed.");
                        registryVerified = true;
                    },
                    RevalidateBeforePromotion = independent.Length == 0 ? null : () =>
                    {
                        if (!registryVerified) throw new InvalidOperationException("Registry verification is incomplete.");
                        ValidatePostBuildSourceState(request);
                        ValidateReleaseValidationIntegrity(result, request.CancellationToken);
                        return result.ReleaseValidationIntegrity!.Hashes;
                    },
                    Progress = request.Progress is IPowerForgeReleaseProgressReporterV2 detailedProgress
                        ? new GitHubReleaseProgressAdapter(detailedProgress)
                        : null
                },
                cancellationToken);
            if (publishResult.Succeeded && !registryVerified)
                throw new InvalidOperationException("Publisher did not complete registry verification.");

            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner!,
                Repository = resolved.Repository!,
                Version = version!,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = publishResult.Succeeded,
                ReleaseUrl = publishResult.HtmlUrl,
                ReusedExistingRelease = publishResult.ReusedExistingRelease,
                ErrorMessage = publishResult.Succeeded ? null : "Unified GitHub release publish failed.",
                SkippedExistingAssets = publishResult.SkippedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                ReplacedExistingAssets = publishResult.ReplacedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                UploadedAssets = publishResult.UploadedAssets?.ToArray() ?? Array.Empty<string>(),
                RecoveredPublishedNuGetAssets = recoveredPublishedNuGetAssets,
                RecoveredPublishedPackageReleaseZips = recoveredPublishedPackageReleaseZips,
                RecoveredPublishedModuleAssets = recoveredPublishedModuleAssets
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PowerForgeUnifiedGitHubReleaseResult
            {
                Owner = resolved.Owner ?? string.Empty,
                Repository = resolved.Repository ?? string.Empty,
                Version = version!,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    internal PowerForgeToolGitHubReleaseResult[] PublishLegacyToolGitHubReleases(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        PowerForgeToolReleaseResult result,
        string? sourceCommit,
        CancellationToken cancellationToken)
    {
        var gitHub = spec.Tools?.GitHub ?? new PowerForgeToolReleaseGitHubOptions();
        var resolved = ResolveGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return new[] { resolved.Error };

        var artefactGroups = result.Artefacts
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ZipPath))
            .GroupBy(entry => (Target: entry.Target, Version: entry.Version))
            .ToArray();

        if (artefactGroups.Length == 0)
        {
            return new[]
            {
                new PowerForgeToolGitHubReleaseResult
                {
                    Success = false,
                    ErrorMessage = "Tool GitHub publishing requires zip assets, but no ZipPath values were produced."
                }
            };
        }

        var results = new List<PowerForgeToolGitHubReleaseResult>();
        foreach (var group in artefactGroups)
        {
            var assets = group
                .Select(entry => entry.ZipPath!)
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (assets.Length == 0)
            {
                results.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = group.Key.Target,
                    Version = group.Key.Version,
                    Success = false,
                    ErrorMessage = $"No zip assets found on disk for tool target '{group.Key.Target}'."
                });
                continue;
            }

            results.Add(PublishGitHubRelease(
                resolved.Owner!,
                resolved.Repository!,
                resolved.Token!,
                gitHub,
                group.Key.Target,
                group.Key.Version,
                assets,
                ResolveToolReleaseCommitish(spec, sourceCommit),
                cancellationToken));
        }

        return results.ToArray();
    }

    internal PowerForgeToolGitHubReleaseResult[] PublishDotNetToolGitHubReleases(
        PowerForgeReleaseSpec spec,
        string configDirectory,
        DotNetPublishPlan plan,
        DotNetPublishResult result,
        string? sharedReleaseVersion,
        string? sourceCommit,
        PowerForgeReleaseRequest request)
    {
        CancellationToken cancellationToken = request.CancellationToken;
        var gitHub = spec.Tools?.GitHub ?? new PowerForgeToolReleaseGitHubOptions();
        var resolved = ResolveGitHubConfiguration(spec, gitHub, configDirectory);
        if (resolved.Error is not null)
            return new[] { resolved.Error };

        var globalAssets = new[]
        {
            result.ManifestJsonPath,
            result.ManifestTextPath,
            result.RunReportPath,
            result.RunReportMarkdownPath
        };

        var releases = new List<PowerForgeToolGitHubReleaseResult>();
        foreach (var target in plan.Targets ?? Array.Empty<DotNetPublishTargetPlan>())
        {
            var version = ResolveDotNetTargetVersion(target.Name, plan, sharedReleaseVersion);
            if (string.IsNullOrWhiteSpace(version))
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Success = false,
                    ErrorMessage = $"Unable to resolve version for DotNet publish target '{target.Name}'."
                });
                continue;
            }

            var assets = new List<string>();
            if (!TryBuildDotNetGitHubRunnableAssets(
                    plan,
                    target,
                    result,
                    out List<string> runnableAssets,
                    out string checksumDirectory,
                    out string safeTarget,
                    out string? artefactError))
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Version = version ?? string.Empty,
                    Success = false,
                    ErrorMessage = artefactError ?? $"No runnable release artifact was produced for DotNet publish target '{target.Name}'."
                });
                continue;
            }
            assets.AddRange(runnableAssets);

            assets.AddRange(
                globalAssets
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Select(path => path!));

            string[] configurationAssets = GetDotNetGitHubConfigurationAssets(
                plan, Path.Combine(checksumDirectory, safeTarget + ".configuration-assets")).ToArray();
            assets.AddRange(configurationAssets);

            var uniqueAssets = assets
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (uniqueAssets.Length == 0)
            {
                releases.Add(new PowerForgeToolGitHubReleaseResult
                {
                    Target = target.Name,
                    Version = version ?? string.Empty,
                    Success = false,
                    ErrorMessage = $"No GitHub-uploadable assets were produced for DotNet publish target '{target.Name}'."
                });
                continue;
            }

            string releaseChecksumsPath = ModulePublisher.WriteGitHubChecksumCatalog(
                Path.Combine(checksumDirectory, safeTarget + ".SHA256SUMS.txt"),
                uniqueAssets);
            string[] releaseAssets = uniqueAssets
                .Concat(new[] { releaseChecksumsPath })
                .ToArray();
            IncludeReleaseOutputsInSourceGuard(request, plan.ProjectRoot,
                configurationAssets.Append(releaseChecksumsPath), configurationAssets.Append(releaseChecksumsPath));
            ValidatePostBuildSourceState(request);

            releases.Add(PublishGitHubRelease(
                resolved.Owner!,
                resolved.Repository!,
                resolved.Token!,
                gitHub,
                target.Name,
                version!,
                releaseAssets,
                ResolveToolReleaseCommitish(spec, sourceCommit),
                cancellationToken));
        }

        return releases.ToArray();
    }

    private PowerForgeToolGitHubReleaseResult PublishGitHubRelease(
        string owner,
        string repository,
        string token,
        PowerForgeToolReleaseGitHubOptions gitHub,
        string target,
        string version,
        string[] assets,
        string? commitish,
        CancellationToken cancellationToken)
    {
        var tagTemplate = string.IsNullOrWhiteSpace(gitHub.TagTemplate)
            ? "{Target}-v{Version}"
            : gitHub.TagTemplate!;
        var releaseNameTemplate = string.IsNullOrWhiteSpace(gitHub.ReleaseNameTemplate)
            ? "{Target} {Version}"
            : gitHub.ReleaseNameTemplate!;

        var tagName = ApplyGitHubTemplate(tagTemplate, target, version, repository);
        var releaseName = ApplyGitHubTemplate(releaseNameTemplate, target, version, repository);

        try
        {
            var publishResult = _publishGitHubRelease(
                new GitHubReleasePublishRequest
                {
                    Owner = owner,
                    Repository = repository,
                    Token = token,
                    TagName = tagName,
                    ReleaseName = releaseName,
                    Commitish = commitish,
                    ExpectedTagCommitSha = GitObjectId.IsFull(commitish) ? commitish : null,
                    GenerateReleaseNotes = gitHub.GenerateReleaseNotes,
                    IsPreRelease = gitHub.IsPreRelease,
                    ReuseExistingReleaseOnConflict = true,
                    ReplaceExistingAssets = gitHub.ReplaceExistingAssets,
                    AssetFilePaths = assets
                },
                cancellationToken);

            return new PowerForgeToolGitHubReleaseResult
            {
                Owner = owner,
                Repository = repository,
                Target = target,
                Version = version,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = publishResult.Succeeded,
                ReleaseUrl = publishResult.HtmlUrl,
                ReusedExistingRelease = publishResult.ReusedExistingRelease,
                ErrorMessage = publishResult.Succeeded ? null : "GitHub release publish failed.",
                SkippedExistingAssets = publishResult.SkippedExistingAssets?.ToArray() ?? Array.Empty<string>(),
                ReplacedExistingAssets = publishResult.ReplacedExistingAssets?.ToArray() ?? Array.Empty<string>()
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PowerForgeToolGitHubReleaseResult
            {
                Owner = owner,
                Repository = repository,
                Target = target,
                Version = version,
                TagName = tagName,
                ReleaseName = releaseName,
                AssetPaths = assets,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    private static (string? Owner, string? Repository, string? Token, PowerForgeToolGitHubReleaseResult? Error) ResolveGitHubConfiguration(
        PowerForgeReleaseSpec spec,
        PowerForgeToolReleaseGitHubOptions gitHub,
        string configDirectory)
    {
        var owner = string.IsNullOrWhiteSpace(gitHub.Owner)
            ? spec.Packages?.GitHubUsername
            : gitHub.Owner!.Trim();
        var repository = string.IsNullOrWhiteSpace(gitHub.Repository)
            ? spec.Packages?.GitHubRepositoryName
            : gitHub.Repository!.Trim();
        var token = ProjectBuildConfigurationLoader.ResolveSecret(
            gitHub.Token,
            gitHub.TokenFilePath,
            gitHub.TokenEnvName,
            configDirectory);

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repository))
        {
            return (null, null, null, new PowerForgeToolGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Tool GitHub publishing requires Owner and Repository."
            });
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return (null, null, null, new PowerForgeToolGitHubReleaseResult
            {
                Success = false,
                ErrorMessage = "Tool GitHub publishing requires a token."
            });
        }

        return (owner, repository, token, null);
    }
}
