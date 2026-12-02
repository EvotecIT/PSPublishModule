[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Plan', 'PrepareMetadata', 'Prepare', 'Publish')]
    [string] $Operation,

    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $Version,

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $ExpectedCommit,

    [string] $Confirm,

    [string] $ConfigPath,

    [string] $ReceiptPath,

    [string] $ReleaseSourceRoot,

    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string] $ExpectedToolCommit,

    [ValidatePattern('^[A-Za-z_][A-Za-z0-9_]*$')]
    [string] $GitHubTokenEnvironmentVariable
)

. (Join-Path $PSScriptRoot 'Private/Invoke-PowerForgePublicReleaseOperation.ps1')
Invoke-PowerForgePublicReleaseOperation -ToolRepositoryPath (Join-Path $PSScriptRoot '..') @PSBoundParameters
