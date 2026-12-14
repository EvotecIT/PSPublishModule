# PowerForge.Abstractions

Small, dependency-free primitives shared by the PowerForge packages:

- `CertificateStoreLocation` for selecting the certificate store in build settings.
- `ILogger`, `NullLogger` and `BufferedLogger`.
- `ProcessRunner`, `IProcessRunner`, `ProcessRunRequest` and `ProcessRunResult`: running external tools with timeouts, bounded output capture and process-tree ownership on Windows and on 64-bit Linux and macOS. On other platforms a run with `ownProcessTree: true` throws `PlatformNotSupportedException`. On Linux and macOS the `net472` build can't start an owned process, and on Linux a `RequireDirectStart` request needs libc's `posix_spawn_file_actions_addchdir_np`; both cases return a result with `StartFailed` set and exit code 127.
- `PathComparison`: the platform path comparison and file-system-aware case probing.
- `PathNormalization`: separator trimming that keeps drive and volume roots intact, full directory prefixes and relative paths.
- `PathContainment`: lexical checks that a path stays inside a root, with the root's own inclusion stated explicitly.
- `PowerForgeJson`: shared read-only `JsonSerializerOptions` presets for reports, configuration files and web APIs.
- `PowerShellRunner`, `IPowerShellRunner` and `PowerShellRunRequest`: running `pwsh` or Windows PowerShell as an external process, with host selection and output capture.
- `PathLinks`: resolving symbolic links and junctions in existing path components. On `net472` it returns the full path without resolving links.

The package targets `net472`, `net8.0` and `net10.0` and is AOT-compatible.
