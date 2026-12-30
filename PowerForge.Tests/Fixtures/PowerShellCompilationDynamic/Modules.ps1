# Script modules: loading, exports, private functions, module variables and which variables a function sees.
function T($Name, $Action) { try { $r = & $Action; "$Name => $(($r | ForEach-Object { "$_" }) -join '|')" } catch { "$Name !! $("$_".Split("`n")[0].Trim())" } }
$x = 'script x'; $callervar = 'cv'
T early { Get-Mod }; 'import:'; Import-Module $PSScriptRoot/Modules/Split/Split.psd1 -Force; 'imported'
Get-Mod; gmod 5; Set-Counter; counter; "count=[$Count] script=[$script:Count] hidden=[$Hidden]"
Use-Block { "block x=$x local=[$local] args=$($args.Count)"; $x = 'changed' }; $x
function F { $x = 'in F'; Use-Block { "F block x=$x" }; Show-Scope }; F
Show-Scope; $VerbosePreference = 'Continue'; $ErrorActionPreference = 'Stop'; Show-Scope; $VerbosePreference = 'SilentlyContinue'
T failstop { Test-Fail }; $ErrorActionPreference = 'Continue'; T failcontinue { Test-Fail }
function G { $ErrorActionPreference = 'Stop'; Test-Fail }; T failfunction { G }
function P { $VerbosePreference = 'Continue'; Show-Scope }; P
T helper { Get-Helper }; T thrown { Stop-It }
Test-Default; 1..4 | Test-Pipe; $sum = 5, 6 | Test-Pipe; $sum; (Get-Mod).Length -gt 5
function W { [CmdletBinding(SupportsShouldProcess)] param() Test-Preview }; W -WhatIf; Test-Preview -WhatIf; $WhatIfPreference = $true; Test-Preview; $WhatIfPreference = $false
function Get-Mod { 'mine' }; Get-Mod; Import-Module $PSScriptRoot/Modules/Split/Split.psd1; Get-Mod; Import-Module "$PSScriptRoot/Modules/Split/Split.psd1" -Force; Get-Mod; Set-Counter
$single = Join-Path $PSScriptRoot 'Modules'; function L { Import-Module (Join-Path $single 'Single/Single.psm1') }; T notyet { Get-Wrapped 1 }; L; Get-Wrapped a
$sep = '<'; 'a', 'b' | Join-All -With { param($i) "$sep$i" }; & 'Get-Wrapped' z; $null -eq (Import-Module $PSScriptRoot/Modules/Single/Single.psm1)
Set-StrictMode -Version Latest; T strict { Get-Mod }
