#requires -Version 5.1
<#
.SYNOPSIS
Keeps one GitHub issue in step with the nightly compiler tests.
.DESCRIPTION
Opens the issue at the first failing run, comments when something new fails, and closes
it once every part passes. A part without a result file is reported as a failure.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ResultsPath,
    [Parameter(Mandatory)] [string[]] $Name,
    [Parameter(Mandatory)] [string] $Repository,
    [Parameter(Mandatory)] [string] $RunUrl,
    [Parameter(Mandatory)] [string] $Commit,
    [string] $Assignee
)

$ErrorActionPreference = 'Stop'
$marker = '<!-- powerforge-nightly-compiler-tests -->'
# An issue holds 65,536 characters.
$listLimit = 200
New-Item -ItemType Directory -Path $ResultsPath -Force | Out-Null

function Invoke-GitHub([string[]] $Arguments) {
    $output = & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw "gh $($Arguments[0..1] -join ' ') failed with exit $LASTEXITCODE." }
    $output
}

function Get-ShortHash([string] $Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text)), 0, 5).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Format-Problem([string[]] $Names) {
    $Names | Select-Object -First $listLimit | ForEach-Object { "- ``$_``" }
    if ($Names.Count -gt $listLimit) { "- and $($Names.Count - $listLimit) more, listed in the run" }
}

$problems = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
foreach ($part in $Name) {
    $path = Join-Path $ResultsPath "$part.json"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        [void] $problems.Add("$part stopped before its tests finished")
        continue
    }
    $result = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    foreach ($test in $result.failed) { [void] $problems.Add(($test -replace '^PowerForge\.Tests\.')) }
    foreach ($test in $result.missing) { [void] $problems.Add(($test -replace '^PowerForge\.Tests\.') + ' (no result)') }
    if (-not $result.passed -and $result.failed.Count -eq 0 -and $result.missing.Count -eq 0) {
        [void] $problems.Add("$part failed outside its tests")
    }
}

# Anyone can copy the marker into an issue, so only issues opened by the workflow count.
$pages = Invoke-GitHub @('api', '--paginate', '--slurp', "repos/$Repository/issues?state=open&creator=github-actions%5Bbot%5D&per_page=100") |
    Out-String | ConvertFrom-Json
$issue = @($pages | ForEach-Object { $_ } | Where-Object { -not $_.pull_request -and "$($_.body)".Contains($marker) } | Sort-Object number)[0]

if ($problems.Count -eq 0) {
    if ($issue) {
        Invoke-GitHub @('issue', 'close', "$($issue.number)", '--repo', $Repository, '--comment', "All compiler tests pass again at $Commit. [Run]($RunUrl)")
    }
    Write-Host 'All nightly compiler tests passed.'
    return
}

$names = @($problems)
$body = @(
    $marker
    # Every failure is recorded here, also the ones the list leaves out.
    "<!-- failing: $(@($names | ForEach-Object { Get-ShortHash $_ }) -join ' ') -->"
    "The nightly compiler tests have $($names.Count) failing entries on ``main`` at $Commit. [Run and test results]($RunUrl)"
    ''
    Format-Problem $names
    ''
    'This list is updated after every nightly run, and the issue closes once all of them pass.'
) -join "`n"
$bodyPath = Join-Path $ResultsPath 'issue.md'
Set-Content -LiteralPath $bodyPath -Value $body

if (-not $issue) {
    $create = @('issue', 'create', '--repo', $Repository, '--title', 'Nightly compiler tests are failing', '--body-file', $bodyPath)
    if ($Assignee) { $create += @('--assignee', $Assignee) }
    Invoke-GitHub $create
    return
}

$known = if ("$($issue.body)" -match '<!-- failing: ([0-9a-f ]*) -->') { $Matches[1] -split ' ' }
$new = @($names | Where-Object { (Get-ShortHash $_) -notin $known })
# Editing the description notifies nobody; a comment does. It goes first, so a failed comment is tried again.
if ($new.Count -gt 0) {
    $commentPath = Join-Path $ResultsPath 'comment.md'
    Set-Content -LiteralPath $commentPath -Value ((@("Newly failing at ${Commit}. [Run]($RunUrl)", '') + @(Format-Problem $new)) -join "`n")
    Invoke-GitHub @('issue', 'comment', "$($issue.number)", '--repo', $Repository, '--body-file', $commentPath)
}
Invoke-GitHub @('issue', 'edit', "$($issue.number)", '--repo', $Repository, '--body-file', $bodyPath)
