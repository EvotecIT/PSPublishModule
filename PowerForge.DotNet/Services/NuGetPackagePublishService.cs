using System.IO;
using System.Linq;
using System.Diagnostics;

namespace PowerForge;

internal sealed class NuGetPackagePublishService
{
    private readonly ILogger _logger;
    private readonly Func<DotNetNuGetPushRequest, CancellationToken, DotNetRepositoryReleaseService.PackagePushResult> _pushPackage;
    private readonly string? _workingDirectory;

    public NuGetPackagePublishService(
        ILogger logger,
        Func<DotNetNuGetPushRequest, DotNetRepositoryReleaseService.PackagePushResult>? pushPackage = null,
        string? workingDirectory = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pushPackage = pushPackage is null
            ? (request, cancellationToken) => DotNetRepositoryReleaseService.PushPackage(request, cancellationToken, _logger)
            : (request, _) => pushPackage(request);
        _workingDirectory = workingDirectory;
    }

    public NuGetPackagePublishResult Execute(NuGetPackagePublishRequest request, Func<string, bool>? shouldPublishPackage = null)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        var result = new NuGetPackagePublishResult();
        var roots = (request.Roots ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (roots.Length == 0)
        {
            result.Success = false;
            result.ErrorMessage = "No paths were provided.";
            return result;
        }

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                result.Success = false;
                result.ErrorMessage = $"Path '{root}' not found.";
                return result;
            }
        }

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = roots
            .SelectMany(root => Directory.EnumerateFiles(root, "*.nupkg", SearchOption.AllDirectories))
            .Where(path => unique.Add(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (packages.Length == 0)
        {
            result.Success = false;
            result.ErrorMessage = $"No packages found in {string.Join(", ", roots)}";
            return result;
        }

        for (var index = 0; index < packages.Length; index++)
        {
            var package = packages[index];
            var position = $"{index + 1}/{packages.Length}";
            if (shouldPublishPackage is not null && !shouldPublishPackage(package))
            {
                result.PublishedItems.Add(package);
                result.PackagePushResults[package] = new DotNetRepositoryReleaseService.PackagePushResult
                {
                    Outcome = DotNetRepositoryReleaseService.PackagePushOutcome.Published
                };
                continue;
            }

            _logger.Info($"Pushing {Path.GetFileName(package)} ({position})");
            var pushResult = _pushPackage(new DotNetNuGetPushRequest(
                    package,
                    request.ApiKey,
                    request.Source,
                    request.SkipDuplicate,
                    request.WorkingDirectory ?? _workingDirectory,
                    timeout: null,
                    suppressCompanionSymbols: true),
                CancellationToken.None)
                ?? new DotNetRepositoryReleaseService.PackagePushResult
                {
                    Outcome = DotNetRepositoryReleaseService.PackagePushOutcome.Failed,
                    Message = "Push handler returned no result."
                };
            result.PackagePushResults[package] = pushResult;

            switch (pushResult.Outcome)
            {
                case DotNetRepositoryReleaseService.PackagePushOutcome.Published:
                    result.PublishedItems.Add(package);
                    _logger.Success($"Pushed {Path.GetFileName(package)} ({position})");
                    break;
                case DotNetRepositoryReleaseService.PackagePushOutcome.SkippedDuplicate:
                    result.PublishedItems.Add(package);
                    result.SkippedDuplicateItems.Add(package);
                    _logger.Info($"Skipped {Path.GetFileName(package)} ({position}): this version already exists on the feed");
                    break;
                default:
                    result.Success = false;
                    result.FailedItems.Add(package);
                    LogPushFailure(package, position, pushResult.Message, continuing: index + 1 < packages.Length);
                    if (pushResult.Message is string message && message.Length > 0 &&
                        string.IsNullOrWhiteSpace(result.ErrorMessage))
                    {
                        result.ErrorMessage = message;
                    }
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(result.ErrorMessage) && !result.Success)
            result.ErrorMessage = $"{result.FailedItems.Count} package(s) failed to push.";

        return result;
    }

    public NuGetPackagePublishResult ExecutePackages(
        IReadOnlyList<string> packages,
        string apiKey,
        string source,
        bool skipDuplicate,
        bool publishFailFast = true,
        bool suppressCompanionSymbols = false,
        Action? remotePublishAttempted = null,
        IProjectBuildProgressReporter? progress = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string[]>? runtimePrerequisites = null,
        NuGetPackagePublishResult? result = null)
    {
        if (packages is null)
            throw new ArgumentNullException(nameof(packages));

        result ??= new NuGetPackagePublishResult();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packagePaths = packages
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Where(path => unique.Add(path))
            .ToArray();

        if (packagePaths.Length == 0)
        {
            result.Success = false;
            result.ErrorMessage = "No package paths were provided.";
            return result;
        }

        var detailedProgress = progress as IProjectBuildProgressReporterV2;
        var progressItems = packagePaths
            .Select((path, index) => new
            {
                Path = path,
                Item = new ProjectBuildProgressItem
                {
                    Phase = ProjectBuildProgressPhase.NuGetPublish,
                    Key = $"publish:{index + 1}:{Path.GetFileName(path)}",
                    Title = Path.GetFileName(path),
                    Kind = ProjectBuildProgressPhase.NuGetPublish.ToString(),
                    Position = index + 1,
                    Total = packagePaths.Length
                }
            })
            .ToDictionary(entry => entry.Path, entry => entry.Item, StringComparer.OrdinalIgnoreCase);
        detailedProgress?.ItemsPlanned(
            ProjectBuildProgressPhase.NuGetPublish,
            progressItems.Values.OrderBy(item => item.Position).ToArray());
        progress?.PhaseStarted(
            ProjectBuildProgressPhase.NuGetPublish,
            packagePaths.Length,
            "Publishing existing package artifacts");
        var completed = 0;

        foreach (var package in packagePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = progressItems[package];
            var watch = Stopwatch.StartNew();
            detailedProgress?.ItemUpdated(item, ProjectBuildProgressItemState.Started, "publishing");
            progress?.PhaseUpdated(
                ProjectBuildProgressPhase.NuGetPublish,
                completed,
                packagePaths.Length,
                Path.GetFileName(package));
            if (!File.Exists(package))
            {
                watch.Stop();
                result.Success = false;
                result.FailedItems.Add(package);
                if (string.IsNullOrWhiteSpace(result.ErrorMessage))
                    result.ErrorMessage = $"Package '{package}' not found.";
                item.Duration = watch.Elapsed;
                detailedProgress?.ItemUpdated(
                    item,
                    ProjectBuildProgressItemState.Failed,
                    result.ErrorMessage);
                completed++;
                if (publishFailFast)
                {
                    progress?.PhaseFailed(ProjectBuildProgressPhase.NuGetPublish, result.ErrorMessage);
                    return result;
                }
                continue;
            }

            bool Succeeded(string path) =>
                result.PackagePushResults.TryGetValue(path, out var previous) &&
                previous.Outcome is DotNetRepositoryReleaseService.PackagePushOutcome.Published
                    or DotNetRepositoryReleaseService.PackagePushOutcome.SkippedDuplicate;

            var missingRuntime = runtimePrerequisites != null && runtimePrerequisites.TryGetValue(package, out var required)
                ? required.FirstOrDefault(path => !Succeeded(path)) : null;
            var symbolReady = DotNetRepositoryReleaseService.CanPublishSymbolPackage(
                package, packagePaths, Succeeded, out var primaryPackage);
            if (missingRuntime != null || !symbolReady)
            {
                watch.Stop();
                var blockedResult = missingRuntime == null
                    ? DotNetRepositoryReleaseService.CreateBlockedCompanionResult(package, primaryPackage)
                    : new DotNetRepositoryReleaseService.PackagePushResult
                    {
                        Outcome = DotNetRepositoryReleaseService.PackagePushOutcome.Failed,
                        Message = $"Cannot publish '{package}' because runtime '{missingRuntime}' did not publish."
                    };
                result.Success = false;
                result.FailedItems.Add(package);
                result.PackagePushResults[package] = blockedResult;
                if (string.IsNullOrWhiteSpace(result.ErrorMessage))
                    result.ErrorMessage = blockedResult.Message;
                item.Duration = watch.Elapsed;
                detailedProgress?.ItemUpdated(
                    item,
                    ProjectBuildProgressItemState.Failed,
                    blockedResult.Message);
                completed++;
                if (publishFailFast)
                {
                    progress?.PhaseFailed(ProjectBuildProgressPhase.NuGetPublish, blockedResult.Message);
                    return result;
                }
                continue;
            }

            remotePublishAttempted?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            var position = $"{completed + 1}/{packagePaths.Length}";
            if (progress is null)
                _logger.Info($"Pushing {Path.GetFileName(package)} ({position})");
            var pushResult = _pushPackage(new DotNetNuGetPushRequest(
                    package,
                    apiKey,
                    source,
                    skipDuplicate,
                    _workingDirectory,
                    timeout: null,
                    suppressCompanionSymbols) { BeforeRetry = remotePublishAttempted },
                cancellationToken)
                ?? new DotNetRepositoryReleaseService.PackagePushResult
                {
                    Outcome = DotNetRepositoryReleaseService.PackagePushOutcome.Failed,
                    Message = "Push handler returned no result."
                };
            result.PackagePushResults[package] = pushResult;
            watch.Stop();
            item.Duration = watch.Elapsed;

            switch (pushResult.Outcome)
            {
                case DotNetRepositoryReleaseService.PackagePushOutcome.Published:
                    result.PublishedItems.Add(package);
                    detailedProgress?.ItemUpdated(item, ProjectBuildProgressItemState.Completed, "published");
                    if (progress is null)
                        _logger.Success($"Pushed {Path.GetFileName(package)} ({position})");
                    break;
                case DotNetRepositoryReleaseService.PackagePushOutcome.SkippedDuplicate:
                    result.PublishedItems.Add(package);
                    result.SkippedDuplicateItems.Add(package);
                    detailedProgress?.ItemUpdated(item, ProjectBuildProgressItemState.Completed, "already existed");
                    if (progress is null)
                        _logger.Info($"Skipped {Path.GetFileName(package)} ({position}): this version already exists on the feed");
                    break;
                default:
                    result.Success = false;
                    result.FailedItems.Add(package);
                    detailedProgress?.ItemUpdated(
                        item,
                        ProjectBuildProgressItemState.Failed,
                        pushResult.Message);
                    LogPushFailure(
                        package,
                        position,
                        pushResult.Message,
                        continuing: !publishFailFast && completed + 1 < packagePaths.Length);
                    if (pushResult.Message is string message && message.Length > 0 &&
                        string.IsNullOrWhiteSpace(result.ErrorMessage))
                    {
                        result.ErrorMessage = message;
                    }
                    if (publishFailFast)
                    {
                        progress?.PhaseFailed(
                            ProjectBuildProgressPhase.NuGetPublish,
                            result.ErrorMessage ?? $"Failed to publish {Path.GetFileName(package)}.");
                        return result;
                    }
                    break;
            }
            completed++;
        }

        if (result.Success)
        {
            progress?.PhaseCompleted(
                ProjectBuildProgressPhase.NuGetPublish,
                $"{completed} package(s) processed");
        }
        else
        {
            progress?.PhaseFailed(
                ProjectBuildProgressPhase.NuGetPublish,
                result.ErrorMessage ?? $"{result.FailedItems.Count} package(s) failed");
        }

        return result;
    }

    /// <summary>
    /// Reported as a warning: the publish result carries the failure and hosts turn it into an error.
    /// When later packages are still attempted, the message says so, so the next lines are not read as a recovery.
    /// </summary>
    private void LogPushFailure(string package, string position, string? message, bool continuing)
    {
        var cause = string.IsNullOrWhiteSpace(message) ? "dotnet nuget push reported no details" : message;
        var suffix = continuing ? " Continuing with the remaining packages." : string.Empty;
        _logger.Warn($"Push failed for {package} ({position}): {cause}{suffix}");
    }
}
