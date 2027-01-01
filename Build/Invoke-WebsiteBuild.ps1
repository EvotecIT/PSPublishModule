<#
.SYNOPSIS
    Builds powerforge-web from this checkout and uses it to build, serve or watch a website.

.DESCRIPTION
    Websites call this script from their own Website/build.ps1, so the steps live here only once.
    Docs/PowerForge.Web.WebsiteStarter.md has the wrapper to copy.

.PARAMETER WebsiteRoot
    Folder with pipeline.json. The site is written to its _site folder.

.PARAMETER Serve
    Starts a local server after the build. Uses the dev mode unless NoDev or CI is set.

.PARAMETER Watch
    Rebuilds when files change. Together with Serve, the server stays up during rebuilds.

.PARAMETER Dev
    Runs the pipeline's dev mode, which is fast and leaves out the optimize and audit tasks.

.PARAMETER Fast
    Runs the pipeline in fast mode.

.PARAMETER NoDev
    Turns off the dev mode that Serve uses by default.

.PARAMETER NoFast
    Turns off the fast mode that Serve uses by default. Add NoDev as well, because the dev mode is always fast.

.PARAMETER Port
    Port of the local server.

.PARAMETER Only
    Pipeline tasks to run, without the others.

.PARAMETER Skip
    Pipeline tasks to leave out.

.PARAMETER CI
    Runs the steps meant for CI. This is the default when the CI, GITHUB_ACTIONS or TF_BUILD variable is true.

.PARAMETER SkipBuildTool
    Uses the powerforge-web that is already built in this checkout.

.EXAMPLE
    ./Build/Invoke-WebsiteBuild.ps1 -WebsiteRoot ../HtmlForgeX/Website -Serve -Watch
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $WebsiteRoot,
    [switch] $Serve,
    [switch] $Watch,
    [switch] $Dev,
    [switch] $Fast,
    [switch] $NoDev,
    [switch] $NoFast,
    [ValidateRange(1, 65535)][int] $Port = 8080,
    [string[]] $Only = @(),
    [string[]] $Skip = @(),
    [switch] $CI,
    [switch] $SkipBuildTool
)

$ErrorActionPreference = 'Stop'
$WebsiteRoot = (Resolve-Path -LiteralPath $WebsiteRoot).ProviderPath
$toolRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'PowerForge.Web.Cli'

if (-not $SkipBuildTool) {
    Write-Host 'Building powerforge-web...' -ForegroundColor Cyan
    # The SDK version comes from this checkout's global.json, not from the website's repository.
    Push-Location -LiteralPath $toolRoot
    try {
        dotnet build 'PowerForge.Web.Cli.csproj' -c Release | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Building powerforge-web failed (exit code $LASTEXITCODE)." }
    } finally {
        Pop-Location
    }
}

$tool = foreach ($configuration in 'Release', 'Debug') {
    $path = Join-Path $toolRoot "bin/$configuration/net10.0/PowerForge.Web.Cli.dll"
    if (Test-Path -LiteralPath $path -PathType Leaf) { $path; break }
}
if (-not $tool) { throw "powerforge-web is not built in '$toolRoot'. Run again without -SkipBuildTool." }

$arguments = @(
    $tool, 'website-build', '--website-root', $WebsiteRoot, '--port', $Port
    if ($Serve) { '--serve' }
    if ($Watch) { '--watch' }
    if ($Dev) { '--dev' }
    if ($Fast) { '--fast' }
    if ($NoDev) { '--no-dev' }
    if ($NoFast) { '--no-fast' }
    if ($CI) { '--ci' }
    if ($Only) { '--only', ($Only -join ',') }
    if ($Skip) { '--skip', ($Skip -join ',') }
)

Push-Location -LiteralPath $WebsiteRoot
try {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "The website build failed (exit code $LASTEXITCODE)." }
} finally {
    Pop-Location
}
