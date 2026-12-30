$place = Join-Path ([System.IO.Path]::GetTempPath()) "redirection-$PID"
$null = New-Item -ItemType Directory $place
function Show([string]$Path) { foreach ($line in Get-Content $Path) { "  [$line]" } }
function Talk {
    [CmdletBinding()] param()
    'result'
    Write-Warning 'careful'
    Write-Verbose 'details' -Verbose
    Write-Host 'shown' -NoNewline
    Write-Host 'again'
    Write-Information 'known'
    Get-Item "$place/missing" -ErrorAction Continue
}
'-- files'
'text' > "$place/a.txt"; 'more' >> "$place/a.txt"; Show "$place/a.txt"
1..3 > "$place/a.txt"; Show "$place/a.txt"
[pscustomobject]@{ Name = 'x'; Size = 1 } > "$place/a.txt"; Show "$place/a.txt"
$null > "$place/a.txt"; (Get-Item "$place/a.txt").Length
Get-ChildItem $place | ForEach-Object Name > "$place/b.txt"; Show "$place/b.txt"

'-- one stream each'
Talk 2> $null 3> "$place/w.txt" 4> "$place/v.txt" 6> "$place/i.txt"
foreach ($name in 'w', 'v', 'i') { $name; Show "$place/$name.txt" }

'-- merged'
$all = Talk 2>&1 3>&1 4>&1 6>&1
foreach ($item in $all) { if ($item -is [string]) { "string $item" } elseif ($item -isnot [System.Management.Automation.ErrorRecord]) { "$($item.GetType().Name) $item" } else { 'error' } }
($all | Where-Object { $_ -is [System.Management.Automation.WarningRecord] }).Message
Talk 2> $null 3>&1 4>&1 6>&1
Talk *> $null
$silent = Talk 2> $null 3> $null 4> $null 6> $null; "only $silent"
Talk 3>&1 2> $null 4> $null 6> $null | ForEach-Object { "<$_>" }

'-- errors in a file'
& { Write-Error 'first'; 'kept'; 1 / 0; 'last' } 2> $null
$failed = & { Write-Error 'first'; 1 / 0; 'last' } 2>&1; $failed.Count; "$failed"
try { & { throw 'stop' } 2> $null } catch { "caught $_" }
try { 'x' > "$place/none/a.txt" } catch { 'no folder' }

'-- order and pipelines'
& { Write-Warning 'inside'; 1; 2; 3 } 3> "$place/o.txt" | Select-Object -First 2; Show "$place/o.txt"
1..3 | ForEach-Object { Write-Warning "w$_"; $_ } 3>&1 | ForEach-Object { "[$_]" }
function Outer { Talk 3>&1; Write-Warning 'outer' }
Outer 2> $null 3> $null 4> $null 6> $null | ForEach-Object { "$_" }
(Talk 2> $null 6> $null 4> $null 3> $null).ToUpper()
$name = 'dynamic'; 'abc' > "$place/$name.log"; Test-Path "$place/dynamic.log"
Remove-Item $place -Recurse -Force
