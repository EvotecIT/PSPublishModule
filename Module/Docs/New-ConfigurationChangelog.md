---
external help file: PSPublishModule-help.xml
Module Name: PSPublishModule
online version: https://github.com/EvotecIT/PSPublishModule
schema: 2.0.0
---
# New-ConfigurationChangelog
## SYNOPSIS
Configures a Markdown changelog for a coordinated release.

## SYNTAX
### __AllParameterSets
```powershell
New-ConfigurationChangelog [-Path <string>] [-UnreleasedHeading <string>] [-SectionFormat <string>] [-RequireEntries] [<CommonParameters>]
```

## DESCRIPTION
Configures a Markdown changelog for a coordinated release.

## EXAMPLES

### EXAMPLE 1
```powershell
New-ConfigurationRelease -VersionSource ProjectBuild -PrimaryProject Contoso.Core -Changelog (New-ConfigurationChangelog -Path CHANGELOG.MD -RequireEntries)
```


## PARAMETERS

### -Path
Changelog path relative to the repository root.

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

### -RequireEntries
Require release notes before uploading any artifacts.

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

### -SectionFormat
Heading template with {Version} and an optional UTC {Date}.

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

### -UnreleasedHeading
Markdown heading that contains the next release's entries.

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

### CommonParameters
This cmdlet supports the common parameters: -Debug, -ErrorAction, -ErrorVariable, -InformationAction, -InformationVariable, -OutVariable, -OutBuffer, -PipelineVariable, -Verbose, -WarningAction, and -WarningVariable. For more information, see [about_CommonParameters](http://go.microsoft.com/fwlink/?LinkID=113216).

## INPUTS

- `None`

## OUTPUTS

- `PowerForge.ReleaseChangelogConfiguration`

## RELATED LINKS

- None
