. (Join-Path $PSScriptRoot 'Test-PowerForgeTrackedReleaseReceipt.ps1')

function Get-PowerForgePublicReleaseReceiptPaths {
    param(
        [string] $ReceiptPath,
        [string] $RepositoryRoot,
        [string] $ToolRepositoryRoot,
        [bool] $SeparateReleaseSource,
        [string] $Version,
        [string] $ExpectedCommit,
        [string] $ExpectedToolCommit
    )

    if ([string]::IsNullOrWhiteSpace($ReceiptPath)) {
        $ReceiptPath = Join-Path ([IO.Path]::GetTempPath()) 'PowerForge.PublicRelease\powerforge-public-release.json'
    }
    $ReceiptPath = [IO.Path]::GetFullPath($ReceiptPath)
    $wrapperFailureReceiptPath = Join-Path `
        (Join-Path ([IO.Path]::GetTempPath()) 'PowerForge.PublicRelease') `
        "powerforge-public-release.$Version.$($ExpectedCommit.ToLowerInvariant()).$($ExpectedToolCommit.ToLowerInvariant()).wrapper-failure.json"
    $releaseReceiptRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'release-receipts'))
    $repositoryUri = [Uri] ($repositoryRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar)
    $toolRepositoryUri = [Uri] ($toolRepositoryRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar)
    $releaseReceiptUri = [Uri] ($releaseReceiptRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar)
    $receiptUri = [Uri] $ReceiptPath
    if ($repositoryUri.IsBaseOf($receiptUri) -and -not $releaseReceiptUri.IsBaseOf($receiptUri)) {
        throw 'ReceiptPath must stay outside the release checkout or under its dedicated release-receipts directory.'
    }
    if ($separateReleaseSource -and $toolRepositoryUri.IsBaseOf($receiptUri)) {
        throw 'ReceiptPath must stay outside the PowerForge tool checkout when ReleaseSourceRoot is separate.'
    }
    [pscustomobject]@{
        Path = $ReceiptPath
        WrapperFailurePath = $wrapperFailureReceiptPath
    }
}

function Initialize-PowerForgePublicReleaseReceipt {
    param([string] $ReceiptPath, [string] $WrapperFailureReceiptPath, [string] $RepositoryRoot)

    $receiptIsTracked = Test-PowerForgeTrackedReleaseReceipt `
        -RepositoryRoot $repositoryRoot `
        -ReceiptPath $ReceiptPath
    if ($receiptIsTracked) {
        throw 'ReceiptPath must not identify a tracked repository file.'
    }
    if (Test-Path -LiteralPath $ReceiptPath) {
        Remove-Item -LiteralPath $ReceiptPath -Force
    }
    if (Test-Path -LiteralPath $wrapperFailureReceiptPath) {
        Remove-Item -LiteralPath $wrapperFailureReceiptPath -Force
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $ReceiptPath) -Force | Out-Null
}
