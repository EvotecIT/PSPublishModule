# Set-StrictMode: which reads become errors, and where the setting applies.
function T($Name, $Action) { try { $r = & $Action; "$Name => $(($r | ForEach-Object { "$_" }) -join '|')" } catch { "$Name !! $_" } }
foreach ($version in 'Off', '2.0', '3.0', 'Latest') {
    "--- $version"; if ($version -eq 'Off') { Set-StrictMode -Off } else { Set-StrictMode -Version $version }
    $o = [pscustomobject]@{ a = 1 }; $h = @{ k = 1 }; $none = $null; $l = 1, 2; $s = 'abc'
    T var { $nosuch }; T text { "x$nosuch" }; T property { $o.zz }; T propertytext { "$($o.zz)" }; T key { $h.zz }; T index { $h['zz'] }; T nullproperty { $none.zz }; T nullcount { $none.Count }; T number { (5).Count }; T string { $s.Count }; T length { (5).Length }; T table { $h.Count }
    T outside { $l[5] }; T negative { $l[-5] }; T letter { $s[9] }; T nullindex { $none[0] }; T each { $l.zz }; T objects { (@($o, $o)).zz }; T some { @($o, [pscustomobject]@{ zz = 1 }).zz }; T all { @($o, [pscustomobject]@{ a = 2 }).a }; T empty { @().zz }; T emptycount { @().Count }; T range { $l[0..5] }
    T where { $o | Where-Object zz -eq 1 }; T whereblock { $o | Where-Object { $_.zz -eq 1 } }; T select { $null -eq ($o | Select-Object zz).zz }; T foreach { $o | ForEach-Object zz }; T add { $q += 1; $q }; T matches { $Matches }; T args { $args.Count }; T env { $env:NOSUCHVALUE }; T bound { $PSBoundParameters.Count }; T exception { try { throw 'x' } catch { $_.Exception.zz } }; T compare { $null -eq $nosuch }
    T enumerate { $h.GetEnumerator() | ForEach-Object { $_.Key; $_.Value } }; T static { [math]::Foo }; T new { $h.zz = 1; $h.zz }; T addkey { $h.yy += 1; $h.yy }; T addindex { $h['q'] += 1; $h['q'] }; T optional { ${none}?.x }; T optionalmissing { ${o}?.x }; T switch { switch ($nosuch) { default { 'd' } } }; T loop { foreach ($i in $nosuch) { 1 }; 'e' }; T chain { $x = @{ b = $null }; $x.b.c }; T list { $g = [System.Collections.Generic.List[int]]::new(); $g[3] }; T nested { $n = @(@(1, 2), @(3)); $n[0][7] }
    T countnone { $r = 1..3 | Where-Object { $_ -gt 5 }; $r.Count }; T countarray { @(1..3 | Where-Object { $_ -gt 5 }).Count }; T properties { $o.PSObject.Properties.Name }; T file { (Get-Item $PSScriptRoot).PSIsContainer }; T switchvalue { switch (1) { 1 { $_ } } }
}
Set-StrictMode -Off; T off { $nosuch; $o.zz }; function Inner { Set-StrictMode -Version Latest; T in { $nosuch } }; Inner; T out { "x$nosuch" }
function Outer { Set-StrictMode -Version 2; Child }; function Child { T child { $nosuch } }; Outer
Set-StrictMode -Version Latest; $nosuch; 'continues'; $x = $o.zz; 'next'; if ($nosuch) { 'y' } else { 'n' }; 'end'
