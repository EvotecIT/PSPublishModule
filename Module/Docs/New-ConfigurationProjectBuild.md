---
external help file: PSPublishModule-help.xml
Module Name: PSPublishModule
online version: https://github.com/EvotecIT/PSPublishModule
schema: 2.0.0
---
# New-ConfigurationProjectBuild
## SYNOPSIS
References an existing project.build.json package build from the module-build DSL.

## SYNTAX
### __AllParameterSets
```powershell
New-ConfigurationProjectBuild [-Name <string>] [-ConfigPath <string>] [-Enabled] [-BuildBeforeModule] [-UseAsReleaseVersionSource] [-ProvideLocalNuGetFeed] [-UpdateVersions] [-Build] [-IncludeSymbols] [-PublishNuget] [-PublishGitHub] [-CreateReleaseZip] [-SignAssemblies] [-TimestampFallbackUrl <string>] [-SigningCheckpointDirectory <string>] [-SignParallelism <Int32>] [-VersionLookupParallelism <Int32>] [-PackageValidationParallelism <Int32>] [-ToolPublishParallelism <Int32>] [-GraphRestore <Boolean>] [-PublishParallelism <Int32>] [-SignDependencyAssemblies] [-SignPackages] [-OverwriteSignedAssemblies] [-OverwriteSignedPackages] [-Options <IDictionary>] [<CommonParameters>]
```

## DESCRIPTION
Use this cmdlet inside Build-Module { } when package build details already live in a JSON file and the
module build should coordinate with that package lane.

## EXAMPLES

### EXAMPLE 1
```powershell
New-ConfigurationProjectBuild -ConfigPath 'C:\Path'
```


## PARAMETERS

### -Build
Whether package projects should be built/packed, overriding the referenced JSON when set.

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

### -BuildBeforeModule
Whether package outputs must be produced before the module lane runs.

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

### -ConfigPath
Path to an existing project.build.json file.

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

### -CreateReleaseZip
Whether release ZIPs should be created, overriding the referenced JSON when set.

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

### -Enabled
Whether this project build lane is enabled. Defaults to true.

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

### -GraphRestore
Restore selected SDK projects together. Requires MSBuild batch packing and an output or staging path. Leave disabled for custom restore targets.

```yaml
Type: Boolean
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -IncludeSymbols
Whether portable symbol packages should be created, overriding the referenced JSON when set.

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

### -Name
Optional friendly name for this package build lane.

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

### -Options
Additional project-build JSON overrides for less common fields.

```yaml
Type: IDictionary
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -OverwriteSignedAssemblies
Whether existing Authenticode assembly signatures may be replaced.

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

### -OverwriteSignedPackages
Whether existing NuGet package signatures may be replaced.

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

### -PackageValidationParallelism
Maximum concurrent project payload checks after MSBuild batch packing (1-32, default up to 8).

```yaml
Type: Int32
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -ProvideLocalNuGetFeed
Whether package outputs should be exposed as a temporary local NuGet feed for the module lane.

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

### -PublishGitHub
Whether package GitHub release publishing should be enabled, overriding the referenced JSON when set.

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

### -PublishNuget
Whether NuGet packages should be published, overriding the referenced JSON when set.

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

### -PublishParallelism
Maximum concurrent independent remote NuGet uploads (1-32, default 4). Set to 1 for sequential uploads.

```yaml
Type: Int32
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -SignAssemblies
Whether assemblies should be signed before packages are created, overriding the referenced JSON when set.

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

### -SignDependencyAssemblies
Whether copied dependency assemblies should also be signed, overriding the referenced JSON when set.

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

### -SigningCheckpointDirectory
Absolute private local Windows directory for reusing verified assembly signatures across retries.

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

### -SignPackages
Whether generated NuGet packages should be signed, overriding the referenced JSON when set.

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

### -SignParallelism
Maximum simultaneous assembly signing operations (1 to 32). Use 1 for hardware keys.

```yaml
Type: Int32
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -TimestampFallbackUrl
Optional HTTPS fallback for Windows Authenticode timestamp recovery.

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

### -ToolPublishParallelism
Maximum concurrent publishes for isolated tool runtimes (1-8, default 2 with at least four logical processors, otherwise 1).

```yaml
Type: Int32
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -UpdateVersions
Whether project/package versions should be updated, overriding the referenced JSON when set.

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

### -UseAsReleaseVersionSource
Whether the resolved package version should be used as the unified release version source.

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

### -VersionLookupParallelism
Maximum concurrent aligned NuGet version lookups (1-32, default 4).

```yaml
Type: Int32
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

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

- `PowerForge.ConfigurationProjectBuildSegment`

## RELATED LINKS

- None
