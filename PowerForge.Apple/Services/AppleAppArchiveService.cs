using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerForge;

/// <summary>
/// Creates and uploads Apple app archives through xcodebuild.
/// </summary>
public sealed partial class AppleAppArchiveService
{
    private readonly IProcessRunner _processRunner;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppleAppArchiveService"/> class.
    /// </summary>
    /// <param name="processRunner">Process runner used to execute xcodebuild.</param>
    public AppleAppArchiveService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    /// <summary>
    /// Creates an Apple app archive.
    /// </summary>
    /// <param name="request">Archive request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Archive result.</returns>
    public async Task<AppleAppArchiveResult> CreateArchiveAsync(
        AppleAppArchiveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.ProjectPath))
            throw new ArgumentException("ProjectPath is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Scheme))
            throw new ArgumentException("Scheme is required.", nameof(request));

        if (!string.IsNullOrWhiteSpace(request.DotNetPublishInstallerId))
            return await CreateDotNetMacArchiveAsync(request, cancellationToken).ConfigureAwait(false);

        var projectPath = Path.GetFullPath(request.ProjectPath);
        if (!File.Exists(projectPath) && !Directory.Exists(projectPath))
            throw new FileNotFoundException("Xcode project or workspace was not found.", projectPath);

        var archivePath = ResolveArchivePath(request);
        var xcodeBuildExecutable = NormalizeExecutable(request.XcodeBuildExecutable);
        if (request.RequireExactPackageSnapshot &&
            !xcodeBuildExecutable.Equals("/usr/bin/xcodebuild", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Exact-source Apple archives require the system Xcode build tool '/usr/bin/xcodebuild'; received '{xcodeBuildExecutable}'.");
        }
        var destination = string.IsNullOrWhiteSpace(request.Destination)
            ? GetGenericDestination(request.Platform, request.ArchiveVariant)
            : request.Destination!.Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);

        var args = new List<string>
        {
            request.IsWorkspace ? "-workspace" : "-project",
            projectPath,
            "-scheme",
            request.Scheme.Trim(),
            "-configuration",
            string.IsNullOrWhiteSpace(request.Configuration) ? "Release" : request.Configuration.Trim(),
            "-destination",
            destination,
            "-archivePath",
            archivePath
        };

        if (request.AllowProvisioningUpdates)
            args.Add("-allowProvisioningUpdates");

        AppleXcodeAuthentication.AddArguments(
            request.AppStoreConnectApiKeyPath,
            request.AppStoreConnectApiKeyId,
            request.AppStoreConnectApiIssuerId,
            request.AllowProvisioningUpdates,
            args);
        args.Add("archive");
        if (request.ArchiveVariant == AppleArchiveVariant.MacCatalyst)
        {
            // Catalyst and a native macOS helper can share static package products.
            // Xcode otherwise gives both variants the same uninstalled object path.
            args.Add("UNINSTALLED_PRODUCTS_DIR=$(TEMP_ROOT)/UninstalledProducts/$(EFFECTIVE_PLATFORM_NAME)");
        }
        var additionalArguments = request.AdditionalArguments ?? Array.Empty<string>();
        args.AddRange(additionalArguments);

        AppleSwiftPackageBuildSnapshot? packageSnapshot = null;
        AppleReleaseSourceMutationMonitor? archiveOutputMonitor = null;
        ProcessRunResult result;
        string? archiveSha256 = null;
        AppleArchiveUploadSnapshot.SnapshotIdentity? archiveIdentity = null;
        try
        {
            var timeout = request.Timeout <= TimeSpan.Zero ? TimeSpan.FromHours(1) : request.Timeout;
            if (request.RequireExactPackageSnapshot)
            {
                AppleSwiftPackageBuildSnapshot.RejectConflictingArguments(additionalArguments);
                var approvedPackageRevisions =
                    AppleSwiftPackageBuildSnapshot.ReadApprovedRemotePackages(
                        projectPath);
                var packageSourceRoot =
                    AppleSwiftPackageBuildSnapshot.ResolveRepositoryRoot(
                        projectPath);
                var packageSourceComparison = PathComparison.ForDirectory(
                    Path.GetPathRoot(packageSourceRoot) ?? packageSourceRoot);
                packageSnapshot = await AppleSwiftPackageBuildSnapshot.CreateAsync(
                        _processRunner,
                        xcodeBuildExecutable,
                        projectPath,
                        request.IsWorkspace,
                        request.Scheme.Trim(),
                        approvedPackageRevisions,
                        packageSourceRoot,
                        packageSourceComparison,
                        timeout,
                        cancellationToken,
                        request.Progress)
                    .ConfigureAwait(false);
                packageSnapshot.AppendArchiveArguments(args);
            }

            request.ReportProgress("Creating signed Xcode archive");

            var archiveParent = Path.GetDirectoryName(archivePath)
                ?? throw new InvalidOperationException($"Apple archive path has no parent: {archivePath}");
            Directory.CreateDirectory(archiveParent);
            archiveOutputMonitor = new AppleReleaseSourceMutationMonitor(
                archiveParent,
                "private Apple archive output",
                "xcodebuild archive",
                "Discard the archive and rebuild it from the approved exact source.",
                enableImmediately: false,
                exactPath: archivePath,
                includeExactPathDescendants: true);

            var processRequest = new ProcessRunRequest(
                    xcodeBuildExecutable,
                    Path.GetDirectoryName(projectPath) ?? Directory.GetCurrentDirectory(),
                    args,
                    timeout,
                    packageSnapshot?.EnvironmentVariables,
                    captureOutput: true,
                    captureError: true,
                    inheritEnvironment: packageSnapshot is null);
            if (packageSnapshot is not null)
                processRequest.SetPreStartBoundary(packageSnapshot.ValidateRootDirectoryUnchanged);
            processRequest.SetCompletionBoundary(completionResult =>
            {
                if (completionResult.Succeeded && Directory.Exists(archivePath))
                {
                    packageSnapshot?.ValidateRootDirectoryUnchanged();
                    archiveIdentity = archiveOutputMonitor!.CaptureExpectedProducerOutput(
                        () => AppleArchiveUploadSnapshot.CaptureCompleteIdentity(archivePath),
                        "xcodebuild archive");
                    archiveSha256 = archiveIdentity.Sha256;
                }
            });
            processRequest.ValidatePreStartBoundaryForCompatibility();
            result = await _processRunner.RunAsync(processRequest, cancellationToken).ConfigureAwait(false);
            processRequest.InvokeCompletionBoundary(result);
            if (result.Succeeded)
                request.ReportProgress("Signed Xcode archive completed");
            packageSnapshot?.ValidateUnchanged();
            archiveOutputMonitor.ValidateNoChanges();
            if (result.Succeeded &&
                (archiveIdentity is null ||
                 string.IsNullOrWhiteSpace(archiveSha256) ||
                 !Directory.Exists(archivePath)))
            {
                throw new InvalidOperationException(
                    $"xcodebuild reported a successful archive but no exact private archive output was bound at process completion: {archivePath}");
            }
            if (!string.IsNullOrWhiteSpace(archiveSha256) && Directory.Exists(archivePath))
            {
                var currentArchiveIdentity = AppleArchiveUploadSnapshot.CaptureCompleteIdentity(archivePath);
                if (archiveIdentity is null || !archiveIdentity.Equals(currentArchiveIdentity))
                {
                    throw new InvalidOperationException(
                        $"The private Apple archive changed after xcodebuild completed. Expected '{archiveSha256}', received '{currentArchiveIdentity.Sha256}'.");
                }
            }
        }
        finally
        {
            archiveOutputMonitor?.Dispose();
            packageSnapshot?.Dispose();
        }

        return new AppleAppArchiveResult
        {
            ArchivePath = archivePath,
            Destination = destination,
            ArchiveSha256 = archiveSha256,
            ProcessResult = result
        };
    }

    /// <summary>
    /// Uploads an Apple app archive to App Store Connect with xcodebuild exportArchive.
    /// </summary>
    /// <param name="request">Upload request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Upload result.</returns>
    public async Task<AppleAppArchiveUploadResult> UploadArchiveAsync(
        AppleAppArchiveUploadRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.ArchivePath))
            throw new ArgumentException("ArchivePath is required.", nameof(request));

        var archivePath = Path.GetFullPath(request.ArchivePath);
        if (!Directory.Exists(archivePath))
            throw new DirectoryNotFoundException($"Archive path was not found: {archivePath}");

        await ValidateArchivedApplicationAsync(request, archivePath, cancellationToken).ConfigureAwait(false);

        var exportPath = ResolveExportPath(request);
        var plistPath = ResolveExportOptionsPlistPath(request);
        Directory.CreateDirectory(exportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(plistPath)!);
        File.WriteAllText(plistPath, BuildExportOptionsPlist(request), Encoding.UTF8);

        var args = new List<string>
        {
            "-exportArchive",
            "-archivePath",
            archivePath,
            "-exportPath",
            exportPath,
            "-exportOptionsPlist",
            plistPath
        };
        if (request.AllowProvisioningUpdates)
            args.Add("-allowProvisioningUpdates");

        AppleXcodeAuthentication.AddArguments(
            request.AppStoreConnectApiKeyPath,
            request.AppStoreConnectApiKeyId,
            request.AppStoreConnectApiIssuerId,
            request.AllowProvisioningUpdates,
            args);
        args.AddRange(request.AdditionalArguments ?? Array.Empty<string>());

        var xcodeBuildExecutable = NormalizeExecutable(request.XcodeBuildExecutable);
        if (request.RequireTrustedSystemTools &&
            !xcodeBuildExecutable.Equals("/usr/bin/xcodebuild", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Exact-source Apple export and upload require the system Xcode build tool '/usr/bin/xcodebuild'; received '{xcodeBuildExecutable}'.");
        }
        var toolEnvironment = request.RequireTrustedSystemTools
            ? AppleTrustedExecutionEnvironment.Create()
            : null;
        var directExport = request.Destination.Equals("export", StringComparison.OrdinalIgnoreCase);
        using var exportMonitor = directExport
            ? new AppleReleaseSourceMutationMonitor(
                exportPath,
                "private Developer ID export",
                "xcodebuild exportArchive",
                "Discard the export and run xcodebuild exportArchive again.",
                enableImmediately: false)
            : null;
        string? exportArtifactPath = null;
        string? exportArtifactSha256 = null;
        var processRequest = new ProcessRunRequest(
                xcodeBuildExecutable,
                Path.GetDirectoryName(archivePath) ?? Directory.GetCurrentDirectory(),
                args,
                request.Timeout <= TimeSpan.Zero ? TimeSpan.FromHours(1) : request.Timeout,
                toolEnvironment,
                captureOutput: true,
                captureError: true,
                inheritEnvironment: toolEnvironment is null);
        if (!directExport)
            processRequest.SetStartBoundary(request.InvokeRemoteMutationStarted);
        if (directExport)
        {
            processRequest.SetCompletionBoundary(completionResult =>
            {
                if (!completionResult.Succeeded)
                    return;
                exportMonitor!.CaptureExpectedProducerOutput(
                    () =>
                    {
                        exportArtifactPath = ResolveDirectAppleArtifactPath(exportPath);
                        exportArtifactSha256 = AppleNotarizationService.ComputeArtifactSha256(exportArtifactPath);
                        return exportArtifactPath + "\n" + exportArtifactSha256;
                    },
                    "xcodebuild exportArchive");
            });
        }
        var result = await _processRunner.RunAsync(processRequest, cancellationToken).ConfigureAwait(false);
        processRequest.InvokeCompletionBoundary(result);
        if (result.Succeeded && directExport)
        {
            exportMonitor!.ValidateNoChanges();
            if (string.IsNullOrWhiteSpace(exportArtifactPath) || string.IsNullOrWhiteSpace(exportArtifactSha256))
                throw new InvalidOperationException("xcodebuild completed without binding the exact Developer ID export at its process completion boundary.");
        }
        var diagnostics = ResolveUploadDiagnostics(result);

        return new AppleAppArchiveUploadResult
        {
            ArchivePath = archivePath,
            ExportPath = exportPath,
            ExportOptionsPlistPath = plistPath,
            DistributionLogPath = diagnostics.DistributionLogPath,
            BuildUploadId = diagnostics.BuildUploadId,
            ExportArtifactPath = exportArtifactPath,
            ExportArtifactSha256 = exportArtifactSha256,
            ProcessResult = result
        };
    }

    private static AppleUploadDiagnostics ResolveUploadDiagnostics(ProcessRunResult result)
    {
        var output = string.Join(Environment.NewLine, result.StdOut, result.StdErr);
        var match = Regex.Match(
            output,
            "Created bundle at path \\\"(?<path>[^\\\"]+\\.xcdistributionlogs)\\\"",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!match.Success)
            return new AppleUploadDiagnostics(null, null);

        var logPath = Path.GetFullPath(match.Groups["path"].Value);
        var contentDeliveryLog = Path.Combine(logPath, "ContentDelivery.log");
        if (!File.Exists(contentDeliveryLog))
            return new AppleUploadDiagnostics(logPath, null);

        var deliveryMatches = Regex.Matches(
            File.ReadAllText(contentDeliveryLog),
            "Delivery UUID:\\s*(?<id>[0-9a-fA-F-]{36})",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        var buildUploadId = deliveryMatches.Count == 0
            ? null
            : deliveryMatches[deliveryMatches.Count - 1].Groups["id"].Value;
        return new AppleUploadDiagnostics(logPath, buildUploadId);
    }

    private readonly struct AppleUploadDiagnostics
    {
        internal AppleUploadDiagnostics(string? distributionLogPath, string? buildUploadId)
        {
            DistributionLogPath = distributionLogPath;
            BuildUploadId = buildUploadId;
        }

        internal string? DistributionLogPath { get; }

        internal string? BuildUploadId { get; }
    }

    /// <summary>
    /// Resolves the generic xcodebuild destination for an Apple platform.
    /// </summary>
    /// <param name="platform">Apple platform.</param>
    /// <returns>xcodebuild destination string.</returns>
    public static string GetGenericDestination(ApplePlatform platform)
        => GetGenericDestination(platform, AppleArchiveVariant.Default);

    /// <summary>
    /// Resolves the generic xcodebuild destination for an Apple platform and archive variant.
    /// </summary>
    /// <param name="platform">Apple platform.</param>
    /// <param name="archiveVariant">Optional archive destination variant.</param>
    /// <returns>xcodebuild destination string.</returns>
    public static string GetGenericDestination(ApplePlatform platform, AppleArchiveVariant archiveVariant)
    {
        if (archiveVariant == AppleArchiveVariant.MacCatalyst)
        {
            if (platform != ApplePlatform.macOS)
                throw new ArgumentException("MacCatalyst archive targets must use Platform macOS for App Store Connect.", nameof(platform));

            return "generic/platform=macOS,variant=Mac Catalyst";
        }

        if (archiveVariant != AppleArchiveVariant.Default)
            throw new ArgumentOutOfRangeException(nameof(archiveVariant), archiveVariant, "Unsupported Apple archive variant.");

        return platform switch
        {
            ApplePlatform.iOS => "generic/platform=iOS",
            ApplePlatform.iPadOS => "generic/platform=iOS",
            ApplePlatform.macOS => "generic/platform=macOS",
            ApplePlatform.tvOS => "generic/platform=tvOS",
            ApplePlatform.watchOS => "generic/platform=watchOS",
            ApplePlatform.visionOS => "generic/platform=visionOS",
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unsupported Apple platform.")
        };
    }

    private static string ResolveArchivePath(AppleAppArchiveRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ArchivePath))
            return Path.GetFullPath(request.ArchivePath!);

        var root = string.IsNullOrWhiteSpace(request.ArchiveRoot)
            ? Path.Combine(Path.GetTempPath(), "powerforge-apple-archives")
            : Path.GetFullPath(request.ArchiveRoot!);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
        var uniqueSuffix = Guid.NewGuid().ToString("N").Substring(0, 12);
        var safeScheme = SanitizePathPart(request.Scheme);
        return Path.Combine(root, $"{safeScheme}-{stamp}-{uniqueSuffix}.xcarchive");
    }

    private static string ResolveExportPath(AppleAppArchiveUploadRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ExportPath))
            return Path.GetFullPath(request.ExportPath!);

        return Path.Combine(Path.GetTempPath(), "powerforge-apple-upload", Path.GetFileNameWithoutExtension(request.ArchivePath));
    }

    private static string ResolveExportOptionsPlistPath(AppleAppArchiveUploadRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ExportOptionsPlistPath))
            return Path.GetFullPath(request.ExportOptionsPlistPath!);

        return Path.Combine(ResolveExportPath(request), "ExportOptions.plist");
    }

    private static string ResolveExportMethod(AppleAppArchiveUploadRequest request)
        => string.IsNullOrWhiteSpace(request.Method) ? "app-store-connect" : request.Method.Trim();

    private static string BuildExportOptionsPlist(AppleAppArchiveUploadRequest request)
    {
        var entries = new List<(string Key, string Type, string Value)>
        {
            ("destination", "string", string.IsNullOrWhiteSpace(request.Destination) ? "upload" : request.Destination.Trim()),
            ("method", "string", ResolveExportMethod(request)),
            ("signingStyle", "string", string.IsNullOrWhiteSpace(request.SigningStyle) ? "automatic" : request.SigningStyle.Trim()),
            ("manageAppVersionAndBuildNumber", "bool", request.ManageAppVersionAndBuildNumber ? "true" : "false"),
            ("uploadSymbols", "bool", request.UploadSymbols ? "true" : "false"),
            ("generateAppStoreInformation", "bool", request.GenerateAppStoreInformation ? "true" : "false")
        };

        if (!string.IsNullOrWhiteSpace(request.TeamId))
            entries.Insert(2, ("teamID", "string", request.TeamId!.Trim()));

        var builder = new StringBuilder();
        builder.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        builder.AppendLine("""<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "https://www.apple.com/DTDs/PropertyList-1.0.dtd">""");
        builder.AppendLine("""<plist version="1.0">""");
        builder.AppendLine("<dict>");
        foreach (var entry in entries)
        {
            builder.Append("  <key>").Append(SecurityElement.Escape(entry.Key)).AppendLine("</key>");
            if (entry.Type == "bool")
                builder.Append("  <").Append(entry.Value).AppendLine("/>");
            else
                builder.Append("  <string>").Append(SecurityElement.Escape(entry.Value)).AppendLine("</string>");
        }
        builder.AppendLine("</dict>");
        builder.AppendLine("</plist>");
        return builder.ToString();
    }

    private static string NormalizeExecutable(string? executable)
    {
        var value = executable?.Trim();
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) &&
            (string.IsNullOrWhiteSpace(value) || value == "xcodebuild"))
            return "/usr/bin/xcodebuild";
        return string.IsNullOrWhiteSpace(value) ? "xcodebuild" : value!;
    }

    private static string SanitizePathPart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().Select(ch => invalid.Contains(ch) || char.IsWhiteSpace(ch) ? '-' : ch).ToArray();
        var sanitized = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(sanitized) ? "AppleApp" : sanitized;
    }

    internal static string ResolveDirectAppleArtifactPath(string exportPath)
    {
        if (!Directory.Exists(exportPath))
            throw new DirectoryNotFoundException($"Apple export path was not found: {exportPath}");

        var artifacts = Directory.EnumerateFileSystemEntries(exportPath)
            .Where(path =>
                (Directory.Exists(path) && Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase)) ||
                (File.Exists(path) &&
                 (Path.GetExtension(path).Equals(".dmg", StringComparison.OrdinalIgnoreCase) ||
                  Path.GetExtension(path).Equals(".pkg", StringComparison.OrdinalIgnoreCase) ||
                  Path.GetExtension(path).Equals(".ipa", StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        if (artifacts.Length != 1)
        {
            throw new InvalidOperationException(
                $"Apple export '{exportPath}' must contain exactly one .app, .dmg, .pkg, or .ipa artifact; found {artifacts.Length}.");
        }

        return Path.GetFullPath(artifacts[0]);
    }
}
