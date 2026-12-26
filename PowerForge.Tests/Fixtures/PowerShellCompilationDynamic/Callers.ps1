# Script members run below the code that uses them, not where they were written
$x = 'outer'; $o = [pscustomobject]@{ N = 1 }
$o | Add-Member ScriptMethod ReadX { $x }; $o | Add-Member ScriptProperty PropX { "p$x" } { param($v) $this.N = "$x$v" }; $o | Add-Member ScriptMethod SetX { $x = 'changed'; $x }
$o | Add-Member ScriptMethod Deep { $y = "$x!"; & { $y } }; $o | Add-Member ScriptMethod Other { $this.ReadX() }; $o | Add-Member ScriptMethod Twice { $x = 'mid'; $this.ReadX(); $this.PropX }
$o | Add-Member ScriptMethod Calls { Helper }; $o | Add-Member ScriptMethod ToString { "text $x" } -Force
function Read-Local { $x = 'inner'; function Helper { "helper $x" }; $o.ReadX(); $o.PropX; $o.PropX = 5; $o.N; $o.SetX(); $x; $o.Deep(); $o.Other(); $o.Twice(); $o.Calls(); "$o"; $o.ToString(); $o | ForEach-Object ReadX; $o | ForEach-Object PropX; $o | ForEach-Object { $_.ReadX() }; ($o | Select-Object PropX).PropX; $o | Where-Object PropX -EQ 'pinner' | ForEach-Object N; & { $x = 'block'; $o.ReadX() }; [string]$o; "$($o.PropX)"; '{0}' -f $o; $o.PSObject.Properties['PropX'].Value; ($o | ConvertTo-Json -Compress) }
Read-Local; $o.ReadX(); $o.PropX; $x
$o, $o | Sort-Object PropX | Select-Object -First 1 -ExpandProperty PropX
function New-Thing { $secret = 'kept'; $t = [pscustomobject]@{}; $t | Add-Member ScriptMethod Get { "[$secret]" }; $t }
$t = New-Thing; $t.Get(); $secret = 'global'; $t.Get()
function Use { param($item) $secret = 'use'; $item.Get() }; Use $t
$script:count = 0; $t | Add-Member ScriptMethod Add { $script:count++; $script:count }; function Bump { $count = 50; $t.Add(); $t.Add() }; Bump; $count
& { Set-StrictMode -Version Latest; try { $o.ReadX() } catch { 'error' } }
# Other blocks that a command runs by itself
function Take($block) { $x = 'taken'; 1 | Select-Object @{ n = 'V'; e = $block } | ForEach-Object V; 'a' -replace 'a', $block; $block.Invoke(); & $block; 2, 1 | Sort-Object { $x } | Select-Object -First 1; 1 | ForEach-Object $block }
Take { "b $x" }
# What a function writes reaches the next command in the code around it
function Emit { $x = 'emit'; 1, 2; $o.ReadX() }; & { $x = 'around'; Emit | ForEach-Object { "$_ $($o.ReadX())" }; Emit | Where-Object { $o.PropX -eq 'paround' } | Measure-Object | ForEach-Object Count }
function Pass { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$In, $Given = $o.ReadX()) begin { $x = 'pass' } process { "$In $Given $($o.ReadX())"; $PSCmdlet.WriteObject($o.PropX) } }; & { $x = 'before'; Emit | Pass | ForEach-Object { "$_ < $($o.ReadX())" } }
class Reader { [string] Read($item) { $x = 'class'; return $item.ReadX() } }; [Reader]::new().Read($o)
try { & { $x = 'failed'; throw 'x' } } catch { $o.ReadX() }; foreach ($n in 1, 2) { & { $x = "n$n"; Emit | Select-Object -First 1; $o.ReadX() } }
# PowerShell ignores -ErrorAction when an object can't be created
$PSDefaultParameterValues = @{ 'New-Object:ErrorAction' = 'Stop' }
$ErrorActionPreference = 'SilentlyContinue'; New-Object System.Version -ArgumentList 'bad'; 'goes on'; $ErrorActionPreference = 'Continue'
try { New-Object System.Version -ArgumentList 'bad'; 'after' } catch { 'caught' }
try { New-Object System.Text.StringBuilder -Property @{ Nope = 1 }; 'after' } catch { 'caught' }
foreach ($action in 'SilentlyContinue', 'Ignore', 'Continue') {
  $PSDefaultParameterValues = @{ 'New-Object:ErrorAction' = $action }; $Error.Clear()
  & { New-Object System.Version -ArgumentList 'bad'; "after $action" } 2>$null; $Error.Count
  try { New-Object System.Version -ArgumentList 'bad' 2>$null; "after $action" } catch { 'caught' }
}
$PSDefaultParameterValues.Clear(); $Error.Clear()
try { New-Object System.Version -ArgumentList 'bad' 2>$null; 'after' } catch { 'caught' }; $Error.Count
try { New-Object System.Version -ArgumentList 'bad' -ErrorAction Stop; 'after' } catch { 'caught' }
try { New-Object System.Version -ArgumentList 'bad' -ErrorAction SilentlyContinue; 'after' } catch { 'caught' }
try { $r = New-Object System.Text.StringBuilder -Property @{ Nope = 1 } 2>$null; 'after'; $null -eq $r } catch { 'caught' }
$PSDefaultParameterValues = @{ 'New-Object:ErrorVariable' = 'bad' }; try { New-Object System.Version -ArgumentList 'bad' 2>$null } catch { 'caught' }; $bad.Count
$ErrorActionPreference = 'SilentlyContinue'; New-Object System.Version -ArgumentList 'bad'; 'end'
