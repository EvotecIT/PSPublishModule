. (Join-Path $PSScriptRoot 'Get-PowerForgeReleaseSourceState.ps1')
. (Join-Path $PSScriptRoot 'Invoke-PowerForgeReleaseTool.ps1')
. (Join-Path $PSScriptRoot 'Get-PowerForgePublicReleaseConfiguration.ps1')
. (Join-Path $PSScriptRoot 'Get-PowerForgePublicReleaseCredentials.ps1')
. (Join-Path $PSScriptRoot 'Write-PowerForgePublicReleaseProvenance.ps1')
. (Join-Path $PSScriptRoot 'Manage-PowerForgePublicReleaseReceipt.ps1')

function Invoke-PowerForgePublicReleaseOperation {
    param(
        [string] $ToolRepositoryPath,
        [string] $Operation,
        [string] $Version,
        [string] $ExpectedCommit,
        [string] $Confirm,
        [string] $ConfigPath,
        [string] $ReceiptPath,
        [string] $ReleaseSourceRoot,
        [string] $ExpectedToolCommit,
        [string] $GitHubTokenEnvironmentVariable
    )

    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest

    $toolRepositoryRoot = Resolve-PowerForgeGitRepositoryRoot `
        -Path $ToolRepositoryPath `
        -Name 'PowerForge tool checkout'
    $repositoryRoot = if ([string]::IsNullOrWhiteSpace($ReleaseSourceRoot)) {
        $toolRepositoryRoot
    } else {
        Resolve-PowerForgeGitRepositoryRoot -Path $ReleaseSourceRoot -Name 'Release source checkout'
    }
    $separateReleaseSource = -not [string]::Equals(
        $repositoryRoot,
        $toolRepositoryRoot,
        [StringComparison]::Ordinal)
    if ([string]::IsNullOrWhiteSpace($ExpectedToolCommit)) {
        if ($separateReleaseSource) {
            throw 'ExpectedToolCommit is required when ReleaseSourceRoot differs from the PowerForge tool checkout.'
        }
        $ExpectedToolCommit = $ExpectedCommit
    } elseif (-not $separateReleaseSource -and $ExpectedToolCommit -ine $ExpectedCommit) {
        throw 'ExpectedToolCommit must match ExpectedCommit when the tool and release source use the same checkout.'
    }
    $receiptPaths = Get-PowerForgePublicReleaseReceiptPaths `
        -ReceiptPath $ReceiptPath -RepositoryRoot $repositoryRoot -ToolRepositoryRoot $toolRepositoryRoot `
        -SeparateReleaseSource $separateReleaseSource -Version $Version `
        -ExpectedCommit $ExpectedCommit -ExpectedToolCommit $ExpectedToolCommit
    $ReceiptPath = $receiptPaths.Path
    $wrapperFailureReceiptPath = $receiptPaths.WrapperFailurePath

    $releaseStage = 'Preflight'
    $actualCommit = $null
    $actualToolCommit = $null
    $releaseOutput = $null
    $effectiveConfigPath = $null
    $releaseRecovery = $null
    $moduleProvenancePath = $null
    $moduleSignedProvenancePath = $null
    $createdProvenance = @()
    $sourceDirty = $true
    $receiptInitialized = $false
    $toolSnapshotRoot = $null
    $toolBuildRoot = $null
    $savedMsBuildDisableNodeReuse = $null
    $savedDotNetCliUseMsBuildServer = $null
    $dotNetLifetimeConfigured = $false
    $preserveSuccessfulReceipt = $false
    $preserveFailedReleaseReceipt = $false

    try {
        if ($Operation -ne 'PrepareMetadata' -and -not $IsWindows) {
            throw 'This signed public release must run on Windows because it uses the Windows certificate store.'
        }

        if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
            $ConfigPath = Join-Path $repositoryRoot 'Build\release.json'
        }
        $ConfigPath = (Resolve-Path -LiteralPath $ConfigPath).Path
        if ([IO.Path]::GetFileName($ConfigPath) -match '^\.release\.authorized\.') {
            throw 'ConfigPath must identify a caller-owned source configuration, not a generated authorized configuration.'
        }
        $retainedCheckoutConfigPath = Join-Path `
            (Split-Path -Parent $ConfigPath) `
            ".release.authorized.$Version.$($ExpectedCommit.ToLowerInvariant()).json"
        . (Join-Path $PSScriptRoot 'New-PowerForgeReleaseEvidenceWorkspace.ps1')
        $effectiveConfigDirectory = New-PowerForgeReleaseEvidenceWorkspace -RepositoryRoot $repositoryRoot
        $effectiveConfigPath = Join-Path $effectiveConfigDirectory ".release.authorized.$Version.$($ExpectedCommit.ToLowerInvariant()).json"

        $source = Get-PowerForgePublicReleaseConfiguration -ConfigPath $ConfigPath -RepositoryRoot $repositoryRoot
        $explicitInputPaths = $source.SourceInputs
        $moduleDirectory = Split-Path -Parent $source.ModuleManifest
        $moduleProvenancePath = Join-Path $moduleDirectory 'PowerForge.ReleaseProvenance.json'
        $moduleSignedProvenancePath = Join-Path $moduleDirectory 'PowerForge.ReleaseProvenance.psd1'
        $generatedProvenancePaths = @(if ($Operation -eq 'Publish') {
            $moduleProvenancePath
            $moduleSignedProvenancePath
        })
        $sourceState = Get-PowerForgeReleaseSourceState `
            -RepositoryRoot $repositoryRoot `
            -GeneratedProvenancePath $generatedProvenancePaths `
            -ReceiptPath $ReceiptPath `
            -GeneratedConfigurationPath $retainedCheckoutConfigPath `
            -ExplicitInputPath $explicitInputPaths
        $sourceDirty = [bool] $sourceState.SourceDirty
        if ($sourceDirty) {
            throw "The release checkout must start clean. Tracked or untracked changes: $(@($sourceState.Changes) -join ', ')"
        }

        if ($separateReleaseSource) {
            $toolState = Get-PowerForgeReleaseSourceState `
                -RepositoryRoot $toolRepositoryRoot `
                -GeneratedProvenancePath @() `
                -ReceiptPath $ReceiptPath
            if ([bool] $toolState.SourceDirty) {
                throw "The PowerForge tool checkout must start clean. Tracked or untracked changes: $(@($toolState.Changes) -join ', ')"
            }
        }

        Initialize-PowerForgePublicReleaseReceipt -ReceiptPath $ReceiptPath `
            -WrapperFailureReceiptPath $wrapperFailureReceiptPath -RepositoryRoot $repositoryRoot
        $receiptInitialized = $true

        $actualCommit = (& git -C $repositoryRoot rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $actualCommit -ine $ExpectedCommit) {
            throw "Expected release commit '$ExpectedCommit', received '$actualCommit'."
        }
        $actualToolCommit = if ($separateReleaseSource) {
            (& git -C $toolRepositoryRoot rev-parse HEAD).Trim()
        } else {
            $actualCommit
        }
        if ($LASTEXITCODE -ne 0 -or $actualToolCommit -ine $ExpectedToolCommit) {
            throw "Expected PowerForge tool commit '$ExpectedToolCommit', received '$actualToolCommit'."
        }
        $toolSnapshotRoot = New-PowerForgeReleaseToolSnapshot `
            -RepositoryRoot $toolRepositoryRoot `
            -Commit $actualToolCommit
        $toolBuildRoot = Join-Path $toolSnapshotRoot 'Build'

        $releaseConfig = $source.Configuration
        . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Set-PowerForgeReleaseGitHubEnvironment.ps1')
        $releaseConfig = Set-PowerForgeReleaseGitHubEnvironment `
            -ReleaseConfig $releaseConfig `
            -EnvironmentVariable $GitHubTokenEnvironmentVariable
        . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Set-PowerForgeAuthorizedReleaseVersion.ps1')
        $releaseConfig = Set-PowerForgeAuthorizedReleaseVersion `
            -ReleaseConfig $releaseConfig `
            -Version $Version `
            -DisableVersionUpdates:($Operation -eq 'Publish')
        . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Resolve-PowerForgeEffectiveConfigurationReferences.ps1')
        $releaseConfig = Resolve-PowerForgeEffectiveConfigurationReferences `
            -ReleaseConfig $releaseConfig `
            -SourceConfigurationPath $ConfigPath `
            -EvidenceDirectory $effectiveConfigDirectory
        . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Set-PowerForgeAuthorizedReleaseCommitish.ps1')
        $releaseConfig = Set-PowerForgeAuthorizedReleaseCommitish `
            -ReleaseConfig $releaseConfig `
            -Operation $Operation `
            -ExpectedCommit $ExpectedCommit
        $certificateThumbprint = $null
        $certificate = $null
        if ($Operation -ne 'PrepareMetadata') {
            $moduleConfig = Get-Content -Raw -LiteralPath $source.ModuleConfig | ConvertFrom-Json -Depth 100
            $certificate = Get-PowerForgePublicReleaseSigningCertificate -ReleaseConfig $releaseConfig `
                -ReleaseConfigPath $ConfigPath -ModuleConfig $moduleConfig -ModuleConfigPath $source.ModuleConfig
            $certificateThumbprint = [string] $releaseConfig.Packages.CertificateThumbprint
        }
        if ($Operation -eq 'Publish') {
            $toolPrivateRoot = Join-Path $toolBuildRoot 'Private'
            . (Join-Path $toolPrivateRoot 'Assert-PowerForgeCommittedReleaseVersion.ps1')
            $projectPaths = @(Get-PowerForgeReleaseProjectPaths -ReleaseConfig $releaseConfig -RepositoryRoot $source.PackageRoot -RequireTracked)
            Assert-PowerForgeCommittedReleaseVersion -RepositoryRoot $source.PackageRoot -Version $Version `
                -ReleaseConfig $releaseConfig -ManifestPath $source.ModuleManifest -ProjectPaths $projectPaths
            $projectSourceState = Get-PowerForgeReleaseSourceState -RepositoryRoot $repositoryRoot `
                -GeneratedProvenancePath $generatedProvenancePaths -ReceiptPath $ReceiptPath `
                -GeneratedConfigurationPath $retainedCheckoutConfigPath -ExplicitInputPath $projectPaths
            if ($projectSourceState.SourceDirty) {
                throw "Release projects must belong to the clean release checkout. Changes: $(@($projectSourceState.Changes) -join ', ')"
            }
            $explicitInputPaths += $projectPaths

            $gitHubToken = Get-PowerForgePublicReleaseGitHubToken -GitHub $releaseConfig.GitHub -ReleaseConfigPath $ConfigPath
            $packageIds = Get-PowerForgeReleasePackageIds `
                -ReleaseConfig $releaseConfig `
                -RepositoryRoot $source.PackageRoot `
                -ProjectPaths $projectPaths
            . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Enable-PowerForgeVerifiedGitHubReleaseRecovery.ps1')
            $releaseRecovery = Enable-PowerForgeVerifiedGitHubReleaseRecovery `
                -ReleaseConfig $releaseConfig `
                -Version $Version `
                -ExpectedCommit $ExpectedCommit `
                -Token $gitHubToken `
                -PackageIds $packageIds `
                -NuGetSource ([string] $releaseConfig.Packages.PublishSource) `
                -ModuleName ([string] $releaseConfig.Module.ModuleName)

            $expectedConfirmation = if ($separateReleaseSource) {
                "publish:$Version`:$ExpectedCommit`:tool:$ExpectedToolCommit"
            } else {
                "publish:$Version`:$ExpectedCommit"
            }
            if ($Confirm -cne $expectedConfirmation) {
                throw "Publish confirmation must exactly equal '$expectedConfirmation'."
            }

            $createdProvenance = @(Write-PowerForgePublicReleaseProvenance `
                -ProvenancePath $moduleProvenancePath `
                -SignedProvenancePath $moduleSignedProvenancePath `
                -ReleaseConfig $releaseConfig -Version $Version -ExpectedCommit $ExpectedCommit -SourceDirty $sourceDirty)
        }

        New-Item -ItemType Directory -Path $effectiveConfigDirectory -Force | Out-Null
        $releaseConfig | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $effectiveConfigPath -Encoding utf8
        $effectiveConfigSha256 = (Get-FileHash -LiteralPath $effectiveConfigPath -Algorithm SHA256).Hash.ToLowerInvariant()

        $savedMsBuildDisableNodeReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE', 'Process')
        $savedDotNetCliUseMsBuildServer = [Environment]::GetEnvironmentVariable('DOTNET_CLI_USE_MSBUILD_SERVER', 'Process')
        [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE', '1', 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_CLI_USE_MSBUILD_SERVER', '0', 'Process')
        $dotNetLifetimeConfigured = $true

        Restore-PowerForgeReleaseTool -ToolSnapshotRoot $toolSnapshotRoot

        $releaseStage = 'Build'
        $buildProcess = Invoke-PowerForgeReleaseToolBuild `
            -ToolSnapshotRoot $toolSnapshotRoot -Operation $Operation -Version $Version `
            -ConfigPath $ConfigPath -EffectiveConfigPath $effectiveConfigPath -RepositoryRoot $repositoryRoot `
            -ExpectedCommit $ExpectedCommit -ExplicitInputPaths $explicitInputPaths
        $exitCode = $buildProcess.ExitCode
        $json = $buildProcess.Receipt
        $releaseOutput = @($json, $buildProcess.StdOut, $buildProcess.StdErr) -join [Environment]::NewLine
        $nativeReceipt = $null
        try {
            $nativeReceipt = $json | ConvertFrom-Json -Depth 100
        } catch {
            # The wrapper failure receipt records malformed or incomplete child output.
        }
        if ($null -ne $nativeReceipt -and $nativeReceipt.Success -is [bool]) {
            $json | Set-Content -LiteralPath $ReceiptPath -Encoding utf8
            $preserveSuccessfulReceipt = $nativeReceipt.Success
            $preserveFailedReleaseReceipt = $nativeReceipt.Success -eq $false -and
                $null -ne $nativeReceipt.PSObject.Properties['ReleaseAssetEntries']
        }
        if ($exitCode -ne 0) {
            if ($null -ne $nativeReceipt -and $null -ne $nativeReceipt.PSObject.Properties['ErrorMessage'] -and
                ![string]::IsNullOrWhiteSpace([string] $nativeReceipt.ErrorMessage)) {
                throw "PowerForge $Operation failed with exit code ${exitCode}. $($nativeReceipt.ErrorMessage)"
            }
            throw "PowerForge $Operation failed with exit code $exitCode. Receipt: $ReceiptPath"
        }

        if ($null -eq $nativeReceipt -or $nativeReceipt.Success -isnot [bool]) {
            throw "PowerForge $Operation did not return a valid JSON receipt. Receipt: $ReceiptPath"
        }
        if (!$nativeReceipt.Success) {
            throw "PowerForge $Operation failed: $($nativeReceipt.ErrorMessage)"
        }
        . (Join-Path (Join-Path $toolBuildRoot 'Private') 'Set-PowerForgePublicReleaseAuthorizationReceipt.ps1')
        Set-PowerForgePublicReleaseAuthorizationReceipt `
            -ReceiptPath $ReceiptPath `
            -ReleaseCommit $actualCommit `
            -ToolCommit $actualToolCommit `
            -ReleaseSourceRoot $repositoryRoot `
            -EffectiveConfigPath $effectiveConfigPath `
            -EffectiveConfigSha256 $effectiveConfigSha256

        [pscustomobject]@{
            Success               = $true
            Operation             = $Operation
            Version               = $Version
            Commit                = $actualCommit
            ToolCommit            = $actualToolCommit
            ReleaseSourceRoot     = $repositoryRoot
            CertificateThumbprint = $certificateThumbprint
            CertificateExpiresUtc = if ($null -ne $certificate) { $certificate.NotAfter.ToUniversalTime() } else { $null }
            GitHubRecovery         = $releaseRecovery
            EffectiveConfigPath    = $effectiveConfigPath
            EffectiveConfigSha256  = $effectiveConfigSha256
            ReceiptPath           = $ReceiptPath
        }
    } catch {
        $outputTail = $releaseOutput
        if ($null -ne $outputTail -and $outputTail.Length -gt 20000) {
            $outputTail = $outputTail.Substring($outputTail.Length - 20000)
        }
        if ($receiptInitialized) {
            $failureReceiptPath = if ($preserveSuccessfulReceipt -or $preserveFailedReleaseReceipt) {
                $wrapperFailureReceiptPath
            } else {
                $ReceiptPath
            }
            $failureReceiptDirectory = Split-Path -Parent $failureReceiptPath
            New-Item -ItemType Directory -Path $failureReceiptDirectory -Force | Out-Null
            [pscustomobject]@{
                Success        = $false
                Status         = 'Failed'
                Stage          = $releaseStage
                Operation      = $Operation
                Version        = $Version
                ExpectedCommit = $ExpectedCommit
                ActualCommit   = $actualCommit
                ExpectedToolCommit = $ExpectedToolCommit
                ActualToolCommit = $actualToolCommit
                ReleaseSourceRoot = $repositoryRoot
                EffectiveConfigPath = $effectiveConfigPath
                ErrorMessage   = $_.Exception.Message
                OutputTail     = $outputTail
                SuccessfulReleaseReceiptPath = if ($preserveSuccessfulReceipt) { $ReceiptPath } else { $null }
                FailedReleaseReceiptPath = if ($preserveFailedReleaseReceipt) { $ReceiptPath } else { $null }
                FailedAtUtc    = [DateTime]::UtcNow
            } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $failureReceiptPath -Encoding utf8
            if ($preserveSuccessfulReceipt) {
                Write-Warning "The successful release receipt was preserved at '$ReceiptPath'. Wrapper failure details were written to '$failureReceiptPath'."
            }
        }
        throw
    } finally {
        foreach ($path in $createdProvenance) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
        if (-not [string]::IsNullOrWhiteSpace($toolSnapshotRoot) -and
            (Test-Path -LiteralPath $toolSnapshotRoot)) {
            Remove-PowerForgeReleaseToolSnapshot -Path $toolSnapshotRoot
        }
        if ($dotNetLifetimeConfigured) {
            [Environment]::SetEnvironmentVariable(
                'MSBUILDDISABLENODEREUSE',
                $savedMsBuildDisableNodeReuse,
                'Process')
            [Environment]::SetEnvironmentVariable(
                'DOTNET_CLI_USE_MSBUILD_SERVER',
                $savedDotNetCliUseMsBuildServer,
                'Process')
        }
    }
}
