# Module signing configuration

Use an approved list when build machines have different signing certificates or when certificates overlap during renewal. Configure the policy in the shared build configuration; individual build scripts do not need certificate-store enumeration or interactive selection.

## Repeated Windows binaries

A .NET release can copy the same assembly into many project outputs. A single
release signing callback indexes DLLs and executables by the SHA-256 of their
complete input bytes, extension, certificate, digest, chain, timestamp servers
and overwrite policy. The Windows module signer also reuses
identical unsigned binaries within its own selection. Each invocation applies
its existing dependency and signature checks before considering reuse.

The index holds file paths and digests. A copy must match the verified bytes
and pass a fresh Authenticode check before replacement. Reuse never unlocks a
hardware key. Look for the signed and reused counts in the build output.
Signing time includes the provider's timestamp request. The additional
timestamp recovery and verification timings report cumulative worker time.

### Configure a release

Set these properties in `project.build.json` or in the `Packages` object of
`release.json`. Use a private directory outside the repository and all package
inputs. Replace the example timestamp service with one you trust.

```json
{
  "SignParallelism": 1,
  "SigningCheckpointDirectory": "D:\\SigningRetry\\MyLibrary-1.2.3",
  "TimestampFallbackUrl": "https://timestamp.example.org"
}
```

`New-ConfigurationProjectBuild` can override the JSON values. The inline
`New-ConfigurationPackageBuild` command accepts the same three parameters.
For example, keep machine-specific paths in the build script.

```powershell
$signing = @{
    SignParallelism = 1
    SigningCheckpointDirectory = Join-Path $env:LOCALAPPDATA 'PowerForge\Retry\MyLibrary-1.2.3'
    TimestampFallbackUrl = 'https://timestamp.example.org'
}
New-ConfigurationProjectBuild -ConfigPath './Build/project.build.json' @signing
New-ConfigurationBuild -SignParallelism 1 -SignTimestampFallbackUrl $signing.TimestampFallbackUrl
```

For module JSON use `Options.Signing.TimestampFallbackUrl` and
`Options.Signing.Parallelism`. The checkpoint directory applies only to
Windows .NET assembly signing. Project parallelism controls assembly and NuGet
signing. The fallback URL applies to Windows Authenticode timestamp recovery.
Explicit settings override environment defaults. These options leave signing
and publication enablement unchanged.

### Continue after an interruption

As an alternative to configuring the checkpoint directory, set
`POWERFORGE_SIGNING_CHECKPOINT` to an absolute, private local directory on
Windows outside the repository and all package inputs. Use a separate directory
for each release. Without a directory the index lasts for the callback only.

```powershell
$env:POWERFORGE_SIGNING_CHECKPOINT = Join-Path $env:LOCALAPPDATA 'PowerForge\Retry\MyLibrary-1.2.3'
```

Retry the same build as the same Windows user on the same machine. The directory
contains signed binaries and Windows user-protected receipts binding their
hashes to signing inputs. A corrupt receipt or payload stops recovery. Set
a new directory for a fresh attempt. Clear the setting and remove the
dedicated retry directory after verifying the release.

This cache covers individual Windows assembly signatures. Existing package
checkpoints and registry readback still control release recovery. Each NuGet
package keeps its own signature. Scripts, OpenAuthenticode, and separately
hosted module builds do not share the assembly cache.

### Reuse module signatures during packaging

PowerForge checks files loaded by the manifest in each output layout. On
Windows, an unchanged root module with a valid timestamped signature from
the selected certificate keeps that signature across unpacked, ZIP and
Gallery outputs. Explicit overwrite still requests a new signature. Invalid
signatures fail verification. Dependency trust rules continue to apply.

### Recover a missing timestamp

When Windows returns a valid signature from the selected certificate without a
requested timestamp, PowerForge can run the Windows SDK x64 SignTool timestamp
command once against the original server. Set `TimestampFallbackUrl` or `POWERFORGE_TIMESTAMP_FALLBACK`
to an approved HTTPS timestamp URL for one additional attempt. The signer
validates the resulting signature and timestamp. Install the SDK on signing
hosts that require this recovery. A denied or failed private-key operation
stops signing.

With overwrite disabled, a later Windows build can repair a missing timestamp
on a valid signature from the selected certificate without using the private key.
With overwrite enabled, a cache miss can require a fresh key operation even if
only the timestamp is missing. Assembly overwrite permits replacing
an existing signature. Identical assembly inputs can still reuse a verified result
under the same overwrite policy. Key proof requests always sign anew. A release can still request the key during preflight.
Only verified results enter the persistent signing checkpoint.

## Signing concurrency

