class Derived : Base { [int]$Part = 2 }
function Get-PartB { [Derived]::new().Hello() }
$loaded = "b"
