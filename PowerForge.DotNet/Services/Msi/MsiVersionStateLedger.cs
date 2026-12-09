using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using static PowerForge.DotNetPublishPipelineRunner;
using static PowerForge.MsiVersionAuthority;

namespace PowerForge;

/// <summary>
/// Reserves, records and verifies MSI version state writes and immutable MSI output reservations for a publish run.
/// </summary>
internal static class MsiVersionStateLedger
{
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, MsiVersionStateWrite>>
        MsiVersionStateWrites = new(StringComparer.Ordinal);

    internal static string CreateMsiReservationOwner()
        => Guid.NewGuid().ToString("N");

    internal static void EnsureVersionedOutputDoesNotExist(
        string? outputDirectory,
        string? outputName,
        string? version,
        bool allowOutputOverwrite,
        string installerId)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(outputName))
        {
            throw new InvalidOperationException(
                $"Versioned MSI installer '{installerId}' requires explicit OutputPath and OutputName values " +
                "so immutable output protection can resolve the exact target file.");
        }

        if (allowOutputOverwrite)
        {
            return;
        }

        var outputPath = Path.Combine(outputDirectory!, outputName! + ".msi");
        if (!File.Exists(outputPath))
            return;

        throw new InvalidOperationException(
            $"MSI output '{outputPath}' already exists for immutable version {version}. " +
            $"Advance the version state for installer '{installerId}' or explicitly set " +
            $"Versioning.AllowOutputOverwrite=true for a non-release rebuild.");
    }

    internal static IDisposable ReserveVersionedOutput(
        string? outputDirectory,
        string? outputName,
        string? version,
        bool allowOutputOverwrite,
        string installerId,
        string reservationOwner)
    {
        EnsureVersionedOutputDoesNotExist(
            outputDirectory,
            outputName,
            version,
            allowOutputOverwrite,
            installerId);
        if (string.IsNullOrWhiteSpace(version))
            return EmptyReservation.Instance;

        var outputPath = Path.Combine(outputDirectory!, outputName! + ".msi");
        var reservationPath = outputPath + ".powerforge-reservation";
        FileStream stream;
        try
        {
            stream = new FileStream(
                reservationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"MSI output '{outputPath}' is already reserved by another publish. " +
                "Wait for that publish to finish or advance the version state.",
                ex);
        }

        try
        {
            if (!allowOutputOverwrite && File.Exists(outputPath))
            {
                throw new InvalidOperationException(
                    $"MSI output '{outputPath}' appeared while immutable version {version} was being reserved.");
            }

            var reservation = Encoding.UTF8.GetBytes(
                $"owner={reservationOwner}{Environment.NewLine}" +
                $"version={version}{Environment.NewLine}" +
                $"createdUtc={DateTime.UtcNow:o}{Environment.NewLine}");
            stream.Write(reservation, 0, reservation.Length);
            stream.Flush(flushToDisk: true);
            return new OutputReservation(stream, reservationPath);
        }
        catch
        {
            stream.Dispose();
            TryDeleteReservation(reservationPath);
            throw;
        }
    }

    internal static IEnumerable<string> EnumerateGeneratedProvenancePaths(
        DotNetPublishPlan plan,
        IEnumerable<DotNetPublishArtefactResult> artefacts,
        IEnumerable<DotNetPublishStorePackageResult> storePackages,
        IEnumerable<DotNetPublishMsiBuildResult> msiBuilds)
    {
        foreach (string provenancePath in plan.GeneratedProvenancePaths ?? Array.Empty<string>())
            yield return provenancePath;

        yield return plan.Outputs.ManifestJsonPath ?? string.Empty;
        yield return plan.Outputs.ManifestTextPath ?? string.Empty;
        yield return plan.Outputs.ChecksumsPath ?? string.Empty;
        yield return plan.Outputs.RunReportPath ?? string.Empty;
        yield return plan.Outputs.RunReportMarkdownPath ?? string.Empty;

        foreach (var version in plan.MsiVersions.Values)
            yield return version.StatePath ?? string.Empty;

        foreach (var step in plan.Steps ?? Array.Empty<DotNetPublishStep>())
        {
            yield return step.StagingPath ?? string.Empty;
            yield return step.ManifestPath ?? string.Empty;
            yield return step.HarvestPath ?? string.Empty;
            yield return step.BundleOutputPath ?? string.Empty;
            yield return step.BundleZipPath ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(step.BundleZipPath))
            {
                yield return step.BundleZipPath + PowerForgePortablePayloadInventory.DirectInventorySuffix;
                yield return step.BundleZipPath + PowerForgePortablePayloadInventory.DirectSignatureSuffix;
            }
            yield return step.StorePackageOutputPath ?? string.Empty;
        }

        foreach (var artefact in artefacts)
        {
            yield return artefact.PublishDir;
            yield return artefact.OutputDir;
            yield return artefact.ZipPath ?? string.Empty;
            foreach (string evidencePath in artefact.EvidencePaths)
                yield return evidencePath;
            foreach (var outputFile in artefact.OutputFiles ?? Array.Empty<string>())
                yield return outputFile;
        }

        foreach (var storePackage in storePackages)
        {
            yield return storePackage.OutputDir;
            foreach (var outputFile in EnumerateStorePackageFiles(storePackage))
                yield return outputFile;
        }

        foreach (var msiBuild in msiBuilds)
        {
            yield return msiBuild.VersionStatePath ?? string.Empty;
            if (msiBuild.GeneratedProject)
                yield return Path.GetDirectoryName(msiBuild.ProjectPath) ?? string.Empty;
            foreach (var outputFile in msiBuild.OutputFiles ?? Array.Empty<string>())
                yield return outputFile;
        }
    }

    internal static IEnumerable<string> EnumerateTrackedGeneratedProvenancePaths(
        DotNetPublishPlan plan,
        IEnumerable<DotNetPublishMsiBuildResult> msiBuilds)
    {
        yield return plan.Outputs.ManifestJsonPath ?? string.Empty;
        yield return plan.Outputs.ManifestTextPath ?? string.Empty;
        yield return plan.Outputs.ChecksumsPath ?? string.Empty;

        foreach (var statePath in EnumeratePlannedMsiVersionStatePaths(plan))
            yield return statePath;

        foreach (var version in plan.MsiVersions.Values)
            yield return version.StatePath ?? string.Empty;

        foreach (var msiBuild in msiBuilds)
            yield return msiBuild.VersionStatePath ?? string.Empty;
    }

    internal static void ValidateTrackedGeneratedProvenancePaths(DotNetPublishPlan plan)
    {
        foreach (var candidate in EnumerateTrackedGeneratedProvenancePaths(
                     plan,
                     Array.Empty<DotNetPublishMsiBuildResult>()))
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            _ = Path.GetFullPath(
                Path.IsPathRooted(candidate)
                    ? candidate
                    : Path.Combine(plan.ProjectRoot, candidate));
        }
    }

    internal static IEnumerable<string> EnumeratePlannedMsiVersionStatePaths(DotNetPublishPlan plan)
    {
        foreach (var step in (plan.Steps ?? Array.Empty<DotNetPublishStep>())
                     .Where(step => step.Kind == DotNetPublishStepKind.MsiBuild))
        {
            var installer = plan.Installers.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, step.InstallerId, StringComparison.OrdinalIgnoreCase));
            if (installer?.Versioning is not { Enabled: true, Monotonic: true })
                continue;

            var tokens = BuildMsiVersionTemplateTokens(plan, installer, step);
            yield return ResolveMsiVersionStatePath(plan, installer, tokens);
        }
    }

    internal static void RecordMsiVersionStateWrite(
        string reservationOwner,
        string statePath,
        string previousContentHash,
        string contentHash)
    {
        if (string.IsNullOrWhiteSpace(reservationOwner)
            || string.IsNullOrWhiteSpace(statePath)
            || string.IsNullOrWhiteSpace(previousContentHash)
            || string.IsNullOrWhiteSpace(contentHash))
            return;

        var writes = MsiVersionStateWrites.GetOrAdd(
            reservationOwner,
            _ => new ConcurrentDictionary<string, MsiVersionStateWrite>(
                DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
        writes.AddOrUpdate(
            Path.GetFullPath(statePath),
            _ => new MsiVersionStateWrite(previousContentHash, contentHash, isContinuous: true),
            (_, priorWrite) => new MsiVersionStateWrite(
                priorWrite.PreviousContentHash,
                contentHash,
                priorWrite.IsContinuous
                && string.Equals(
                    priorWrite.ContentHash,
                    previousContentHash,
                    StringComparison.Ordinal)));
    }

    internal static string[] GetVerifiedMsiVersionStateWrites(
        string projectRoot,
        IReadOnlyDictionary<string, string> cleanTrackedGeneratedPaths,
        string reservationOwner,
        string? trackedStatus = null)
    {
        if (!MsiVersionStateWrites.TryGetValue(reservationOwner, out var writes))
            return Array.Empty<string>();

        var gitRoot = PublishSourceProvenance.ReadGitText(projectRoot, "rev-parse --show-toplevel");
        if (string.IsNullOrWhiteSpace(gitRoot))
            return Array.Empty<string>();
        trackedStatus ??= PublishSourceProvenance.ReadGitRawText(
            gitRoot!,
            "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        if (trackedStatus is null)
            return Array.Empty<string>();

        var verified = new List<string>();
        foreach (var candidate in cleanTrackedGeneratedPaths)
        {
            try
            {
                var fullPath = Path.GetFullPath(candidate.Key);
                if (!writes.TryGetValue(fullPath, out var write)
                    || !write.IsContinuous
                    || !File.Exists(fullPath))
                    continue;

                var gitRelativePath = PublishSourceProvenance.ToGitRelativeExclusion(projectRoot, gitRoot!, fullPath);
                if (string.IsNullOrWhiteSpace(gitRelativePath)
                    || !HasExactTrackedStatus(trackedStatus, gitRelativePath!, " M")
                    || !IsRegularTrackedFile(gitRoot!, gitRelativePath!)
                    || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    continue;

                var workingTreeMetadataDiff = PublishSourceProvenance.ReadGitRawText(
                    gitRoot!,
                    $"diff --summary HEAD -- {PublishSourceProvenance.QuoteLiteralGitPath(gitRelativePath!)}");
                if (workingTreeMetadataDiff is null
                    || !string.IsNullOrWhiteSpace(workingTreeMetadataDiff))
                    continue;

                var actualHash = PublishSourceProvenance.ComputeSha256Hex(File.ReadAllBytes(fullPath));
                if (string.Equals(write.PreviousContentHash, candidate.Value, StringComparison.Ordinal)
                    && string.Equals(actualHash, write.ContentHash, StringComparison.Ordinal))
                    verified.Add(fullPath);
            }
            catch
            {
                // Fail closed: an unreadable or invalid state path remains dirty.
            }
        }

        return verified.ToArray();
    }

    private static bool HasExactTrackedStatus(
        string trackedStatus,
        string gitRelativePath,
        string expectedStatus)
    {
        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var records = trackedStatus.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            if (record.Length < 4 || record[2] != ' ')
                return false;

            var status = record.Substring(0, 2);
            var path = SourceTreeLocalChanges.NormalizeGitPath(record.Substring(3));
            if (string.Equals(path, gitRelativePath, comparison))
                return string.Equals(status, expectedStatus, StringComparison.Ordinal);

            bool renameOrCopy = status.IndexOf('R') >= 0 || status.IndexOf('C') >= 0;
            if (renameOrCopy && ++index >= records.Length)
                return false;
        }

        return false;
    }

    private static bool IsRegularTrackedFile(string gitRoot, string gitRelativePath)
    {
        var stage = PublishSourceProvenance.ReadGitText(
            gitRoot,
            $"ls-files --stage -- {PublishSourceProvenance.QuoteLiteralGitPath(gitRelativePath)}");
        if (string.IsNullOrWhiteSpace(stage))
            return false;

        var separator = stage!.IndexOf(' ');
        if (separator <= 0)
            return false;

        var mode = stage.Substring(0, separator);
        return string.Equals(mode, "100644", StringComparison.Ordinal)
            || string.Equals(mode, "100755", StringComparison.Ordinal);
    }

    internal static IReadOnlyDictionary<string, string> CaptureCleanTrackedGeneratedProvenanceState(
        string projectRoot,
        IEnumerable<string>? generatedPaths)
    {
        var comparison = DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var state = new Dictionary<string, string>(comparison);
        foreach (var candidate in CaptureCleanTrackedGeneratedProvenancePaths(projectRoot, generatedPaths))
        {
            var fullPath = Path.GetFullPath(candidate);
            var content = File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : Array.Empty<byte>();
            state[fullPath] = PublishSourceProvenance.ComputeSha256Hex(content);
        }

        return state;
    }

    internal static void ClearMsiVersionStateWrites(string reservationOwner)
    {
        if (!string.IsNullOrWhiteSpace(reservationOwner))
            MsiVersionStateWrites.TryRemove(reservationOwner, out _);
    }

    internal static string[] CaptureCleanTrackedGeneratedProvenancePaths(
        string projectRoot,
        IEnumerable<string>? generatedPaths)
    {
        var gitRoot = PublishSourceProvenance.ReadGitText(projectRoot, "rev-parse --show-toplevel");
        if (string.IsNullOrWhiteSpace(gitRoot))
            return Array.Empty<string>();

        var trackedOutput = PublishSourceProvenance.ReadGitRawText(gitRoot!, "status --porcelain=v1 -z --untracked-files=no --ignore-submodules=none");
        if (trackedOutput is null || !PublishSourceProvenance.TryParseTrackedStatusPaths(trackedOutput, out var changedPaths))
            return Array.Empty<string>();

        var comparison = DotNetPublishPaths.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return (generatedPaths ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(
                Path.IsPathRooted(path)
                    ? path
                    : Path.Combine(projectRoot, path)))
            .Select(path => new
            {
                FullPath = path,
                GitRelativePath = PublishSourceProvenance.ToGitRelativeExclusion(projectRoot, gitRoot!, path)
            })
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.GitRelativePath))
            .Where(candidate => !changedPaths.Any(path =>
                PublishSourceProvenance.IsGeneratedPath(
                    path,
                    new[] { candidate.GitRelativePath! },
                    comparison)))
            .Select(candidate => candidate.FullPath)
            .Distinct(DotNetPublishPaths.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }

    private sealed class MsiVersionStateWrite
    {
        internal MsiVersionStateWrite(
            string previousContentHash,
            string contentHash,
            bool isContinuous)
        {
            PreviousContentHash = previousContentHash;
            ContentHash = contentHash;
            IsContinuous = isContinuous;
        }

        internal string PreviousContentHash { get; }

        internal string ContentHash { get; }

        internal bool IsContinuous { get; }
    }

    private static void TryDeleteReservation(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // A stale reservation sidecar is safer than silently reusing an artifact identity.
        }
    }

    private sealed class OutputReservation : IDisposable
    {
        private readonly string _path;
        private FileStream? _stream;

        public OutputReservation(FileStream stream, string path)
        {
            _stream = stream;
            _path = path;
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
            TryDeleteReservation(_path);
        }
    }

    private sealed class EmptyReservation : IDisposable
    {
        internal static EmptyReservation Instance { get; } = new();

        public void Dispose()
        {
        }
    }

    internal static void ReserveMsiVersionState(
        DotNetPublishMsiVersionPlan version,
        string context,
        string reservationOwner,
        bool allowOutputOverwrite = false)
    {
        if (version is null || string.IsNullOrWhiteSpace(version.StatePath) || !version.Patch.HasValue)
            return;

        if (!TryParseMsiVersion(version.Version, out var major, out var minor, out var patch))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(version.StatePath!)!);
        FileStream stateStream;
        try
        {
            stateStream = new FileStream(
                version.StatePath!,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"MSI version state '{version.StatePath}' is being reserved by another publish.",
                ex);
        }

        using (stateStream)
        {
            var previous = ReadMsiVersionState(stateStream);
            if (previous is not null
                && previous.LastPatch == patch
                && string.Equals(previous.Version, version.Version, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(previous.ReservationOwner, reservationOwner, StringComparison.Ordinal))
                    return;

                if (allowOutputOverwrite && string.IsNullOrWhiteSpace(previous.ReservationOwner))
                {
                    var overwriteTransition = WriteMsiVersionState(
                        stateStream,
                        patch,
                        version.Version,
                        reservationOwner);
                    RecordMsiVersionStateWrite(
                        reservationOwner,
                        version.StatePath!,
                        overwriteTransition.PreviousContentHash,
                        overwriteTransition.ContentHash);
                    return;
                }

                throw new InvalidOperationException(
                    $"MSI version '{version.Version}' in state '{version.StatePath}' is already reserved " +
                    "by another publish. Re-plan or rerun to allocate the next version.");
            }

            if (ShouldBumpMsiPatch(previous, major, minor, patch))
            {
                var previousVersion = string.IsNullOrWhiteSpace(previous?.Version)
                    ? previous?.LastPatch.ToString(CultureInfo.InvariantCulture)
                    : previous!.Version;
                throw new InvalidOperationException(
                    $"MSI version state '{version.StatePath}' advanced to '{previousVersion}' before {context} could reserve '{version.Version}'. Re-plan or rerun the publish to avoid duplicate MSI versions.");
            }

            ReserveMsiGitTagVersion(version, context, reservationOwner);

            var transition = WriteMsiVersionState(stateStream, patch, version.Version, reservationOwner);
            RecordMsiVersionStateWrite(
                reservationOwner,
                version.StatePath!,
                transition.PreviousContentHash,
                transition.ContentHash);
        }
    }

    internal static bool ReleaseMsiVersionStateReservation(
        DotNetPublishMsiVersionPlan version,
        string reservationOwner)
    {
        if (version is null || string.IsNullOrWhiteSpace(version.StatePath) || !version.Patch.HasValue)
            return true;

        try
        {
            using var stateStream = new FileStream(
                version.StatePath!,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            var current = ReadMsiVersionState(stateStream);
            if (current is null
                || current.LastPatch != version.Patch.Value
                || !string.Equals(current.Version, version.Version, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(current.ReservationOwner, reservationOwner, StringComparison.Ordinal))
            {
                return true;
            }

            _ = WriteMsiVersionState(stateStream, version.Patch.Value, version.Version, reservationOwner: null);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static MsiVersionState? ReadMsiVersionState(string statePath)
    {
        try
        {
            if (!File.Exists(statePath)) return null;
            var json = File.ReadAllText(statePath);
            return JsonSerializer.Deserialize<MsiVersionState>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
        }
        catch
        {
            return null;
        }
    }

    private static MsiVersionState? ReadMsiVersionState(Stream stream)
    {
        if (stream.Length == 0)
            return null;

        stream.Position = 0;
        return JsonSerializer.Deserialize<MsiVersionState>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    private static (string PreviousContentHash, string ContentHash) WriteMsiVersionState(
        Stream stream,
        int patch,
        string version,
        string? reservationOwner)
    {
        stream.Position = 0;
        var previousContentHash = PublishSourceProvenance.ComputeSha256Hex(stream);
        var state = new MsiVersionState
        {
            LastPatch = patch,
            Version = version,
            UpdatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ReservationOwner = reservationOwner
        };

        var json = JsonSerializer.Serialize(state, PowerForgeJson.Report);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
        stream.SetLength(0);
        stream.Position = 0;
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
        if (stream is FileStream fileStream)
            fileStream.Flush(flushToDisk: true);
        return (
            previousContentHash,
            PublishSourceProvenance.ComputeSha256Hex(bytes));
    }

    internal sealed class MsiVersionState
    {
        public int LastPatch { get; set; }
        public string? Version { get; set; }
        public string? UpdatedUtc { get; set; }
        public string? ReservationOwner { get; set; }
    }
}
