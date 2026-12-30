# Whose variables a statement reads and changes.
$x = 1
function Read-Own { "[$local:x]"; $local:x = 2; $local:x += 3; "[$local:x][$script:x]" }
Read-Own
'I' -in 'i', 'j'; 'I' -cin 'i', 'j'
class Limited { [ValidateRange(1, 5)][int]$N = 3; hidden [int]$Secret = 9 }
$l = [Limited]::new()
$l.PSObject.Properties['Secret'].Value
function Set-It { $total = 5; (1..2).ForEach({ $total++ }); $total }
Set-It
function Get-Default { param($a = 1, $b = $a + 1) "$a $b" }
$a = 10
Get-Default
"a `$x $x $("in $($x + 1)")"

# Named scopes that are also the current one, and a command without output in a variable of one scope
$named = 0; Set-Variable named 1 -Scope Global; $named; Set-Variable named 2 -Scope Script; $named; (Get-Variable named -Scope Global).Value
function Set-Outer { Set-Variable named 9 -Scope Script; Set-Variable named 1 -Scope Local; Set-Variable outer 7 -Scope 1; $named }; Set-Outer; $named; $outer
try { Set-Variable named 1 -Scope Nope -ErrorAction Stop } catch { 'no such scope' }
$local:nothing = & {}; @($local:nothing).Count; $script:nothing = & {}; @($script:nothing).Count
