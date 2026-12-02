[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $ConfigPath,
    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',
    [string] $EffectiveConfigurationPath,
    [string] $SourceRepositoryRoot,
    [ValidatePattern('^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$')]
    [string] $ExpectedSourceRevision,
    [string[]] $SourceInputPath,
    [Alias('ModuleRunMode')]
    [ValidateSet('Manifest', 'Documentation', 'Build', 'Publish')]
    [string] $RunMode = 'Build',
    [switch] $Publish,
    [switch] $Plan,
    [switch] $Validate,
    [switch] $PrepareMetadata,
    [switch] $Json,
    [switch] $PackagesOnly,
    [switch] $ModuleOnly,
    [switch] $ToolsOnly,
    [switch] $PublishNuget,
    [Alias('PublishGitHub')]
    [switch] $PublishProjectGitHub,
    [switch] $PublishToolGitHub,
    [ValidateSet('auto', 'net10.0', 'net8.0')]
    [string] $ModuleFramework = 'auto',
    [string] $ModuleVersion,
    [string] $ReleaseVersion,
    [string] $NativeArchiveRoot,
    [string] $StageRoot,
    [Alias('PreReleaseTag')]
    [string] $ModulePreReleaseTag,
    [Alias('NoBuild')]
    [switch] $ModuleNoDotnetBuild,
    [Alias('NoSign')]
    [switch] $ModuleNoSign,
    [switch] $ModuleSkipInstall,
    [Alias('SignModule')]
    [switch] $ModuleSignModule,
    [Alias('CertificateThumbprint')]
    [string] $ModuleCertificateThumbprint,
    [Alias('SignIncludeBinaries')]
    [switch] $ModuleSignIncludeBinaries,
    [Alias('SignIncludeInternals')]
    [switch] $ModuleSignIncludeInternals,
    [Alias('SignIncludeExe')]
    [switch] $ModuleSignIncludeExe,
    [Alias('DiagnosticsBaselinePath')]
    [string] $ModuleDiagnosticsBaselinePath,
    [Alias('GenerateDiagnosticsBaseline')]
    [switch] $ModuleGenerateDiagnosticsBaseline,
    [Alias('UpdateDiagnosticsBaseline')]
    [switch] $ModuleUpdateDiagnosticsBaseline,
    [Alias('FailOnNewDiagnostics')]
    [switch] $ModuleFailOnNewDiagnostics,
    [Alias('FailOnDiagnosticsSeverity')]
    [ValidateSet('Warning', 'Error')]
    [string] $ModuleFailOnDiagnosticsSeverity,
    [Alias('Sign')]
    [bool] $EnableSigning,
    [Alias('Targets')]
    [string[]] $Target,
    [Alias('Runtime', 'Rid')]
    [string[]] $Runtimes,
    [Alias('Framework')]
    [string[]] $Frameworks,
    [Alias('Flavor')]
    [ValidateSet('SingleContained', 'SingleFx', 'Portable', 'Fx')]
    [string[]] $Flavors,
    [string] $ModuleHostPath
)

if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
    $ConfigPath = Join-Path $PSScriptRoot 'release.json'
}

