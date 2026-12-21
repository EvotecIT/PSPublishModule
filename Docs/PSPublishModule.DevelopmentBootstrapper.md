# PowerShell module development bootstrappers

PSPublishModule already generates production module bootstrappers during staging and packaging. Development bootstrappers are different: they live in the source checkout and make local F5/import workflows easier while the final packaged module remains production-shaped.

Use this feature when a source checkout needs to import a freshly built local .NET binary before the module is packaged. It is intentionally a development-time convenience, not a replacement for the packaged bootstrapper.

## Inventory summary

A scan across the Evotec repository root found three useful families:

- Script-only modules that do not need binary development loading.
- Simple binary modules with older always-on development `.psm1` loaders.
- A small set of newer or conflict-prone binary modules, such as PSWriteOffice, that need environment-gated local binary loading and sometimes AssemblyLoadContext support on PowerShell Core.

That does not justify many per-module templates. The shared scope is intentionally small:

- `Off`: do not generate development binary loading logic.
- `Environment`: generate development binary loading logic, but only activate it when the module-specific environment variable is `true`.
- `Auto`: generate development binary loading logic and use it automatically when a matching local build output exists.

`Environment` is the default when `New-ConfigurationBuild -NETDevelopmentBinaries` is used. This keeps local source `bin` outputs from taking over a module import unless the maintainer opts in for that shell.

## Use cases

Use development bootstrappers for:

- A binary-backed module where maintainers run `dotnet build` or F5 from an IDE and then import the source module without packaging it first.
- A module with dependency conflicts that should use `NETAssemblyLoadContext` on PowerShell Core during local development, matching the packaged module behavior more closely.
- A source tree with checked-in `Public`, `Private`, `Classes`, `Enums`, or `Lib` layout where PowerForge can regenerate the source `.psm1` safely.
- A team repository where the source `.psm1` should include the loader, but local binaries should only win when a maintainer explicitly sets an environment variable.

Avoid development bootstrappers for:

- Pure script modules with no local binary output.
- Hand-authored single-file `.psm1` modules unless you explicitly choose `ReplaceSingleFile`.
- Source layouts that depend on custom `Information.IncludePS1` folders not represented by the standard source loader. PowerForge preserves those files by default so custom dot-sourcing is not lost.
- CI/package validation. The packaged/staged bootstrapper remains the proof for release behavior.

## Build configuration

The main entrypoint is still `New-ConfigurationBuild` / `Invoke-ModuleBuild`.

```powershell
New-ConfigurationBuild `
    -NETProjectPath "$PSScriptRoot\..\Sources\Example\Example.csproj" `
    -NETProjectName 'Example' `
    -NETFramework 'net8.0', 'net472' `
    -NETAssemblyLoadContext `
    -NETDevelopmentBinaries
