using System.Text.Json.Serialization;

namespace PowerForge;

/// <summary>
/// Summary of module code-signing performed during a pipeline run.
/// </summary>
public sealed class ModuleSigningResult
{
    /// <summary>Number of files matched by include patterns before excludes were applied.</summary>
    [JsonPropertyName("totalMatched")]
    public int TotalMatched { get; set; }

    /// <summary>Number of files remaining after excludes were applied.</summary>
    [JsonPropertyName("totalAfterExclude")]
    public int TotalAfterExclude { get; set; }

    /// <summary>Number of files that were already signed by the configured certificate.</summary>
    [JsonPropertyName("alreadySignedByThisCert")]
    public int AlreadySignedByThisCert { get; set; }

    /// <summary>Number of files that were already signed by a different (third-party) certificate.</summary>
    [JsonPropertyName("alreadySignedOther")]
    public int AlreadySignedOther { get; set; }

    /// <summary>Number of files attempted for signing during this run.</summary>
    [JsonPropertyName("attempted")]
    public int Attempted { get; set; }

    /// <summary>Signing operations that ran without producing a successful signature.</summary>
    public int SigningFailures => Math.Max(0, Attempted - SignedTotal);

    /// <summary>Remaining targets skipped after a signing or precheck failure.</summary>
    public int NotAttempted { get; set; }

    /// <summary>Number of previously unsigned files successfully signed.</summary>
    [JsonPropertyName("signedNew")]
    public int SignedNew { get; set; }

    /// <summary>Number of previously signed files successfully re-signed (overwrite mode).</summary>
    [JsonPropertyName("resigned")]
    public int Resigned { get; set; }

    /// <summary>Number of files that failed signing.</summary>
    [JsonPropertyName("failed")]
    public int Failed { get; set; }

    /// <summary>Number of failures raised while inspecting a pre-existing signature, before any signing attempt.</summary>
    [JsonPropertyName("precheckFailure")]
    public int PrecheckFailure { get; set; }

    /// <summary>Number of sign operations that returned an "UnknownError" status.</summary>
    [JsonPropertyName("unknownError")]
    public int UnknownError { get; set; }

    /// <summary>Number of signing operations that ended in a terminating host/provider exception.</summary>
    [JsonPropertyName("signingException")]
    public int SigningException { get; set; }

    /// <summary>Thumbprint of the certificate used for signing (if available).</summary>
    [JsonPropertyName("certificateThumbprint")]
    public string? CertificateThumbprint { get; set; }

    /// <summary>List of file paths that failed signing (truncated).</summary>
    [JsonPropertyName("failedFiles")]
    public string[] FailedFiles { get; set; } = Array.Empty<string>();

    /// <summary>Exact package file paths whose signing was not fulfilled, including unattempted files after a failure.</summary>
    [JsonPropertyName("failedFilePaths")]
    public string[] FailedFilePaths { get; set; } = Array.Empty<string>();

    /// <summary>Exact package file paths whose Authenticode signature was valid when signing completed.</summary>
    [JsonPropertyName("verifiedFilePaths")]
    public string[] VerifiedFilePaths { get; set; } = Array.Empty<string>();

    /// <summary>Bundled files retained by policy without claiming a trusted signature.</summary>
    [JsonPropertyName("preservedDependencyPaths")]
    public string[] PreservedDependencyPaths { get; set; } = Array.Empty<string>();

    /// <summary>Valid third-party signatures intentionally preserved by the signing pipeline.</summary>
    [JsonPropertyName("preservedThirdPartySignatures")]
    public ModuleSigningPreservedSignature[] PreservedThirdPartySignatures { get; set; } = Array.Empty<ModuleSigningPreservedSignature>();

    /// <summary>Total number of files already signed (by this cert + third-party).</summary>
    [JsonIgnore]
    public int AlreadySigned => Math.Max(0, AlreadySignedByThisCert + AlreadySignedOther);

    /// <summary>Total number of files successfully signed during this run (new + re-signed).</summary>
    [JsonIgnore]
    public int SignedTotal => Math.Max(0, SignedNew + Resigned);

    /// <summary>True when no signing failures were reported.</summary>
    [JsonIgnore]
    public bool Success => Failed <= 0;

    /// <inheritdoc />
    public override string ToString()
        => $"matched={TotalMatched}, afterExclude={TotalAfterExclude}, alreadySignedOther={AlreadySignedOther}, " +
           $"alreadySignedByThisCert={AlreadySignedByThisCert}, signedNew={SignedNew}, resigned={Resigned}, failed={Failed}";
}

/// <summary>Identity of one valid third-party signature preserved by the module-signing pipeline.</summary>
public sealed class ModuleSigningPreservedSignature
{
    /// <summary>Exact package file path.</summary>
    [JsonPropertyName("filePath")]
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Signer certificate subject.</summary>
    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    /// <summary>Normalized signer certificate thumbprint.</summary>
    [JsonPropertyName("thumbprint")]
    public string Thumbprint { get; set; } = string.Empty;
}
