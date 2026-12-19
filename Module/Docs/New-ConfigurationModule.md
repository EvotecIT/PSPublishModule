---
external help file: PSPublishModule-help.xml
Module Name: PSPublishModule
online version: https://github.com/EvotecIT/PSPublishModule
schema: 2.0.0
---
# New-ConfigurationModule
## SYNOPSIS
Provides a way to configure required, external, embedded, or approved modules used in the project.

## SYNTAX
### __AllParameterSets
```powershell
New-ConfigurationModule -Name <string[]> [-Type <ModuleDependencyKind>] [-Version <string>] [-MinimumVersion <string>] [-RequiredVersion <string>] [-Guid <string>] [-VersionSource <ModuleDependencyVersionSource>] [-HelpersOnly] [<CommonParameters>]
```

## DESCRIPTION
Emits module dependency configuration segments. These are later used to patch the module manifest and (optionally)
install/package dependencies during a build.

Use RequiredModule for dependencies that should appear in the manifest and can also be bundled into build
artefacts when New-ConfigurationArtefact -AddRequiredModules is enabled. Use ExternalModule for
dependencies that must exist on the target system but should not be bundled into artefacts. Use
EmbeddedModule for dependencies that should be bundled under Internals\Modules and installed/imported
later by explicit path with Install-ModuleDependency / Import-ModuleDependency.

RequiredModule entries are written to the manifest RequiredModules. ExternalModule entries
are written to PrivateData.PSData.ExternalModuleDependencies. EmbeddedModule entries are copied
into the built module internals and are not emitted as manifest dependencies. ApprovedModule entries are
used by merge/missing-function workflows and are not emitted as manifest dependencies.
When the same module is both required and approved, the source retains its required declaration,
while finalized manifests and dependency artefacts omit the approved module.

Built-in Microsoft.PowerShell.* modules are ignored during manifest refresh because they are inbox runtime
modules, not gallery-resolvable dependencies.

Dependencies resolve from installed modules by default. Select -VersionSource PSGallery or
-VersionSource PublishRepository when repository state must be authoritative. Select
-VersionSource Auto explicitly when an installed-first, repository-fallback policy is desired.

Choose only one versioning style per dependency: a minimum version (-Version or
-MinimumVersion) or an exact version (-RequiredVersion). Mixing them for the same module is treated
as invalid input.

## EXAMPLES

### EXAMPLE 1
```powershell
PS> New-ConfigurationModule -Type RequiredModule -Name 'Pester' -Version '5.6.1'
```

Declares a required dependency that is written into the manifest.

### EXAMPLE 2
```powershell
PS> New-ConfigurationModule -Type ExternalModule -Name 'Az.Accounts' -Version 'Latest'
```

Declares a dependency that is expected to be installed separately (not bundled into artefacts).

### EXAMPLE 3
```powershell
PS> New-ConfigurationModule -Type RequiredModule -Name 'PSWriteColor' -RequiredVersion '1.0.0'
```

Uses RequiredVersion when an exact match is required.

### EXAMPLE 4
```powershell
PS> New-ConfigurationModule -Type EmbeddedModule -Name 'Microsoft.Graph.Authentication' -RequiredVersion '2.25.0'
```

Bundles the dependency under Internals\Modules without adding it to PSD1 RequiredModules.

### EXAMPLE 5
```powershell
PS> New-ConfigurationModule -Type ApprovedModule -Name 'PSSharedGoods','PSWriteColor'
```

Allows approved helper functions to be copied into the built module when they are actually used.

### EXAMPLE 6
```powershell
PS> New-ConfigurationModule -Type RequiredModule -Name 'Pester' -Version 'Latest' -Guid 'Auto' -VersionSource PSGallery
```

Resolves repository metadata explicitly instead of allowing an installed local build to win.

## PARAMETERS

### -Guid
GUID of the dependency module (or Auto). This is most useful when you want manifest validation to lock
onto a specific module identity across repositories.

```yaml
Type: String
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -HelpersOnly
For EmbeddedModule, merge only referenced script helpers and isolate their script variables. Requires a merged script build.

```yaml
Type: SwitchParameter
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -MinimumVersion
Minimum version of the dependency module (preferred over -Version). Use this when any newer compatible
version is acceptable.

```yaml
Type: String
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Name
Name of the PowerShell module(s) that your module depends on. Multiple names emit one configuration segment per
module using the same dependency settings.

```yaml
Type: String[]
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: True
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -RequiredVersion
Required version of the dependency module (exact match). Use this when consumers and packaging must resolve the
exact same version.

```yaml
Type: String
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Type
Choose between RequiredModule, ExternalModule, EmbeddedModule, and ApprovedModule.
RequiredModule is used for manifest and optional packaging, ExternalModule is install-only,
EmbeddedModule is bundled under Internals for explicit install/import by path, and ApprovedModule
is merge-only.

```yaml
Type: ModuleDependencyKind
Parameter Sets: __AllParameterSets
Aliases: None
Possible values: RequiredModule, ExternalModule, ApprovedModule, EmbeddedModule

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Version
Minimum version of the dependency module (or Auto/Latest). This is treated the same as
-MinimumVersion and cannot be combined with -RequiredVersion.

```yaml
Type: String
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -VersionSource
Source used when resolving dependency versions. Installed modules are used by default.

```yaml
Type: ModuleDependencyVersionSource
Parameter Sets: __AllParameterSets
Aliases: None
Possible values: Auto, Installed, PSGallery, PublishRepository

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

- `None`

## OUTPUTS

- `None`

## RELATED LINKS

- None
