function Get-PowerForgeReleaseProjectPaths {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [psobject] $ReleaseConfig,

        [Parameter(Mandatory)]
        [string] $RepositoryRoot,

        [switch] $RequireTracked
    )

    $tracks = $ReleaseConfig.Packages.PSObject.Properties['VersionTracks']
    if ($null -eq $tracks -or $null -eq $tracks.Value) {
        throw 'The release configuration does not define package version tracks.'
    }

    $projectNames = foreach ($track in $tracks.Value.PSObject.Properties) {
        $entries = $track.Value.PSObject.Properties |
            Where-Object Name -in 'AnchorProject', 'Projects' |
            ForEach-Object Value
        foreach ($project in $entries) {
            if (-not [string]::IsNullOrWhiteSpace([string] $project)) {
                [string] $project
            }
        }
    }

    $trackedProjects = $null
    if ($RequireTracked) {
        $selectionOverrides = $ReleaseConfig.Packages.PSObject.Properties |
            Where-Object { $_.Name -in 'ExpectedVersionMap', 'ExpectedVersionMapUseWildcards', 'IncludeProjects', 'ExcludeProjects', 'ExcludeDirectories' -and $_.Value }
        $includeTracks = $ReleaseConfig.Packages.PSObject.Properties['ExpectedVersionMapAsInclude']
        if ($selectionOverrides -or $null -eq $includeTracks -or $includeTracks.Value -ne $true) {
            throw 'Guarded publication requires exact version-track project names as the package selection. Set Packages.ExpectedVersionMapAsInclude to true and use VersionTracks without additional project filters or version-map overrides.'
        }
    }
    foreach ($projectName in @($projectNames | Select-Object -Unique)) {
        if ($RequireTracked -and ($projectName -match '[/\\]' -or $projectName -like '*.csproj')) {
            throw "Version-track project '$projectName' must be a project name without a path or .csproj extension."
        }
        $relativeProjectPath = if ($projectName.EndsWith('.csproj', [StringComparison]::OrdinalIgnoreCase)) {
            $projectName
        } else {
            $leaf = Split-Path -Leaf $projectName.TrimEnd([char[]] @('/', '\'))
            Join-Path $projectName "$leaf.csproj"
        }
        $projectPath = if ([IO.Path]::IsPathRooted($relativeProjectPath)) {
            [IO.Path]::GetFullPath($relativeProjectPath)
        } else {
            [IO.Path]::GetFullPath((Join-Path $RepositoryRoot $relativeProjectPath))
        }
        if (-not $RequireTracked -and (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
            $projectPath
            continue
        }
        if ($projectName -match '[/\\]' -or $projectName.EndsWith('.csproj', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Configured release project was not found: $projectPath"
        }

        # Version tracks select projects by name. A consumer's projects need
        # not live in top-level directories named after their project files.
        if ($null -eq $trackedProjects) {
            $trackedProjects = @(& git -C $RepositoryRoot -c core.quotepath=false ls-files -- '*.csproj')
            if ($LASTEXITCODE -ne 0) {
                throw "Unable to enumerate tracked release projects in '$RepositoryRoot'."
            }
        }
        $matches = @($trackedProjects | Where-Object { [IO.Path]::GetFileNameWithoutExtension($_) -ieq $projectName })
        if ($matches.Count -ne 1) {
            throw "Version-track project '$projectName' must match one tracked project under '$RepositoryRoot'. Found $($matches.Count)."
        }
        [IO.Path]::GetFullPath((Join-Path $RepositoryRoot $matches[0]))
    }
}

function Get-PowerForgeReleasePackageIds {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [psobject] $ReleaseConfig,

        [Parameter(Mandatory)]
        [string] $RepositoryRoot,

        [string[]] $ProjectPaths
    )

    $configurationProperty =
        $ReleaseConfig.Packages.PSObject.Properties['Configuration']
    $configuration = if ($null -eq $configurationProperty) {
        $null
    } else {
        [string] $configurationProperty.Value
    }
    if ([string]::IsNullOrWhiteSpace($configuration)) {
        $configuration = 'Release'
    }

    if (-not $PSBoundParameters.ContainsKey('ProjectPaths')) {
        $ProjectPaths = @(Get-PowerForgeReleaseProjectPaths -ReleaseConfig $ReleaseConfig -RepositoryRoot $RepositoryRoot)
    }
    $packageIds = foreach ($projectPath in $ProjectPaths) {
        $evaluation = Get-PowerForgeEvaluatedProjectProperties `
            -ProjectPath $projectPath `
            -Configuration $configuration
        $targetFrameworks = @(
            ([string] $evaluation.TargetFrameworks).Split(
                [char[]] @(';'),
                [StringSplitOptions]::RemoveEmptyEntries) |
                ForEach-Object { $_.Trim() } |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        )
        $packageId = [string] $evaluation.PackageId
        $frameworkPackageIds = if ($targetFrameworks.Count -eq 0) {
            @()
        } else {
            @(
                foreach ($targetFramework in $targetFrameworks) {
                    $frameworkEvaluation = Get-PowerForgeEvaluatedProjectProperties `
                        -ProjectPath $projectPath `
                        -Configuration $configuration `
                        -TargetFramework $targetFramework
                    [string] $frameworkEvaluation.PackageId
                }
            )
        }
        $distinctFrameworkPackageIds = @(
            $frameworkPackageIds |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
                Sort-Object -Unique
        )
        if ($distinctFrameworkPackageIds.Count -gt 1) {
            $reportedIds = if ($distinctFrameworkPackageIds.Count -eq 0) {
                '<missing>'
            } else {
                $distinctFrameworkPackageIds -join ', '
            }
            throw "Release project '$projectPath' must evaluate to exactly one package ID across all target frameworks; found '$reportedIds'."
        }
        if ([string]::IsNullOrWhiteSpace($packageId)) {
            throw "Release project '$projectPath' did not evaluate a package-level package ID."
        }
        if ($packageId -notmatch '^[A-Za-z0-9_.-]+$') {
            throw "Release project '$projectPath' resolved unsafe package ID '$packageId'."
        }
        $packageId
    }

    @($packageIds | Sort-Object -Unique)
}

function Get-PowerForgeEvaluatedProjectProperties {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string] $ProjectPath,

        [Parameter(Mandatory)]
        [string] $Configuration,

        [string] $TargetFramework
    )

    $dotnet = Get-Command dotnet -CommandType Application -ErrorAction Stop |
        Select-Object -First 1
    $arguments = @(
        'msbuild',
        $ProjectPath,
        '-nologo',
        "-property:Configuration=$Configuration"
    )
    if (-not [string]::IsNullOrWhiteSpace($TargetFramework)) {
        $arguments += "-property:TargetFramework=$TargetFramework"
    }
    $arguments += @(
        '-getProperty:PackageId',
        '-getProperty:TargetFrameworks'
    )

    Push-Location -LiteralPath (Split-Path -Parent $ProjectPath)
    try {
        $output = & $dotnet.Source @arguments
        if ($LASTEXITCODE -ne 0) {
            throw "MSBuild package identity evaluation failed for '$ProjectPath' with exit code $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }
    $result = ConvertFrom-PowerForgeMsBuildPropertyOutput `
        -Output $output `
        -ProjectPath $ProjectPath
    $propertiesProperty = $result.PSObject.Properties['Properties']
    if ($null -eq $propertiesProperty -or $null -eq $propertiesProperty.Value) {
        throw "MSBuild package identity evaluation returned no properties for '$ProjectPath'."
    }
    $properties = $propertiesProperty.Value
    $packageIdProperty = $properties.PSObject.Properties['PackageId']
    $targetFrameworksProperty = $properties.PSObject.Properties['TargetFrameworks']
    [pscustomobject] @{
        PackageId = if ($null -eq $packageIdProperty) {
            $null
        } else {
            [string] $packageIdProperty.Value
        }
        TargetFrameworks = if ($null -eq $targetFrameworksProperty) {
            $null
        } else {
            [string] $targetFrameworksProperty.Value
        }
    }
}

function ConvertFrom-PowerForgeMsBuildPropertyOutput {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [object[]] $Output,

        [Parameter(Mandatory)]
        [string] $ProjectPath
    )

    $text = @($Output | ForEach-Object { [string] $_ }) -join [Environment]::NewLine
    $jsonStart = $text.IndexOf('{')
    $jsonEnd = $text.LastIndexOf('}')
    if ($jsonStart -lt 0 -or $jsonEnd -lt $jsonStart) {
        throw "MSBuild package identity evaluation returned no JSON payload for '$ProjectPath'."
    }
    $json = $text.Substring($jsonStart, $jsonEnd - $jsonStart + 1)
    try {
        $json | ConvertFrom-Json -ErrorAction Stop
    } catch {
        throw "MSBuild package identity evaluation returned invalid output for '$ProjectPath': $($_.Exception.Message)"
    }
}
