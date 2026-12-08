# PowerForge.Signing

Code-signing primitives shared by the PowerForge packages:

- `SigningOptionsConfiguration`, `CertificateStoreLocation`, `AuthenticodeSignRequest` and `CodeSigningCertificateLookupResult`: the signing settings and request types used by module, compiler and release signing.
- Certificate selection and validation for Authenticode, NuGet and evidence signing, including approved-thumbprint lists and PFX inputs.
- A signing scheduler that signs the first file serially, so a hardware token is unlocked once, then signs the rest in parallel.
- The portable payload inventory: a canonical file list with hashes, signed as detached CMS evidence. Verification checks an RFC 3161 timestamp when the signature carries one.

The package targets `net472`, `net8.0` and `net10.0`. Its payload inventory JSON uses reflection-based serialization, so it is not marked AOT-compatible.
