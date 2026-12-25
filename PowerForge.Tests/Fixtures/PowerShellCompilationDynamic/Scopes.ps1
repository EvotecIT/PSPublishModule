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
