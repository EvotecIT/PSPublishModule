param($Name = 'main')
$outer = 'outer'; $script:own = 'main'
function Show-Own { "own $script:own, $outer" }

'-- dot-sourced files'
. $PSScriptRoot/Scripts/helper.ps1 -Name given
"$Name, $shared, $viaScript, $($args.Count), $($MyInvocation.InvocationName -eq '.')"
Get-Helped; Get-Nested; [Base]::new().Hello()
foreach ($file in Get-ChildItem "$PSScriptRoot/Scripts/parts" -Filter *.ps1) { . $file.FullName }
Get-PartA; Get-PartB; $loaded

'-- called files'
& "$PSScriptRoot/Scripts/child.ps1" -Number 2
"$LASTEXITCODE, $own, $outer"
$child = Join-Path $PSScriptRoot 'Scripts/child.ps1'
1, 2 | & $child -Number 3 | Select-Object -First 3
$result = & $child 4; $result.Count; $LASTEXITCODE
try { & $child 9 } catch { "caught $_" }
& $child 5 > $null; $LASTEXITCODE

'-- dot-sourced code'
. { $dotted = 1; "args $args" } 5; $dotted
$block = { $dotted = 2; $args[0] }; . $block 6; $dotted; & $block 7
function Set-It { $fromFunction = 'set' }; . Set-It; $fromFunction
function Test-Inside { . { $inner = 'here' }; $inner }; Test-Inside; $null -eq $inner
