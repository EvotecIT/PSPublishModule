using System.Text;
using System.Text.Json;

namespace PowerForge;

/// <summary>Writes source provenance into a data file that is included in module Authenticode signing.</summary>
public static class PowerForgeModuleSourceAttestationWriter
{
    /// <summary>Canonical file name placed beside the primary module manifest.</summary>
    public const string FileName = "PowerForge.ReleaseProvenance.psd1";

    /// <summary>Writes a data-only source attestation beside the selected module manifest before signing.</summary>
    /// <param name="manifestPath">Primary module manifest that will be signed and packed.</param>
    /// <param name="moduleName">Primary module name.</param>
    /// <param name="version">Full module version, including any prerelease label.</param>
    /// <param name="sourceRevision">Full SHA-1 or SHA-256 Git object ID.</param>
    /// <param name="sourceDirty">Whether tracked or untracked source inputs were dirty.</param>
    /// <returns>Full path to the generated attestation.</returns>
    public static string Write(
        string manifestPath,
        string moduleName,
        string version,
        string sourceRevision,
        bool sourceDirty)
    {
        string manifest = Path.GetFullPath(RequireText(manifestPath, nameof(manifestPath)));
        if (!File.Exists(manifest))
            throw new FileNotFoundException("Primary module manifest was not found.", manifest);

        string name = RequireSafeValue(moduleName, nameof(moduleName));
        string normalizedVersion = RequireSafeValue(version, nameof(version));
        string revision = DotNetPublishReleaseArtifactVerifier.RequireFullGitObjectId(
            sourceRevision,
            nameof(sourceRevision)).ToLowerInvariant();
        string destination = Path.Combine(Path.GetDirectoryName(manifest)!, FileName);
        File.WriteAllText(destination, FormatSourceAttestation(name, normalizedVersion, revision, sourceDirty), new UTF8Encoding(false));
        return destination;
    }

    private static string FormatSourceDirty(bool sourceDirty) => sourceDirty ? "true" : "false";

    private static string FormatSourceAttestation(string name, string normalizedVersion, string revision, bool sourceDirty)
        => string.Join(Environment.NewLine, new[]
        {
            "@{",
            "    SchemaVersion = '1'",
            $"    ModuleName = '{name}'",
            $"    Version = '{normalizedVersion}'",
            $"    SourceRevision = '{revision}'",
            $"    SourceDirty = '{FormatSourceDirty(sourceDirty)}'",
            "}",
            string.Empty
        });

