# Builds the website tool and returns whether the selected pipeline needs the social card renderer.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $RunnerRoot,
    [Parameter(Mandatory)][string] $WebsiteRoot,
    [Parameter(Mandatory)][string] $PipelineConfig,
    [Parameter(Mandatory)][string] $PipelineMode,
    [ValidateRange(0, 60)][int] $RetryDelaySeconds = 5
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $RunnerRoot 'PowerForge.Web.Cli/PowerForge.Web.Cli.csproj'
$restoreConfig = Join-Path $RunnerRoot '.github/nuget.public.config'
$properties = @('-p:RestoreLockedMode=false', "-p:RestoreConfigFile=$restoreConfig")

# Only the restore depends on the network, so only the restore is retried. A build failure stops at once.
$restoreAttempts = 3
for ($attempt = 1; $attempt -le $restoreAttempts; $attempt++) {
    dotnet restore $project @properties | Out-Host
    if ($LASTEXITCODE -eq 0) { break }
    if ($attempt -eq $restoreAttempts) {
        throw "Package restore for the website tool failed $restoreAttempts times. The NuGet errors are above."
    }
    $delay = $RetryDelaySeconds * $attempt
    Write-Host "::warning::Package restore for the website tool failed (attempt $attempt of $restoreAttempts). Retrying in $delay seconds."
    Start-Sleep -Seconds $delay
}

dotnet build $project --no-restore --framework net10.0 @properties | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw 'The website tool did not build. The compiler errors are above.'
}

$output = @(dotnet run --no-build --framework net10.0 --project $project -- website-runner --website-root $WebsiteRoot --pipeline-config $PipelineConfig --pipeline-mode $PipelineMode --check-social-cards)
if ($LASTEXITCODE -ne 0 -or $output.Count -eq 0 -or $output[-1] -notin @('true', 'false')) {
    $output | Out-Host
    throw 'Unable to determine social card requirements from the website pipeline. The website tool output is above.'
}
return $output[-1] -eq 'true'
