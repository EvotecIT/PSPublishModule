[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string] $Runtime,

    [Parameter(Mandatory)]
    [string] $OutputDirectory,

    [switch] $Archive
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../PowerForge.Compiler.App/PowerForge.Compiler.App.csproj'
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$macApp = $Runtime.StartsWith('osx-', [StringComparison]::Ordinal)
$layoutName = if ($macApp) { 'PowerForge Compiler.app' } else { "PowerForgeCompiler-$Runtime" }
$archiveExtension = if ($Runtime.StartsWith('linux-', [StringComparison]::Ordinal)) { 'tar.gz' } else { 'zip' }
$archivePath = Join-Path $root "PowerForgeCompiler-$Runtime.$archiveExtension"
if ($Archive -and $macApp -and -not $IsMacOS) {
    throw 'Archive the macOS app on macOS to preserve its bundle layout and executable modes.'
}
if ($Archive -and (Test-Path -LiteralPath $archivePath)) {
    throw "The compiler app archive already exists at '$archivePath'. Choose a fresh output directory."
}
$layout = Join-Path $root $layoutName
if (Test-Path -LiteralPath $layout) {
    throw "The compiler app output already exists at '$layout'. Choose a fresh output directory."
}

$publishPath = if ($macApp) { Join-Path $layout 'Contents/MacOS' } else { $layout }
& dotnet publish $project -c Release -r $Runtime --self-contained true -o $publishPath --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Compiler app publish failed for $Runtime with exit code $LASTEXITCODE."
}

if ($macApp) {
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $project) 'Info.plist') -Destination (Join-Path $layout 'Contents')
}

if (-not $Archive) {
    Get-Item -LiteralPath $layout
    return
}

if ($macApp) {
    & ditto -c -k --keepParent $layout $archivePath
    if ($LASTEXITCODE -ne 0) { throw 'Could not archive the macOS compiler app.' }
} elseif ($Runtime.StartsWith('linux-', [StringComparison]::Ordinal)) {
    & tar -czf $archivePath -C $root $layoutName
    if ($LASTEXITCODE -ne 0) { throw 'Could not archive the Linux compiler app.' }
} else {
    [System.IO.Compression.ZipFile]::CreateFromDirectory($layout, $archivePath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
}

Get-Item -LiteralPath $archivePath