    internal static (string RegistryProvenancePath, string SourceAttestationPath) WriteReleaseProvenance(
        string manifestPath,
        string moduleName,
        string version,
        string repositoryUrl,
        string sourceRevision,
        bool sourceDirty)
    {
        string manifest = Path.GetFullPath(RequireText(manifestPath, nameof(manifestPath)));
        if (!File.Exists(manifest))
            throw new FileNotFoundException("Primary module manifest was not found.", manifest);

        string name = RequireSafeValue(moduleName, nameof(moduleName));
        string normalizedVersion = RequireSafeValue(version, nameof(version));
        string revision = DotNetPublishReleaseArtifactVerifier.RequireFullGitObjectId(
            sourceRevision,
            nameof(sourceRevision)).ToLowerInvariant();
        string repository = RequireText(repositoryUrl, nameof(repositoryUrl));
        string registryProvenancePath = Path.Combine(
            Path.GetDirectoryName(manifest)!,
            PublishedRegistryProvenanceValidator.ModuleProvenanceFileName);
        string sourceAttestationPath = Path.Combine(Path.GetDirectoryName(manifest)!, FileName);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            moduleName = name,
            version = normalizedVersion,
            repository,
            commit = revision,
            sourceDirty
        }, new JsonSerializerOptions { WriteIndented = true });
        var registryCreated = false;
        var attestationCreated = false;
        try
        {
            using (var stream = new FileStream(registryProvenancePath, FileMode.CreateNew, FileAccess.Write))
            {
                registryCreated = true;
                stream.Write(payload, 0, payload.Length);
            }
            using (var stream = new FileStream(sourceAttestationPath, FileMode.CreateNew, FileAccess.Write))
            {
                attestationCreated = true;
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(FormatSourceAttestation(name, normalizedVersion, revision, sourceDirty));
            }
        }
        catch
        {
            if (attestationCreated)
                File.Delete(sourceAttestationPath);
            if (registryCreated)
                File.Delete(registryProvenancePath);
            throw;
        }
        return (registryProvenancePath, sourceAttestationPath);
    }

    /// <summary>
    /// Binds the complete final packed-layout signing inventory into the source attestation before its final signature is applied.
    /// </summary>
    /// <param name="manifestPath">Primary module manifest beside the source attestation.</param>
    /// <param name="moduleRoot">Root directory whose relative paths mirror the packed archive.</param>
    /// <param name="signingResult">Successful signing result for the final packed layout.</param>
    /// <returns>The normalized full path of the rewritten attestation.</returns>
    public static string BindSigningInventory(
        string manifestPath,
        string moduleRoot,
        ModuleSigningResult signingResult)
    {
        string manifest = Path.GetFullPath(RequireText(manifestPath, nameof(manifestPath)));
        string destination = Path.Combine(
            Path.GetDirectoryName(manifest) ?? throw new InvalidOperationException("Primary module manifest directory could not be resolved."),
            FileName);
        if (!File.Exists(destination))
            throw new FileNotFoundException("Signed module source attestation was not found.", destination);
        PowerForgeModuleSourceAttestation existing = Read(File.ReadAllBytes(destination));
        string inventorySha256 = PowerForgeModuleSigningEvidenceWriter.ComputeSigningInventorySha256(
            moduleRoot,
            signingResult);
        string payloadInventorySha256 = PowerForgePayloadInventoryHash.ComputeDirectory(
            moduleRoot,
            new[] { destination });
        WriteContent(
            destination,
            existing.ModuleName,
            existing.Version,
            existing.SourceRevision,
            existing.SourceDirty,
            inventorySha256,
            payloadInventorySha256);
        return destination;
    }

    internal static PowerForgeModuleSourceAttestation Read(byte[] bytes)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes ?? Array.Empty<byte>());
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("Signed module source attestation is not valid UTF-8.", exception);
        }

        string schema = ReadRequired(text, "SchemaVersion");
        if (!string.Equals(schema, "1", StringComparison.Ordinal) &&
            !string.Equals(schema, "2", StringComparison.Ordinal) &&
            !string.Equals(schema, "3", StringComparison.Ordinal))
            throw new InvalidDataException("Signed module source attestation schema version is not supported.");
        string dirty = ReadRequired(text, "SourceDirty");
        bool sourceDirty = string.Equals(dirty, "true", StringComparison.OrdinalIgnoreCase);
        if (!sourceDirty && !string.Equals(dirty, "false", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Signed module source attestation has an invalid SourceDirty value.");
        string? signingInventorySha256 = !string.Equals(schema, "1", StringComparison.Ordinal)
            ? RequireSha256(ReadRequired(text, "SigningInventorySha256"))
            : null;
        string? payloadInventorySha256 = string.Equals(schema, "3", StringComparison.Ordinal)
            ? RequireSha256(ReadRequired(text, "PayloadInventorySha256"))
            : null;
        return new PowerForgeModuleSourceAttestation(
            ReadRequired(text, "ModuleName"),
            ReadRequired(text, "Version"),
            DotNetPublishReleaseArtifactVerifier.RequireFullGitObjectId(
                ReadRequired(text, "SourceRevision"),
                "signed module source revision"),
            sourceDirty,
            signingInventorySha256,
            payloadInventorySha256);
    }

    private static void WriteContent(
        string destination,
        string moduleName,
        string version,
        string sourceRevision,
        bool sourceDirty,
        string signingInventorySha256,
        string payloadInventorySha256)
    {
        string content = string.Join(Environment.NewLine, new[]
        {
            "@{",
            "    SchemaVersion = '3'",
            $"    ModuleName = '{RequireSafeValue(moduleName, nameof(moduleName))}'",
            $"    Version = '{RequireSafeValue(version, nameof(version))}'",
            $"    SourceRevision = '{DotNetPublishReleaseArtifactVerifier.RequireFullGitObjectId(sourceRevision, nameof(sourceRevision)).ToLowerInvariant()}'",
            $"    SourceDirty = '{FormatSourceDirty(sourceDirty)}'",
            $"    SigningInventorySha256 = '{RequireSha256(signingInventorySha256)}'",
            $"    PayloadInventorySha256 = '{RequireSha256(payloadInventorySha256)}'",
            "}",
            string.Empty
        });
        File.WriteAllText(destination, content, new UTF8Encoding(false));
    }

    private static string RequireSha256(string value)
    {
        string normalized = RequireText(value, nameof(value));
        if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("Signed module signing inventory SHA-256 is malformed.");
        return normalized.ToLowerInvariant();
    }

    private static string ReadRequired(string text, string name)
    {
        if (!ModuleManifestTextParser.TryGetTopLevelQuotedStringValue(text, name, out string? value) ||
            string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException($"Signed module source attestation is missing '{name}'.");
        return value!.Trim();
    }

    private static string RequireSafeValue(string? value, string name)
    {
        string normalized = RequireText(value, name);
        if (normalized.Any(character =>
                !(char.IsLetterOrDigit(character) || character == '.' || character == '-' || character == '_')))
            throw new ArgumentException($"{name} contains characters that cannot be represented safely.", name);
        return normalized;
    }

    private static string RequireText(string? value, string name)
    {
        string normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 0
            ? normalized
            : throw new ArgumentException($"{name} is required.", name);
    }
}

internal sealed class PowerForgeModuleSourceAttestation
{
    internal PowerForgeModuleSourceAttestation(
        string moduleName,
        string version,
        string sourceRevision,
        bool sourceDirty,
        string? signingInventorySha256,
        string? payloadInventorySha256)
    {
        ModuleName = moduleName;
        Version = version;
        SourceRevision = sourceRevision;
        SourceDirty = sourceDirty;
        SigningInventorySha256 = signingInventorySha256;
        PayloadInventorySha256 = payloadInventorySha256;
    }

    internal string ModuleName { get; }
    internal string Version { get; }
    internal string SourceRevision { get; }
    internal bool SourceDirty { get; }
    internal string? SigningInventorySha256 { get; }
    internal string? PayloadInventorySha256 { get; }
}
