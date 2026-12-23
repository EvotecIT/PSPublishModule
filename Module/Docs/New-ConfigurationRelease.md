---
external help file: PSPublishModule-help.xml
Module Name: PSPublishModule
online version: https://github.com/EvotecIT/PSPublishModule
schema: 2.0.0
---
# New-ConfigurationRelease
## SYNOPSIS
Creates repo-level release coordination settings for a module and package build.

## SYNTAX
### __AllParameterSets
```powershell
New-ConfigurationRelease [-StageRoot <string>] [-VersionSource <ReleaseVersionSource>] [-Version <string>] [-PrimaryProject <string>] [-SynchronizeModuleVersion] [-ResumeIncompleteRelease] [-RestartRelease] [-Changelog <ReleaseChangelogConfiguration>] [-ReusePreparedPackages] [-PrepareOnly] [-CommitVersionChanges <ReleaseVersionCommitMode>] [-VerifyPublished] [-VerificationTimeoutSeconds <Int32>] [-BuildOrder <string[]>] [-PublishOrder <string[]>] [<CommonParameters>]
```

## DESCRIPTION
Creates repo-level release coordination settings for a module and package build.

## EXAMPLES

### EXAMPLE 1
```powershell
New-ConfigurationRelease -BuildOrder @('Value')
```


## PARAMETERS

### -BuildOrder
Preferred build order for high-level release lanes.

```yaml
Type: String[]
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -Changelog
Changelog configuration from New-ConfigurationChangelog.

```yaml
Type: ReleaseChangelogConfiguration
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -CommitVersionChanges
Saves the version numbers a publish run wrote into tracked files (module manifest, project files and other
version metadata) to Git once every publish step succeeds. Off (default) leaves them uncommitted,
Commit commits them locally and Push also pushes the commit to the branch's configured upstream.
Only files whose changes are limited to version numbers are committed; other uncommitted work is left alone.
Anything that goes wrong becomes a warning with the command to finish by hand, and never fails the release.

```yaml
Type: ReleaseVersionCommitMode
Parameter Sets: __AllParameterSets
Aliases: None
Possible values: Off, Commit, Push

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -PrepareOnly
Retain validated release packages without publishing or installing them.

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

### -PrimaryProject
Primary package/project used when the version source is a package/project build.
Required by SynchronizeModuleVersion to identify the package coordinated with module history.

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

### -PublishOrder
Preferred publish order for destinations such as NuGet, PowerShellGallery, and GitHub.

```yaml
Type: String[]
Parameter Sets: __AllParameterSets
Aliases: None
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -RestartRelease
Archives the incomplete checkpoint and starts a fresh release.

```yaml
Type: SwitchParameter
Parameter Sets: __AllParameterSets
Aliases: Fresh
Possible values:

Required: False
Position: named
Default value: None
Accept pipeline input: False
Accept wildcard characters: False
```

### -ResumeIncompleteRelease
Preserves the existing incomplete checkpoint even when the commit or requested version differs.
Source and payload validation still apply.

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

### -ReusePreparedPackages
Reuses the verified package and release archive payloads from an incomplete release without rebuilding or signing them again.
Requires ResumeIncompleteRelease and its complete payload cache. Module preparation and destination checks still run.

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

### -StageRoot
Staged release root where upload-ready assets should be copied.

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

### -SynchronizeModuleVersion
Coordinates the module and selected primary package on one version.
This is enabled automatically when VersionSource is ProjectBuild or
PackageBuild and PrimaryProject is configured.
The next available module version becomes a floor for the primary package; a higher numeric package version still wins.
At the same numeric version, a stable X-pattern candidate does not erase the configured module prerelease;
explicit prerelease versions retain normal semantic-version ordering.
PrimaryProject is required, and exactly one selected lane must run before the module and use
UseAsReleaseVersionSource. Package groups using AlignPackageVersions are raised together.
Publish runs resume a compatible incomplete checkpoint and skip destinations that already completed.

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

### -VerificationTimeoutSeconds
Maximum time to wait for public destinations after publishing. Defaults to 7200 seconds.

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

### -VerifyPublished
Checks recorded public NuGet.org packages, PowerShell Gallery modules and GitHub release assets.
Inspect the verification report for pending, failed or skipped checks. Retry the report without running the publisher again.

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

### -Version
Explicit release version used when VersionSource is Manual.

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
Source used to resolve the coordinated release version.

```yaml
Type: ReleaseVersionSource
Parameter Sets: __AllParameterSets
Aliases: None
Possible values: Module, ProjectBuild, PackageBuild, Manual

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

- `PowerForge.ConfigurationReleaseSegment`

## RELATED LINKS

- None
