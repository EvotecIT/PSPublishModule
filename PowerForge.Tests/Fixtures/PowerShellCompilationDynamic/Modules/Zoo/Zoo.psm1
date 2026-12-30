enum Food { Hay; Meat }
class Animal {
    [string]$Name; [Food]$Eats = 'Hay'; static [int]$Count = 0
    hidden [int]$Secret = 7
    Animal([string]$name) { $this.Name = $name; [Animal]::Count++ }
    [string] Sound() { return '...' }
    [string] ToString() { return "$($this.Name) says $($this.Sound())" }
}
class Lion : Animal { Lion([string]$name) : base($name) { $this.Eats = [Food]::Meat } [string] Sound() { return Get-Roar } }
function Get-Roar { 'ROAR' }
function New-Lion { param([string]$Name) [Lion]::new($Name) }
$FunctionsToExport = @('New-Lion')
Export-ModuleMember -Function $FunctionsToExport
