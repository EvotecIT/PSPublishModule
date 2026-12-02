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

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$powerShell = if ($PSVersionTable.PSEdition -eq 'Desktop') {
    (Get-Command pwsh -CommandType Application -ErrorAction Stop).Source
} else {
    (Get-Process -Id $PID).Path
}

$toolRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$sourceRoot = if ($ReleaseSourceRoot) { (Resolve-Path -LiteralPath $ReleaseSourceRoot).Path } else { $toolRoot }
$separateSource = $sourceRoot -ne $toolRoot
if ($separateSource -and !$ExpectedToolCommit) {
    throw 'ExpectedToolCommit is required when ReleaseSourceRoot differs from the PowerForge tool checkout.'
}
if (!$separateSource -and $ExpectedToolCommit -and $ExpectedToolCommit -ine $ExpectedCommit) {
    throw 'ExpectedToolCommit must match ExpectedCommit when both use the same checkout.'
}
$expectedTool = if ($ExpectedToolCommit) { $ExpectedToolCommit } else { $ExpectedCommit }
$toolCommit = & git -C $toolRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $toolCommit -ine $expectedTool) {
    throw "Expected PowerForge tool commit '$expectedTool', received '$toolCommit'."
}
if ($separateSource) {
    $toolStatus = & git -C $toolRoot status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $toolStatus) {
        throw 'The PowerForge tool checkout must start clean.'
    }
}

$configuration = if ($ConfigPath) { (Resolve-Path -LiteralPath $ConfigPath).Path } else { Join-Path $sourceRoot 'Build/release.json' }
$request = @{
    GuardedOperation = $Operation
    ConfigPath = $configuration
    SourceRepositoryRoot = $sourceRoot
    ExpectedSourceRevision = $ExpectedCommit
    ReleaseVersion = $Version
    NoInteractive = $true
}
if ($separateSource) { $request.ExpectedToolRevision = $toolCommit }
if ($Confirm) { $request.PublishConfirmation = $Confirm }
if ($GitHubTokenEnvironmentVariable) { $request.GitHubTokenEnvironmentVariable = $GitHubTokenEnvironmentVariable }
if ($ReceiptPath) {
    $request.ReceiptPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReceiptPath)
    if ($separateSource) {
        $toolUri = [Uri] ($toolRoot.TrimEnd([char[]] @('/', '\')) + [IO.Path]::DirectorySeparatorChar)
        if ($toolUri.IsBaseOf([Uri] $request.ReceiptPath)) {
            throw 'ReceiptPath must stay outside the PowerForge tool checkout when ReleaseSourceRoot is separate.'
        }
    }
}

$snapshot = Join-Path ([IO.Path]::GetTempPath()) "PowerForge/ReleaseTool/$([Guid]::NewGuid().ToString('N'))"
$archive = "$snapshot.zip"
$savedNodeReuse = $env:MSBUILDDISABLENODEREUSE
$savedBuildServer = $env:DOTNET_CLI_USE_MSBUILD_SERVER
try {
    New-Item -ItemType Directory -Path $snapshot -Force | Out-Null
    & git -C $toolRoot archive --format=zip --output=$archive $toolCommit
    if ($LASTEXITCODE -ne 0) { throw 'Unable to create the pinned PowerForge tool snapshot.' }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $snapshot)
    Push-Location -LiteralPath $snapshot
    try {
        $env:MSBUILDDISABLENODEREUSE = '1'
        $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
        $project = Join-Path $snapshot 'PSPublishModule/PSPublishModule.csproj'
        $output = & dotnet build $project -c Release -f net8.0 --nologo --verbosity quiet "-p:SourceRevisionId=$toolCommit" 2>&1
        if ($LASTEXITCODE -ne 0) { throw "PowerForge tool bootstrap failed.`n$($output | Out-String)" }
        $request.ModuleHostPath = Join-Path $snapshot 'PSPublishModule/bin/Release/net8.0/PSPublishModule.dll'
        $requestPath = Join-Path $snapshot 'guarded-release-request.clixml'
        $request | Export-Clixml -LiteralPath $requestPath
        $runner = Join-Path $snapshot 'Build/Private/Invoke-PowerForgePublicReleaseBuild.ps1'
        $resultPath = Join-Path $snapshot 'guarded-release-result.clixml'
        & $powerShell -NoProfile -NonInteractive -File $runner -RequestPath $requestPath -ResultPath $resultPath |
            ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { throw "PowerForge $Operation failed (exit code $LASTEXITCODE)." }
        Import-Clixml -LiteralPath $resultPath
    } finally {
        Pop-Location
    }
} finally {
    $env:MSBUILDDISABLENODEREUSE = $savedNodeReuse
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = $savedBuildServer
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $snapshot) {
        $resolvedSnapshot = (Resolve-Path -LiteralPath $snapshot).ProviderPath
        if ($resolvedSnapshot -eq [IO.Path]::GetFullPath($snapshot)) {
            Remove-Item -LiteralPath $resolvedSnapshot -Recurse -ErrorAction Continue
        }
    }
}
