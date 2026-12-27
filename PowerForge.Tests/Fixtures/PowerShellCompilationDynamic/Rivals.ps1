$o = [pscustomobject]@{ A = 1 }; $o | Add-Member ScriptMethod Hello { "hi $($this.A)" }; $o | Add-Member ScriptMethod Add { param($n) $this.A + $n }
$o | ForEach-Object Hello; $o | ForEach-Object hello; $o | ForEach-Object Add 5; $o | ForEach-Object A; $o, $o | ForEach-Object -MemberName Hello; "[$($o | ForEach-Object Nope)]"
foreach ($do in { $m | Add-Member Answer -NotePropertyValue 42 }, { $m | Add-Member -NotePropertyName B 43 }, { $m | Add-Member C 44 }, { $m | Add-Member -NotePropertyValue 45 D }, { $m | Add-Member NoteProperty E 46 }, { $m | Add-Member F -NotePropertyValue $null }, { $m | Add-Member -Name G -Value 47 -MemberType NoteProperty }, { $m | Add-Member H -NotePropertyValue 1 -PassThru | Out-Null }) {
  $m = [pscustomobject]@{}; try { & $do; @($m.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ',' } catch { 'refused' }
}
$pv = 0; 1..3 | Write-Output -PipelineVariable pv | Out-Null; "pv[$pv]"
1..3 | Write-Output -PipelineVariable fresh | Out-Null; "fresh[$fresh]"
$pv = 'old'; 1..3 | Write-Output -PipelineVariable pv | ForEach-Object { "see $pv" }; "pv[$pv]"
$pv = 'old'; 1..3 | ForEach-Object { $_ * 2 } -PipelineVariable pv | Select-Object -First 2 | Out-Null; "pv[$pv]"
$pv = 'old'; try { 1..3 | ForEach-Object { if ($_ -eq 3) { throw 'x' }; $_ } -PipelineVariable pv | Out-Null } catch { "caught" }; "pv[$pv]"
$pv = 'old'; @() | Write-Output -PipelineVariable pv | Out-Null; "pv[$pv]"
$nul = $null; 1..2 | Write-Output -PipelineVariable nul | Out-Null; "nul[$nul]"
function Inner { 1..3 | Write-Output -PipelineVariable pv | Out-Null; "in[$pv]" }; $pv = 'outer'; Inner; "pv[$pv]"
function Gen { [CmdletBinding()] param() 7; 8 }; $pv = 'old'; Gen -PipelineVariable pv | Out-Null; "pv[$pv]"
class Loud { static [int] $Count; [string] ToString() { [Loud]::Count++; return "text$([Loud]::Count)" } }
Write-Host ([Loud]::new()) -InformationVariable iv; "$([Loud]::Count) $($iv[0].MessageData.Message)"; [Loud]::Count = 0
Write-Host ([Loud]::new()); [Loud]::Count; [Loud]::Count = 0
Write-Host ([Loud]::new()) -InformationAction Ignore; [Loud]::Count; [Loud]::Count = 0
Write-Host ([Loud]::new()) 6>$null; [Loud]::Count; [Loud]::Count = 0
$m = [pscustomobject]@{}; try { $m | Add-Member -MemberType NoteProperty -Name @([Loud]::new()) -Value 1 -ErrorAction Stop } catch { 'refused' }; [Loud]::Count
foreach ($action in 'Stop', 'SilentlyContinue', 'Ignore') {
  $PSDefaultParameterValues = @{ 'ForEach-Object:InputObject' = 42; 'ForEach-Object:ErrorAction' = $action; 'Where-Object:InputObject' = 42; 'Where-Object:ErrorAction' = $action }
  $Error.Clear(); try { 1 | ForEach-Object { $_ }; 'after' } catch { 'caught' }; "$($Error.Count)"
  try { 1 | Where-Object { $_ }; 'after' } catch { 'caught' }
}
$PSDefaultParameterValues = @{ 'ForEach-Object:ErrorAction' = 'Stop' }
try { 1 | ForEach-Object { Write-Error inner 2>$null; 'on' } } catch { 'caught inner' }
$PSDefaultParameterValues = @{ 'ForEach-Object:ErrorAction' = 'SilentlyContinue' }; 1 | ForEach-Object { Write-Error quiet 2>$null; "p=$ErrorActionPreference" }
$PSDefaultParameterValues.Clear(); 1 | ForEach-Object { Write-Error quiet2 2>$null; "p=$ErrorActionPreference" } -ErrorAction SilentlyContinue
Write-Host a b -Separator '-' -ForegroundColor Red -NoNewline -InformationVariable iv; ''; $d = $iv[0].MessageData; "$d|$($d.Message)|$($d.NoNewLine)|$($d.ForegroundColor)|$($iv[0])"
Write-Information raw -InformationVariable iv; $iv[0].MessageData.GetType().Name; $kept = Write-Host both 6>&1; $kept.MessageData.Message; "$kept"
$m = [pscustomobject]@{}; $m | Add-Member -NotePropertyName L @(1, 2); $m | Add-Member K @(3, 4, 5); $m | Add-Member -NotePropertyName T scriptmethod; "$($m.L.Count) $($m.K.Count) $($m.T)"
