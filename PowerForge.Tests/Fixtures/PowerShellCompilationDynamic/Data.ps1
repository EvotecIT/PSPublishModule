# Data files, data in text, joined text, time zones and updates.
$f = Join-Path ([IO.Path]::GetTempPath()) 'pf-data.psd1'
@'
# a comment
@{
    Name = 'x'; 'Quoted Key' = "dq `t tab ""in"" $true"   # trailing
    Num = 5; Neg = -3; Dbl = 1.5; Hex = 0xFF; KB = 2KB; Big = 12345678901; L = 5L; Dec = 1.5d
    List = 'a', 'b', 'c'
    One = @('single'); Empty = @(); Mixed = @(1; 'two'
      3)
    Nested = @{ A = @{ B = $null }; T = $true; F = $false }
    <# block
       comment #>
    Here = @"
line1
line2
"@
    HereS = @"
q'x
"@
    'a b' = 1
    1 = 'int key'
    Rows = @( @{ x = 1 }, @{ x = 2 } )
}
'@ | Set-Content $f
$d = Import-PowerShellDataFile $f
"$($d.GetType().Name) $($d.Count)"
foreach ($k in $d.Keys | ForEach-Object { "$_" } | Sort-Object) { $v = $d[$k]; if ($k -eq '1') { $v = $d[1] }; "$k = $(if ($null -eq $v) { 'null' } else { $v.GetType().Name + ' ' + ($v -join '|') })" }
$d.Nested.A.B -eq $null; $d.Nested.T; $d.Rows[1].x; $d.Mixed.Count; $d.name
(Import-PowerShellDataFile -LiteralPath $f).Name
"@{ A = Get-Date }" | Set-Content $f; try { Import-PowerShellDataFile $f } catch { '1' }
"'justtext'" | Set-Content $f; Import-PowerShellDataFile $f -ErrorVariable e -ErrorAction SilentlyContinue; "2 $e"
"@{ A = " | Set-Content $f; Import-PowerShellDataFile $f -ErrorVariable e -ErrorAction SilentlyContinue; "3 $e"
"@{ A = `$env:PATH }" | Set-Content $f; try { Import-PowerShellDataFile $f } catch { '4' }
Import-PowerShellDataFile nofile.psd1 -ErrorVariable e -ErrorAction SilentlyContinue; "5 $e"
"@{ A = 1; a = 2 }" | Set-Content $f; Import-PowerShellDataFile $f -ErrorVariable e -ErrorAction SilentlyContinue; "6 $e"
Remove-Item $f
$s = ConvertFrom-StringData "a = 1`n# c`n b=two words `n`nc=x=y\tz\\q"
"$($s.GetType().Name) $($s.Count) [$($s.a)] [$($s.b)] [$($s.c)]"
(ConvertFrom-StringData 'k:v;' -Delimiter ':').k
@('m=1','n=2') | ConvertFrom-StringData | ForEach-Object { $_.Keys }
try { ConvertFrom-StringData 'noequals' } catch { "$_" }
try { ConvertFrom-StringData "a=1`nA=2" } catch { "$_" }
$t = New-TemporaryFile; $t.Exists; $t.Length; $t.Extension; $t.GetType().Name; Remove-Item $t
1..3 | Join-String -Separator ', '; 'a','b' | Join-String -SingleQuote -Separator '+' -OutputPrefix '[' -OutputSuffix ']'; 'a','b' | Join-String -DoubleQuote
[pscustomobject]@{N='p'},[pscustomobject]@{N='q'} | Join-String N -Separator ';'; 1..3 | Join-String { $_ * 2 } -Separator '/'; 1.5,2 | Join-String -FormatString '{0:n2}' -Separator ' '; 1,2 | Join-String; $null | Join-String; @() | Join-String
(Get-TimeZone -Id UTC).Id; (Get-TimeZone).Id -eq [TimeZoneInfo]::Local.Id; (Get-TimeZone -ListAvailable).Count -gt 50; Get-TimeZone -Id nope -ErrorVariable e -ErrorAction SilentlyContinue; "$e"; (Get-TimeZone 'Coordinated*').Id -join ','
if ($IsWindows) { $h = @(Get-HotFix | Sort-Object HotFixID); $h.Count; $h[0].HotFixID; $h[0].InstalledOn -is [datetime]; @(Get-HotFix $h[0].HotFixID).Count; Get-HotFix KB1 -ErrorVariable e -ErrorAction SilentlyContinue; "$e"; ($h | Select-Object HotFixID, InstalledOn -First 2 | Out-String).Trim() }
