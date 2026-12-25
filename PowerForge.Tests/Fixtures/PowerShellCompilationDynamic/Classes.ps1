using module ./Modules/Zoo/Zoo.psm1
enum Color { Red; Green = 5; Blue }
[Flags()] enum Access { None = 0; Read = 1; Write = 2; All = 3 }
enum Small : byte { One = 1; Two }

class Shape : System.IComparable {
    [string]$Name = 'shape'
    [ValidateRange(0, 100)][int]$Size
    [ValidateSet('a', 'b')][string]$Kind = 'a'
    [Color]$Color = 'Green'
    hidden [string]$Secret = 'hush'
    static [int]$Count = 0
    static [hashtable]$Known = @{}

    Shape() { [Shape]::Count++ }
    Shape([string]$name) { $this.Name = $name; [Shape]::Count += 1 }
    Shape([string]$name, [int]$size) { $this.Name = $name; $this.Size = $size; [Shape]::Known[$name] = $this }

    [double] Area() { return $this.Size * 1.5 }
    [string] Describe() { return "$($this.Name) of $($this.Area())" }
    [string] Say([int]$number) { return "number $number" }
    [string] Say([string]$text) { return "text $text" }
    [void] Grow() { if ($this.Size -gt 50) { return }; $this.Size += 10 }
    [int] CompareTo([object]$other) { return $this.Size.CompareTo($other.Size) }
    static [Shape] Make([string]$name) { return [Shape]::new($name, 7) }
}

class Square : Shape {
    [int]$Side
    Square([int]$side) : base("square$side", $side) { $this.Side = $side }
    [double] Area() { return $this.Side * $this.Side }
    [string] Describe() { return 'Square: ' + ([Shape]$this).Describe() }
    [string] ToString() { return "[$($this.Side)]" }
}

class Problem : System.Exception {
    [int]$Code
    Problem([string]$message, [int]$code) : base($message) { $this.Code = $code }
}

class Stack {
    hidden [System.Collections.Generic.List[object]]$Items = [System.Collections.Generic.List[object]]::new()
    [object]$Last = $this.Items.Count
    [void] Push([object]$item) { $this.Items.Add($item) }
    [object] Pop() {
        if ($this.Items.Count -eq 0) { throw [System.InvalidOperationException]::new('The stack is empty.') }
        $item = $this.Items[-1]
        $this.Items.RemoveAt($this.Items.Count - 1)
        return $item
    }
    [string[]] Names() { return $this.Items | ForEach-Object { "n$_" } }
    [string] Joined() { $parts = foreach ($item in $this.Items) { if ($item -eq 2) { continue }; "<$item>" }; return $parts -join '' }
    [int] First([int]$above) { foreach ($item in $this.Items) { if ($item -gt $above) { return $item } }; return -1 }
    [int] Wrong() { return 'abc' }
    Quiet() { 'not returned' }
    [int] Half() { $x = 1 / $this.Zero; return $x }
}

class Node { [Node]$Next; [int]$Value; Node([int]$value) { $this.Value = $value } }
class Empty { }
class First { [string]$P = 'init'; First() { Write-Host "First sees $($this.Show())" } [string] Show() { return "P $($this.P)" } }
class Second : First { [string]$Q = 'also'; [string] Show() { return "Q $($this.Q)" } }

$script:level = 3
function Get-Level { "level $script:level" }
class User {
    static [string]$Start = (Get-Level)
    [string] Read() { return Get-Level }
    [string] Pipe() { $out = 1..3 | Where-Object { $_ -gt 1 } | ForEach-Object { $_ * 2 }; return "$out" }
    [string] Try() { try { throw 'inner' } catch { return "caught $_" } finally { Write-Host 'finally' } }
    [void] Tell() { Write-Host 'host'; Write-Warning 'warning' }
}