$publishRequested = $Publish -or $RunMode -eq 'Publish'
$fullPublishRequested = $Publish -or ($RunMode -eq 'Publish' -and -not $ModuleOnly)
$operation = if ($PrepareMetadata) {
    'Prepare PowerForge release version metadata'
} elseif ($Plan) {
    'Plan unified PowerForge release'
} elseif ($Validate) {
    'Validate unified PowerForge release'
} elseif ($publishRequested -or $PublishNuget -or $PublishProjectGitHub -or $PublishToolGitHub) {
    'Publish unified PowerForge release'
} else {
    'Build unified PowerForge release'
}
$shouldRun = $false
if (-not ($Json -and $WhatIfPreference)) {
    $shouldRun = $PSCmdlet.ShouldProcess($ConfigPath, $operation)
}
if (-not $shouldRun) {
    $skipped = [ordered]@{
        Success = $true
        Skipped = $true
        Reason  = 'ShouldProcess declined the operation.'
    }
    if ($Json) { $skipped | ConvertTo-Json -Depth 5 } else { [pscustomobject] $skipped }
    return
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$bootstrapFrameworks = if ($PSEdition -eq 'Desktop') {
    $desktopChildFramework = if ($ModuleFramework -eq 'auto') { 'net8.0' } else { $ModuleFramework }
    @('net472', $desktopChildFramework) | Select-Object -Unique
} elseif ($ModuleFramework -eq 'net10.0') {
    @('net8.0', 'net10.0')
} else {
    @('net8.0')
}
$importFramework = @($bootstrapFrameworks)[0]
$moduleProject = Join-Path $repoRoot 'PSPublishModule\PSPublishModule.csproj'
$moduleBinary = Join-Path $repoRoot "PSPublishModule\bin\$Configuration\$importFramework\PSPublishModule.dll"

$result = $null
try {
    if ($PrepareMetadata -and ($Plan -or $Validate -or $publishRequested -or
            $PublishNuget -or $PublishProjectGitHub -or $PublishToolGitHub -or
            $PackagesOnly -or $ModuleOnly -or $ToolsOnly -or $NativeArchiveRoot -or $StageRoot)) {
        throw 'PrepareMetadata cannot be combined with planning, validation, publication, or lane selection.'
    }
    if ($Publish -and $ModuleOnly) {
        throw 'The full -Publish switch cannot be combined with -ModuleOnly. Use -ModuleOnly -RunMode Publish for an intentional module-only publication.'
    }
    if ($publishRequested -and $PackagesOnly) {
        throw 'A full publish request cannot be combined with -PackagesOnly. Use -PackagesOnly -PublishNuget for a package-only publication.'
    }
    if ($publishRequested -and $ToolsOnly) {
        throw 'A full publish request cannot be combined with -ToolsOnly. Use -ToolsOnly -PublishToolGitHub for a tool-only publication.'
    }
    $hasLaneSpecificGitHubOverride =
        $PSBoundParameters.ContainsKey('PublishProjectGitHub') -or
        $PSBoundParameters.ContainsKey('PublishToolGitHub')
    if ($fullPublishRequested -and $hasLaneSpecificGitHubOverride) {
        throw 'A full publish request cannot be combined with lane-specific GitHub publication switches. The unified GitHub release is published last automatically.'
    }

    foreach ($framework in $bootstrapFrameworks) {
        $buildOutput = & dotnet build $moduleProject -c $Configuration -f $framework --nologo --verbosity quiet 2>&1
        if ($LASTEXITCODE -ne 0) {
            $buildDetails = ($buildOutput | Out-String).Trim()
            throw "Failed to bootstrap PSPublishModule ($framework, exit code $LASTEXITCODE).`n$buildDetails"
        }
    }

    Get-Module PSPublishModule -All -ErrorAction SilentlyContinue |
        Remove-Module -Force -ErrorAction SilentlyContinue
    Import-Module $moduleBinary -Force -ErrorAction Stop -Verbose:$false

    if ($PrepareMetadata) {
        $metadataParameters = @{
            ConfigPath = $ConfigPath
            EffectiveConfigurationPath = $EffectiveConfigurationPath
            ReleaseVersion = $ModuleVersion
            PrepareMetadata = $true
            Confirm = $false
            ErrorAction = 'Stop'
        }
        if ($Json) {
            $metadataParameters.WarningAction = 'SilentlyContinue'
            $result = Invoke-PowerForgeRelease @metadataParameters 6>$null
            $result | ConvertTo-Json -Depth 20
        } else {
            Invoke-PowerForgeRelease @metadataParameters
        }
        return
    }

    $invokeParams = @{}
    foreach ($entry in $PSBoundParameters.GetEnumerator()) {
        if ($entry.Key -notin @('Json', 'Publish', 'RunMode', 'WhatIf', 'Confirm', 'PrepareMetadata')) {
            $invokeParams[$entry.Key] = $entry.Value
        }
    }
    foreach ($switchName in @(
            'ModuleSignIncludeBinaries',
            'ModuleSignIncludeInternals',
            'ModuleSignIncludeExe',
            'ModuleGenerateDiagnosticsBaseline',
            'ModuleUpdateDiagnosticsBaseline',
            'ModuleFailOnNewDiagnostics'
        )) {
        if ($PSBoundParameters.ContainsKey($switchName)) {
            $invokeParams[$switchName] = [bool] $PSBoundParameters[$switchName]
        }
    }
    if ($PSBoundParameters.ContainsKey('EnableSigning')) {
        $invokeParams.Remove('EnableSigning')
        $invokeParams.Sign = $EnableSigning
    }
    $invokeParams.ConfigPath = $ConfigPath
    if ($StageRoot) {
        $invokeParams.StageRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StageRoot)
    }
    $invokeParams.Configuration = $Configuration
    $invokeParams.ModuleRunMode = if ($publishRequested) { 'Publish' } else { $RunMode }
    $invokeParams.ErrorAction = 'Stop'
    if ($fullPublishRequested) {
        $invokeParams.PublishNuget = $true
    }
    if ($publishRequested) {
        if (-not $ModuleNoSign) {
            $invokeParams.ModuleSignModule = $true
        }
    }
    if ($Json) {
        $invokeParams.NoInteractive = $true
        $invokeParams.WarningAction = 'SilentlyContinue'
    }

    Invoke-PowerForgeRelease @invokeParams | ForEach-Object { $result = $_ }
    if ($null -eq $result) {
        throw 'Unified release execution returned no result.'
    }
    if ($Json) { $result | ConvertTo-Json -Depth 20 } else { $result }
} catch {
    if ($Json) {
        if ($null -eq $result) {
            $result = [pscustomobject]@{
                Success = $false
                ErrorMessage = $_.Exception.Message
            }
        } else {
            $result | Add-Member -NotePropertyName Success -NotePropertyValue $false -Force
            if ([string]::IsNullOrWhiteSpace([string] $result.ErrorMessage)) {
                $result | Add-Member -NotePropertyName ErrorMessage -NotePropertyValue $_.Exception.Message -Force
            }
        }
        $result | ConvertTo-Json -Depth 20
    } else {
        Write-Error $_
    }
    exit 1
}
