# Comma-separated text, comparing lists, searching text and file hashes.
$root = Join-Path ([IO.Path]::GetTempPath()) "pftables$PID"
New-Item $root -ItemType Directory -Force | Out-Null
Push-Location $root
$root = "$PWD"
function Fail($error_) { "error: $($error_.Exception.Message.Replace($root, 'ROOT'))" }
function Show { process { $_ | ConvertTo-Json -Compress } }

'== to csv'
[pscustomobject]@{ A = 'x"y'; B = 1.5; C = $null; D = [datetime]'2024-05-06 07:08:09'; E = $true; F = @(1, 2); G = @{ a = 1 }; H = [timespan]'01:02'; I = [DayOfWeek]1; J = '' } | ConvertTo-Csv
[pscustomobject]@{ A = 'x,y'; B = ''; C = "l`nm"; D = ' p' } | ConvertTo-Csv -UseQuotes AsNeeded
[pscustomobject]@{ A = 1; B = 'x,y' } | ConvertTo-Csv -UseQuotes Never -NoTypeInformation
[pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 } | ConvertTo-Csv
@{ x = 1 } | ConvertTo-Csv
[ordered]@{ x = 1; y = 2 } | ConvertTo-Csv -Delimiter ';' -NoHeader
'abc' | ConvertTo-Csv

'== from csv'
"a,b,`n1,2`n3,4,5,6`n`n `"q`"`"z`" , w x " | ConvertFrom-Csv | Show
'a,b', '"1', '2",3' | ConvertFrom-Csv | Show
'1,2' | ConvertFrom-Csv -Header x, y, z | Show
'a,,c', '1,2,3' | ConvertFrom-Csv -WarningAction SilentlyContinue | Show
'#TYPE x', 'a', '1' | ConvertFrom-Csv | Show
'a,b', '#1,2', '3,4' | ConvertFrom-Csv | Show
"a,b`n#1,2`n3,4" | ConvertFrom-Csv | Show
'a,b', ',', 'x', '1,2,', '"1"  ,"2"x', '"","",""', '  ,' | ConvertFrom-Csv | Show
'"a""b","c d"', '"x" y,z"w,v"' | ConvertFrom-Csv | Show
"a,b`r`n1,`"x`r`ny`"`r`n" | ConvertFrom-Csv | Show
"#Software: x`n#Fields: a b`n1 2" | ConvertFrom-Csv -Delimiter ' ' | Show
"a`tb", "1`t2" | ConvertFrom-Csv -Delimiter "`t" | Show
(ConvertFrom-Csv 'a,b', '1,2').b
@('a b' | ConvertFrom-Csv).Count
try { 'a,A', '1,2' | ConvertFrom-Csv } catch { Fail $_ }

'== files'
[pscustomobject]@{ A = 1; B = 'x' }, [pscustomobject]@{ A = 3; B = 'é' } | Export-Csv e.csv -NoTypeInformation
[pscustomobject]@{ B = 'y'; A = 2; C = 3 } | Export-Csv e.csv -Append
try { [pscustomobject]@{ Z = 'y' } | Export-Csv e.csv -Append -ErrorAction Stop } catch { Fail $_ }
[pscustomobject]@{ Z = 'y'; A = 4 } | Export-Csv e.csv -Append -Force
Get-Content e.csv | ForEach-Object { $_.Replace([string][char]233, 'E') }
try { [pscustomobject]@{ Z = 'y' } | Export-Csv e.csv -NoClobber -ErrorAction Stop } catch { Fail $_ }
Import-Csv e.csv | Where-Object A -ne 3 | Show
(Import-Csv e.csv)[1].B -eq [char]233
(Import-Csv e.csv | Where-Object A -gt 2).A
Import-Csv e.csv -Header p, q | Select-Object -First 1 | Show
try { Import-Csv missing.csv -ErrorAction Stop } catch { Fail $_ }
@() | Export-Csv empty.csv
(Get-Item empty.csv).Length

'== compare'
Compare-Object 1, 2, 3 2, 3, 4
Compare-Object a, b, c c, b, a -IncludeEqual | Show
Compare-Object a, A a, a -CaseSensitive | Show
Compare-Object 1, 5, 3, 9 9, 2, 3, 5, 7 -IncludeEqual | Show
Compare-Object 1, 2 '1', '2'
Compare-Object 1, 2, 3 1, 3, 4 -ExcludeDifferent | Show
$x = [pscustomobject]@{ N = 'a'; V = 1 }, [pscustomobject]@{ N = 'b'; V = 2 }
$y = [pscustomobject]@{ N = 'a'; V = 3 }, [pscustomobject]@{ N = 'c'; V = 2 }
Compare-Object $x $y -Property N
Compare-Object $x $y -Property N, V -IncludeEqual | Show
@(Compare-Object $x $y).Count
'a', 'b' | Compare-Object b | Show
Compare-Object @() a | Show
try { Compare-Object a $null } catch { Fail $_ }

'== search'
Set-Content s.txt 'one two', 'Two three', 'four two two'
Select-String two s.txt
Select-String -Path s.txt -Pattern two -AllMatches | ForEach-Object { "$($_.LineNumber) $($_.Matches.Count) $($_.Filename) $("$_".Replace($root, 'ROOT'))" }
'abc', 'xbz' | Select-String b
('abc' | Select-String z -NotMatch).Line
('abc' | Select-String b -NotMatch) -eq $null
(Select-String t.o s.txt -SimpleMatch).Count
(Select-String two s.txt -List -CaseSensitive).Line
Select-String two s.txt -Quiet
"[$('abc' | Select-String z -Quiet)]"
Select-String two s.txt -Raw
(Select-String 'th(r)' s.txt).Matches.Groups[1].Value
Select-String -Pattern a, o -Path s.txt | ForEach-Object { "$($_.LineNumber) $($_.Pattern) $($_.Matches.Value)" }
Get-Item s.txt | Select-String three | ForEach-Object LineNumber
5, 15 | Select-String 5 | ForEach-Object { "$($_.LineNumber) $($_.Path) $_" }
(Select-String two s.txt -SimpleMatch)[0].Matches.Count
try { Select-String two missing.txt -ErrorAction Stop } catch { Fail $_ }

'== hash'
Set-Content h.txt abc -NoNewline
Get-FileHash h.txt | ForEach-Object { "$($_.Algorithm) $($_.Hash)" }
(Get-FileHash h.txt -Algorithm md5).Hash
Get-Item h.txt | Get-FileHash -Algorithm SHA1 | ForEach-Object { "$($_.Algorithm) $($_.Hash) $(Split-Path $_.Path -Leaf)" }
try { Get-FileHash missing.txt -ErrorAction Stop } catch { Fail $_ }
Pop-Location
Remove-Item $root -Recurse