'-- enums'
[Color]::Green; [int][Color]::Blue; [Color]'red'; [Color]5; "$([Color]::Red)"
[Color]::Red -eq 'Red'; [Color]::Red -lt [Color]::Blue
[Access]'Read, Write'; [Access]::Read -bor [Access]::Write; ([Access]3).HasFlag([Access]::Write); [Access]6
[Small]::Two.value__; [Small]::Two.GetType().Name; [Color].GetEnumNames() -join ','
switch ([Color]::Blue) { 'Blue' { 'it is blue' } }
$table = @{ [Color]::Red = 'r' }; $table[[Color]::Red]
try { [Color]'nope' } catch { "$_" }
try { [Color]77 } catch { "$_" }

'-- objects'
$shape = [Shape]::new('box', 4)
$shape | Format-Table | Out-String
$shape.Area(); $shape.Describe(); $shape.Say(1); $shape.Say('one')
$shape.Grow(); $shape.Size; $shape.Size = 60; $shape.Grow(); $shape.Size
"$shape"; $shape.GetType().Name; $shape -is [Shape]; $shape.Secret
$null = [Shape]::new(), [Shape]::new('x'); [Shape]::Count; [Shape]::Known.Count
[Shape]::Make('made').Name
try { $shape.Size = 101 } catch { "$_" }
try { $shape.Kind = 'z' } catch { "$_" }
try { $shape.Size = 'abc' } catch { "$_" }
try { [Shape]::new(1, 2, 3) } catch { "$_" }
try { $shape.Nope() } catch { "$_" }

'-- inheritance'
$square = [Square]::new(3)
$square.Describe(); $square.Name; "$square"; $square -is [Shape]; [Square].BaseType.Name
$square, $shape | Sort-Object | ForEach-Object Name
$square -lt $shape
$null = [Second]::new()
try { throw [Problem]::new('custom', 42) } catch [Problem] { "$($_.Exception.Code) $($_.Exception.Message)" }

'-- methods'
$stack = [Stack]::new(); $stack.Push(1); $stack.Push(2); $stack.Push(3)
$stack.Joined(); $stack.First(1); $stack.Names(); $stack.Last; $null -eq $stack.Quiet()
$stack.Pop(); $stack.Pop(); $stack.Pop()
try { $stack.Pop() } catch [System.InvalidOperationException] { $_.Exception.Message }
try { $stack.Wrong() } catch { "$_" }
$stack.Half(); 'after the error'

'-- the script around them'
$user = [User]::new(); $user.Read(); $user.Pipe(); $user.Try(); [User]::Start; $user.Tell()
$script:level = 4; $user.Read()

'-- conversions and output'
$node = [Node]::new(1); $node.Next = [Node]::new(2); $node.Next.Value; $null -eq $node.Next.Next; ([Node]'5').Value
([Shape]@{ Name = 'table'; Size = '8' }).Describe()
try { [Node]@{ Nope = 1 } } catch { 'no such constructor' }
try { [Shape]@{ Nope = 1 } } catch { "$_" }
(New-Object Shape 'made', 9).Size; (New-Object Shape -Property @{ Size = 6 }).Size
function Use([Node]$Node) { $Node.Value }; Use 12
[Empty]::new(); 'between'; [Empty]::new() | ConvertTo-Json -Compress
$shape | Select-Object Name, Size | Format-Table | Out-String; $shape | Format-List; $node | ConvertTo-Json -Compress
$shape.PSObject.Properties.Name -join ','
('Node' -as [type]).Name; [Node].FullName; [Node[]]$list = 1, 2; $list.Count; $list.GetType().Name

'-- a module with classes'
$l = [Lion]::new('Leo'); "$l"; $l.Eats; [Animal]::Count
$m = New-Lion Mia; $m.Sound(); $m -is [Animal]; [Animal]::Count
class Cub : Lion { Cub() : base('cub') {} [string] Sound() { return 'mew ' + ([Animal]$this).Name } }
"$([Cub]::new())"; [Food].GetEnumNames() -join ','

