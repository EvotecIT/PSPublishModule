$PSDefaultParameterValues = @{ 'New-Object:ArgumentList' = 128 }
(New-Object System.Text.StringBuilder).Capacity; (New-Object -TypeName System.Text.StringBuilder -ArgumentList 64).Capacity; (New-Object System.Text.StringBuilder 32).Capacity
$PSDefaultParameterValues = @{ 'New-Object:ArgumentList' = 'ab', 50 }; $b = New-Object System.Text.StringBuilder; "$b $($b.Capacity)"
$PSDefaultParameterValues = @{ 'New-Object:Property' = @{ Capacity = 99 } }; (New-Object System.Text.StringBuilder).Capacity; (New-Object System.Text.StringBuilder -Property @{ Length = 3 }).Length
(New-Object PSObject).Capacity; (New-Object PSObject -Property @{ X = 1 }).X
$PSDefaultParameterValues = @{ 'New-Object:ErrorAction' = 'Stop'; 'New-Object:OutVariable' = 'made' }; $x = New-Object System.Text.StringBuilder; $made.Count
$PSDefaultParameterValues.Clear(); $list = New-Object 'System.Collections.Generic.List[string]'; $list.Add('q'); $list.Count
$o = [pscustomobject]@{ A = 1 }; $o | Add-Member ScriptMethod Hello { "hi $($this.A)" }
& { Set-StrictMode -Version 2; $o | ForEach-Object Hello; $o | ForEach-Object A; try { $o | ForEach-Object Nope -ErrorAction Stop } catch { 'unknown' }; $o.Hello(); try { $o.Nope } catch { 'missing' } }
& { Set-StrictMode -Version Latest; $o, $o | ForEach-Object Hello; $o | ForEach-Object ToString; }
[int]$v = 1; $ExecutionContext.SessionState.PSVariable.Remove('v'); $v = 'text'; $v
[int]$u = 1; Remove-Variable u; $u = 'text'; $u
[int]$s = 5; $ExecutionContext.SessionState.PSVariable.Set('s', '7'); $s.GetType().Name; try { $ExecutionContext.SessionState.PSVariable.Set('s', 'x') } catch { 'typed' }
$f = New-TemporaryFile
foreach ($text in "-1", "+1", "- 1", "+ 1", "-0x10", "-1.5", ".5", "-.5", "1kb", "-1kb", "2L", "--1", "1a", "1.2.3", "a", "a-b", "-a", "a.b", "a:b", "a/b", "_a", "a_1", "a*", "a+", "1e3", "-1e3", "1.", "a?", "a\b", "*", "a%b", "a!", "a~b", "if", "1d", "5u", "1_0", "a@b", "a[0]", "a``b", "%", "-", "+-1", "!a", "a$b", "a|b", "<a", "a&b") {
  foreach ($whole in "@{ $text = 'v' }", "@{ k = $text }", "@{ k = @($text, 2) }") {
    Set-Content $f $whole; try { $t = Import-PowerShellDataFile $f -ErrorAction Stop; $k = @($t.Keys)[0]; $r = $t[$k]; "$whole $k $($k.GetType().Name) $r $(@($r)[0].GetType().Name)" } catch { "$whole refused" }
  }
}
Remove-Item $f
$n = New-Object PSObject -Property @{ X = 1 }; "[$($n.ToString())] [$n]"; $chosen = [pscustomobject]@{ A = 1; B = 2 } | Select-Object A; "[$($chosen.ToString())] [$chosen]"
$m = [pscustomobject]@{ A = 1 }; $m | Add-Member ScriptMethod ToString { 'mine' } -Force; "[$($m.ToString())] [$m]"; $m | ForEach-Object ToString
$n | ForEach-Object ToString | ForEach-Object Length; $n | ForEach-Object GetType | ForEach-Object Name; [pscustomobject]@{ GetType = 'own' } | ForEach-Object GetType; "$([string]$n) $('{0}' -f $n)"
