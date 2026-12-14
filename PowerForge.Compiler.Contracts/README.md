# PowerForge.Compiler.Contracts

Compiler models and services from PowerForge that need no PowerShell host:

- Module compilation configuration and results, compilation plans, projects, diagnostics, coverage and explanations.
- ABI, target contract and target framework policy models, with ABI building and compatibility checks.
- Provider package contracts and readers, native executable and library inspection, and dependency lock hashing.
- The semantic oracle catalogs, with their embedded oracle cases and host artifact pins.

`PowerForge` and `PowerForge.Compiler` both reference this package, so the core engine can carry compilation settings and results without loading the compiler or `Microsoft.PowerShell.SDK`.

Provider inspection uses NuGet.Packaging. Artifact publication and signing live in the compiler and signing packages. Selecting a semantic profile leaves the qualification case index unloaded until a caller requests provenance.

The package targets `net472`, `net8.0` and `net10.0`.
