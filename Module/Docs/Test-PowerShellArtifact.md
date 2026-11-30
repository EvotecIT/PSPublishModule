---
external help file: PSPublishModule-help.xml
Module Name: PSPublishModule
online version: https://github.com/EvotecIT/PSPublishModule
schema: 2.0.0
---
# Test-PowerShellArtifact
## SYNOPSIS
Checks a PowerShell artifact selection or reports compiler prerequisites.

## SYNTAX
### Source (Default)
```powershell
Test-PowerShellArtifact [-Path] <string[]> [-EntryPoint <string>] [-Kind <PowerShellCompilationArtifactKind>] [-Mode <PowerShellCompilationMode>] [-TargetContract <PowerShellCompilationTargetContract>] [-TargetFramework <string>] [-RuntimeIdentifier <string>] [-SelfContained] [-SingleFile <bool>] [-Optimization <PowerShellCompilationExecutableOptimization>] [-ResourceMode <PowerShellCompilationResourceMode>] [-IncludeResource <string[]>] [-ExcludeResource <string[]>] [-OutputDirectory <string>] [-Name <string>] [-WriteReview <string>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

### Environment
```powershell
Test-PowerShellArtifact -Environment [-TargetContract <PowerShellCompilationTargetContract>] [-WhatIf] [-Confirm] [<CommonParameters>]
```

## DESCRIPTION
Checks a PowerShell artifact selection or reports compiler prerequisites.

## EXAMPLES

### EXAMPLE 1
```powershell
Test-PowerShellArtifact -Path .\tool.ps1 -WriteReview .\tool.review.json
```


### EXAMPLE 2
```powershell
Test-PowerShellArtifact -Environment
```


## PARAMETERS

### -EntryPoint
Entrypoint for multiple scripts that form an executable.

```yaml
Type: String
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Environment
Check the installed build prerequisites without analyzing source.

```yaml
Type: SwitchParameter
Parameter Sets: Environment
Aliases: None
Possible values:

Required: True
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -ExcludeResource
Resource paths or glob patterns excluded from the review.

```yaml
Type: String[]
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -IncludeResource
Resource paths or glob patterns explicitly included in the review.

```yaml
Type: String[]
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Kind
Artifact kind when the inferred kind is unsuitable.

```yaml
Type: PowerShellCompilationArtifactKind
Parameter Sets: Source
Aliases: None
Possible values: Executable, Library, BinaryModule

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Mode
Compilation mode when the inferred mode is unsuitable.

```yaml
Type: PowerShellCompilationMode
Parameter Sets: Source
Aliases: None
Possible values: Analyze, Package, Hybrid, Strict

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Name
Artifact name when overriding the inferred name.

```yaml
Type: String
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Optimization
Optional trimming or NativeAOT deployment.

```yaml
Type: PowerShellCompilationExecutableOptimization
Parameter Sets: Source
Aliases: None
Possible values: None, Trimmed, NativeAot

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -OutputDirectory
Output directory considered when resolving the resource inventory.

```yaml
Type: String
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Path
Script, module, or ordered set of loose script paths to check.

```yaml
Type: String[]
Parameter Sets: Source
Aliases: None
Possible values:

Required: True
Position: 0
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -ResourceMode
Resource inclusion policy for dependency analysis.

```yaml
Type: PowerShellCompilationResourceMode
Parameter Sets: Source
Aliases: None
Possible values: Declared, CompleteModule, None

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -RuntimeIdentifier
Runtime identifier for an executable target.

```yaml
Type: String
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -SelfContained
Include the .NET runtime in the executable.

```yaml
Type: SwitchParameter
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -SingleFile
Publish an executable as one file.

```yaml
Type: Boolean
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -TargetContract
Exact target to check, including runtime and deployment settings.

```yaml
Type: PowerShellCompilationTargetContract
Parameter Sets: Source, Environment
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -TargetFramework
Framework used when constructing the default artifact target.

```yaml
Type: String
Parameter Sets: Source
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -WriteReview
New file in which to save the proposed review.

```yaml
Type: String
Parameter Sets: Source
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

- `PowerForge.PowerShellCompilationCheckResult`
- `PowerForge.PowerShellCompilationEnvironmentResult`

## RELATED LINKS

- None
