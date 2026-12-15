# Inventory is independent of the loader. Files may include tests and examples
# that are never imported. Never execute, dot-source or resolve package code.
function Get-CompatibilitySourceInventory {
    param([Parameter(Mandatory)] [string] $Root, [switch] $IncludeDefinition)

    $files = @(Get-ChildItem -LiteralPath $Root -File -Recurse -Force |
        Where-Object Extension -in '.ps1','.psm1' | Sort-Object FullName)
    $invalid = [Collections.Generic.List[string]]::new()
    $functions = @(foreach ($file in $files) {
        $relative = $file.FullName.Substring($Root.TrimEnd('/','\').Length + 1).Replace('\','/')
        $tokens = $errors = $null
        $tree = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
        if ($errors.Count) { $invalid.Add($relative); continue }
        foreach ($definition in $tree.FindAll({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
                $node.Parent -is [System.Management.Automation.Language.NamedBlockAst] -and
                $node.Parent.Parent -eq $tree
        }, $false)) {
            $body = $definition.Body
            $calls = @($body.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.CommandAst]
            }, $false) | ForEach-Object {
                $name = $_.GetCommandName()
                if ($name) { $name } else { '<dynamic>' }
            } | Sort-Object -Unique)
            $record = [ordered]@{
                file = $relative; line = $definition.Extent.StartLineNumber; name = $definition.Name
                category = Get-CompatibilitySourceCategory $relative
                processBlock = $null -ne $body.ProcessBlock
                beginBlock = $null -ne $body.BeginBlock
                commands = $calls
            }
            if ($IncludeDefinition) { $record.definition = $definition.Extent.Text }
            $record
        }
    })
    [ordered]@{
        files = $files.Count; parseFailures = $invalid.ToArray()
        topLevelFunctions = $functions.Count; functions = $functions
    }
}

function Get-CompatibilitySourceCategory {
    param([string] $RelativePath)
    if ($RelativePath -match '(^|/)(tests?|specs?|fixtures?)/|\.(tests?|spec)\.ps1$') { return 'Test' }
    if ($RelativePath -match '(^|/)(examples?|samples?|demos?)/') { return 'Example' }
    if ($RelativePath -match '(^|/)(private|internal)/') { return 'Private' }
    if ($RelativePath -match '(^|/)public/') { return 'Public' }
    if ($RelativePath -match '\.psm1$') { return 'Module' }
    return 'Other'
}

function Get-IsolatedFunctionSummary {
    param([AllowEmptyCollection()] [object[]] $Rows)
    $Rows | Group-Object { $_.category }, { $_.status } | Sort-Object Name | ForEach-Object {
        [ordered]@{ category = $_.Group[0].category; status = $_.Group[0].status; count = $_.Count }
    }
}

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
