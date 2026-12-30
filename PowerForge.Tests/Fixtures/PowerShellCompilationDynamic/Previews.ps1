# What -WhatIf shows instead of a change, and what -Verbose tells about one.
$r = Join-Path ([IO.Path]::GetTempPath()) 'pf-previews'
if (Test-Path $r) { Remove-Item $r -Recurse }
$null = New-Item $r -ItemType Directory; Push-Location $r
$null = New-Item d/e -ItemType Directory -Force; Set-Content f.txt x; Set-Content d/g.txt y; Set-Content d/e/h.txt z
# Messages are gathered through a redirection, previews can only be seen on the console.
function Told($Name, [scriptblock]$Block) { "--- $Name"; & $Block 4>&1 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.VerboseRecord]) { "V: $_".Replace($r, '~') } elseif ($_ -is [System.Management.Automation.ErrorRecord]) { "E: $_".Replace($r, '~') } else { 'output' } } }
function State { (Get-ChildItem . -Recurse | ForEach-Object { $_.FullName.Substring($r.Length + 1).Replace('\', '/') } | Sort-Object) -join ' ' }
function Preview {
    [CmdletBinding(SupportsShouldProcess)] param()
    New-Item new.txt; New-Item f.txt -Force; New-Item f.txt; New-Item nd -ItemType Directory; New-Item a/b/c.txt -Force
    Set-Content f.txt v; Set-Content new.txt v; Set-Content *.txt v; Add-Content f.txt v; Clear-Content f.txt; 'q' | Out-File o.txt; 'q' > o2.txt; 'q' >> f.txt; [pscustomobject]@{ a = 1 } | Export-Csv c.csv
    'kept' | Tee-Object t.txt
    Copy-Item f.txt f2.txt; Copy-Item f.txt d; Copy-Item d d2 -Recurse; Move-Item f.txt d; Move-Item d d3; Rename-Item f.txt fr.txt; Rename-Item d dr
    Remove-Item f.txt; Remove-Item d -Recurse; Remove-Item * -Recurse; Remove-Item none.txt -ErrorAction SilentlyContinue
    Invoke-Item f.txt
    'end'
}
Preview -WhatIf
State
Told 'new' { New-Item n1.txt -Verbose; New-Item n2/n3/n4.txt -Force -Verbose; New-Item nd -ItemType Directory -Verbose; New-Item nd -ItemType Directory -Force -Verbose; New-Item n1.txt -Verbose }
Told 'write' { Set-Content f.txt v -Verbose; Set-Content s.txt v -Verbose; Add-Content f.txt v -Verbose; Clear-Content s.txt -Verbose; 'q' | Out-File o.txt -Verbose; [pscustomobject]@{ a = 1 } | Export-Csv c.csv -Verbose }
Told 'copy' { Copy-Item f.txt f2.txt -Verbose; Copy-Item f.txt d -Verbose; Copy-Item d d2 -Verbose; Copy-Item d d3 -Recurse -Verbose; Copy-Item d d3 -Recurse -Verbose; Copy-Item d/* d2 -Recurse -Force -Verbose }
Told 'move' { Move-Item f2.txt f3.txt -Verbose; Move-Item f3.txt d -Verbose; Move-Item d2 d4 -Verbose; Rename-Item f.txt fr.txt -Verbose; Rename-Item d4 dr -Verbose }
Told 'remove' { Remove-Item fr.txt -Verbose; Remove-Item d, dr -Recurse -Verbose; Remove-Item none.txt -Verbose; Remove-Item * -Recurse -Verbose }
State
function Loud { [CmdletBinding()] param() Set-Content z.txt 1; Write-Verbose 'mine'; Get-Item z.txt }
Told 'inherited' { Loud -Verbose }
Told 'explicit' { Write-Verbose 'shown' -Verbose; Get-Date -Verbose; Set-Content z.txt 2 -Verbose:$false; $VerbosePreference = 'Continue'; Set-Content z.txt 3; Set-Content z.txt 4 -Verbose:$false }
Remove-Item z.txt -WhatIf:$false; Test-Path z.txt
Pop-Location; Remove-Item $r -Recurse
