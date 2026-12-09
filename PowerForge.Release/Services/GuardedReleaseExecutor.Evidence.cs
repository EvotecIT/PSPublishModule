using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static PowerForge.PowerForgeReleaseService;

namespace PowerForge;

internal sealed partial class GuardedReleaseExecutor
{
    private static string ResolveGuardedReleaseRoot(string configPath, string? requestedRoot, CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(requestedRoot ?? Path.GetDirectoryName(configPath)!);
        var git = GitClient.CreateTrustedSystemClient();
        var reply = git.ShowTopLevelAsync(directory, cancellationToken).GetAwaiter().GetResult();
        if (!reply.Succeeded || string.IsNullOrWhiteSpace(reply.StdOut))
            throw new InvalidOperationException("Guarded release requires a Git source checkout.");
        var root = Path.GetFullPath(reply.StdOut.Trim());
        if (requestedRoot is not null && !PathEquals(root, directory))
            throw new InvalidOperationException("SourceRepositoryRoot must identify its exact Git top-level directory.");
        return root;
    }

    private static string ResolveGuardedReceiptPath(string root, string? requestedPath)
    {
        var receipt = Path.GetFullPath(requestedPath ?? Path.Combine(
            Path.GetTempPath(), "PowerForge.PublicRelease", $"release-{Guid.NewGuid():N}.json"));
        if (PathIsWithin(receipt, root))
        {
            if (!PathIsWithin(receipt, Path.Combine(root, "release-receipts")))
                throw new InvalidOperationException("ReceiptPath must stay outside the release checkout or under its dedicated release-receipts directory.");
            var relative = ToGitPath(root, receipt);
            var git = GitClient.CreateTrustedSystemClient();
            var tracked = git.RunRawAsync(root, ["ls-files", "-z", "--", $":(literal){relative}"], TimeSpan.FromSeconds(30))
                .GetAwaiter().GetResult();
            if (!tracked.Succeeded || !string.IsNullOrEmpty(tracked.StdOut))
                throw new InvalidOperationException("ReceiptPath must not identify a tracked repository file.");
        }
        AssertGuardedReceiptPathIsOrdinary(receipt);
        return receipt;
    }

    internal static void AssertGuardedReceiptPathIsOrdinary(string receipt)
    {
        for (string? path = receipt; path is not null; path = Path.GetDirectoryName(path))
        {
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"ReceiptPath must not traverse a symbolic link or junction: {path}");
        }
        if (Directory.Exists(receipt))
            throw new InvalidOperationException("ReceiptPath must identify a file.");
    }

    private static void CheckGuardedSource(
        string root, string? receipt, IEnumerable<string> inputs, string revision, SourceTreeLocalChanges localChangesAtStart)
        => ValidateExpectedSourceSnapshot(PublishSourceProvenance.ReadSourceProvenance(
            root, generatedPaths: receipt is null ? null : new[] { receipt },
            explicitInputPaths: inputs, sourceRootPaths: new[] { root }), revision, localChangesAtStart);

    private static string ReadCommittedGuardedInput(string root, string revision, string input, CancellationToken token)
    {
        if (!PathIsWithin(input, root))
            throw new InvalidOperationException($"Guarded release input lies outside the source checkout: {input}");
        var relative = ToGitPath(root, input);
        var result = GitClient.CreateTrustedSystemClient()
            .RunRawAsync(root, ["cat-file", "blob", $"{revision}:{relative}"], TimeSpan.FromSeconds(30), token)
            .GetAwaiter().GetResult();
        if (!result.Succeeded)
            throw new InvalidOperationException($"Guarded release input does not resolve to a file in revision '{revision}': {relative}");
        return result.StdOut.TrimStart('\uFEFF');
    }

    private static byte[] ReadVerifiedDotNetConfiguration(string root, string revision, string input, CancellationToken token)
    {
        var committed = ReadCommittedGuardedInput(root, revision, input, token);
        var bytes = File.ReadAllBytes(input);
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        if (ModulePipelineConfigurationService.ComputeConfigurationHash(reader.ReadToEnd()) !=
            ModulePipelineConfigurationService.ComputeConfigurationHash(committed))
            throw new InvalidOperationException($"DotNet publish configuration differs from the authorized release input: {input}");
        return bytes;
    }

    private static void WriteGuardedEffectiveConfiguration(PowerForgeReleaseSpec spec, string destination, byte[]? dotNetConfiguration)
    {
        if (dotNetConfiguration is not null)
        {
            var fileName = $".release.dotnetpublish.{ComputeConfigurationSha256(dotNetConfiguration)}.json";
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(destination)!, fileName), dotNetConfiguration);
            spec.Tools!.DotNetPublishConfigPath = fileName;
        }
        var effectiveBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(spec, CreateJsonOptions()));
        File.WriteAllBytes(destination, effectiveBytes);
        spec.LoadedConfigurationPath = destination;
        spec.LoadedConfigurationSha256 = ComputeConfigurationSha256(effectiveBytes);
    }

    private static void WriteGuardedReceipt(PowerForgeGuardedReleaseResult summary, JsonObject result)
    {
        var path = summary.ReceiptPath!;
        AssertGuardedReceiptPathIsOrdinary(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (summary.EffectiveConfigPath is not null)
        {
            result["ReleaseAuthorization"] = new JsonObject
            {
                ["ReleaseCommit"] = summary.Commit,
                ["ToolCommit"] = summary.ToolCommit,
                ["ReleaseSourceRoot"] = summary.ReleaseSourceRoot,
                ["EffectiveConfigPath"] = summary.EffectiveConfigPath,
                ["EffectiveConfigSha256"] = summary.EffectiveConfigSha256
            };
        }
        if (summary.SourceDirty is { } sourceDirty)
        {
            result["SourceDirty"] = sourceDirty;
            result["SourceDirtyPaths"] = new JsonArray(summary.SourceDirtyPaths
                .Select(static path => (JsonNode?)JsonValue.Create(path))
                .ToArray());
        }
        var candidate = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(candidate, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(candidate, path, null);
            else
                File.Move(candidate, path);
        }
        finally
        {
            if (File.Exists(candidate))
                File.Delete(candidate);
        }
    }

    private static void WriteGuardedProvenance(
        string manifest, string name, string version, PowerForgeReleaseGitHubOptions gitHub, string revision,
        bool sourceDirty, List<string> created)
    {
        var paths = PowerForgeModuleSourceAttestationWriter.WriteReleaseProvenance(
            manifest, name, version, $"https://github.com/{gitHub.Owner}/{gitHub.Repository}", revision, sourceDirty);
        created.Add(paths.RegistryProvenancePath);
        created.Add(paths.SourceAttestationPath);
    }
}
