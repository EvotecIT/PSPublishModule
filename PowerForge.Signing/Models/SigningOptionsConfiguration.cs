namespace PowerForge;

/// <summary>
/// Signing options configuration (legacy: Options.Signing).
/// </summary>
public sealed class SigningOptionsConfiguration
{
    /// <summary>Bundled module policy: Preserve (default), RequireSigned, SignUnsigned or ReplaceVendor (also requires OverwriteSigned).</summary>
    public string? DependencyPolicy { get; set; }

    /// <summary>Maximum concurrent signing operations (1 to 32). Defaults to serial unless POWERFORGE_SIGNING_PARALLELISM is set.</summary>
    public int? Parallelism { get; set; }

    /// <summary>Optional HTTPS fallback for Windows Authenticode timestamp recovery.</summary>
    public string? TimestampFallbackUrl { get; set; }

    internal bool MandatoryContent { get; set; }
    internal string[] DependencyRoots { get; set; } = System.Array.Empty<string>();
    internal bool AllowEmptySelection { get; set; }

    /// <summary>When true, include Internals folder scripts in signing.</summary>
    public bool? IncludeInternals { get; set; }

    /// <summary>
    /// When false, exclude binary files from signing.
    /// Default behavior includes <c>*.dll</c> and <c>*.cat</c>.
    /// </summary>
    public bool? IncludeBinaries { get; set; }

    /// <summary>When true, include .exe files in signing.</summary>
    public bool? IncludeExe { get; set; }

    /// <summary>Custom include patterns passed to the signer.</summary>
    public string[]? Include { get; set; }

    /// <summary>Additional path substrings to exclude from signing.</summary>
    public string[]? ExcludePaths { get; set; }

    /// <summary>
    /// When true, re-sign files with the current publisher signature.
    /// Default behavior signs only files that are <c>NotSigned</c>.
    /// </summary>
    public bool? OverwriteSigned { get; set; }

    /// <summary>Thumbprint of a code-signing certificate from the local cert store.</summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>
    /// Ordered approved code-signing thumbprints. When no explicit certificate is supplied,
    /// selects the first usable approved certificate from CurrentUser/My then LocalMachine/My.
    /// Explicit certificates and PFX inputs must also match this list. Empty preserves legacy selection.
    /// </summary>
    public string[]? AllowedCertificateThumbprints { get; set; }

    /// <summary>Path to a PFX containing a code-signing certificate.</summary>
    public string? CertificatePFXPath { get; set; }

    /// <summary>Base64 string of a PFX containing a code-signing certificate.</summary>
    public string? CertificatePFXBase64 { get; set; }

    /// <summary>Password for the PFX provided via CertificatePFXPath or CertificatePFXBase64.</summary>
    public string? CertificatePFXPassword { get; set; }

    /// <summary>Name of the environment variable read only when signing to obtain the PFX password.</summary>
    public string? CertificatePFXPasswordEnvironmentVariable { get; set; }

    /// <summary>Name of the environment variable read only when signing to obtain the PFX Base64 payload.</summary>
    public string? CertificatePFXBase64EnvironmentVariable { get; set; }
}
