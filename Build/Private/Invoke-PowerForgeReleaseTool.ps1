function New-PowerForgeReleaseToolSnapshot {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string] $RepositoryRoot,

        [Parameter(Mandatory)]
        [string] $Commit
    )

    $temporaryRoot = [IO.Path]::GetTempPath()
    $snapshotParent = Join-Path $temporaryRoot 'PowerForge/ReleaseTool'
    $snapshotRoot = Join-Path $snapshotParent ([Guid]::NewGuid().ToString('N'))
    $archivePath = "$snapshotRoot.zip"
    New-Item -ItemType Directory -Path $snapshotRoot -Force | Out-Null
    try {
        & git -C $RepositoryRoot archive --format=zip --output=$archivePath $Commit
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
            throw "Unable to create an immutable PowerForge tool snapshot for commit '$Commit'."
        }
        Expand-Archive -LiteralPath $archivePath -DestinationPath $snapshotRoot
        $buildScript = Join-Path $snapshotRoot 'Build\Build-Project.ps1'
        if (-not (Test-Path -LiteralPath $buildScript -PathType Leaf)) {
            throw 'The immutable PowerForge tool snapshot does not contain Build/Build-Project.ps1.'
        }
        $snapshotRoot
    } catch {
        if (Test-Path -LiteralPath $snapshotRoot) {
            Remove-Item -LiteralPath $snapshotRoot -Recurse -ErrorAction SilentlyContinue
        }
        throw
    } finally {
        if (Test-Path -LiteralPath $archivePath) {
            Remove-Item -LiteralPath $archivePath -ErrorAction SilentlyContinue
        }
    }
}

function Remove-PowerForgeReleaseToolSnapshot {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    for ($attempt = 1; $attempt -le 5; $attempt++) {
        if (-not (Test-Path -LiteralPath $Path)) {
            return
        }
        try {
            Remove-Item -LiteralPath $Path -Recurse -ErrorAction Stop
            return
        } catch {
            if ($attempt -eq 5) {
                Write-Warning "Unable to remove the temporary PowerForge tool snapshot '$Path': $($_.Exception.Message)"
                return
            }
            Start-Sleep -Milliseconds 500
        }
    }
}

function Restore-PowerForgeReleaseTool {
    param([string] $ToolSnapshotRoot)

    $snapshotModuleProject = Join-Path $ToolSnapshotRoot 'PSPublishModule/PSPublishModule.csproj'
    Push-Location -LiteralPath $ToolSnapshotRoot
    try {
        $restoreOutput = @(& dotnet restore $snapshotModuleProject --disable-parallel --nologo --verbosity quiet 2>&1)
        if ($LASTEXITCODE -ne 0) {
            $restoreDetails = ($restoreOutput | Out-String).Trim()
            throw "Failed to restore the immutable PowerForge tool snapshot (exit code $LASTEXITCODE).`n$restoreDetails"
        }
    } finally {
        Pop-Location
    }
}

function Invoke-PowerForgeReleaseBuildProcess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string] $RunnerScript,

        [Parameter(Mandatory)]
        [string] $BuildScript,

        [Parameter(Mandatory)]
        [string] $RequestPath
    )

    $hostProcess = Get-Process -Id $PID
    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $hostProcess.Path
    $startInfo.Arguments = "-NoProfile -NonInteractive -File `"$RunnerScript`""
    $startInfo.WorkingDirectory = Split-Path -Parent $RequestPath
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.EnvironmentVariables['POWERFORGE_RELEASE_BUILD_SCRIPT'] = $BuildScript
    $startInfo.EnvironmentVariables['POWERFORGE_RELEASE_BUILD_REQUEST'] = $RequestPath
    $resultPath = Join-Path (Split-Path -Parent $RequestPath) '.release-build-result.json'
    $startInfo.EnvironmentVariables['POWERFORGE_RELEASE_BUILD_RESULT'] = $resultPath

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) {
            throw 'Unable to start the isolated PowerForge public-release build process.'
        }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            StdOut   = $stdout.GetAwaiter().GetResult()
            StdErr   = $stderr.GetAwaiter().GetResult()
            Receipt  = if (Test-Path -LiteralPath $resultPath -PathType Leaf) {
                [IO.File]::ReadAllText($resultPath, [Text.Encoding]::UTF8)
            } else { $null }
        }
    } finally {
        $process.Dispose()
    }
}


function Invoke-PowerForgeReleaseToolBuild {
    param(
        [string] $ToolSnapshotRoot,
        [string] $Operation,
        [string] $Version,
        [string] $ConfigPath,
        [string] $EffectiveConfigPath,
        [string] $RepositoryRoot,
        [string] $ExpectedCommit,
        [string[]] $ExplicitInputPaths
    )

    $toolBuildRoot = Join-Path $toolSnapshotRoot 'Build'
    $buildScript = Join-Path $toolBuildRoot 'Build-Project.ps1'
    $buildParameters = @{
        ModuleVersion = $Version
        ConfigPath    = $ConfigPath
        EffectiveConfigurationPath = $effectiveConfigPath
        ModuleHostPath = Join-Path $toolSnapshotRoot 'PSPublishModule\bin\Release\net8.0\PSPublishModule.dll'
        ModuleSkipInstall = $true
        Json          = $true
    }
    switch ($Operation) {
        'Plan' {
            $buildParameters.Plan = $true
        }
        'PrepareMetadata' {
            $buildParameters.PrepareMetadata = $true
        }
        'Prepare' {
            $buildParameters.RunMode = 'Build'
            $buildParameters.ModuleSignModule = $true
        }
        'Publish' {
            $buildParameters.Publish = $true
            $buildParameters.Confirm = $false
            $buildParameters.SourceRepositoryRoot = $repositoryRoot
            $buildParameters.ExpectedSourceRevision = $ExpectedCommit
            $buildParameters.SourceInputPath = [string[]] $explicitInputPaths
        }
    }

    $buildRequestPath = Join-Path $toolSnapshotRoot '.release-build-request.clixml'
    $buildParameters | Export-Clixml -LiteralPath $buildRequestPath -Depth 20
    $buildRunner = Join-Path $toolBuildRoot 'Private\Invoke-PowerForgePublicReleaseBuild.ps1'
    Invoke-PowerForgeReleaseBuildProcess `
        -RunnerScript $buildRunner `
        -BuildScript $buildScript `
        -RequestPath $buildRequestPath
}