'-- more classes'
class Stack2 { hidden [System.Collections.Generic.List[object]]$items = [System.Collections.Generic.List[object]]::new()
 [void] Push([object]$o) { $this.items.Add($o) }
 [object] Pop() { if ($this.items.Count -eq 0) { throw 'empty' } $x = $this.items[$this.items.Count-1]; $this.items.RemoveAt($this.items.Count-1); return $x }
 [int] Count() { return $this.items.Count } }
$s = [Stack2]::new(); 1..3 | ForEach-Object { $s.Push($_) }; $s.Pop(); $s.Count(); try { $s.Pop(); $s.Pop(); $s.Pop() } catch { "err $_" }
class Point { [int]$X; [int]$Y; Point([int]$x,[int]$y){$this.X=$x;$this.Y=$y}
 static [Point] op_Addition([Point]$a,[Point]$b){ return [Point]::new($a.X+$b.X,$a.Y+$b.Y) }
 [bool] Equals([object]$o) { return $o -is [Point] -and $o.X -eq $this.X -and $o.Y -eq $this.Y }
 [int] GetHashCode() { return $this.X * 31 + $this.Y } }
$p = [Point]::new(1,2) + [Point]::new(3,4); "$($p.X),$($p.Y)"; [Point]::new(1,2) -eq [Point]::new(1,2)
$q = [Point]@{ } 2>$null
class Cfg { [string]$Name; [int[]]$Ports; [hashtable]$Extra = @{}; [datetime]$When }
$c = [Cfg]@{ Name='a'; Ports=1,2 }; $c.Ports.Count; $c.Extra.x = 5; $c.Extra.x; $c | ConvertTo-Json -Compress
$c2 = New-Object Cfg -Property @{ Name='b' }; $c2.Name; $c2.Ports -eq $null
class V { [ValidateRange(1,10)][int]$N = 5; [ValidateSet('a','b')][string]$S = 'a'; [ValidateNotNullOrEmpty()][string]$T = 'x' }
$v = [V]::new(); try { $v.N = 11 } catch { "$_" }; try { $v.S = 'c' } catch { "$_" }; try { $v.T = '' } catch { "$_" }
function Take([Point]$p, [Cfg]$c) { "$($p.X) $($c.Name)" }; Take ([Point]::new(9,9)) @{ Name = 'fromhash' }
[Flags()] enum Perm { R = 1; W = 2; X = 4 }
$pm = [Perm]'R, W'; $pm; $pm -band [Perm]::W; $pm.HasFlag([Perm]::X); [int]$pm; [Perm]::X.value__; [enum]::GetNames([Perm]) -join '|'
switch ($pm) { 'R, W' { 'both' } }
class Cmp : System.IComparable { [int]$K; Cmp([int]$k){$this.K=$k} [int] CompareTo([object]$o){ return $this.K.CompareTo($o.K) } }
([Cmp]::new(3),[Cmp]::new(1),[Cmp]::new(2) | Sort-Object).K -join ','; [Cmp]::new(3) -gt [Cmp]::new(1)
class A { [string] Hi() { return 'A' } } class B : A { [string] Hi() { return 'B' + ([A]$this).Hi().Length } }
class C : A { [string] Hi() { return 'C' + $this.Up() } [string] Up() { return ([A]$this).GetType().Name } }; [C]::new().Hi()
$arr = [Point[]]@([Point]::new(1,1)); $arr.GetType().Name; $arr[0].X++; $arr[0].X
$h = @{}; $h[[Perm]::R] = 1; $h[[Perm]::R]
$list = [System.Collections.Generic.List[Point]]::new(); $list.Add([Point]::new(5,5)); $list[0].Y; $list.Count
$d = [System.Collections.Generic.Dictionary[string,Point]]::new(); $d['a'] = [Point]::new(7,8); $d['a'].X
foreach ($e in [Perm].GetEnumValues()) { "$e=$([int]$e)" }
$c.Name += 'z'; $c.Name; $c.Ports += 3; $c.Ports -join ','
