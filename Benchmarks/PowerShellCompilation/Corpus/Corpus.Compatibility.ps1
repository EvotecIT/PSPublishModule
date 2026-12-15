# Independent check lanes for the unmodified external source packet.
function Get-CompatibilityInputs {
    param($Packet, [string] $Run, [string] $Cache, [switch] $Offline)

    $scripts = @($Packet.sources | ForEach-Object { $_.scripts })
    if ($Packet.schemaVersion -ne 1 -or $scripts.Count -ne 100 -or $Packet.modules.Count -ne 50) {
        throw 'Expected the complete 100-script and 50-module compatibility packet.'
    }
    $inputs = [Collections.Generic.List[object]]::new()
    $extract = Join-Path $Run 'source'
    New-Item -ItemType Directory -Path $extract | Out-Null
    foreach ($source in $Packet.sources + $Packet.modules) {
        $module = $null -ne $source.PSObject.Properties['entryPoint']
        if ($module) {
            Assert-AssessmentWorkloadId $source.id
            $url = "https://cdn.powershellgallery.com/packages/$($source.id).$($source.version).nupkg".ToLowerInvariant()
            $entries = @($source.entryPoint)
        } else {
            $url = $source.url
            $entries = $source.scripts
        }
        $payload = Get-VerifiedCorpusPayload -Uri $url -Sha256 $source.sha256 -CacheRoot $Cache -CacheExtension '.payload' -Label $url -OfflineMode:$Offline
        $root = Join-Path $extract $source.sha256
        if (Test-Path -LiteralPath $root) { throw "Duplicate compatibility archive $url." }
        Expand-VerifiedCorpusArchive -PayloadPath $payload -Target $root -ContainmentRoot $extract -Label $url
        foreach ($entry in $entries) {
            $path = Assert-ContainedPath -Root $root -Path (Join-Path $root $entry) -Label 'Compatibility entry point'
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing entry point $entry." }
            $id = if ($module) { $source.id } else { [IO.Path]::GetFileNameWithoutExtension($path) }
            $inputs.Add([pscustomobject]@{
                id = $id
                kind = if ($module) { 'Module' } else { 'Script' }
                path = $path
                sourceSha256 = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
                archiveSha256 = $source.sha256
            })
        }
    }
    if (@($inputs.id | Sort-Object -Unique).Count -ne 150) { throw 'Duplicate compatibility input name.' }
    return $inputs
}

function Invoke-CompatibilityCheck {
    param($Item, [string] $Cli, [string] $Run, [string] $Profile, [string] $Mode, [string] $Resources)
    $arguments = @($Cli, 'powershell', 'check', $Item.path, '--framework', 'net10.0', '--semantic-profile', $Profile,
        '--mode', $Mode, '--resource-mode', $Resources, '--output', 'json')
    $record = [ordered]@{
        id = $Item.id; kind = $Item.kind; sourceSha256 = $Item.sourceSha256; archiveSha256 = $Item.archiveSha256
        mode = $Mode; resources = $Resources; status = 'Error'; blockers = @()
    }
    try {
        $process = Invoke-OwnedProcess -FileName dotnet -Arguments $arguments -WorkingDirectory $Run
        $record.checkMilliseconds = $process.DurationMilliseconds
        $response = $process.StandardOutput | ConvertFrom-Json
        if ($response.command -cne 'powershell.check' -or $process.ExitCode -notin 0,1 -or $response.success -isnot [bool] -or
            $response.success -ne $response.result.canProceed -or
            $response.exitCode -ne $process.ExitCode -or $response.result.canProceed -isnot [bool] -or
            $response.result.canProceed -ne ($process.ExitCode -eq 0)) { throw 'Invalid compiler check result.' }
        $result = $response.result
        $errors = @($result.diagnostics | Where-Object severity -eq Error)
        if ($result.canProceed -eq ($errors.Count -gt 0)) { throw 'Inconsistent compiler diagnostics.' }
        $record.blockers = @($errors | ForEach-Object {
            if ($_.featureId) { $_.featureId } else { $_.code }
        } | Sort-Object -Unique)
        if ($errors.Count) {
            $record.firstError = $errors[0].message.Replace($Run, '<run>')
        }
        $explanation = Get-CorpusProperty $result 'explanation'
        $record.hasPlan = $null -ne $explanation
        if ($explanation) {
            $record.functionCoverage = Get-CompatibilityFunctionCoverage $explanation
            $record.typedUnits = $explanation.typedUnits
            $record.runtimeFallbackUnits = $explanation.runtimeFallbackUnits
            $record.rejectedUnits = $explanation.rejectedUnits
        }
        $record.status = if ($result.canProceed) { 'Accepted' } else { 'Blocked' }
    } catch {
        $record.error = $_.Exception.Message
    }
    [pscustomobject] $record
}

function Get-CompatibilitySummary {
    param([object[]] $Rows)
    foreach ($group in $Rows | Group-Object kind, mode, resources) {
        $first = $group.Group[0]
        $blocked = @($group.Group | Where-Object status -eq Blocked)
        $counts = @($blocked | ForEach-Object { $_.blockers } | Group-Object | Sort-Object -Property @{ Expression = 'Count'; Descending = $true }, Name)
        [ordered]@{
            kind = $first.kind; mode = $first.mode; resources = $first.resources
            submitted = $group.Count
            accepted = @($group.Group | Where-Object status -eq Accepted).Count
            acceptedWithTypedUnits = @($group.Group | Where-Object { $_.status -eq 'Accepted' -and (Get-CorpusProperty $_ 'typedUnits' 0) -gt 0 }).Count
            blocked = $blocked.Count
            errors = @($group.Group | Where-Object status -eq Error).Count
            blockers = @($counts | ForEach-Object { [ordered]@{ feature = $_.Name; affectedInputs = $_.Count } })
        }
    }
}