Module, Authenticode and NuGet batches sign one item at a time by default.
This keeps a smart card or redirected key on a single signing worker. Independent
build processes still need exclusive access to a provider that cannot share a key.

For Windows batches with at least 32 pending DLLs or executables and no explicit
parallelism setting, the default overlaps preparation and verification of two files.
The first key operation runs alone. All subsequent key calls stay on the original
thread. If worker runspaces cannot load the provider, the batch stays serial.
Set project `SignParallelism` to 1 to keep the signing loop entirely on that thread.
Signature checks before and after replacement still apply to every cached copy.

Use `New-ConfigurationBuild -SignParallelism 1` or `Options.Signing.Parallelism`
to pin a module build to serial signing, even when the process has set
`POWERFORGE_SIGNING_PARALLELISM`. Only choose a higher limit (up to 32) for
a provider that supports concurrent signing. Explicit request settings take
precedence over the environment. The first signature runs alone. OpenAuthenticode
module signing remains serial.

Upgrade all runners before adding the parallelism option to a shared spec.
If you roll back, restore the previous spec too. Older runners may reject the
setting or treat a standalone parallelism segment as empty signing options.
Use the environment variable during a mixed-version rollout.

If Windows reports "The handle is invalid", check the key connection and RDP
smart card redirection. If parallel signing was enabled, set the limit to 1.
A failed private-key operation stops scheduling new work. Outstanding calls finish
and the module summary reports the remaining files as unattempted. The signer
does not retry private-key operations automatically.

## Select an approved certificate

```powershell
Import-Module PSPublishModule

Build-Module -ModuleName 'MyModule' {
    New-ConfigurationBuild -Enable -SignModule -AllowedCertificateThumbprints @(
        '1111111111111111111111111111111111111111'
        '2222222222222222222222222222222222222222'
    )
}
```

Replace the example thumbprints with your code-signing certificate thumbprints. The list is also the priority order. For each identity, the signing host checks `CurrentUser\My`, then `LocalMachine\My`, before trying the next identity. It skips missing certificates, certificates without private keys, expired/not-yet-valid certificates and certificates whose enhanced key usages exclude code signing. A certificate without an EKU restriction retains the existing signing behaviour.

Selection reads certificate metadata; it does not test-sign with every candidate or open unrelated private keys. Hardware PIN/touch/consent may still be required when the selected certificate actually signs files. Selection cannot establish that a hardware provider is available or that the user will approve its prompt.

`CertificateThumbprint` remains an explicit choice. With a nonempty approved list, that choice must be listed and must be usable; it does not fall back to another identity. PFX certificates must match the same list. When no approved signer is available, signing fails with candidate diagnostics. It never picks another certificate from the store or silently produces an unsigned release.

Omitting the list, setting it to null or supplying an empty array preserves explicit single-thumbprint/PFX configuration. Keep an approved list in the authoritative configuration when enforcing a signing policy. It is a build rule, not protection from someone who can edit that configuration or execute arbitrary signing code.

The module profile command accepts the same `AllowedCertificateThumbprints` option. Delivery and final artefact signing preserve the module policy. Existing valid third-party signatures retain their normal handling; this list selects the publisher's signing identity and does not declare every vendor certificate untrusted.

## Bundled dependencies and existing signatures

Set `-SignDependencyPolicy` on `New-ConfigurationBuild` or `DependencyPolicy` in the signing options.
The signer recognizes a versioned dependency by a package-relative path containing
`Modules/<name>/<version>/`. This includes nested copies such as
`Files/Modules/MicrosoftTeams/7.8.0/`. The builder also identifies declared dependency
roots such as `ThirdParty/Vendor` even without a version directory. Other custom
folders follow the normal project signing rules. Supplemental destinations also check the full destination path for that versioned layout. Use `-SignExcludePaths` for explicit directory
or file exclusions. A manifest-loaded file has its own mandatory signing pass. This signs unsigned loaded content by default. RequireSigned still rejects unsigned versioned dependencies.

| Policy | Behavior |
| --- | --- |
| `Preserve` (default) | Keep unsigned versioned dependencies unchanged and report them separately. Keep valid third-party signatures even when `-SignOverwriteSigned` is set. |
| `RequireSigned` | Fail on an unsigned versioned dependency or an untrusted catalog. |
| `SignUnsigned` | Sign unsigned versioned dependencies with the publisher certificate. Use only for content the publisher takes responsibility for. |
| `ReplaceVendor` | Together with `-SignOverwriteSigned`, allow replacing valid third-party signatures across the signing batch. This can affect files outside the dependency directory. |