```

Optional overrides exist for unusual layouts:

- `-NETDevelopmentBinariesMode Environment|Auto|Off`
- `-NETDevelopmentBinariesPath <path-to-bin-root>`
- `-NETDevelopmentBinariesEnvironmentVariable <name>`
- `-NETDevelopmentConfigurationEnvironmentVariable <name>`
- `-NETDevelopmentSourceBootstrapperMode PreserveSingleFile|ReplaceSingleFile`

When no environment names are supplied, PowerForge derives:

- `<MODULE>_USE_DEVELOPMENT_BINARIES`
- `<MODULE>_DEVELOPMENT_CONFIGURATION`

The generated source `.psm1` probes `bin\<Configuration>\<TFM>\<Module>.dll`, preferring Core-compatible TFMs in PowerShell Core and desktop-compatible TFMs in Windows PowerShell. PowerShell Core loads the development binary through the [precompiled module loader](PowerForge.ModuleLoader.md) when `NETAssemblyLoadContext` is enabled; Windows PowerShell keeps the direct-import compatibility path. The module build writes that loader to `<DevelopmentBinariesPath>\PowerForge.ModuleLoader\`, beside the build outputs, so the source tree only receives the `.psm1`. After deleting `bin`, run the module build once to restore it.

### Process-shared dependencies

Modules that intentionally exchange types from a common dependency can declare exact assembly simple names with `New-ConfigurationBuild -NETSharedAssemblies 'Common.Runtime', 'Common.Display'`. `SharedAssemblies` is an alias. The corresponding build-spec and `BuildLibraries` JSON property is `SharedAssemblies`.

Use `-NETPreloadSharedAssemblies 'Common.Runtime'` (alias `PreloadSharedAssemblies`, with the same JSON property name) for the subset that must load before the binary data host initializes. Declaration alone does not preload a dependency, export its commands, or scan its types. Shared dependencies are excluded from the generated blanket library preload. Empty lists preserve the existing loading policy.

On PowerShell Core, the module's private ALC checks declared shared names before its dependency resolvers and adjacent files. A single process policy reuses an already loaded copy before looking in the selected module payload. The first loaded shared dependency establishes the non-collectible shared context; a fresh process uses Default. This also allows an older dependency loaded by an earlier private loader to remain the shared runtime. Other dependencies stay private. Already duplicated shared names, collectible contexts, or shared dependencies spread across different contexts are rejected rather than creating another runtime. Windows PowerShell reuses the first loaded AppDomain copy. Removing a module does not unload or replace shared assemblies; start a new process to change versions.

Sharing requires a compatible assembly identity and ABI for the process lifetime. Keep shared dependencies out of `NETBinaryModule`; binary exports must remain product data hosts. Names cannot contain paths, filename extensions, wildcards or display-name qualifiers, and system/PowerShell host assemblies cannot be opted in. `PreloadSharedAssemblies` must be a subset of `SharedAssemblies`.

The process policy registers exact shared names and their selected payload paths without loading them. When a module first requests a lazy shared dependency, its own registered payload supplies that dependency; an earlier declaration alone cannot select another module's unloaded copy. Once loaded, the process reuses that instance. The policy checks the requested name, culture and public key token before loading a file or returning an existing instance; a different version with the same identity can still satisfy the request. A CLR resolver attached to the chosen shared context resolves lazy shared-to-shared references from the registered map; Desktop also checks the requesting shared assembly's provenance. These callbacks last for the process lifetime, so removing the product module does not break later use of a loaded shared adapter. Empty and partial preload lists remain lazy; registration does not preload all declared dependencies.

For optional presentation, preload only the runtime needed before data-host import. Keep the optional adapter in `SharedAssemblies` and any private presentation assembly in `NETIgnoreLibraryOnLoad`. Product code reads the loaded runtime's metadata before loading those optional assemblies or calling new members. If the loaded feature level is insufficient, the product keeps native formatting and its data cmdlets available. PowerForge does not select product feature levels or load optional presentation on a product's behalf.

Both development and packaged ALC loaders identify module DLLs by their physical
paths, resolving symbolic links and Windows directory junctions. Importing the
same module through a physical directory and an alias reuses its assembly and
cmdlet types; aliases in an export group also identify one member. Separate
physical module copies keep separate contexts. Contexts remain non-collectible:
restart the process to use a replaced DLL at the same physical path.

### Minimum PowerShell 7 version

A generated bootstrapper for a binary module checks the PowerShell 7 version before it loads any assembly. The minimum follows the lowest .NET Core target framework the module ships: net6.0 needs 7.2, net8.0 needs 7.4 and net10.0 needs 7.6. A module built for net8.0 and net10.0 therefore still loads on 7.4, because the bootstrapper picks the newest payload the running .NET supports. On an older release, import stops with a message such as:

```text
MyModule needs PowerShell 7.6 or later on PowerShell 7; this is 7.4.6. Windows PowerShell 5.1 is also supported.
```

The last sentence appears only when the module also targets .NET Framework. A netstandard payload runs on every PowerShell 7 release, so it gets no check, and Windows PowerShell 5.1 imports exactly as before.

Use `New-ConfigurationBuild -NETMinimumCorePowerShellVersion 7.4` (alias `MinimumCorePowerShellVersion`, with the same build-spec and `BuildLibraries` JSON property) to choose a different minimum, for example when a module guards newer APIs itself. A configured value also applies to a script-only bootstrapper.

## Opt-in import flow

With the default `Environment` mode, a maintainer opts into local binaries per shell:

```powershell
$env:EXAMPLE_USE_DEVELOPMENT_BINARIES = 'true'
$env:EXAMPLE_DEVELOPMENT_CONFIGURATION = 'Debug'
Import-Module .\Example.psd1 -Force
```

Unset the variable, or set it to anything other than `true`, to go back to the packaged/source fallback:

```powershell
Remove-Item Env:\EXAMPLE_USE_DEVELOPMENT_BINARIES -ErrorAction SilentlyContinue
Import-Module .\Example.psd1 -Force
```

Use `Auto` only when a repository's normal source import should always prefer a matching local build output when one exists:

```powershell
New-ConfigurationBuild `
    -NETProjectPath "$PSScriptRoot\..\Sources\Example\Example.csproj" `
    -NETProjectName 'Example' `
    -NETDevelopmentBinaries `
    -NETDevelopmentBinariesMode Auto
