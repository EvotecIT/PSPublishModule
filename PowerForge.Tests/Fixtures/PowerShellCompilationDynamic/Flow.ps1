# break and continue reach the loop of the caller, and labels reach outer loops
function Leave { 'a'; break; 'b' }
foreach ($i in 1..3) { "i$i"; Leave; 'after' }
function Skip { continue }
function Walk { foreach ($x in 1, 2) { "g$x"; Skip; 'not here' } }
Walk
foreach ($n in 1..3) { 1..3 | ForEach-Object { if ($_ -eq 2) { continue }; "$n$_" } }
:outer foreach ($i in 1..3) { foreach ($j in 1..3) { if ($j -eq 2) { continue outer }; if ($i -eq 3) { break outer }; "$i$j" } }
:top while ($true) { switch (1, 2, 3) { 1 { 'one'; continue } 2 { 'two'; break top } 3 { 'three' } } }
:rows for ($i = 0; $i -lt 3; $i++) { $j = 0; do { $j++; if ($j -eq 2) { continue rows }; "$i-$j" } while ($j -lt 3) }
$count = 0
:o foreach ($a in 1..3) { :m foreach ($b in 1..3) { foreach ($c in 1..2) { $count++; if ($b -eq 2) { continue o }; if ($c -eq 1) { continue m } } } }
$count
function Out-Of { break far }
:far foreach ($a in 1..3) { foreach ($b in 1..3) { "$a$b"; Out-Of } }
function Find-It($n) { foreach ($i in 1..5) { try { if ($i -eq $n) { break }; "t$i" } finally { "f$i" } }; 'done' }
Find-It 3

# $Error keeps what was caught or kept quiet, but not what was ignored
$Error.Clear()
try { throw 'first' } catch { }
try { [int]'q' } catch { }
Get-Item nope -ErrorAction SilentlyContinue
Get-Item nope -ErrorAction Ignore
$Error.Count
$Error[2].Exception.Message
$Error.Clear()
$Error.Count

# The host, dates and types that are only known while the script runs
$PSVersionTable.PSVersion.Major
"$($PSVersionTable.PSEdition) $($PSVersionTable.PSVersion -ge [version]'5.1') $($Host.Name) $($Host.Version.Major)"
$math = [math]
$math::Max(1, 2)
$name = 'System.Text.StringBuilder'; ([type]$name).Name
[System.Management.Automation.ErrorCategory]::InvalidData
Get-Date -Year 2024 -Month 2 -Day 3 -Hour 4 -Minute 5 -Second 6 -Format s
Get-Date -Date '2024-01-31' -Month 2 -Format s
Get-Date -Date '2024-05-06 07:08:09' -UFormat '%Y-%m-%d %H:%M:%S %j %%'
"$(1..5 | Select-Object -SkipLast 2)|$(1..5 | Select-Object -Index 0, 3)|$(1..5 | Select-Object -Last 2 -Skip 1)"
[int]$sum = 1; [int]$sum += '4'; $sum
'q', 'w' | Tee-Object -Variable copy | ForEach-Object { $_ * 2 }
$copy -join '+'
"$(3, 3, 1, 1, 3 | Get-Unique)"

# C# code of the script is part of the program
if (-not ([System.Management.Automation.PSTypeName]'Fixture.Tool').Type) {
    Add-Type -TypeDefinition @'
using System;
// public class NotThis { }
namespace Fixture
{
    public static class Tool
    {
        public const string Text = "public class Nor { }";
        public class Part { public int Size = 3; }
        public static string Greet(string name) { return "hi " + name; }
    }
    public enum Level { Low = 1, High }
}
'@
}
[Fixture.Tool]::Greet('x')
[Fixture.Tool]::Text
([Fixture.Tool+Part]::new()).Size
[Fixture.Level]::High
$code = 'public static int Twice(int n) { return n * 2; }'
$made = Add-Type -MemberDefinition $code -Name Numbers -Namespace Fixture -PassThru
$made::Twice(4) + [Fixture.Numbers]::Twice(1)
('Fixture.Nope' -as [type]) -eq $null
Add-Type 'public class Counter { static int n; public int Value { get { return ++n; } } } public class State { public static int Count; public static readonly int Fixed = 3; }'
@([Counter]::new(), [Counter]::new()).Value; [State]::Count = 1; [State]::Count += 4; [State]::Count; try { [State]::Fixed = 4 } catch { 'fixed' }; [State]::Fixed
'end'
continue
'not here'
