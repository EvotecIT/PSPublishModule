function Get-CompatibilityFunctionCoverage {
    param($Explanation)
    $functions = @($Explanation.files | ForEach-Object { $_.units } | Where-Object kind -eq Function)
    [ordered]@{
        total = $functions.Count
        emitted = @($functions | Where-Object emitted -eq $true).Count
        runtimeRouted = @($functions | Where-Object decision -eq RuntimeFallback).Count
        retainedSource = @($functions | Where-Object retainedHostedSource -eq $true).Count
        rejected = @($functions | Where-Object decision -eq Rejected).Count
    }
}

# A diagnostic set describes the current check. Later phases may expose additional blockers.
function Get-CompatibilityBlockers {
    param([Parameter(Mandatory)] [object[]] $Rows)

    foreach ($lane in ($Rows | Group-Object kind,mode,resources | Sort-Object Name)) {
        $first = $lane.Group[0]
        $planned = @($lane.Group | Where-Object { $_.status -eq 'Blocked' -and $_.hasPlan })
        $inputs = @(foreach ($row in $planned) {
            $features = @($row.blockers | Where-Object { $_ } | Sort-Object -Unique)
            [pscustomobject]@{
                id = $row.id; features = $features; count = $features.Count
                signature = $features -join ' + '
            }
        })
        $combinations = foreach ($group in ($inputs | Where-Object { $_.count -in 1,2,3 } | Group-Object signature)) {
            $set = $group.Group[0].features
            $covered = foreach ($inputRow in $inputs) {
                if (!$inputRow.count -or $inputRow.count -gt $set.Count) { continue }
                if (!@($inputRow.features | Where-Object { $_ -notin $set }).Count) { $inputRow.id }
            }
            [pscustomobject]@{
                features = $set; signature = $group.Name; exact = @($group.Group.id | Sort-Object)
                covered = @($covered | Sort-Object); coveredCount = @($covered).Count
            }
        }
        $rank = @{ Expression = 'Count'; Descending = $true }
        $frequency = @($inputs | ForEach-Object { $_.features } | Group-Object | Sort-Object -Property $rank,Name)
        [ordered]@{
            kind = $first.kind; mode = $first.mode; resources = $first.resources
            withoutPlan = @($lane.Group | Where-Object { $_.status -eq 'Blocked' -and !$_.hasPlan } |
                Select-Object id,blockers,firstError)
            affected = @($frequency | ForEach-Object { [ordered]@{ feature = $_.Name; inputs = $_.Count } })
            nearest = @($inputs | Sort-Object count,id)
            combinations = @($combinations | Sort-Object -Property @{ Expression = 'coveredCount'; Descending = $true },signature)
            coverage = @($lane.Group | Where-Object { $_.status -ne 'Error' -and $_.hasPlan } |
                Select-Object id,status,functionCoverage)
        }
    }
}
