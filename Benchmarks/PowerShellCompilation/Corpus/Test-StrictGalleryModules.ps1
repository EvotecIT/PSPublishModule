#requires -Version 5.1
# Separate from the fixed compatibility packet. Build only, never import.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CliAssemblyPath,
    [Parameter(Mandatory)] [string] $WorkspacePath,
    [string] $PayloadCachePath,
    [switch] $Offline,
    [Parameter(DontShow)] [switch] $CompatibilityWorker
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion -lt [version]'7.6') {
    & (Join-Path $PSScriptRoot 'Start-CompatibilityWorker.ps1') -EntryPoint $PSCommandPath -Parameters $PSBoundParameters
    return
}
. (Join-Path $PSScriptRoot 'Corpus.Runner.Common.ps1')
$cli = (Resolve-Path -LiteralPath $CliAssemblyPath).Path
if (!$PayloadCachePath) { $PayloadCachePath = Join-Path $WorkspacePath 'payloads' }
$run = (New-Item -ItemType Directory -Path (Join-Path $WorkspacePath ([guid]::NewGuid().ToString('N')))).FullName
$cases = @(
    @{
        Name = 'BandwidthConverter'; Version = '1.0.0'; Methods = 1; Routed = 1
        Hash = 'b84c5bda5c1c22c500a3d257572b37386d1c2531eab11828e00db3f896fb0a4a'
    }
    @{
        Name = 'ConvertBase64Strings'; Version = '0.0.1'; Methods = 2; Routed = 0
        Hash = '6eca9b393957c68939a088d83ffcf53894bc21c255eb15c23d4c2ad8d0a2f064'
    }
    @{
        Name = 'PowerShell-Core-Compatibility-Alias'; Version = '0.1.0'; Methods = 1; Routed = 0
        Hash = '9c360db999cceabdd1f59594a76f75169ad9eb6d658676f2302aa0a5d3f95435'
    }
)
foreach ($case in $cases) {
    $name = $case.Name
    $url = "https://cdn.powershellgallery.com/packages/$name.$($case.Version).nupkg".ToLowerInvariant()
    $payload = Get-VerifiedCorpusPayload -Uri $url -Sha256 $case.Hash -CacheRoot $PayloadCachePath -CacheExtension '.payload' -Label $name -OfflineMode:$Offline
    $root = Join-Path $run $name
    Expand-VerifiedCorpusArchive -PayloadPath $payload -Target $root -ContainmentRoot $run -Label $name
    $source = Join-Path $root "$name.psd1"
    $review = Join-Path $run "$name.review.json"
    $output = Join-Path $run "$name.output"
    $options = @('--framework','net10.0','--mode','Strict','--semantic-profile','PowerForge.Oracle.PowerShell/7.6','--out',$output,'--output','json')
    & dotnet $cli powershell check $source @options --write-review $review > "$run/$name.check.json"
    if ($LASTEXITCODE) { throw "Strict check failed for $name in $run." }
    & dotnet $cli powershell build $source @options --reviewed-check $review --no-build-cache > "$run/$name.build.json"
    if ($LASTEXITCODE) { throw "Strict build failed for $name in $run." }
    $manifest = Get-Content -LiteralPath "$output/$name.powerforge-compilation.json" -Raw | ConvertFrom-Json
    if ($manifest.compiledMethods -lt $case.Methods -or $null -eq $manifest.runtimeRoutedUnits -or
        $manifest.runtimeRoutedUnits -gt $case.Routed -or (!$case.Routed -and $manifest.usesPowerShellRuntimeFallback -ne $false) -or
        !(Test-Path -LiteralPath "$output/$name/$name.dll" -PathType Leaf) -or
        !(Test-Path -LiteralPath "$output/$name/$name.psd1" -PathType Leaf)) {
        throw "Unexpected binary module or runtime routing for $name in $output."
    }
    [pscustomobject]@{
        Name = $name; Version = $case.Version; CompiledMethods = $manifest.compiledMethods
        RuntimeRoutedUnits = $manifest.runtimeRoutedUnits; OutputPath = $output
    }
}
