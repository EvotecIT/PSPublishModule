[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^(?:[0-9a-f]{40}|[0-9a-f]{64})$')][string] $SourceSha,
    [Parameter(Mandatory)][string] $Branch
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (!$env:GITHUB_TOKEN -or !$env:GITHUB_OUTPUT) {
    throw 'Pages deployment ordering requires a GitHub token and workflow output file.'
}

$api = "$($env:GITHUB_API_URL.TrimEnd('/'))/repos/$env:GITHUB_REPOSITORY"
$server = $env:GITHUB_SERVER_URL.TrimEnd('/')
$jobUrl = '^' + [Regex]::Escape("$server/$env:GITHUB_REPOSITORY") + '/actions/runs/(?<run>\d+)/job/(?<job>\d+)$'
$headers = @{
    Accept = 'application/vnd.github+json'
    Authorization = "Bearer $env:GITHUB_TOKEN"
    'X-GitHub-Api-Version' = '2022-11-28'
}

function Read-GitHub([string] $Path) {
    Invoke-RestMethod -Uri "$api/$Path" -Headers $headers -TimeoutSec 15 -MaximumRetryCount 2
}

$page = 1
do {
    [object[]] $deployments = Read-GitHub "deployments?environment=github-pages&per_page=30&page=$page"
    foreach ($deployment in $deployments) {
        [object[]] $statuses = Read-GitHub "deployments/$($deployment.id)/statuses?per_page=100"
        $published = $statuses | Where-Object {
            $_.state -eq 'success' -and $_.environment_url -match '^https?://' -and $_.log_url -match $jobUrl
        } | Select-Object -First 1
        if ($null -eq $published) { continue }
        if ($deployment.ref -ne $Branch) { return }

        $publishedSha = [string]$deployment.sha
        if ($publishedSha -notmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$') {
            throw 'The last successful Pages deployment has no valid commit SHA.'
        }
        if ($publishedSha -eq $SourceSha) { return }

        # Pages records the event SHA. Require proof that this publisher checked that its build used that SHA.
        $receipt = [Regex]::Match($published.log_url, $jobUrl, 'IgnoreCase')
        $jobId = $receipt.Groups['job'].Value
        try {
            $job = Read-GitHub "actions/jobs/$jobId"
        } catch [Microsoft.PowerShell.Commands.HttpResponseException] {
            if ($_.Exception.Response.StatusCode -ne [Net.HttpStatusCode]::NotFound) { throw }
            Write-Host 'The latest Pages deployment has no retained publisher job. Its source cannot order this publish.'
            return
        }
        $sourceProof = $job.steps | Where-Object {
            $_.name -eq 'Verify Pages publish order for the event commit' -and $_.conclusion -eq 'success'
        } | Select-Object -First 1
        if ([string]$job.run_id -ne $receipt.Groups['run'].Value -or $null -eq $sourceProof) {
            return
        }

        $comparison = Read-GitHub "compare/$SourceSha...${publishedSha}?per_page=1"
        if ($comparison.status -eq 'ahead') {
            Write-Host "Skipping Pages publish for $SourceSha because its descendant $publishedSha is already deployed."
            'superseded=true' >> $env:GITHUB_OUTPUT
        } elseif ($comparison.status -notin 'behind', 'diverged', 'identical') {
            throw 'GitHub did not return a recognized commit comparison for the Pages deployment.'
        }
        return
    }
    $page++
} while ($deployments.Count -eq 30)