```

## Source PSM1 maintenance

Documentation mode leaves the source `.psm1` unchanged, even when development binaries are disabled for that run. Use build mode to regenerate the source loader or clear development loading logic.

PowerForge only overwrites source `.psm1` files when the layout is generated-safe:

- Standard script folders: `Classes`, `Enums`, `Private`, `Public`.
- Binary source layout: checked-in `Lib\<layout>` folders.
- Existing PowerForge-generated development bootstrapper files.

Hand-authored single-file source modules are preserved by default. To replace one intentionally:

```powershell
New-ConfigurationBuild `
    -NETProjectPath "$PSScriptRoot\..\Sources\Example\Example.csproj" `
    -NETDevelopmentBinaries `
    -NETDevelopmentSourceBootstrapperMode ReplaceSingleFile
```

When `DevelopmentBinariesMode` is `Off`, PowerForge removes development loading logic from known generated source bootstrappers. For `Lib`-based source layouts it regenerates the normal source binary loader instead of deleting the module entrypoint.

## JSON configuration

Build-level JSON uses unprefixed `Build` properties:

```json
{
  "Build": {
    "Name": "Example",
    "SourcePath": "Module",
    "CsprojPath": "Sources/Example/Example.csproj",
    "DevelopmentBinariesMode": "Environment",
    "DevelopmentBinariesPath": "Sources/Example/bin",
    "DevelopmentBinariesEnvironmentVariable": "EXAMPLE_USE_DEVELOPMENT_BINARIES",
    "DevelopmentConfigurationEnvironmentVariable": "EXAMPLE_DEVELOPMENT_CONFIGURATION",
    "DevelopmentSourceBootstrapperMode": "PreserveSingleFile"
  }
}
```

BuildLibraries segments may use either the unprefixed names or the cmdlet-style `NET*` aliases:

```json
{
  "Type": "BuildLibraries",
  "BuildLibraries": {
    "NETProjectPath": "Sources/Example/Example.csproj",
    "NETAssemblyLoadContext": true,
    "NETDevelopmentBinaries": true,
    "NETDevelopmentBinariesMode": "Environment",
    "NETDevelopmentBinariesPath": "Sources/Example/bin"
  }
}
```

For build-level `DevelopmentBinariesPath`, relative paths are resolved from the config file directory, like `CsprojPath`. For segment-level `DevelopmentBinariesPath`, relative paths stay source-root relative, matching the rest of the BuildLibraries segment behavior.

## Repository guidance

Prefer fixing PowerForge/PSPublishModule when several repositories need the same development import behavior. Repository-local `.psm1` loaders should be kept for truly unusual source layouts only. Common patterns that belong in PowerForge include:

- Environment-gated local binary loading.
- AssemblyLoadContext source imports on PowerShell Core.
- Direct-import reuse when a development assembly is already loaded.
- Runtime/native probing for development outputs.
- Safe source `.psm1` regeneration rules for standard script folders and `Lib` layouts.
