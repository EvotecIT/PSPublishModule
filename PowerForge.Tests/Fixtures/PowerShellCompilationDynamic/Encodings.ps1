# How XML files are read, with and without a word about their encoding
$d = Join-Path $PSScriptRoot 'xml-probe'; $null = New-Item -ItemType Directory $d -Force
function Save($Name, $Encoding, $Text) { [IO.File]::WriteAllBytes("$d/$Name", [Text.Encoding]::GetEncoding($Encoding).GetPreamble() + [Text.Encoding]::GetEncoding($Encoding).GetBytes($Text)) }
$body = "<r><i n='1'>caf$([char]0xE9)</i></r>"
Save 'latin.xml' 'iso-8859-1' "<?xml version='1.0' encoding='iso-8859-1'?>$body"; Save 'utf16.xml' 'utf-16' "<?xml version='1.0' encoding='utf-16'?>$body"; [IO.File]::WriteAllText("$d/plain.xml", $body); [IO.File]::WriteAllText("$d/wrong.xml", "<?xml version='1.0' encoding='utf-16'?>$body")
[IO.File]::WriteAllText("$d/bad.xml", '<r><i>'); [IO.File]::WriteAllText("$d/space.xml", "<r>`n  <i>a</i>`n</r>"); [IO.File]::WriteAllText("$d/dtd.xml", '<!DOCTYPE r [<!ENTITY e "x">]><r><i>&e;</i></r>')
foreach ($f in 'latin', 'utf16', 'plain', 'wrong', 'space', 'dtd', 'bad') { $Error.Clear(); $r = @(Select-Xml -XPath '//i' -Path "$d/$f.xml" -ErrorAction SilentlyContinue); $e = @($Error); $t = "$($r[0].Node.InnerText)"; "$f $($r.Count) $($t.Length) $([int[]][char[]]$t) $(@($e).Count) $(@($e)[0].Exception.Message -replace [regex]::Escape($d))" }
(Select-Xml -XPath "//i[.='caf$([char]0xE9)']" -LiteralPath "$d/latin.xml").Node.n; $x = [xml]::new(); $x.Load("$d/latin.xml"); "loaded $([int[]][char[]]$x.r.i.InnerText)"; $x = [xml](Get-Content "$d/latin.xml" -Raw); "cast $([int[]][char[]]$x.r.i.InnerText)"; "bytes $(([IO.File]::ReadAllBytes("$d/latin.xml") | Where-Object { $_ -gt 127 }) -join ",")"
(Get-ChildItem "$d/latin.xml" | Select-Xml '//i').Node.InnerText.Length; Select-Xml '//i' "$d/latin.xml" | ForEach-Object { Split-Path $_.Path -Leaf; $_.Pattern }
([pscustomobject]@{ Path = "$d/plain.xml" }, [pscustomobject]@{ PSPath = "$d/plain.xml" } | Select-Xml '//i').Node.n; ([xml]'<r><i>n</i></r>' | Select-Xml '//i').Node.InnerText; ('<r><i>s</i></r>' | Select-Xml '//i').Path
# Entities of the document itself work, up to a limit. Others are never fetched.
[IO.File]::WriteAllText("$d/secret.txt", 'inside'); $place = "file:///$($d.Replace('\', '/').TrimStart('/'))"
function Entity([string]$Name, [string]$Text) { try { "$Name [$(([xml]$Text).r.i)]" } catch { "$Name $("$_" -match 'MaxCharactersFromEntities')" } }
Entity own '<!DOCTYPE r [<!ENTITY e "x">]><r><i>&e;</i></r>'; Entity file "<!DOCTYPE r [<!ENTITY e SYSTEM `"$place/secret.txt`">]><r><i>a&e;</i></r>"; Entity definition "<!DOCTYPE r SYSTEM `"$place/none.dtd`"><r><i>a</i></r>"
Entity long ('<!DOCTYPE r [<!ENTITY e "' + ('y' * 600) + '">]><r><i>&e;&e;</i></r>'); Entity nested ('<!DOCTYPE r [<!ENTITY a "' + ('y' * 100) + '"><!ENTITY b "' + ('&a;' * 100) + '">]><r><i>&b;</i></r>')
Remove-Item $d -Recurse
