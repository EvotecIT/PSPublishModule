. (Join-Path $PSScriptRoot 'Get-PowerForgeReleasePackageIds.ps1')

function Assert-PowerForgeCommittedReleaseVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string] $RepositoryRoot,

        [Parameter(Mandatory)]
        [ValidatePattern('^\d+\.\d+\.\d+$')]
        [string] $Version,

        [Parameter(Mandatory)]
        [psobject] $ReleaseConfig,

        [string] $ManifestPath = (Join-Path $RepositoryRoot 'Module/PSPublishModule.psd1'),

        [string[]] $ProjectPaths
    )

    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "The committed module manifest is unavailable: $manifestPath"
    }
    $manifest = Import-PowerShellDataFile -LiteralPath $manifestPath
    if ([string] $manifest.ModuleVersion -ne $Version) {
        throw "Publish requires committed module version '$Version'; the manifest contains '$($manifest.ModuleVersion)'."
    }

    if (-not $PSBoundParameters.ContainsKey('ProjectPaths')) {
        $ProjectPaths = @(Get-PowerForgeReleaseProjectPaths -ReleaseConfig $ReleaseConfig -RepositoryRoot $RepositoryRoot)
    }
    if ($projectPaths.Count -eq 0) {
        throw 'The release configuration does not resolve any package projects.'
    }

    foreach ($projectPath in $projectPaths) {
        [xml] $project = Get-Content -Raw -LiteralPath $projectPath
        $committedVersions = @($project.Project.PropertyGroup |
            ForEach-Object {
                $versionProperty = $_.PSObject.Properties['VersionPrefix']
                if ($null -ne $versionProperty) {
                    [string] $versionProperty.Value
                }
            } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
            Select-Object -Unique)
        if ($committedVersions.Count -ne 1 -or $committedVersions[0] -ne $Version) {
            $actual = if ($committedVersions.Count -eq 0) { '<missing>' } else { $committedVersions -join ', ' }
            throw "Publish requires committed project version '$Version' in '$projectPath'; found '$actual'."
        }
    }
}
