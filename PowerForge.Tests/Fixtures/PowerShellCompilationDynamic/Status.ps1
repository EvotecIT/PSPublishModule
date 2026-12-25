# $? after commands, programs, functions and expressions
Get-Item nosuch -ErrorAction SilentlyContinue; "1 $?"
"x" > $null; "2 $?"
$x = Get-Item nosuch -ErrorAction SilentlyContinue; "3 $?"
$x = 1; "4 $?"
function Inner { Get-Item nosuch -ErrorAction SilentlyContinue; "in $?" }
Inner; "5 $?"
function Report { [CmdletBinding()] param() $PSCmdlet.WriteError([System.Management.Automation.ErrorRecord]::new([Exception]::new('q'), 'id', 'NotSpecified', $null)) }
Report -ErrorAction SilentlyContinue; "6 $?"
1 | ForEach-Object { Get-Item nosuch -ErrorAction SilentlyContinue }; "7 $?"
(Get-Item nosuch -ErrorAction SilentlyContinue); "8 $?"
$x = @(Get-Item nosuch -ErrorAction SilentlyContinue); "9 $?"
$x = "$(Get-Item nosuch -ErrorAction SilentlyContinue)"; "10 $?"
if (Get-Item nosuch -ErrorAction SilentlyContinue) { 'yes' } else { "11 $?" }
git nosuchcommand 2>$null; "12 $?"
$x = git --version; "13 $?"
$x = git nosuchcommand 2>$null; "14 $?"
try { throw 'a' } catch { "15 $?" }
"16 $?"
$ErrorActionPreference = 'SilentlyContinue'
$x = [int]'abc'; "17 $?"
if (-not $?) { 'bad' } else { "18 $?" }
Get-Item nosuch; if ($?) { 'good' } else { "19 $?" }
Get-Item nosuch | Out-Null; "20 $?"
function Last { Get-Item nosuch; return $? }
Last; "21 $?"

# Chains
'a' && 'b' || 'c'
git nosuchcommand 2>$null || 'fallback'
git nosuchcommand 2>$null && 'not this'; "22 $?"
$x = [int]'x' || 'after an error'; "$x"

# Error records
$ErrorActionPreference = 'Continue'
$record = [System.Management.Automation.ErrorRecord]::new([ArgumentException]::new('why'), 'MyId', 'InvalidData', 5)
"$record|$($record.FullyQualifiedErrorId)|$($record.CategoryInfo)|$($record.TargetObject)"
function Fail { [CmdletBinding()] param() $PSCmdlet.ThrowTerminatingError($record) }
try { Fail } catch [ArgumentException] { "$($_.FullyQualifiedErrorId)|$($_.CategoryInfo)" }
Write-Error -Message 'm' -Category InvalidData -TargetObject 'T' -ErrorAction SilentlyContinue; "$($Error[0].CategoryInfo)"
Write-Error -ErrorRecord $record -ErrorAction SilentlyContinue; "$($Error[0]) $($Error[0].TargetObject)"
try { Get-Item nosuch -ErrorAction Stop } catch [System.Management.Automation.ItemNotFoundException] { "$($_.CategoryInfo.Category) $($_.Exception.GetType().FullName)" }

# trap
function Continues { trap { "t: $_ $($Error[0])"; continue } 'a1'; throw 'one'; 'a2'; [int]'x'; 'a3' }
Continues
function Typed { trap { "any: $_"; continue } trap [System.FormatException] { 'format'; continue } throw 'two'; [int]::Parse('x'); 'b3' }
Typed
function Leaves { trap { 'leaving'; break } 'c1'; throw 'three'; 'c2' }
try { Leaves } catch { "caught $_" }
function Unmatched { trap [System.IO.IOException] { 'io'; continue } [int]'y'; 'u2' }
try { Unmatched } catch { 'nobody' }
function Reports { trap { 'reporting' } 'd1'; throw 'four'; 'd2' }
Reports 2>&1 | ForEach-Object { "$_" }
function Scoped { $n = 1; trap { $n = 5; $script:seen = $n; continue } throw 'x'; "n=$n seen=$script:seen" }
Scoped
function Deep { [int]'zz'; 'not here' }
function Calls { trap { 'deep'; continue } Deep; 'f2' }
Calls
function Nested { trap { "g: $_"; continue } if ($true) { throw 'in if'; 'not here' } ; 'g2' }
Nested
function Loops { foreach ($i in 1..3) { trap { "h $i"; continue } if ($i -eq 2) { throw 'x' } ; "i $i" } }
Loops
function Stops { $ErrorActionPreference = 'Stop'; trap { 'k-trap' } Get-Item nosuch; 'k2' }
try { Stops } catch { 'k caught' }
function Outer { trap { "l: $_"; continue } Between; 'l2' }
function Between { trap { "m: $_"; break } throw 'deep' }
Outer

# Types inside text
"$([int]) $([datetime]) $([object]) $([int[]]) $([System.Collections.Generic.List[string]])"
'is ' + [string]

& { trap { "last: $_"; exit 3 } throw 'end' }
'not here'
