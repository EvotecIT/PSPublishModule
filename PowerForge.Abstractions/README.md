# PowerForge.Abstractions

Small, dependency-free primitives shared by the PowerForge packages:

- `ILogger` and `NullLogger`.
- `PathComparison`: the platform path comparison and file-system-aware case probing.
- `PathNormalization`: separator trimming that keeps drive and volume roots intact, full directory prefixes and relative paths.
- `PathContainment`: lexical checks that a path stays inside a root, with the root's own inclusion stated explicitly.
- `PathLinks`: resolving symbolic links and junctions in existing path components. On `net472` it returns the full path without resolving links.

The package targets `net472`, `net8.0` and `net10.0` and is AOT-compatible.
