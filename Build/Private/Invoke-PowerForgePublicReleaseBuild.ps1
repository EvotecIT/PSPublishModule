[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$BuildScript = [Environment]::GetEnvironmentVariable('POWERFORGE_RELEASE_BUILD_SCRIPT', 'Process')
$RequestPath = [Environment]::GetEnvironmentVariable('POWERFORGE_RELEASE_BUILD_REQUEST', 'Process')
$ResultPath = [Environment]::GetEnvironmentVariable('POWERFORGE_RELEASE_BUILD_RESULT', 'Process')
if ([string]::IsNullOrWhiteSpace($BuildScript) -or
    [string]::IsNullOrWhiteSpace($RequestPath) -or
    [string]::IsNullOrWhiteSpace($ResultPath)) {
    throw 'The isolated public-release build process did not receive its script, request, and result paths.'
}
$parameters = Import-Clixml -LiteralPath $RequestPath
$global:LASTEXITCODE = 0
& $BuildScript @parameters 2>&1 | ForEach-Object {
    # Native progress can write directly to stdout. Only the PowerShell build
    # result goes into the receipt, even when the build script exits with an error.
    $receipt = $null
    if ($_ -is [string] -and $_.TrimStart().StartsWith('{')) {
        try { $receipt = ConvertFrom-Json -InputObject $_ -ErrorAction Stop } catch { }
    }
    if ($null -ne $receipt -and $receipt.Success -is [bool]) {
        if (Test-Path -LiteralPath $ResultPath) {
            throw 'The isolated public-release build returned more than one receipt.'
        }
        [IO.File]::WriteAllText($ResultPath, [string] $_, [Text.UTF8Encoding]::new($false))
        return
    }
    [Console]::Out.WriteLine([string] $_)
}
$exitCode = $LASTEXITCODE
exit $exitCode
