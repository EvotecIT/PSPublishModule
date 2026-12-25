# Numbers of any size, measured properties, splatted variables of a scope and parts of paths
'-- big numbers'
$b = [System.Numerics.BigInteger]42; $z = [System.Numerics.BigInteger]0; $h = [System.Numerics.BigInteger]::Parse('123456789012345678901234567890')
foreach ($t in [int], [long], [byte], [double], [float], [decimal], [string], [bool], [uint64], [int16], [sbyte], [uint32], [char], [DayOfWeek], [bigint]) { try { $r = $b -as $t; "$($t.Name) $r $(if ($null -ne $r) { $r.GetType().Name })" } catch { "$($t.Name) error" } }
[int]$b; [long]$b; [double]$h; [decimal]$b; try { [int]$h } catch { "B1 $_" }; try { [byte][bigint]-1 } catch { "B2 $_" }; try { [decimal][bigint]::Pow(10, 40) } catch { "B3 $_" }
[bool]$z; [bool]$b; [bool][bigint]-1; if ($z) { 'yes' } else { 'no' }; !$z; $z -and $true; $z -or $false; while ($z) { 'loop'; break }; [bool]@($z); [bool]@($z, $z)
function Take([int]$N) { $N + 1 }; Take $b; try { Take $h } catch { 'B4' }
$j = '{"a":123456789012345678901,"b":7}' | ConvertFrom-Json; $j.a.GetType().Name; [double]$j.a; [bool]$j.a; [int[]]($b, 3) -join ','; (1..50)[$b]; 'x' * [int]$b.IsEven
$b -eq 42; 42 -eq $b; $b -gt 5; $b + 1; (1 + $b).GetType().Name; $z -eq $false; $false -eq $z; $z -eq 0; [math]::Max([int]$b, 1); 5 -lt $b; $b -lt $h
[bigint]$true; [bigint]'77'; [bigint]3.7; try { [DayOfWeek][bigint]2 } catch { 'B5' }
'-- measure'
$o = [pscustomobject]@{ A = 1; B = 2; C = 'x' }, [pscustomobject]@{ A = 3; B = 5; C = 'y z' }
$o | Measure-Object -Property A, B -Sum | ForEach-Object { "$($_.Property) $($_.Count) $($_.Sum) $($_.Average)" }
$o | Measure-Object A, B -Sum -Average -Maximum -Minimum; ($o | Measure-Object -Property A, B).Count; ($o | Measure-Object -Property A, B).GetType().Name
try { $o | Measure-Object -Property A, Nope -Sum -ErrorAction Stop | ForEach-Object { "$($_.Property) $($_.Count)" } } catch { "M1 $_" }
$o | Measure-Object -Property A, Nope -Sum -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Property) $($_.Count) $($_.Sum)" }
$o | Measure-Object -Property * -Maximum | ForEach-Object { "$($_.Property) $($_.Count) $($_.Maximum)" }; $o[0] | Measure-Object -Property 'A*' -Sum | ForEach-Object { "$($_.Property) $($_.Sum)" }
$o | Measure-Object -Property { $_.A * 2 } -Sum | ForEach-Object { "$($_.Property) $($_.Sum)" }; $o | Measure-Object -Property A, A -Sum | ForEach-Object { "$($_.Property) $($_.Count) $($_.Sum)" }
$mixed = [pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 }, [pscustomobject]@{ A = 5; B = 6 }; $mixed | Measure-Object A, B -Sum -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Property) $($_.Count) $($_.Sum)" }
@() | Measure-Object -Property A, B -Sum | ForEach-Object { "empty $($_.Property) $($_.Count)" }; @{ A = 4; B = 1 }, @{ A = 6; B = 1 } | Measure-Object -Property A, B -Sum | ForEach-Object { "$($_.Property) $($_.Sum)" }; Measure-Object -InputObject $o[0] -Property B, A -Sum | ForEach-Object { "$($_.Property) $($_.Sum)" }
'-- splats'
$script:p = @{ Value = 42 }; function Show-Value { param($Value, $Other) "$Value/$Other" }; Show-Value @script:p; Show-Value @p
$global:g = @{ Value = 'g' }; Show-Value @global:g; Show-Value @g; $script:l = 1, 2; Show-Value @script:l
function In-Scope { $p = @{ Value = 'local' }; Show-Value @p; Show-Value @script:p; Show-Value @local:p; $script:p = @{ Value = 'changed' }; Show-Value @script:p -Other 9 }; In-Scope; Show-Value @p
$script:w = @{ Object = 'host' }; Write-Output @script:l; $script:e = @{ InputObject = 'out' }; Write-Output @script:e; $script:a = '-NoProfile', '-c', '"native $(1+1)"'; pwsh @script:a; pwsh @a
Show-Value @script:none; $env:PF_X = 'e'; & { Show-Value @script:p }; & 'Show-Value' @script:p; function Fill { param($P) Show-Value @P; Show-Value @script:p }; Fill @{ Value = 'param' }
'-- paths'
foreach ($path in 'folder\report.csv', 'folder/report.csv', 'a\b/c.d.txt', 'folder\', 'folder\sub/', 'x', '.\x.y', 'a.b\c', '\\srv\share\f.txt', 'a\.env') { "$path => $(Split-Path $path -Leaf) | $(Split-Path $path -LeafBase) | $(Split-Path $path -Extension) | $(Split-Path $path)" }
$o = [pscustomobject]@{ A = 1; B = $null }, [pscustomobject]@{ A = $null; B = $null }, [pscustomobject]@{ A = 5; B = 2 }
'1'; $o | Measure-Object -Property A -Sum | % { "$($_.Count) $($_.Sum)" }; '2'; ($o | Measure-Object -Property Nope); '3'; $null -eq ($o | Measure-Object -Property Nope -Sum); '4'; @() | Measure-Object -Property A | % { "x$($_.Count)" }; '5'; @() | Measure-Object -Sum | % { "x$($_.Count) $($_.Sum) $($_.Sum.GetType().Name)" }
'6'; $o | Measure-Object -Property B -Maximum -Minimum -Average -Sum | % { "$($_.Count) $($_.Sum) $($_.Maximum) $($_.Average)" }
'7'; [pscustomobject]@{ C = 'x'; D = 1 } | Measure-Object -Property C, D -Sum -ErrorAction SilentlyContinue | % { "$($_.Property) $($_.Count) $($_.Sum)" }; "$($Error[0])"
'8'; try { [pscustomobject]@{ C = 'x' } | Measure-Object -Property C -Sum -ErrorAction Stop } catch { "$_" }; '9'; 'a', 2, 3 | Measure-Object -Sum -ErrorAction SilentlyContinue | % { "$($_.Count) $($_.Sum)" }; "$($Error[0])"
'10'; [pscustomobject]@{ C = $null } | Measure-Object -Property C | % { "x$($_.Count)" }; '11'; $null, 1 | Measure-Object | % Count; '12'; 1, 2 | Measure-Object -Property Length | % { "x$($_.Count)" }
'13'; 'ab', 'c' | Measure-Object -Property Length, Nope -Sum | % { "$($_.Property) $($_.Count) $($_.Sum)" }; '14'; $o | Measure-Object -Property { 7 } -Average | % { "$($_.Property) $($_.Count) $($_.Average)" }; '15'; $o | Measure-Object -Property a -Sum | % Property; '16'; $o | Measure-Object -Property 'a*' -Sum | % Property
'17'; Get-Item $HOME | Measure-Object -Property Name, Nope -Maximum | % { "$($_.Property) $($_.Count) $($_.Maximum)" }
$Error.Clear(); $null = $o | Measure-Object -Property Nope, A; $Error.Count
Set-StrictMode -Version Latest; '18'; try { $o | Measure-Object -Property Nope, A -Sum -ErrorAction Stop | % Property } catch { "$_" }; $Error.Clear(); '19'; $o | Measure-Object -Property Nope, A -Sum -ErrorAction SilentlyContinue | % Property; $Error.Count; '20'; try { @() | Measure-Object -Property A -ErrorAction Stop } catch { "$_" }
function Flag([bool]$F) { "f$F" }; try { Flag ([bigint]0) } catch { "$_" }; try { Flag ([bigint]5) } catch { "$_" }; function Sw([switch]$S) { "s$S" }; try { Sw -S:([bigint]1) } catch { "$_" }
[bigint]::Zero, 1 | Where-Object { $_ }; [char][int][bigint]65; try { [char][bigint]65 } catch { "$_" }; [bigint]5 -as [bool]; [int[]][bigint]5; [double][bigint]5 / 2; [string]::new('a', [bigint]3)
'-- more'
$h = [bigint]::Parse('123456789012345678901234567890'); $b = [bigint]42
5 -eq $h; $h -eq 5; 1.5 -lt $b; 42.0 -eq $b; 42.5 -eq $b; '42' -eq $b; $b -eq '42'; $true -eq $b; [long]42 -eq $b; try { 5 -lt $h } catch { 'X1' }; 1.5 -lt $h; $b, 1, 7 | Sort-Object | ForEach-Object { "$_" }; 1, 42 -contains $b; $b -in 1, 42; 42 -ne $b
[bigint]3.99; [bigint]-3.99; [bigint]2.5d; [bigint][float]1.5; [bigint]'0'; try { [bigint]'3.7' } catch { 'X2' }; ($b, 8 | Measure-Object -Sum).Sum; $b / 5; $b % 5; 5 + $b; 100 - $b; 2 * $b; -$b
Set-StrictMode -Version Latest; $mixed = [pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 }, [pscustomobject]@{ A = 5; B = 6 }; $Error.Clear(); $mixed | Measure-Object A, B -Sum -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Property) $($_.Count)" }; $Error.Count
$mixed | Measure-Object Q, A, R -ErrorAction SilentlyContinue | ForEach-Object Property; $Error.Count; $mixed | Measure-Object 'Q*', A -ErrorAction SilentlyContinue | ForEach-Object Property; $Error.Count
$null = @() | Measure-Object Q -ErrorAction SilentlyContinue; $Error.Count; @{ alpha = 1 } | Measure-Object -Property ALPHA -Sum | ForEach-Object Property; 'abc' | Measure-Object -Property length -Sum | ForEach-Object Property
'-- order'
Set-StrictMode -Version Latest
$two = [pscustomobject]@{ A = 1; B = 2 }, [pscustomobject]@{ C = 3 }
foreach ($names in ('A', 'Nope'), ('Nope', 'A'), ('C', 'Nope', 'A'), ('C', 'A', 'Nope')) { try { $two | Measure-Object $names -ErrorAction Stop | ForEach-Object Property } catch { "error $names" } }
$two | Measure-Object C, A | ForEach-Object Property
