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
$comparison = if ($env:OS -eq 'Windows_NT') { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
foreach ($root in @($toolRoot, $sourceRoot)) {
    $top = & git --no-replace-objects -C $root rev-parse --show-toplevel
    if ($LASTEXITCODE -ne 0 -or ![string]::Equals([IO.Path]::GetFullPath($top), $root, $comparison)) {
        throw "Release source and tool paths must identify exact Git top-level directories: $root"
    }
}
$separateSource = ![string]::Equals($sourceRoot, $toolRoot, $comparison)
$expectedTool = if ($ExpectedToolCommit) { $ExpectedToolCommit } else { $ExpectedCommit }
$request = @{
    GuardedOperation = $Operation
    SourceRepositoryRoot = $sourceRoot
    ExpectedSourceRevision = $ExpectedCommit
    ReleaseVersion = $Version
    NoInteractive = $true
}
if ($separateSource -and $ExpectedToolCommit) { $request.ExpectedToolRevision = $ExpectedToolCommit }
if ($Confirm) { $request.PublishConfirmation = $Confirm }
if ($GitHubTokenEnvironmentVariable) { $request.GitHubTokenEnvironmentVariable = $GitHubTokenEnvironmentVariable }
if ($ReceiptPath) {
    $request.ReceiptPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReceiptPath)
    $separator = [IO.Path]::DirectorySeparatorChar
    $toolPrefix = $toolRoot.TrimEnd([char[]] @('/', '\')) + $separator
    $sourcePrefix = $sourceRoot.TrimEnd([char[]] @('/', '\')) + $separator
    if ($separateSource -and $request.ReceiptPath.StartsWith($toolPrefix, $comparison)) {
        throw 'ReceiptPath must stay outside the PowerForge tool checkout when ReleaseSourceRoot is separate.'
    }
    if ($request.ReceiptPath.StartsWith($sourcePrefix, $comparison)) {
        $relative = $request.ReceiptPath.Substring($sourcePrefix.Length).Replace('\', '/')
        if (!$relative.StartsWith('release-receipts/', $comparison)) {
            throw 'ReceiptPath must stay outside the release checkout or under its dedicated release-receipts directory.'
        }
        $tracked = & git --no-replace-objects -C $sourceRoot ls-files -- ":(literal)$relative"
        if ($LASTEXITCODE -ne 0 -or $tracked) { throw 'ReceiptPath must not identify a tracked repository file.' }
    }
    for ($path = $request.ReceiptPath; $path; $path = [IO.Path]::GetDirectoryName($path)) {
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "ReceiptPath must not traverse a symbolic link or junction: $path"
        }
    }
    if ([IO.Directory]::Exists($request.ReceiptPath)) { throw 'ReceiptPath must identify a file.' }
}

$snapshot = Join-Path ([IO.Path]::GetTempPath()) "PowerForge/ReleaseTool/$([Guid]::NewGuid().ToString('N'))"
$archive = "$snapshot.zip"
$engineReadyPath = Join-Path $snapshot 'guarded-release-engine-ready'
$savedNodeReuse = $env:MSBUILDDISABLENODEREUSE
$savedBuildServer = $env:DOTNET_CLI_USE_MSBUILD_SERVER
try {
    if ($separateSource -and !$ExpectedToolCommit) {
        throw 'ExpectedToolCommit is required when ReleaseSourceRoot differs from the PowerForge tool checkout.'
    }
    if (!$separateSource -and $ExpectedToolCommit -and $ExpectedToolCommit -ine $ExpectedCommit) {
        throw 'ExpectedToolCommit must match ExpectedCommit when both use the same checkout.'
    }
    $toolCommit = & git --no-replace-objects -C $toolRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $toolCommit -ine $expectedTool) {
        throw "Expected PowerForge tool commit '$expectedTool', received '$toolCommit'."
    }
    if ($separateSource) {
        $toolStatus = @(& git --no-replace-objects -C $toolRoot status --porcelain=v1 --untracked-files=all)
        if ($LASTEXITCODE -ne 0) { throw 'Unable to read the Git status of the PowerForge tool checkout.' }
        if ($toolStatus.Count -gt 0) {
            # The tool is built from a snapshot of the expected commit, so local changes are not part of it.
            $listed = @($toolStatus | Select-Object -First 20 | ForEach-Object { $_.Substring(3) }) -join ', '
            $more = if ($toolStatus.Count -gt 20) { " (+$($toolStatus.Count - 20) more)" } else { '' }
            Write-Warning "The PowerForge tool checkout has $($toolStatus.Count) uncommitted or untracked change(s); the tool is built from commit $toolCommit without them. Changed paths: $listed$more."
        }
        $sourceCommit = & git --no-replace-objects -C $sourceRoot rev-parse HEAD
        if ($LASTEXITCODE -ne 0 -or $sourceCommit -ine $ExpectedCommit) {
            throw "Expected release commit '$ExpectedCommit', received '$sourceCommit'."
        }
    }
    $request.ConfigPath = if ($ConfigPath) { (Resolve-Path -LiteralPath $ConfigPath).Path } else { Join-Path $sourceRoot 'Build/release.json' }
    New-Item -ItemType Directory -Path $snapshot -Force | Out-Null
    & git --no-replace-objects -C $toolRoot archive --format=zip --output=$archive $toolCommit
    if ($LASTEXITCODE -ne 0) { throw 'Unable to create the pinned PowerForge tool snapshot.' }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $snapshot)
    Push-Location -LiteralPath $snapshot
    try {
        $env:MSBUILDDISABLENODEREUSE = '1'
        $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
        $project = Join-Path $snapshot 'PSPublishModule/PSPublishModule.csproj'
        $output = & dotnet build $project -c Release -f net10.0 --nologo --verbosity quiet "-p:SourceRevisionId=$toolCommit" 2>&1
        if ($LASTEXITCODE -ne 0) { throw "PowerForge tool bootstrap failed.`n$($output | Out-String)" }
        $request.ModuleHostPath = Join-Path $snapshot 'PSPublishModule/bin/Release/net10.0/PSPublishModule.dll'
        $requestPath = Join-Path $snapshot 'guarded-release-request.clixml'
        $request | Export-Clixml -LiteralPath $requestPath
        $runner = Join-Path $snapshot 'Build/Private/Invoke-PowerForgePublicReleaseBuild.ps1'
        $resultPath = Join-Path $snapshot 'guarded-release-result.clixml'
        & $powerShell -NoProfile -NonInteractive -File $runner -RequestPath $requestPath -ResultPath $resultPath -EngineReadyPath $engineReadyPath |
            ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { throw "PowerForge $Operation failed (exit code $LASTEXITCODE)." }
        Import-Clixml -LiteralPath $resultPath
    } finally {
        Pop-Location
    }
} catch {
    if ($request.ContainsKey('ReceiptPath') -and ![IO.File]::Exists($engineReadyPath)) {
        $failure = $_
        $receipt = $request.ReceiptPath
        $priorReceipt = [IO.File]::Exists($receipt)
        if ($priorReceipt) {
            $receipt = Join-Path ([IO.Path]::GetTempPath()) "PowerForge.PublicRelease/bootstrap-$([Guid]::NewGuid().ToString('N')).json"
        }
        $candidate = "$receipt.$([Guid]::NewGuid().ToString('N')).tmp"
        try {
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($receipt))
            $result = @{
                Success = $false
                Status = 'Failed'
                Stage = 'Preflight'
                Operation = $Operation
                Version = $Version
                ExpectedCommit = $ExpectedCommit
                ErrorMessage = $failure.Exception.Message
            } | ConvertTo-Json
            [IO.File]::WriteAllText($candidate, $result)
            [IO.File]::Move($candidate, $receipt)
            if ($priorReceipt) { Write-Warning "The prior release receipt was preserved. Bootstrap failure evidence: $receipt" }
        } catch { Write-Warning "Release bootstrap failed and could not write its receipt '$receipt': $_" }
        finally { if ([IO.File]::Exists($candidate)) { [IO.File]::Delete($candidate) } }
    }
    throw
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
