# Smaller rules, one or two lines each
"$((1, '01' | Get-Unique -AsString) -join '|') $(('01', 1 | Get-Unique) -join '|') $((1, '01' | Get-Unique) -join '|') $(('a', 'A' | Get-Unique -AsString -CaseInsensitive) -join '|') $(('a', 'A' | Get-Unique -AsString) -join '|') $(@($null, $null, 1 | Get-Unique).Count)"
$n = 0; & { foreach ($i in 1..50) { $script:n++; 1 } } | Get-Unique | Select-Object -First 1; $n
$copy = Join-Path ([IO.Path]::GetTempPath()) "pf-copy-$PID.txt"
$n = 0; & { foreach ($i in 1..50) { $script:n++; "l$i" } } | Tee-Object $copy | Select-Object -First 2; $n; Get-Content $copy
$n = 0; & { foreach ($i in 1..50) { $script:n++; "l$i" } } | Tee-Object -Variable saved | Select-Object -First 1; $n; $null -eq $saved
1..3 | Tee-Object -Variable saved | ForEach-Object { "$_ [$($saved -join ',')]" }; $saved -join ','; @() | Tee-Object -Variable saved; $null -eq $saved
@() | Tee-Object $copy; (Get-Content $copy).Count; 'x' | Tee-Object $copy -Append; Get-Content $copy
[pscustomobject]@{ A = 1; B = 2 }, [pscustomobject]@{ A = 3; B = 4 } | Tee-Object $copy | Out-Null; Get-Content $copy; Remove-Item $copy
Add-Type 'public class FieldProbe { public int X = 42; public string Name { get; set; } = "n"; public static int S = 1; public int B = 2; }'
$fields = [FieldProbe]::new(); ($fields | Select-Object *).X; $fields | ConvertTo-Csv; $fields | ConvertTo-Html -Fragment; $fields.PSObject.Properties.Name -join ','
"$($global:PID -eq $PID) $($script:PID -eq $PID) $($local:PID -eq $PID) $($global:HOME -eq $HOME) $($global:true) $($null -eq $global:null) $($global:PSVersionTable.PSVersion.Major) $($global:PSCulture -eq $PSCulture) $($global:PSEdition) $($script:PSScriptRoot -eq $PSScriptRoot) $($global:PSCommandPath -eq $PSCommandPath)"
function Get-Scoped { "$($script:PID -eq $PID) $($local:PID -eq $PID) $($null -eq $local:PWD) $($null -eq $local:Error) $($local:PSScriptRoot -eq $PSScriptRoot) $($local:MyInvocation.MyCommand.Name) $($local:true) $($script:args.Count) $($script:PSScriptRoot -eq $PSScriptRoot) $($script:MyInvocation.MyCommand.Name -eq (Split-Path $PSCommandPath -Leaf)) $($global:Error.Count -eq $Error.Count)" }; Get-Scoped 1
$script:Profile = 'mine'; $script:Profile
foreach ($select in { 1..5 | Select-Object -First 2 -SkipLast 1 }, { 1..5 | Select-Object -Last 2 -SkipLast 1 }, { 1..5 | Select-Object -Skip 1 -SkipLast 1 }, { 1..5 | Select-Object -Index 1, -2 },
    { 1..5 | Select-Object -First -1 }, { 1..5 | Select-Object -SkipLast -1 }, { 1..5 | Select-Object -Index 9 }) { try { "$(& $select)" } catch { "$_" } }
