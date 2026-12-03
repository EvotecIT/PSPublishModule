# PowerForge.ModuleLoader

PowerForge generates a PowerShell module bootstrapper (`.psm1`) that loads the module's binaries through a small precompiled loader: an isolated `AssemblyLoadContext` on PowerShell 7 and a scoped `AssemblyResolve` handler on Windows PowerShell 5.1. The module build ships that loader inside every packaged module.

A repository usually also keeps a source bootstrapper next to the module manifest, so the module can be imported straight from the checkout and run against the project's own Debug or Release build. That bootstrapper looks for the loader under the project's `bin` folder. This package puts it there on every build, so a fresh clone or a CI job only needs `dotnet build` before `Import-Module`.

## Usage

Add a development-only reference to the module's binary project:

```xml
<PackageReference Include="PowerForge.ModuleLoader" Version="3.0.198" PrivateAssets="all" />
```

After `dotnet build`, the loader is in `bin/PowerForge.ModuleLoader/Core` (PowerShell 7) and `bin/PowerForge.ModuleLoader/Desktop` (Windows PowerShell 5.1). Use the same version as the PSPublishModule release that generated the bootstrapper.

The package adds no assembly to the project's references or to its own package. It only copies the loader at build time.

## Settings

| Property | Default | Purpose |
| --- | --- | --- |
| `PowerForgeModuleLoaderDirectory` | `$(BaseOutputPath)PowerForge.ModuleLoader` under the project folder | Where the loader is copied. Match the development binary root configured for the module build. |
| `PowerForgeCopyModuleLoader` | `true` | Set to `false` to skip the copy. |
