using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NuGet.Versioning;
using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class ControlledBuildProvenance
{
    private static bool TryReadControlledEvaluatedPublishInputs(
        ProjectEvaluationRequest request,
        VerifiedPackageInputCatalog? verifiedPackages,
        IReadOnlyCollection<VerifiedPackageInputCatalog> graphVerifiedPackages,
        IReadOnlyCollection<string> trustedBuildInfrastructureRoots,
        IReadOnlyCollection<string> evaluatedBuildInputs,
        IReadOnlyCollection<string> executableMsBuildInputs,
        IReadOnlyCollection<string> evaluatedImports,
        string? evaluatedPathMap,
        bool proveControlledGeneratedInputs,
        IReadOnlyCollection<ControlledPublishGraphNode> graphBuildNodes,
        IReadOnlyCollection<EvaluatedProjectReference> rootProjectReferences,
        IReadOnlyDictionary<string, string> evaluatedProperties,
        out EvaluatedPublishInput[] publishInputs,
        out string? failureReason)
    {
        publishInputs = Array.Empty<EvaluatedPublishInput>();
        failureReason = null;
        string controlledOutputRoot = Path.Combine(
            NormalizeBuildInputPathRoot(Path.GetTempPath()),
            "pfpi-" + Guid.NewGuid().ToString("N"));
        string controlledSourceRoot = Path.Combine(controlledOutputRoot, "source");
        string? controlledGitRoot = null;
        try
        {
            Directory.CreateDirectory(controlledOutputRoot);
            if (!TryCreateControlledSourceCheckout(
                    request.ProjectPath,
                    controlledSourceRoot,
                    evaluatedBuildInputs,
                    executableMsBuildInputs,
                    request.ReadEffectiveGlobalProperties(),
                    BuildControlledPublishProjectContexts(
                        request,
                        evaluatedProperties,
                        graphBuildNodes),
                    BuildControlledPublishTargetGuardContexts(
                        request,
                        evaluatedProperties,
                        evaluatedImports,
                        graphBuildNodes),
                    out controlledGitRoot,
                    out string? controlledProjectPath,
                    out string? checkoutFailureReason))
            {
                failureReason = "the controlled source checkout could not be created" +
                    (string.IsNullOrWhiteSpace(checkoutFailureReason)
                        ? "."
                        : ": " + checkoutFailureReason);
                return false;
            }
            if (!TryCreateControlledBuildEnvironment(
                    request.EnvironmentVariables,
                    request.ControlledBuildEnvironmentVariableNames,
                    controlledGitRoot!,
                    controlledSourceRoot,
                    Path.GetDirectoryName(request.ProjectPath)!,
                    out IReadOnlyDictionary<string, string?> controlledEnvironment))
            {
                failureReason = "the controlled build environment could not be created.";
                return false;
            }
            if (!TryCreateControlledPublishInputPlaceholdersForContexts(
                    controlledGitRoot!,
                    controlledSourceRoot,
                    controlledProjectPath!,
                    executableMsBuildInputs,
                    request.ReadEffectiveGlobalProperties(),
                    ReadControlledFrameworkMatrixProjects(graphBuildNodes).Count > 0,
                    BuildControlledPublishTargetGuardContexts(
                        request, evaluatedProperties, evaluatedImports, graphBuildNodes)))
            {
                failureReason = "controlled publish-input placeholders could not be created.";
                return false;
            }

            string offlinePackageSource = Directory.CreateDirectory(
                Path.Combine(controlledOutputRoot, "packages-source")).FullName;
            var offlinePackageSources = new List<string>();
            foreach (VerifiedPackageInputCatalog packageCatalog in graphVerifiedPackages)
            {
                // All graph catalogs feed one content-verified source. The seeder reuses an
                // existing identical archive and fails closed when the same package identity
                // resolves to different bytes. Avoiding one full source copy per project keeps
                // large desktop graphs within a bounded temporary-disk footprint.
                if (!packageCatalog.TrySeedControlledPackageSource(
                        offlinePackageSource,
                        controlledSourceRoot,
                        controlledProjectPath!,
                        request.TrustedBuildPackages,
                        out string[] catalogSources,
                        out string catalogFailureReason,
                        evaluatedProperties,
                        allowSdkManagedToolchainPackages: true))
                {
                    failureReason = "the verified offline package source could not be seeded: " + catalogFailureReason;
                    return false;
                }
                offlinePackageSources.AddRange(catalogSources);
            }
            if (offlinePackageSources.Count == 0)
                offlinePackageSources.Add(offlinePackageSource);
            if (!TrySeedControlledProjectMetadataPackages(
                    graphBuildNodes.SelectMany(node => new[]
                    {
                        new KeyValuePair<string?, string?>(node.PackageId, node.PackageVersion),
                        new KeyValuePair<string?, string?>(
                            node.PackageId,
                            node.PackageValidationBaselineVersion)
                    }).Where(identity => !string.IsNullOrWhiteSpace(identity.Value)),
                    offlinePackageSource,
                    out string projectMetadataFailureReason))
            {
                failureReason = "the controlled project metadata source could not be created: " +
                    projectMetadataFailureReason;
                return false;
            }
            offlinePackageSources.Add(offlinePackageSource);
            string[] distinctOfflinePackageSources = offlinePackageSources
                .Distinct(FileSystemPathSafety.ExistingPathComparer)
                .ToArray();
            string controlledNuGetConfig = Path.Combine(controlledOutputRoot, "NuGet.Config");
            new XDocument(
                new XElement("configuration",
                    new XElement("packageSources",
                        new XElement("clear"),
                        distinctOfflinePackageSources.Select((source, index) =>
                            new XElement("add",
                                new XAttribute("key", "verified-" + index),
                                new XAttribute("value", source)))),
                    new XElement("auditSources", new XElement("clear"))))
                .Save(controlledNuGetConfig);
            string offlinePackageSourceList = string.Join(";", distinctOfflinePackageSources);

            if (!TryCreateControlledRestoreContextProps(
                    request,
                    graphBuildNodes,
                    rootProjectReferences,
                    evaluatedProperties,
                    controlledGitRoot!,
                    controlledSourceRoot,
                    controlledOutputRoot,
                    controlledEnvironment,
                    graphVerifiedPackages.Concat(verifiedPackages is null
                        ? Array.Empty<VerifiedPackageInputCatalog>()
                        : new[] { verifiedPackages }).Distinct().ToArray(),
                    out string? restoreContextProps,
                    out string? restoreContextFailureReason))
            {
                failureReason = "the controlled restore contexts could not be mapped: " +
                    restoreContextFailureReason;
                return false;
            }

            if (!TryBuildControlledPublishProjectGraph(
                    graphBuildNodes,
                    controlledGitRoot!,
                    controlledSourceRoot,
                    controlledEnvironment,
                    controlledNuGetConfig,
                    offlinePackageSourceList,
                    controlledOutputRoot,
                    restoreContextProps,
                    out string? controlledGraphFailureReason))
            {
                failureReason = "the controlled project-reference graph could not be built" +
                    (string.IsNullOrWhiteSpace(controlledGraphFailureReason)
                        ? "."
                        : $": {controlledGraphFailureReason}");
                return false;
            }
            if (!TryRestoreControlledPublishRoot(
                    request,
                    controlledGitRoot!,
                    controlledSourceRoot,
                    controlledProjectPath!,
                    controlledEnvironment,
                    controlledNuGetConfig,
                    offlinePackageSourceList,
                    controlledOutputRoot,
                    restoreContextProps))
            {
                failureReason = "the controlled root project could not be restored.";
                return false;
            }

            var arguments = new List<string>
            {
                "msbuild",
                controlledProjectPath!,
                "-nologo",
                "-verbosity:quiet",
                "-target:Rebuild;ComputeFilesToPublish",
                "-getItem:ResolvedFileToPublish"
            };
            if (!TryAppendControlledProjectEvaluationProperties(
                    arguments,
                    request,
                    controlledGitRoot!,
                    controlledSourceRoot))
            {
                failureReason = "controlled project evaluation properties could not be remapped.";
                return false;
            }
            // The graph nodes are restored and validated independently above. Rebuild references
            // when one project has one effective restore context so assembly identities and PDB
            // metadata match the real root prebuild. Distinct contexts use their independently
            // rebuilt outputs; rebuilding them through one shared assets path would conflate the
            // contexts or leave one selected framework without restore data.
            bool rebuildProjectReferences =
                !HasDistinctControlledProjectRestoreContexts(graphBuildNodes);
            arguments.Add("-p:BuildProjectReferences=" +
                rebuildProjectReferences.ToString().ToLowerInvariant());
            arguments.Add("-p:RestoreRecursive=false");
            AppendControlledRestoreContextProps(arguments, restoreContextProps);
            if (!TryBuildControlledPathMap(
                    controlledSourceRoot,
                    controlledGitRoot!,
                    evaluatedPathMap,
                    out string controlledPathMap))
            {
                failureReason = "the controlled PathMap could not be constructed.";
                return false;
            }
            arguments.Add("-p:PathMap=" + EscapeMsBuildPropertyValue(controlledPathMap));
            AppendControlledProofSafeguards(
                arguments,
                controlledNuGetConfig,
                offlinePackageSourceList,
                Path.Combine(controlledOutputRoot, "packages.lock.json"));

            var process = RunControlledMsBuildEvaluationProcess(
                Path.GetDirectoryName(controlledProjectPath!)!,
                arguments,
                controlledEnvironment,
                TimeSpan.FromMinutes(5),
                controlledOutputRoot);
            if (process.ExitCode != 0 || process.TimedOut)
            {
                failureReason = process.TimedOut
                    ? "the controlled root publish-input evaluation timed out."
                    : $"the controlled root publish-input evaluation exited with code {process.ExitCode}." +
                      ReadControlledProcessFailureDetail(process);
                return false;
            }

            int itemsMarker = process.StdOut.LastIndexOf("\"Items\"", StringComparison.Ordinal);
            int jsonStart = itemsMarker < 0
                ? -1
                : process.StdOut.LastIndexOf('{', itemsMarker);
            int jsonEnd = process.StdOut.LastIndexOf('}');
            if (jsonStart < 0 || jsonEnd < jsonStart)
            {
                failureReason = "the controlled root publish-input evaluation returned no readable item JSON.";
                return false;
            }
            using JsonDocument document = JsonDocument.Parse(
                process.StdOut.Substring(jsonStart, jsonEnd - jsonStart + 1));
            if (!document.RootElement.TryGetProperty("Items", out JsonElement items) ||
                !items.TryGetProperty("ResolvedFileToPublish", out JsonElement resolvedFiles) ||
                resolvedFiles.ValueKind != JsonValueKind.Array)
            {
                return true;
            }

            var results = new List<EvaluatedPublishInput>();
            string controlledProjectDirectory = Path.GetDirectoryName(controlledProjectPath!)!;
            string controlledPackageRoot = controlledEnvironment.TryGetValue(
                    "NUGET_PACKAGES",
                    out string? packageRoot)
                ? Path.GetFullPath(packageRoot!)
                : string.Empty;
            VerifiedPackageInputCatalog[] packageCatalogs = graphVerifiedPackages
                .Concat(verifiedPackages is null
                    ? Array.Empty<VerifiedPackageInputCatalog>()
                    : new[] { verifiedPackages })
                .Distinct()
                .ToArray();
            foreach (JsonElement value in resolvedFiles.EnumerateArray())
            {
                EvaluatedProjectItem? item = ReadEvaluatedProjectItem(
                    value,
                    controlledProjectDirectory);
                if (item is null ||
                    !item.Metadata.TryGetValue("RelativePath", out string? relativePath) ||
                    !IsControlledPublishRelativePath(relativePath))
                {
                    failureReason = "a controlled publish item has no safe RelativePath.";
                    return false;
                }

                if (IsSameOrBelowBuildInputPath(item.FullPath, offlinePackageSource))
                {
                    failureReason = "a controlled publish item resolved inside the temporary offline package source.";
                    return false;
                }
                if (IsTrustedExternalBuildInfrastructurePath(
                        item.FullPath,
                        trustedBuildInfrastructureRoots))
                {
                    continue;
                }
                if (!TryMapControlledPublishInputPath(
                        item.FullPath,
                        controlledSourceRoot,
                        controlledGitRoot!,
                        controlledPackageRoot,
                        packageCatalogs,
                        out string originalInputPath,
                        out bool isPackageBacked))
                {
                    failureReason = "controlled publish item path could not be mapped: " +
                        RedactCommandLineSecrets(item.FullPath);
                    return false;
                }
                if (!TryMapControlledPublishMetadata(
                        item.Metadata,
                        controlledSourceRoot,
                        controlledGitRoot!,
                        controlledPackageRoot,
                        controlledOutputRoot,
                        packageCatalogs,
                        out IReadOnlyDictionary<string, string> mappedMetadata))
                {
                    failureReason = $"metadata for controlled publish item '{item.FullPath}' could not be mapped safely.";
                    return false;
                }

                bool isSdkDefined = false;
                bool isProjectDefined = false;
                if (item.Metadata.TryGetValue(
                        "DefiningProjectFullPath",
                        out string? definingProject) &&
                    !string.IsNullOrWhiteSpace(definingProject))
                {
                    isSdkDefined = IsTrustedExternalBuildInfrastructurePath(
                        definingProject!,
                        trustedBuildInfrastructureRoots);
                    isProjectDefined = !isSdkDefined &&
                        IsSameOrBelowBuildInputPath(definingProject!, controlledSourceRoot);
                }
                bool isControlledEquivalent = (isSdkDefined || isProjectDefined) &&
                    File.Exists(originalInputPath) &&
                    File.Exists(item.FullPath) &&
                    AreControlledGeneratedOutputsEquivalent(originalInputPath, item.FullPath);
                if (isPackageBacked)
                {
                    isControlledEquivalent = File.Exists(originalInputPath) &&
                        File.Exists(item.FullPath) &&
                        AreControlledGeneratedOutputsEquivalent(originalInputPath, item.FullPath);
                }
                string? controlledSha256 = isControlledEquivalent
                    ? PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(item.FullPath))
                    : null;
                int? controlledUnixFileMode = isControlledEquivalent
                    ? ReadControlledUnixFileMode(item.FullPath)
                    : null;
                if (isSdkDefined && !proveControlledGeneratedInputs && !isPackageBacked)
                    continue;
                results.Add(new EvaluatedPublishInput(
                    originalInputPath,
                    relativePath,
                    mappedMetadata,
                    isSdkDefined,
                    isProjectDefined,
                    isControlledEquivalent,
                    controlledSha256,
                    controlledUnixFileMode,
                    isPackageBacked));
            }

            publishInputs = results.ToArray();
            return true;
        }
        catch (Exception ex)
        {
            publishInputs = Array.Empty<EvaluatedPublishInput>();
            failureReason = "controlled publish-input evaluation threw " + ex.GetType().Name + ".";
            return false;
        }
        finally
        {
            RemoveControlledSourceCheckout(controlledGitRoot, controlledSourceRoot);
            try
            {
                if (Directory.Exists(controlledOutputRoot))
                    Directory.Delete(controlledOutputRoot, recursive: true);
            }
            catch
            {
                // Temporary controlled-build cleanup is best effort.
            }
        }
    }

    internal static bool TrySeedControlledProjectMetadataPackages(
        IEnumerable<KeyValuePair<string?, string?>> identities,
        string packageSource,
        out string failureReason)
    {
        failureReason = string.Empty;
        try
        {
            Directory.CreateDirectory(packageSource);
            foreach (KeyValuePair<string?, string?> identity in identities)
            {
                string packageId = identity.Key?.Trim() ?? string.Empty;
                string packageVersion = identity.Value?.Trim() ?? string.Empty;
                if (!IsSafeControlledProjectPackageId(packageId) ||
                    !NuGetVersion.TryParse(packageVersion, out NuGetVersion? parsedVersion))
                {
                    failureReason = $"project package identity is invalid: '{packageId}' '{packageVersion}'";
                    return false;
                }

                string normalizedVersion = parsedVersion.ToNormalizedString();
                string packagePath = Path.Combine(
                    packageSource,
                    packageId.ToLowerInvariant() + "." + normalizedVersion.ToLowerInvariant() + ".nupkg");
                if (File.Exists(packagePath))
                    continue;

                string temporaryPath = packagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
                    {
                        ZipArchiveEntry nuspecEntry = archive.CreateEntry(
                            packageId + ".nuspec",
                            CompressionLevel.Optimal);
                        using Stream stream = nuspecEntry.Open();
                        using var writer = new StreamWriter(
                            stream,
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        XNamespace nuspec = "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd";
                        new XDocument(
                            new XElement(
                                nuspec + "package",
                                new XElement(nuspec + "metadata",
                                    new XElement(nuspec + "id", packageId),
                                    new XElement(nuspec + "version", normalizedVersion),
                                    new XElement(nuspec + "authors", "PowerForge"),
                                    new XElement(
                                        nuspec + "description",
                                        "Metadata-only placeholder for a controlled ProjectReference restore."))))
                            .Save(writer, SaveOptions.DisableFormatting);
                    }
                    File.Move(temporaryPath, packagePath);
                }
                finally
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
            }
            return true;
        }
        catch (Exception exception)
        {
            failureReason = exception.GetBaseException().Message;
            return false;
        }
    }

    private static bool IsSafeControlledProjectPackageId(string packageId)
    {
        if (packageId.Length is < 1 or > 100 ||
            !IsAsciiLetterOrDigit(packageId[0]) ||
            !IsAsciiLetterOrDigit(packageId[packageId.Length - 1]))
        {
            return false;
        }
        return packageId.All(character =>
            IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');
    }

    private static bool IsAsciiLetterOrDigit(char value)
        => value is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';

    private static bool TryRestoreControlledPublishRoot(
        ProjectEvaluationRequest request,
        string originalGitRoot,
        string controlledSourceRoot,
        string controlledProjectPath,
        IReadOnlyDictionary<string, string?> controlledEnvironment,
        string controlledNuGetConfig,
        string offlinePackageSourceList,
        string controlledOutputRoot,
        string? restoreContextProps)
    {
        try
        {
            var arguments = new List<string>
            {
                "msbuild",
                controlledProjectPath,
                "-nologo",
                "-verbosity:quiet",
                "-target:Restore",
                "-p:RestoreRecursive=false"
            };
            if (!TryAppendControlledProjectEvaluationProperties(
                    arguments,
                    request,
                    originalGitRoot,
                    controlledSourceRoot))
            {
                return false;
            }
            AppendControlledProofSafeguards(
                arguments,
                controlledNuGetConfig,
                offlinePackageSourceList,
                Path.Combine(controlledOutputRoot, "root-packages.lock.json"));
            AppendControlledRestoreContextProps(arguments, restoreContextProps);

            var process = RunControlledMsBuildEvaluationProcess(
                Path.GetDirectoryName(controlledProjectPath)!,
                arguments,
                controlledEnvironment,
                TimeSpan.FromMinutes(5),
                controlledOutputRoot);
            return process.ExitCode == 0 && !process.TimedOut;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>[]>
        BuildControlledPublishProjectContexts(
            ProjectEvaluationRequest rootRequest,
            IReadOnlyDictionary<string, string> rootEvaluatedProperties,
            IReadOnlyCollection<ControlledPublishGraphNode> graphBuildNodes)
    {
        return graphBuildNodes
            .Select(node => (
                Request: node.Request,
                EvaluatedProperties: node.EvaluatedProperties))
            .Concat(new[]
            {
                (Request: rootRequest, EvaluatedProperties: rootEvaluatedProperties)
            })
            .GroupBy(
                node => Path.GetFullPath(node.Request.ProjectPath),
                FileSystemPathSafety.ExistingPathComparer)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(node => node.Request.BuildControlledEvaluationProperties(
                        node.EvaluatedProperties))
                    .GroupBy(
                        properties => string.Join("\n", properties.OrderBy(
                            property => property.Key,
                            StringComparer.OrdinalIgnoreCase).Select(property =>
                            property.Key + "=" + property.Value)),
                        StringComparer.Ordinal)
                    .Select(context => (IReadOnlyDictionary<string, string>)context.First())
                    .ToArray(),
                FileSystemPathSafety.ExistingPathComparer);
    }

    private static TargetGuardEvaluationContext[] BuildControlledPublishTargetGuardContexts(
        ProjectEvaluationRequest rootRequest,
        IReadOnlyDictionary<string, string> rootEvaluatedProperties,
        IReadOnlyCollection<string> rootEvaluatedImports,
        IReadOnlyCollection<ControlledPublishGraphNode> graphBuildNodes)
    {
        HashSet<string> matrixProjects = ReadControlledFrameworkMatrixProjects(graphBuildNodes);
        return graphBuildNodes
            .Select(node => new TargetGuardEvaluationContext(
                node.Request.ProjectPath,
                node.Request.ReadEffectiveGlobalProperties(),
                node.Request.BuildControlledEvaluationProperties(node.EvaluatedProperties),
                node.EvaluatedImports,
                ReadTargetGuardGeneratedImportRoots(node.Request.ProjectPath, node.EvaluatedProperties),
                unstableGuardProperties: matrixProjects.Contains(Path.GetFullPath(node.Request.ProjectPath))
                    ? new[] { "TargetFramework" }
                    : Array.Empty<string>()))
            .Append(new TargetGuardEvaluationContext(
                rootRequest.ProjectPath,
                rootRequest.ReadEffectiveGlobalProperties(),
                rootRequest.BuildControlledEvaluationProperties(rootEvaluatedProperties),
                rootEvaluatedImports,
                ReadTargetGuardGeneratedImportRoots(rootRequest.ProjectPath, rootEvaluatedProperties),
                unstableGuardProperties: matrixProjects.Contains(Path.GetFullPath(rootRequest.ProjectPath))
                    ? new[] { "TargetFramework" }
                    : Array.Empty<string>()))
            .ToArray();
    }

    private static HashSet<string> ReadControlledFrameworkMatrixProjects(
        IReadOnlyCollection<ControlledPublishGraphNode> graphBuildNodes)
    {
        var matrixProjects = new HashSet<string>(FileSystemPathSafety.ExistingPathComparer);
        foreach (IGrouping<string, ControlledPublishGraphNode> project in graphBuildNodes.GroupBy(
                     node => Path.GetFullPath(node.Request.ProjectPath),
                     FileSystemPathSafety.ExistingPathComparer))
        {
            if (project.GroupBy(BuildControlledRestoreContextKey, StringComparer.Ordinal)
                .Any(context =>
                {
                    string?[] selectedFrameworks = context
                        .Select(node => node.Request.TargetFramework).ToArray();
                    return context.Any(node => SelectControlledMultiFrameworkRestoreFrameworks(
                        node.EvaluatedProperties,
                        selectedFrameworks).Length > 1);
                }))
                matrixProjects.Add(project.Key);
        }
        return matrixProjects;
    }

    private static bool TryBuildControlledPublishProjectGraph(
        IReadOnlyCollection<ControlledPublishGraphNode> graphBuildNodes,
        string originalGitRoot,
        string controlledSourceRoot,
        IReadOnlyDictionary<string, string?> controlledEnvironment,
        string controlledNuGetConfig,
        string offlinePackageSourceList,
        string controlledOutputRoot,
        string? restoreContextProps,
        out string? failureReason)
    {
        failureReason = null;
        var projectContexts = graphBuildNodes
            .GroupBy(node => Path.GetFullPath(node.Request.ProjectPath),
                FileSystemPathSafety.ExistingPathComparer)
            .ToDictionary(group => group.Key, group => (
                Isolated: group.Select(BuildControlledRestoreContextKey)
                    .Distinct(StringComparer.Ordinal).Skip(1).Any(),
                CanonicalControlledProjectPath: Path.GetFullPath(Path.Combine(
                    controlledSourceRoot,
                    PathNormalization.GetRelativePath(originalGitRoot, group.Key)))),
                FileSystemPathSafety.ExistingPathComparer);
        foreach (ControlledPublishGraphNode node in graphBuildNodes)
        {
            string projectPath = Path.GetFullPath(node.Request.ProjectPath);
            var projectContext = projectContexts[projectPath];
            string contextKey = BuildControlledRestoreContextKey(node);
            string?[] selectedFrameworks = graphBuildNodes
                .Where(candidate =>
                    FileSystemPathSafety.ExistingPathComparer.Equals(
                        Path.GetFullPath(candidate.Request.ProjectPath),
                        projectPath) &&
                    BuildControlledRestoreContextKey(candidate).Equals(contextKey, StringComparison.Ordinal))
                .Select(candidate => candidate.Request.TargetFramework)
                .ToArray();
            string[] frameworks = SelectControlledMultiFrameworkRestoreFrameworks(
                node.EvaluatedProperties,
                selectedFrameworks);
            if (frameworks.Length == 0 && selectedFrameworks
                    .Where(framework => !string.IsNullOrWhiteSpace(framework))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .Count() > 1)
            {
                failureReason = $"project '{projectPath}' selects multiple target frameworks " +
                    "outside its declared TargetFrameworks matrix; " +
                    "context-isolated restore assets are required.";
                return false;
            }
            bool restoreWithFrameworkMatrix = frameworks.Length > 1;
            bool frameworkSpecificOutput = projectContext.Isolated &&
                node.EvaluatedProperties.TryGetValue("AppendTargetFrameworkToOutputPath", out string? appendFramework) &&
                !string.Equals(appendFramework?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            if (restoreWithFrameworkMatrix)
            {
                // Restore immediately before this node so each effective property context owns the
                // assets file it consumes. Walking the frozen graph in postorder ensures every
                // referenced node has already produced its controlled output. Use only the matrix
                // declared by the evaluated project; globally retargeted single-target projects
                // retain their concrete per-node restore.
                if (!TryRestoreControlledMultiFrameworkProject(
                        projectPath,
                        node,
                        frameworks,
                        ReadControlledDeclaredTargetFrameworksValue(node.EvaluatedProperties)!,
                        originalGitRoot,
                        controlledSourceRoot,
                        controlledEnvironment,
                        controlledNuGetConfig,
                        offlinePackageSourceList,
                        controlledOutputRoot,
                        restoreContextProps,
                        out failureReason))
                {
                    return false;
                }
            }
            if (!TryBuildControlledPublishGraphNode(
                    node,
                    restore: !restoreWithFrameworkMatrix,
                    projectContext.Isolated,
                    frameworkSpecificOutput,
                    projectContext.CanonicalControlledProjectPath,
                    originalGitRoot,
                    controlledSourceRoot,
                    controlledEnvironment,
                    controlledNuGetConfig,
                    offlinePackageSourceList,
                    controlledOutputRoot,
                    restoreContextProps,
                    out failureReason))
                return false;
        }
        return true;
    }

    private static string ReadControlledProcessFailureDetail(
        (int ExitCode, string StdOut, string StdErr, bool TimedOut) process)
    {
        string output = string.IsNullOrWhiteSpace(process.StdErr)
            ? process.StdOut
            : process.StdErr;
        string detail = string.Join(" | ", output
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Reverse()
            .Take(6)
            .Reverse());
        return string.IsNullOrWhiteSpace(detail)
            ? string.Empty
            : ": " + RedactCommandLineSecrets(detail);
    }

    internal static void AppendControlledRootGraphRestoreOverrides(
        ICollection<string> arguments,
        string unusedLockFilePath)
    {
        AppendControlledPackageLockIsolation(arguments, unusedLockFilePath);
        arguments.Add("-p:BuildProjectReferences=true");
        arguments.Add("-p:RestoreRecursive=true");
        arguments.Add("-p:WarningsNotAsErrors=NU1510");
    }

    internal static void AppendControlledPackageLockIsolation(
        ICollection<string> arguments,
        string unusedLockFilePath)
    {
        arguments.Add("-p:RestoreLockedMode=false");
        arguments.Add("-p:RestoreForceEvaluate=true");
        arguments.Add("-p:NuGetLockFilePath=" + EscapeMsBuildPropertyValue(unusedLockFilePath));
        arguments.Add("-p:RestorePackagesWithLockFile=false");
    }

    private static bool TryAppendControlledProjectEvaluationProperties(
        ICollection<string> arguments,
        ProjectEvaluationRequest request,
        string gitRoot,
        string controlledSourceRoot)
    {
        string inputBaseDirectory = Path.GetDirectoryName(request.ProjectPath)!;
        if (request.Configuration is not null)
        {
            if (!TryRemapControlledBuildValue(
                    request.Configuration,
                    gitRoot,
                    controlledSourceRoot,
                    inputBaseDirectory,
                    out string controlledConfiguration))
            {
                return false;
            }
            arguments.Add("-p:Configuration=" + EscapeMsBuildPropertyValue(controlledConfiguration));
        }
        if (request.HasExplicitTargetFramework)
        {
            if (!TryRemapControlledBuildValue(
                    request.TargetFramework!,
                    gitRoot,
                    controlledSourceRoot,
                    inputBaseDirectory,
                    out string controlledTargetFramework))
            {
                return false;
            }
            arguments.Add("-p:TargetFramework=" + EscapeMsBuildPropertyValue(controlledTargetFramework));
        }
        foreach (KeyValuePair<string, string> property in request.GlobalProperties.OrderBy(
                     entry => entry.Key,
                     StringComparer.OrdinalIgnoreCase))
        {
            if (property.Key.Equals("MSBuildToolsPath", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("MSBuildSDKsPath", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (property.Key.Equals("Configuration", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("BuildProjectReferences", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("RestoreRecursive", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("PathMap", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!TryRemapControlledBuildValue(
                    property.Value,
                    gitRoot,
                    controlledSourceRoot,
                    inputBaseDirectory,
                    out string controlledValue))
            {
                return false;
            }
            if (property.Key.Equals("RuntimeIdentifiers", StringComparison.OrdinalIgnoreCase))
            {
                request.GlobalProperties.TryGetValue(
                    "RuntimeIdentifier",
                    out string? selectedRuntimeIdentifier);
                string[] controlledRuntimeIdentifiers = SelectControlledRuntimeIdentifiers(
                    controlledValue,
                    selectedRuntimeIdentifier);
                if (controlledRuntimeIdentifiers.Length > 0)
                {
                    arguments.Add("-p:RuntimeIdentifiers=" +
                        MsBuildCommandLine.BuildListPropertyValue(controlledRuntimeIdentifiers));
                }
                continue;
            }
            arguments.Add("-p:" + property.Key + "=" + EscapeMsBuildPropertyValue(controlledValue));
        }

        return true;
    }

    internal static string[] SelectControlledRuntimeIdentifiers(
        string runtimeIdentifiers,
        string? selectedRuntimeIdentifier)
    {
        if (string.IsNullOrWhiteSpace(selectedRuntimeIdentifier))
            return Array.Empty<string>();

        string selected = selectedRuntimeIdentifier!.Trim();
        return runtimeIdentifiers
            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => value.Equals(selected, StringComparison.OrdinalIgnoreCase))
            .Take(1)
            .DefaultIfEmpty(selected)
            .ToArray();
    }

    private static bool TryCreateControlledPublishInputPlaceholders(
        string gitRoot,
        string controlledSourceRoot,
        string controlledProjectPath,
        IReadOnlyCollection<string> executableMsBuildInputs,
        IReadOnlyDictionary<string, string> evaluatedGlobalProperties,
        bool hasControlledFrameworkMatrix)
        => TryCreateControlledPublishInputPlaceholdersForContexts(
            gitRoot,
            controlledSourceRoot,
            controlledProjectPath,
            executableMsBuildInputs,
            evaluatedGlobalProperties,
            hasControlledFrameworkMatrix,
            targetGuardContexts: null);

    internal static bool TryCreateControlledPublishInputPlaceholdersForContexts(
        string gitRoot,
        string controlledSourceRoot,
        string controlledProjectPath,
        IReadOnlyCollection<string> executableMsBuildInputs,
        IReadOnlyDictionary<string, string> evaluatedGlobalProperties,
        bool hasControlledFrameworkMatrix,
        IReadOnlyCollection<TargetGuardEvaluationContext>? targetGuardContexts)
    {
        try
        {
            var documents = new List<(XDocument Document, string DeclaringPath)>();
            foreach (string originalPath in executableMsBuildInputs)
            {
                string fullOriginalPath = Path.GetFullPath(originalPath);
                if (!IsSameOrBelowBuildInputPath(fullOriginalPath, gitRoot))
                    continue;
                string relativePath = PathNormalization.GetRelativePath(gitRoot, fullOriginalPath);
                string controlledPath = Path.GetFullPath(Path.Combine(controlledSourceRoot, relativePath));
                if (!IsSameOrBelowBuildInputPath(controlledPath, controlledSourceRoot) ||
                    !File.Exists(controlledPath))
                {
                    continue;
                }
                documents.Add((XDocument.Load(controlledPath, LoadOptions.None), controlledPath));
            }

            string sourceProjectPath = Path.GetFullPath(Path.Combine(
                gitRoot,
                PathNormalization.GetRelativePath(controlledSourceRoot, controlledProjectPath)));
            var proofsByDocument = new Dictionary<string, List<TargetGuardDocumentProof>>(
                FileSystemPathSafety.ExistingPathComparer);
            foreach (TargetGuardEvaluationContext sourceContext in targetGuardContexts ??
                     [new TargetGuardEvaluationContext(
                         sourceProjectPath,
                         evaluatedGlobalProperties,
                         evaluatedGlobalProperties,
                         executableMsBuildInputs)])
            {
                if (!IsSameOrBelowBuildInputPath(sourceContext.ProjectPath, gitRoot))
                    return false;
                string contextProjectPath = Path.GetFullPath(Path.Combine(
                    controlledSourceRoot,
                    PathNormalization.GetRelativePath(gitRoot, sourceContext.ProjectPath)));
                var stableGuardGlobals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> property in sourceContext.GlobalProperties)
                {
                    if (!TryRemapControlledBuildValue(
                            property.Value,
                            gitRoot,
                            controlledSourceRoot,
                            Path.GetDirectoryName(sourceContext.ProjectPath)!,
                            out string controlledValue))
                    {
                        return false;
                    }
                    if (string.Equals(controlledValue, property.Value, StringComparison.Ordinal))
                        stableGuardGlobals[property.Key] = property.Value;
                }
                Dictionary<string, string> immutableProperties = ReadImmutableTargetGuardProperties(
                    stableGuardGlobals,
                    executableMsBuildInputs.Concat(documents.Select(source => source.DeclaringPath)),
                    sourceContext.UnstableGuardProperties.Concat(
                        hasControlledFrameworkMatrix ? new[] { "TargetFramework" } : Array.Empty<string>()));
                var controlledContext = new TargetGuardEvaluationContext(
                    contextProjectPath,
                    stableGuardGlobals,
                    stableGuardGlobals,
                    sourceContext.EvaluatedImports.Select(import =>
                        IsSameOrBelowBuildInputPath(import, controlledSourceRoot) ||
                        !IsSameOrBelowBuildInputPath(import, gitRoot)
                            ? Path.GetFullPath(import)
                            : Path.GetFullPath(Path.Combine(
                                controlledSourceRoot,
                                PathNormalization.GetRelativePath(gitRoot, import))))
                        .ToArray());
                var proof = new TargetGuardDocumentProof(controlledContext, immutableProperties);
                foreach (string sourcePath in sourceContext.EvaluatedImports.Append(sourceContext.ProjectPath))
                {
                    if (!IsSameOrBelowBuildInputPath(sourcePath, gitRoot))
                        continue;
                    string controlledPath = Path.GetFullPath(Path.Combine(
                        controlledSourceRoot,
                        PathNormalization.GetRelativePath(gitRoot, sourcePath)));
                    if (!proofsByDocument.TryGetValue(controlledPath, out List<TargetGuardDocumentProof>? proofs))
                    {
                        proofs = new List<TargetGuardDocumentProof>();
                        proofsByDocument[controlledPath] = proofs;
                    }
                    proofs.Add(proof);
                }
            }
            foreach ((XDocument document, string declaringPath) in documents)
            {
                if (!proofsByDocument.TryGetValue(declaringPath, out List<TargetGuardDocumentProof>? proofs))
                {
                    // A candidate import without an authoritative loading instance cannot
                    // borrow the root project's global properties or path resolution.
                    proofs = [new TargetGuardDocumentProof(
                        new TargetGuardEvaluationContext(
                            declaringPath,
                            EmptyTargetGuardProperties,
                            EmptyTargetGuardProperties,
                            [declaringPath]),
                        EmptyTargetGuardProperties)];
                }
                foreach (XElement item in document.Descendants().Where(IsTargetTimePublishFileItem))
                {
                    if (proofs.All(proof => IsDefinitelyInactiveControlledBuildOperation(
                            item,
                            proof.EvaluatedProperties,
                            declaringPath,
                            immutableGlobalProperties: proof.ImmutableProperties)))
                    {
                        continue;
                    }
                    foreach (XAttribute include in item.Attributes().Where(attribute =>
                                 attribute.Name.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase)))
                    {
                        foreach (TargetGuardDocumentProof proof in proofs)
                        {
                            if (IsDefinitelyInactiveControlledBuildOperation(
                                    item,
                                    proof.EvaluatedProperties,
                                    declaringPath,
                                    immutableGlobalProperties: proof.ImmutableProperties))
                                continue;
                            string contextProjectDirectory = Path.GetDirectoryName(proof.Context.ProjectPath)!;
                            var contextDocumentPaths = new HashSet<string>(
                                proof.Context.EvaluatedImports.Append(proof.Context.ProjectPath),
                                FileSystemPathSafety.ExistingPathComparer);
                            (XDocument Document, string DeclaringPath)[] contextDocuments = documents
                                .Where(source => contextDocumentPaths.Contains(source.DeclaringPath))
                                .ToArray();
                            if (contextDocuments.Length == 0)
                                return false;
                            if (!TryExpandControlledTaskInputValues(
                                    include.Value,
                                    declaringPath,
                                    contextProjectDirectory,
                                    contextDocuments,
                                    proof.EvaluatedProperties,
                                    out string[] expandedValues,
                                    consumingElement: item,
                                    immutableGlobalProperties: proof.ImmutableProperties))
                                return false;
                            foreach (string value in expandedValues.SelectMany(expanded =>
                                     DecodeMsBuildEscapes(expanded).Split(';')))
                            {
                                string candidate = value.Trim().Trim('\'', '"');
                                if (candidate.Length == 0)
                                    continue;
                                if (!TryResolveControlledTaskInputPath(
                                        candidate,
                                        declaringPath,
                                        contextProjectDirectory,
                                        controlledSourceRoot,
                                        controlledSourceRoot,
                                        out string inputPath))
                                {
                                    return false;
                                }
                                if (File.Exists(inputPath))
                                {
                                    if (PathLinks.HasReparsePointBelowRoot(inputPath, controlledSourceRoot))
                                        return false;
                                    continue;
                                }
                                if (Directory.Exists(inputPath))
                                    return false;
                                string parentDirectory = Directory.CreateDirectory(
                                    Path.GetDirectoryName(inputPath)!).FullName;
                                if (PathLinks.HasReparsePointBelowRoot(parentDirectory, controlledSourceRoot))
                                    return false;
                                using (File.Create(inputPath))
                                {
                                }
                            }
                        }
                    }
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTargetTimePublishFileItem(XElement element)
    {
        if (!element.Ancestors().Any(ancestor =>
                ancestor.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        if (ControlledPublishFileItemNames.Contains(element.Name.LocalName))
            return true;
        if (!element.Name.LocalName.Equals("Content", StringComparison.OrdinalIgnoreCase) &&
            !element.Name.LocalName.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return element.Attributes().Any(attribute =>
                   attribute.Name.LocalName.Equals("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase)) ||
               element.Elements().Any(metadata =>
                   metadata.Name.LocalName.Equals("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase));
    }
}
