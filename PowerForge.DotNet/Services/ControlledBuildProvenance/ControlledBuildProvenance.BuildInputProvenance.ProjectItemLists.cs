using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Frameworks;
using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

internal static partial class ControlledBuildProvenance
{
    private sealed class EvaluatedProjectItem
    {
        internal EvaluatedProjectItem(string fullPath, IReadOnlyDictionary<string, string> metadata)
        {
            FullPath = fullPath;
            Metadata = metadata;
        }

        internal string FullPath { get; }

        internal IReadOnlyDictionary<string, string> Metadata { get; }
    }

    private sealed class EvaluatedPublishInput
    {
        internal EvaluatedPublishInput(
            string fullPath,
            string relativePath,
            IReadOnlyDictionary<string, string> metadata,
            bool isSdkDefined,
            bool isProjectDefined,
            bool isControlledEquivalent = false,
            string? controlledSha256 = null,
            int? controlledUnixFileMode = null,
            bool isPackageBacked = false)
        {
            FullPath = fullPath;
            RelativePath = relativePath;
            Metadata = metadata;
            IsSdkDefined = isSdkDefined;
            IsProjectDefined = isProjectDefined;
            IsControlledEquivalent = isControlledEquivalent;
            ControlledSha256 = controlledSha256;
            ControlledUnixFileMode = controlledUnixFileMode;
            IsPackageBacked = isPackageBacked;
        }

        internal string FullPath { get; }

        internal string RelativePath { get; }

        internal IReadOnlyDictionary<string, string> Metadata { get; }

        internal bool IsSdkDefined { get; }

        internal bool IsProjectDefined { get; }

        internal bool IsControlledEquivalent { get; }

        internal string? ControlledSha256 { get; }

        internal int? ControlledUnixFileMode { get; }

        internal bool IsPackageBacked { get; }
    }

    internal sealed class NoBuildPublishInput
    {
        internal NoBuildPublishInput(
            string evaluationKey,
            string fullPath,
            string relativePath,
            IReadOnlyDictionary<string, string> metadata,
            string sha256,
            string? customAfterMicrosoftCommonTargets = null,
            int? unixFileMode = null,
            bool isPackageBacked = false)
        {
            EvaluationKey = evaluationKey;
            FullPath = fullPath;
            RelativePath = relativePath;
            Metadata = metadata;
            Sha256 = sha256;
            CustomAfterMicrosoftCommonTargets = customAfterMicrosoftCommonTargets;
            UnixFileMode = unixFileMode;
            IsPackageBacked = isPackageBacked;
        }

        internal string EvaluationKey { get; }

        internal string FullPath { get; }

        internal string RelativePath { get; }

        internal IReadOnlyDictionary<string, string> Metadata { get; }

        internal string Sha256 { get; }

        internal string? CustomAfterMicrosoftCommonTargets { get; }

        internal int? UnixFileMode { get; }

        internal bool IsPackageBacked { get; }
    }

    private sealed class ControlledPublishGraphNode
    {
        internal ControlledPublishGraphNode(
            ProjectEvaluationRequest request,
            string? pathMap,
            IReadOnlyDictionary<string, string> evaluatedProperties,
            string[] evaluatedImports,
            EvaluatedProjectReference[] projectReferences,
            string? packageId,
            string? packageVersion,
            string? packageValidationBaselineVersion)
        {
            Request = request;
            PathMap = pathMap;
            EvaluatedProperties = evaluatedProperties;
            EvaluatedImports = evaluatedImports;
            ProjectReferences = projectReferences;
            PackageId = packageId;
            PackageVersion = packageVersion;
            PackageValidationBaselineVersion = packageValidationBaselineVersion;
        }

        internal ProjectEvaluationRequest Request { get; }

        internal string? PathMap { get; }

        internal IReadOnlyDictionary<string, string> EvaluatedProperties { get; }

        internal string[] EvaluatedImports { get; }

        internal EvaluatedProjectReference[] ProjectReferences { get; }

        internal string? PackageId { get; }

        internal string? PackageVersion { get; }

        internal string? PackageValidationBaselineVersion { get; }
    }

