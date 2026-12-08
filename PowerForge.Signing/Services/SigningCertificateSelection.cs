namespace PowerForge;

/// <summary>
/// Identifies a signing certificate in the current-user or local-machine store by thumbprint or subject.
/// A thumbprint, when present, takes precedence over the subject.
/// </summary>
internal sealed class SigningCertificateSelection
{
    internal SigningCertificateSelection(string? thumbprint, string? subjectName)
    {
        Thumbprint = thumbprint;
        SubjectName = subjectName;
    }

    internal string? Thumbprint { get; }

    internal string? SubjectName { get; }
}
