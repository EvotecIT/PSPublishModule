# Set-StrictMode can be called by its full name or through a variable.
Microsoft.PowerShell.Core\Set-StrictMode -Version Latest
$o = [pscustomobject]@{ A = 1 }
try { $o.Missing; 'none' } catch { 'caught' }

# An error inside $( ) ends only the statement in there. A single expression in @( ) is part of the statement around it.
$ErrorActionPreference = 'SilentlyContinue'
"[$(1/0)] after"
$x = 'a' + $(1/0; 'b'); "x=$x"
$y = @(1; 1/0; 2); "y=$y"
$z = @($null.Missing()); "z=$($z.Count)"
Write-Output "v$(1/0)w" $(1/0) ok
try { "[$(1/0)] no" } catch { 'caught' }
$ErrorActionPreference = 'Continue'

# Aliases find what they stand for when they are called.
function Show-It($X) { "it $X" }
Set-Alias one Show-It; Set-Alias two one; New-Alias -Name rows -Value Measure-Object
two 5; one 6; (1, 2, 3 | rows).Count