    private static string[] ReadProjectReferenceItemListNames(
        XDocument document,
        IReadOnlyDictionary<string, string> evaluatedProperties)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (document.Descendants().Any(element =>
                element.Name.LocalName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase)))
        {
            names.Add("ProjectReference");
        }
        foreach (string itemSpec in document.Descendants().Where(element =>
                     element.Name.LocalName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                 .SelectMany(element => element.Attributes())
                 .Where(attribute =>
                     attribute.Name.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase) ||
                     attribute.Name.LocalName.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
                     attribute.Name.LocalName.Equals("Remove", StringComparison.OrdinalIgnoreCase) ||
                     attribute.Name.LocalName.Equals("Exclude", StringComparison.OrdinalIgnoreCase))
                 .Select(attribute => attribute.Value))
        {
            foreach (Match match in Regex.Matches(
                         itemSpec,
                         @"@\(\s*([A-Za-z_][A-Za-z0-9_.-]*?)(?=\s*(?:->|,|\)))",
                         RegexOptions.CultureInvariant))
            {
                names.Add(match.Groups[1].Value);
            }
        }
        if (document.Descendants().Where(element =>
                element.Name.LocalName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
            .SelectMany(element => element.Attributes().Where(attribute =>
                attribute.Name.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase) ||
                attribute.Name.LocalName.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
                attribute.Name.LocalName.Equals("Remove", StringComparison.OrdinalIgnoreCase)))
            .Any(attribute => IsMsBuildPropertyFunctionExpression(attribute.Value)))
        {
            names.Add("ProjectReference");
        }
        if (document.Descendants().Any(element =>
                element.Name.LocalName.Equals("Output", StringComparison.OrdinalIgnoreCase) &&
                element.Attributes().Any(attribute =>
                    attribute.Name.LocalName.Equals("ItemName", StringComparison.OrdinalIgnoreCase) &&
                    IsPotentialProjectReferenceTaskOutput(attribute.Value, evaluatedProperties)) &&
                element.Ancestors().Any(ancestor =>
                    ancestor.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase))))
        {
            names.Add("ProjectReference");
        }
        return names.ToArray();
    }

    private static bool TryReadEvaluatedProjectItemPaths(
        ProjectEvaluationRequest request,
        IReadOnlyCollection<string> itemNames,
        IReadOnlyCollection<string> evaluationTargets,
        bool preservePublishBuildProjectReferences,
        out IReadOnlyDictionary<string, EvaluatedProjectItem[]> evaluatedItems)
    {
        evaluatedItems = new Dictionary<string, EvaluatedProjectItem[]>(StringComparer.OrdinalIgnoreCase);
        if (itemNames.Count == 0)
            return true;

        var arguments = new List<string>
        {
            "msbuild",
            request.ProjectPath,
            "-nologo",
            "-verbosity:quiet"
        };
        foreach (string itemName in itemNames)
            arguments.Add("-getItem:" + itemName);
        if (evaluationTargets.Count > 0)
            arguments.Add("-target:" + string.Join(";", evaluationTargets));
        if (request.Configuration is not null)
            arguments.Add("-p:Configuration=" + EscapeMsBuildPropertyValue(request.Configuration));
        if (request.HasExplicitTargetFramework)
            arguments.Add("-p:TargetFramework=" + EscapeMsBuildPropertyValue(request.TargetFramework));
        foreach (KeyValuePair<string, string> property in request.GlobalProperties.OrderBy(
                     entry => entry.Key,
                     StringComparer.OrdinalIgnoreCase))
        {
            if (property.Key.Equals("Configuration", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                property.Key.Equals("BuildProjectReferences", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            arguments.Add("-p:" + property.Key + "=" + EscapeMsBuildPropertyValue(property.Value));
        }
        AddProjectReferenceExecutionProperties(
            arguments,
            request,
            preservePublishBuildProjectReferences);

        try
        {
            var process = RunBuildInputEvaluationProcess(
                "dotnet",
                Path.GetDirectoryName(request.ProjectPath)!,
                arguments,
                request.EnvironmentVariables,
                TimeSpan.FromMinutes(2));
            if (process.ExitCode != 0 || process.TimedOut)
                return false;

            int itemsMarker = process.StdOut.LastIndexOf("\"Items\"", StringComparison.Ordinal);
            int jsonStart = itemsMarker < 0
                ? -1
                : process.StdOut.LastIndexOf('{', itemsMarker);
            int jsonEnd = process.StdOut.LastIndexOf('}');
            if (jsonStart < 0 || jsonEnd < jsonStart)
                return false;

            using JsonDocument document = JsonDocument.Parse(
                process.StdOut.Substring(jsonStart, jsonEnd - jsonStart + 1));
            if (!document.RootElement.TryGetProperty("Items", out JsonElement items))
                return false;

            string projectDirectory = Path.GetDirectoryName(request.ProjectPath)!;
            var results = new Dictionary<string, EvaluatedProjectItem[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string itemName in itemNames)
            {
                if (!items.TryGetProperty(itemName, out JsonElement values) ||
                    values.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                results[itemName] = values.EnumerateArray()
                    .Select(value => ReadEvaluatedProjectItem(value, projectDirectory))
                    .OfType<EvaluatedProjectItem>()
                    .ToArray();
            }
            evaluatedItems = results;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadEvaluatedPublishInputs(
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
        if (!proveControlledGeneratedInputs &&
            !ContainsPotentialPublishItemMutation(
                request.ProjectPath,
                executableMsBuildInputs,
                trustedBuildInfrastructureRoots,
                verifiedPackages))
        {
            return true;
        }

        return TryReadControlledEvaluatedPublishInputs(
            request,
            verifiedPackages,
            graphVerifiedPackages,
            trustedBuildInfrastructureRoots,
            evaluatedBuildInputs,
            executableMsBuildInputs,
            evaluatedImports,
            evaluatedPathMap,
            proveControlledGeneratedInputs,
            graphBuildNodes,
            rootProjectReferences,
            evaluatedProperties,
            out publishInputs,
            out failureReason);
    }

    private static bool TryReadFrozenProjectReferenceGraph(
        ProjectEvaluationRequest rootRequest,
        IReadOnlyDictionary<string, ProjectEvaluationRequest> requestsByEvaluation,
        IReadOnlyDictionary<string, EvaluatedProjectInputs> evaluationsByEvaluation,
        IReadOnlyDictionary<string, string?> pathMapsByEvaluation,
        out ControlledPublishGraphNode[] graphNodes,
        out string[] graphEvaluationKeys,
        out string? failureReason)
    {
        var states = new Dictionary<string, int>(StringComparer.Ordinal);
        var orderedKeys = new List<string>();
        string? graphFailureReason = null;
        failureReason = null;
        string rootKey = rootRequest.BuildVisitKey();
        if (!Visit(rootKey))
        {
            graphNodes = Array.Empty<ControlledPublishGraphNode>();
            graphEvaluationKeys = Array.Empty<string>();
            failureReason = graphFailureReason;
            return false;
        }

        graphEvaluationKeys = orderedKeys.ToArray();
        graphNodes = orderedKeys
            .Where(key => !key.Equals(rootKey, StringComparison.Ordinal))
            .Select(key => new ControlledPublishGraphNode(
                requestsByEvaluation[key],
                pathMapsByEvaluation[key],
                evaluationsByEvaluation[key].EvaluatedProperties,
                evaluationsByEvaluation[key].EvaluatedImports,
                evaluationsByEvaluation[key].ProjectReferences,
                evaluationsByEvaluation[key].PackageId,
                evaluationsByEvaluation[key].PackageVersion,
                evaluationsByEvaluation[key].PackageValidationBaselineVersion))
            .ToArray();
        return true;

        bool Visit(string key)
        {
            if (states.TryGetValue(key, out int state))
                return state == 2;
            if (!requestsByEvaluation.TryGetValue(key, out ProjectEvaluationRequest? request) ||
                !evaluationsByEvaluation.TryGetValue(key, out EvaluatedProjectInputs? evaluation))
            {
                graphFailureReason = "an evaluated project node was missing from the frozen graph";
                return false;
            }

            states[key] = 1;
            if (request.DisablesTargetFrameworkInheritance &&
                string.IsNullOrEmpty(request.TargetFramework) &&
                evaluation.TargetFrameworks.Length > 0)
            {
                foreach (string targetFramework in evaluation.TargetFrameworks)
                {
                    ProjectEvaluationRequest innerRequest = request.ForProject(
                        request.ProjectPath,
                        targetFramework);
                    string innerKey = innerRequest.BuildVisitKey();
                    if (!requestsByEvaluation.ContainsKey(innerKey) ||
                        !evaluationsByEvaluation.ContainsKey(innerKey))
                    {
                        graphFailureReason = $"the explicitly framework-independent reference to '{request.ProjectPath}' did not match the frozen '{targetFramework}' evaluation";
                        return false;
                    }
                    if (!Visit(innerKey))
                        return false;
                }
                states[key] = 2;
                return true;
            }
            foreach (EvaluatedProjectReference reference in evaluation.ProjectReferences)
            {
                if (!File.Exists(reference.ProjectPath))
                    continue;
                ProjectEvaluationRequest childRequest = request.ForProject(reference);
                if (!TryResolveProjectEvaluationKey(
                        childRequest,
                        request.TargetFramework,
                        evaluation.TargetPlatformVersion,
                        requestsByEvaluation,
                        evaluationsByEvaluation,
                        out string childKey))
                {
                    graphFailureReason = $"the reference from '{request.ProjectPath}' ({request.TargetFramework ?? "unspecified"}) to '{childRequest.ProjectPath}' ({childRequest.TargetFramework ?? "unspecified"}) did not match one frozen evaluation";
                    return false;
                }
                if (states.TryGetValue(childKey, out int childState) && childState == 1)
                {
                    graphFailureReason = $"the reference from '{request.ProjectPath}' to '{childRequest.ProjectPath}' formed a cycle in the frozen graph";
                    return false;
                }
                if (!Visit(childKey))
                    return false;
            }
            states[key] = 2;
            orderedKeys.Add(key);
            return true;
        }

    }

    private static bool TryResolveProjectEvaluationKey(
        ProjectEvaluationRequest candidate,
        string? inheritedTargetFramework,
        string? inheritedTargetPlatformVersion,
        IReadOnlyDictionary<string, ProjectEvaluationRequest> requestsByEvaluation,
        IReadOnlyDictionary<string, EvaluatedProjectInputs> evaluationsByEvaluation,
        out string key)
    {
        key = candidate.BuildVisitKey();
        if (candidate.TargetFramework is not null ||
            candidate.DisablesTargetFrameworkInheritance)
        {
            return requestsByEvaluation.ContainsKey(key) &&
                   evaluationsByEvaluation.ContainsKey(key);
        }

        if (!string.IsNullOrWhiteSpace(inheritedTargetFramework))
        {
            string outerKey = candidate.BuildVisitKey();
            if (evaluationsByEvaluation.TryGetValue(
                    outerKey,
                    out EvaluatedProjectInputs? outerEvaluation))
            {
                string[] matchingKeys = outerEvaluation.TargetFrameworks
                    .Where(targetFramework => !string.IsNullOrWhiteSpace(targetFramework))
                    .Select(targetFramework => candidate
                        .ForProject(candidate.ProjectPath, targetFramework)
                        .BuildVisitKey())
                    .Where(candidateKey =>
                        requestsByEvaluation.ContainsKey(candidateKey) &&
                        evaluationsByEvaluation.ContainsKey(candidateKey))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (TrySelectNearestProjectEvaluationKey(
                        inheritedTargetFramework!,
                        inheritedTargetPlatformVersion,
                        matchingKeys,
                        requestsByEvaluation,
                        out string inheritedKey))
                {
                    key = inheritedKey;
                    return true;
                }
            }
        }
        if (requestsByEvaluation.ContainsKey(key) && evaluationsByEvaluation.ContainsKey(key))
            return true;
        return false;
    }

    private static bool TrySelectNearestProjectEvaluationKey(
        string inheritedTargetFramework,
        string? inheritedTargetPlatformVersion,
        IReadOnlyCollection<string> candidateKeys,
        IReadOnlyDictionary<string, ProjectEvaluationRequest> requestsByEvaluation,
        out string key)
    {
        key = string.Empty;
        NuGetFramework requested = NuGetFramework.ParseFolder(inheritedTargetFramework);
        if (requested.IsUnsupported)
            return false;
        if (requested.HasPlatform &&
            Version.TryParse(inheritedTargetPlatformVersion, out Version? platformVersion))
        {
            requested = new NuGetFramework(
                requested.Framework,
                requested.Version,
                requested.Platform,
                platformVersion);
        }

        (string Key, NuGetFramework Framework)[] candidates = candidateKeys
            .Select(candidateKey => (
                Key: candidateKey,
                Framework: NuGetFramework.ParseFolder(
                    requestsByEvaluation[candidateKey].TargetFramework!)))
            .Where(candidate => !candidate.Framework.IsUnsupported)
            .ToArray();
        NuGetFramework? nearest = new FrameworkReducer().GetNearest(
            requested,
            candidates.Select(candidate => candidate.Framework));
        if (nearest is null)
            return false;

        string[] nearestKeys = candidates
            .Where(candidate => candidate.Framework.Equals(nearest))
            .Select(candidate => candidate.Key)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (nearestKeys.Length != 1)
            return false;

        key = nearestKeys[0];
        return true;
    }

    private static bool TryResolveGeneratedProjectReferenceEvaluationKey(
        ProjectEvaluationRequest parentRequest,
        string? inheritedTargetPlatformVersion,
        EvaluatedProjectReference generatedReference,
        IReadOnlyCollection<EvaluatedProjectReference> resolvedReferences,
        IReadOnlyDictionary<string, ProjectEvaluationRequest> requestsByEvaluation,
        IReadOnlyDictionary<string, EvaluatedProjectInputs> evaluationsByEvaluation,
        out string key)
    {
        key = string.Empty;
        string generatedProjectPath = NormalizeProjectReferenceIdentityPath(
            generatedReference.ProjectPath);
        KeyValuePair<string, string>[] matches = resolvedReferences
            .Select(parentRequest.ForProject)
            .Select(candidate =>
            {
                if (!TryResolveProjectEvaluationKey(
                        candidate,
                        parentRequest.TargetFramework,
                        inheritedTargetPlatformVersion,
                        requestsByEvaluation,
                        evaluationsByEvaluation,
                        out string candidateKey))
                {
                    return (KeyValuePair<string, string>?)null;
                }
                return new KeyValuePair<string, string>(candidate.ProjectPath, candidateKey);
            })
            .Where(candidate => candidate.HasValue)
            .Select(candidate => candidate!.Value)
            .ToArray();
        return TrySelectSingleResolvedGeneratedProjectReferenceEvaluationKey(
            generatedProjectPath,
            matches,
            out key);
    }

    internal static bool TrySelectSingleResolvedGeneratedProjectReferenceEvaluationKey(
        string generatedProjectPath,
        IEnumerable<KeyValuePair<string, string>> resolvedCandidates,
        out string key)
    {
        key = string.Empty;
        StringComparison comparison = DotNetPublishPaths.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string[] matches = resolvedCandidates
            .Where(candidate => NormalizeProjectReferenceIdentityPath(candidate.Key).Equals(
                NormalizeProjectReferenceIdentityPath(generatedProjectPath),
                comparison))
            .Select(candidate => candidate.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (matches.Length != 1)
            return false;

        key = matches[0];
        return true;
    }

    private static bool ContainsPotentialPublishItemMutation(
        string projectPath,
        IEnumerable<string> executableMsBuildInputs,
        IEnumerable<string> trustedBuildInfrastructureRoots,
        VerifiedPackageInputCatalog? verifiedPackages)
    {
        string? gitRoot = PublishSourceProvenance.ReadGitText(
            Path.GetDirectoryName(projectPath)!,
            "rev-parse --show-toplevel");
        string controlledRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(gitRoot)
                ? Path.GetDirectoryName(projectPath)!
                : gitRoot!);
        foreach (string path in executableMsBuildInputs.Distinct(
                     DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            if (!IsSameOrBelowBuildInputPath(path, controlledRoot) ||
                IsTrustedExternalBuildInfrastructurePath(path, trustedBuildInfrastructureRoots) ||
                verifiedPackages?.TryVerify(path, out _) is true)
            {
                continue;
            }

            XDocument document;
            try
            {
                document = XDocument.Load(path, LoadOptions.None);
            }
            catch
            {
                return true;
            }

            foreach (XElement element in document.Descendants().Where(candidate =>
                         candidate.Ancestors().Any(ancestor =>
                             ancestor.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase))))
            {
                if (ControlledPublishFileItemNames.Contains(element.Name.LocalName))
                    return true;
                if ((element.Name.LocalName.Equals("Content", StringComparison.OrdinalIgnoreCase) ||
                     element.Name.LocalName.Equals("None", StringComparison.OrdinalIgnoreCase)) &&
                    element.Attributes().Any(attribute =>
                        IsPublishItemSelectionAttribute(attribute.Name.LocalName) ||
                        attribute.Name.LocalName.Equals("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase)) &&
                    (element.Attributes().Any(attribute =>
                         attribute.Name.LocalName.Equals("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase)) ||
                     element.Elements().Any(metadata =>
                         metadata.Name.LocalName.Equals("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase))))
                {
                    return true;
                }
                if (!element.Name.LocalName.Equals("Output", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? itemName = element.Attributes().FirstOrDefault(attribute =>
                    attribute.Name.LocalName.Equals("ItemName", StringComparison.OrdinalIgnoreCase))?.Value;
                if (string.IsNullOrWhiteSpace(itemName))
                    continue;
                string decoded = DecodeMsBuildEscapes(itemName!).Trim();
                if (ContainsUnresolvedBuildExpression(decoded) ||
                    ControlledPublishFileItemNames.Contains(decoded) ||
                    decoded.Equals("Content", StringComparison.OrdinalIgnoreCase) ||
                    decoded.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsPublishItemSelectionAttribute(string name)
        => name.Equals("Include", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Update", StringComparison.OrdinalIgnoreCase);

    internal static bool IsControlledPublishRelativePath(string value)
    {
        string candidate = DecodeMsBuildEscapes(value).Trim().Trim('\'', '"');
        if (candidate.Length == 0 ||
            Path.IsPathRooted(candidate) ||
            ContainsUnresolvedBuildExpression(candidate) ||
            ContainsUncontrolledEnvironmentReference(candidate) ||
            ContainsUncontrolledAmbientPropertyFunction(candidate))
        {
            return false;
        }

        try
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "powerforge-publish-root"));
            string destination = Path.GetFullPath(Path.Combine(root, candidate));
            return IsSameOrBelowBuildInputPath(destination, root);
        }
        catch
        {
            return false;
        }
    }

    private static void AddProjectReferenceExecutionProperties(
        ICollection<string> arguments,
        ProjectEvaluationRequest request,
        bool preservePublishBuildProjectReferences)
    {
        string buildProjectReferences = request.GlobalProperties.TryGetValue(
            "BuildProjectReferences",
            out string? requestedBuildProjectReferences)
            ? requestedBuildProjectReferences
            : "true";
        arguments.Add("-p:BuildProjectReferences=" + EscapeMsBuildPropertyValue(
            preservePublishBuildProjectReferences ? buildProjectReferences : "false"));
        if (preservePublishBuildProjectReferences)
            arguments.Add("-p:BuildingProject=true");
    }

    private static EvaluatedProjectItem? ReadEvaluatedProjectItem(
        JsonElement item,
        string projectDirectory)
    {
        string? path = ReadItemText(item, "FullPath") ?? ReadItemText(item, "Identity");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string fullPath = Path.GetFullPath(Path.IsPathRooted(path!)
            ? path!
            : Path.Combine(projectDirectory, path!));
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in item.EnumerateObject())
        {
            string? value = ReadItemText(item, property.Name);
            if (value is not null)
                metadata[property.Name] = value;
        }
        metadata["FullPath"] = fullPath;
        return new EvaluatedProjectItem(fullPath, metadata);
    }
}