$o = @{ X = 0 }; function Get-Target { $o.X = 1; $o }; (Get-Target).X = $o.X; "a $($o.X)"
"A,B`nx," | ConvertFrom-Csv | ForEach-Object { "b [$($_.B)] $($null -eq $_.B)" }
"A,B`n," | ConvertFrom-Csv | ForEach-Object { "b2 [$($_.A)] [$($_.B)] $($null -eq $_.A) $($null -eq $_.B)" }
"A,B`nx,`"`"" | ConvertFrom-Csv | ForEach-Object { "b3 $($null -eq $_.B)" }
$d = Join-Path ([IO.Path]::GetTempPath()) "pf-details-$PID"; $null = New-Item -ItemType Directory $d
try {
  Set-Content $d/u.txt 'x' -Encoding unicode; Add-Content $d/u.txt 'y' -Encoding utf8; (Get-Content $d/u.txt -AsByteStream) -join ' '
  Set-Content $d/a.bin 'q'; Set-Content $d/b.bin 'q'
  Set-Content "$d/*.bin" ([byte[]](1, 2)) -AsByteStream; (Get-Content $d/a.bin -AsByteStream) -join ' '; (Get-Content $d/b.bin -AsByteStream) -join ' '
  (Set-Content $d/a.bin ([byte[]](1, 2)) -AsByteStream -PassThru | ForEach-Object { "$_" }) -join ','
  ([byte[]](3, 4) | Set-Content $d/a.bin -AsByteStream -PassThru | ForEach-Object { "$_" }) -join ','
  (Get-Item $d/a.bin).IsReadOnly = $true
  try { Set-Content $d/a.bin ([byte[]](1, 2)) -AsByteStream -EA Stop } catch { 'ro' }
  Set-Content $d/a.bin ([byte[]](9)) -AsByteStream -Force; (Get-Content $d/a.bin -AsByteStream) -join ' '; (Get-Item $d/a.bin).IsReadOnly
  (Get-Item $d/a.bin).IsReadOnly = $true; Clear-Content $d/a.bin -Force; (Get-Item $d/a.bin).Length; (Get-Item $d/a.bin).IsReadOnly
  Set-Content $d/n.bin ([byte[]](1..9)) -AsByteStream
  "t $((Get-Content $d/n.bin -AsByteStream -TotalCount 3) -join ' ') l $((Get-Content $d/n.bin -AsByteStream -Tail 2) -join ' ') z $((Get-Content $d/n.bin -AsByteStream -TotalCount 0) -join ' ') "
  Set-Content $d/bad.xml '<r'; Set-Content $d/good.xml '<r>ok</r>'
  Select-Xml -LiteralPath $d/bad.xml, $d/good.xml -XPath /r -ErrorAction SilentlyContinue | ForEach-Object { $_.Node.InnerText }
} finally { Remove-Item $d -Recurse -Force }
"c $((Get-Date '2024-05-06 07:08:09Z').ToUniversalTime().ToString('s'))"
Get-Date -Date '2024-05-06 07:08:09' -Format filedate
(Get-Date -Date '2024-05-06 07:08:09' -Format FileDateUniversal); (Get-Date -Date '2024-05-06 07:08:09' -Format filedatetimeuniversal)
Join-Path a b c d e | ForEach-Object { $_.Replace('\', '/') }
$t = [Math]; & { Set-StrictMode -Version Latest; try { $t::NoSuchProperty; 'wrong' } catch { "caught $_" } }
:outer switch (1) { 1 { 'first'; continue outer } 1 { 'wrong' } }
:outer switch (1, 2) { 1 { 'one'; continue outer } 2 { 'two' } default { 'd' } }
$x = 10; function F { [int]$x += 1; $x }; F; $x
function F2 { $x += 1; $x }; F2
& { [int]$q = 5; [int]$q += 2; $q }
foreach ($day in '2021-01-01', '2020-12-31', '2018-12-31', '2023-01-01') { Get-Date -Date $day -UFormat '%G-%g %Y-%y %V' }
$x = [pscustomobject]@{ N = 1 }; (& { $x; $x.N = 2; $x } | ConvertTo-Html -Fragment) -join ''
([pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 } | ConvertTo-Html -Fragment) -join ''
([pscustomobject]@{ A = 1; B = 3 }, [pscustomobject]@{ B = 2 } | ConvertTo-Html -Fragment) -join ''
(@{ A = 1 }, @{ B = 2 } | ConvertTo-Html -Fragment) -join ''
([pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 } | ConvertTo-Html -Fragment -As List) -join ''
Get-Unique -InputObject 5
Get-Unique -InputObject 5, 5, 6
& { $i = 0; while ($true) { ($i++) } } | Select-Object -Index 0, 2
1..5 | Select-Object -SkipLast 2 | Select-Object -First 1
1..5 | Select-Object -Index 3, 1
1..5 | Select-Object -Skip 1 -SkipLast 1
[pscredential]::Empty.GetNetworkCredential() -eq $null
class Foo { [string]$V = 'v' }; ([type]'Foo').Name; ([type]'Foo')::new().V
Add-Type 'public class SwitchProbe {}' -PassThru:$false; 'done'
Add-Type -PassThru @'
#if false
public class Missing {}
#else
public class Present1 {}
#endif
#if DEBUG || TRACE
public class Debugging {}
#elif true
public class Present2 {}
#endif
'@ | ForEach-Object Name
$x = [xml]'<root><N>before</N></root>'
$x.root
$x.root.N = 'after'