A precheck failure stops the entire signing batch before the first write. This includes
hash mismatches and indeterminate executable signatures even with overwrite enabled.
For a versioned dependency's `_manifest/spdx_<version>/manifest.cat`, Windows can
report an untrusted root. Unless `RequireSigned` is set, the Windows worker can keep
that metadata unchanged after checking the catalog type, signer identity and CMS
signature integrity. The worker reports the trust warning and records the path in
`PreservedDependencyPaths`. The catalog does not count as a trusted signature.
Check the dependency source independently. An intact signature alone cannot establish
publisher trust.

## Replacing build output

For a fresh, self-contained script or unpacked layout, the builder signs in a sibling
workspace and promotes the completed directory. Signing paths in progress output can
therefore differ from the final output path. A failed promotion restores the previous
directory where possible. If rollback fails, the error identifies the recovery workspace.
Archive builds also prepare the ZIP and its signing evidence before replacement.
Finalizers receive the stable destination in OutputPath. Write sidecars beside
PendingOutputPath and return those pending paths so they can be promoted together.

`DoNotClear` layouts and explicit external destinations can share directories with
caller-owned files. The builder keeps their existing in-place layout semantics. Separate
destinations are not committed as one unit. Use separate output paths for concurrent builds.
Cleanup failures identify the retained workspace. Check the reported path and any
recovery files before removing a leftover directory.

## Build JSON

The equivalent options segment is:

```json
{
  "Type": "Options",
  "Options": {
    "Signing": {
      "AllowedCertificateThumbprints": [
        "1111111111111111111111111111111111111111",
        "2222222222222222222222222222222222222222"
      ]
    }
  }
}
```

Include it in the build specification's `Segments` array and enable signing in its Build segment. Execute the specification with `Invoke-ModuleBuild -ConfigPath Build/powerforge.json -RunMode Build`.

To export the PowerShell configuration without executing signing, supply the module and settings:

```powershell
Invoke-ModuleBuild -ModuleName 'MyModule' -JsonOnly -JsonPath Build/powerforge.json -Settings {
    New-ConfigurationBuild -Enable -SignModule -AllowedCertificateThumbprints @(
        '1111111111111111111111111111111111111111'
        '2222222222222222222222222222222222222222'
    )
}
```

## PFX inputs and secret references

Use environment references for JSON kept in source control:

```powershell
New-ConfigurationBuild -Enable -SignModule `
    -CertificatePFXBase64EnvironmentVariable 'BUILD_SIGNING_PFX' `
    -CertificatePFXPasswordEnvironmentVariable 'BUILD_SIGNING_PASSWORD' `
    -AllowedCertificateThumbprints @('1111111111111111111111111111111111111111')
```

```json
{
  "Type": "Options",
  "Options": {
    "Signing": {
      "CertificatePFXBase64EnvironmentVariable": "BUILD_SIGNING_PFX",
      "CertificatePFXPasswordEnvironmentVariable": "BUILD_SIGNING_PASSWORD",
      "AllowedCertificateThumbprints": ["1111111111111111111111111111111111111111"]
    }
  }
}
```

Signed module builds resolve the environment references and check the certificate before staging files. Unsigned builds, planning and configuration export keep the variable names without resolving the secrets. Missing or empty variables fail with the variable name, without its value. For a PFX file, use `CertificatePFXPath` with `CertificatePFXPasswordEnvironmentVariable`. Configure a single certificate source from an explicit thumbprint, PFX path or PFX Base64. If you use an environment reference, leave the corresponding literal value unset.

Existing `CertificatePFXBase64` and `CertificatePFXPassword` inputs remain supported, including an explicit empty password for an unprotected fixture or PFX. Those literal values remain part of the configuration supplied by the caller; do not put private key material or passwords in checked-in build JSON or exported files.

The signing host receives PFX data through child-scoped environment overrides, never command-line arguments or temporary secret files. It removes both the source-variable names and transport variables from its environment before provider operations, and imports PFX keys with `EphemeralKeySet` on Windows and Linux. macOS cannot import a PFX private key without writing to a keychain, so PFX signing fails explicitly on macOS. It does not fall back to keychain-backed loading. Use an approved certificate already installed in a certificate store, or perform PFX signing on Windows or Linux. This applies to compilation-evidence signing as well as module files. See [.NET cross-platform cryptography](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography#read-a-pkcs12pfx).

The parent process environment is unchanged. This reduces command-line and descendant-process exposure; it does not isolate secrets from a debugger, process dump, privileged administrator or other code running in the caller's process.

## Related configuration

- [Delivery layouts and mappings](PSPublishModule.ModuleDelivery.md) describe which files are packaged and signed.
- Release payload signature validation has a separate thumbprint list for validating completed artifacts. It does not select the signing certificate.
- This policy applies to module and delivery Authenticode signing. Project/NuGet release signing has its own configuration. Graph and other runtime authentication certificates are separate from build code signing.
