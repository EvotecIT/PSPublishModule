# Rarely used forms of variables by name, arrays, null text, added members, warnings about parameters and data files.
$script:y = 'old'; $g = 'top'
function setv { [CmdletBinding()] param() $PSCmdlet.SessionState.PSVariable.Set('script:y', 'new'); $PSCmdlet.SessionState.PSVariable.GetValue('script:y'); $PSCmdlet.SessionState.PSVariable.GetValue('script:none', 'dflt'); $PSCmdlet.SessionState.PSVariable.Set('global:zz', 5); $PSCmdlet.SessionState.PSVariable.GetValue('global:zz'); $PSCmdlet.SessionState.PSVariable.Set('local:q', 3); $q; $PSCmdlet.SessionState.PSVariable.Remove('script:g'); "g=[$g]" }
setv; $y; $global:zz
[int[,][]].FullName; [int[][,]].FullName; [int[,]].FullName; [string[][][,,]].FullName
function tp([int[,][]]$a) { $null -eq $a }; tp
class P { static [string] Pick([object]$o) { return "object $($null -eq $o)" } static [string] Pick([string]$s) { return "string $($null -eq $s)" } }
[P]::Pick([NullString]::Value); [P]::Pick($null)
try { [char]::IsDigit([NullString]::Value) } catch { 'rejected digit' }
try { [Math]::Abs([NullString]::Value) } catch { 'rejected abs' }
try { [string]::Concat([object][NullString]::Value, 'x') } catch { 'rejected concat' }
try { [IO.Path]::GetFileName([NullString]::Value) -eq $null } catch { 'rejected name' }
try { [Collections.ArrayList]::new().Add([NullString]::Value) } catch { 'rejected add' }
$o = [pscustomobject]@{ N = 1 }; $o | Add-Member ScriptProperty RO { 4 }; $o | Add-Member ScriptProperty RW { 4 } { }; $o | Add-Member AliasProperty Al N; $o | Add-Member AliasProperty AlR RO
foreach ($n in 'N','RO','RW','Al','AlR') { "$n $($o.PSObject.Properties[$n].IsSettable) $($o.PSObject.Properties[$n].IsGettable)" }
$c = [pscustomobject]@{}; $c | Add-Member AliasProperty A A; "read=[$($c.A)]"; try { $c.A = 1; 'set' } catch { "cycle $($_.Exception.Message)" }
$d = [pscustomobject]@{}; $d | Add-Member AliasProperty A B; $d | Add-Member AliasProperty B A; "read=[$($d.A)]"; try { $d.A = 1; 'set' } catch { "cycle $($_.Exception.Message)" }
$e = [pscustomobject]@{}; $e | Add-Member AliasProperty A B; $e | Add-Member B 7; $e.A; $e.A = 8; $e.B
$m = [pscustomobject]@{}; $m | Add-Member E1 $null; $m | Add-Member E2 ''; $m | Add-Member E3 @(); $m.PSObject.Properties.Name -join ','; $null -eq $m.E1; $m.E3.Count
try { $m | Add-Member NoteProperty $null 5 -ErrorAction Stop } catch { "name" }
try { $m | Add-Member NoteProperty '' 5 -ErrorAction Stop } catch { "name" }
Push-Location ([IO.Path]::GetTempPath())
function ob { [CmdletBinding()] param([Obsolete('use X')]$Old, $X) Write-Warning 'own' }
ob -Old 1 -WarningVariable w -WarningAction Ignore; "w=$($w.Count) $w"
ob -Old 1 -WarningVariable w -WarningAction SilentlyContinue; "w=$($w.Count) $w"
ob -Old 1 -WarningVariable w; "w=$($w.Count) $w"
Set-Content -LiteralPath pf-corner1.psd1 -Value "@{ Name = 'x' };"; (Import-PowerShellDataFile ./pf-corner1.psd1).Name
Set-Content -LiteralPath pf-corner2.psd1 -Value "@{ Name = 'y' } ; ;`n# end`n;"; (Import-PowerShellDataFile ./pf-corner2.psd1).Name
$many = "@{`n" + ((1..501 | ForEach-Object { "k$_ = $_" }) -join "`n") + "`n}"; Set-Content -LiteralPath pf-corner3.psd1 -Value $many
try { (Import-PowerShellDataFile ./pf-corner3.psd1 -ErrorAction Stop).Count } catch { "limit" }
(Import-PowerShellDataFile ./pf-corner3.psd1 -SkipLimitCheck).Count
$ok = "@{`n" + ((1..500 | ForEach-Object { "k$_ = $_" }) -join "`n") + "`n}"; Set-Content -LiteralPath pf-corner3.psd1 -Value $ok; try { (Import-PowerShellDataFile ./pf-corner3.psd1 -ErrorAction Stop).Count } catch { 'limit500' }
$nest = "@{ a = @{`n" + ((1..400 | ForEach-Object { "k$_ = $_" }) -join "`n") + "`n}; b = @{`n" + ((1..101 | ForEach-Object { "k$_ = $_" }) -join "`n") + "`n} }"; Set-Content -LiteralPath pf-corner3.psd1 -Value $nest; try { (Import-PowerShellDataFile ./pf-corner3.psd1 -ErrorAction Stop).Count } catch { 'limitnest' }
Remove-Item pf-corner1.psd1, pf-corner2.psd1, pf-corner3.psd1
function vb { [CmdletBinding()] param() Set-Content -LiteralPath pf-corner.txt -Value 1; 1 | Export-Csv pf-corner.csv; Remove-Item pf-corner.txt, pf-corner.csv; New-Item pf-corner.txt | Out-Null; Remove-Item pf-corner.txt }
'inherited'; vb -Verbose
$VerbosePreference = 'Continue'; 'preference'; Set-Content -LiteralPath pf-corner.txt -Value 1; Remove-Item pf-corner.txt; Set-Content -LiteralPath pf-corner.txt -Value 1 -Verbose:$false; Remove-Item pf-corner.txt -Verbose:$false
$VerbosePreference = 'SilentlyContinue'
$a = "@{ a = @(" + ((1..501) -join ',') + ") }"; Set-Content pf-corner4.psd1 $a; (Import-PowerShellDataFile pf-corner4.psd1).a.Count
$a = "@{ a = @{" + ((1..501 | ForEach-Object { "k$_ = $_" }) -join ';') + "} }"; Set-Content pf-corner4.psd1 $a; try { (Import-PowerShellDataFile pf-corner4.psd1).a.Count } catch { 'limit nested' }
$a = "@{ a = " + ((1..501) -join ',') + " }"; Set-Content pf-corner4.psd1 $a; (Import-PowerShellDataFile pf-corner4.psd1).a.Count
$a = "@{ a = @(" + ((1..501) -join ';') + ") }"; Set-Content pf-corner4.psd1 $a; (Import-PowerShellDataFile pf-corner4.psd1).a.Count
Remove-Item pf-corner4.psd1
Pop-Location
foreach ($do in { $m | Add-Member '' 5 }, { $m | Add-Member $null 5 }, { $m | Add-Member -NotePropertyName '' -NotePropertyValue 5 }, { $m | Add-Member -NotePropertyName $null -NotePropertyValue 5 }, { $m | Add-Member @{ '' = 5 } }, { $m | Add-Member NoteProperty '' 5 }, { $m | Add-Member ' ' 5 }) {
  $m = [pscustomobject]@{ A = 1 }; $ErrorActionPreference = 'Stop'
  try { & $do; 'added ' + @($m.PSObject.Properties).Count } catch { 'refused' }
}
