# Uses parameters that only PowerShell 7 has
$folder = New-Item (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())) -ItemType Directory
Set-Location $folder

# XML elements read and write as properties
[xml]$x = '<r a="1"><s>t</s><i n="x">1</i><i n="y">2</i><c><d>5</d></c><e/></r>'
"$($x.r.a) $($x.r.s) $($x.r.c.d) $($x.r.i.Count) $($x.r.i[1].n) $($x.r.i[1].'#text')"
"$x|$($x.r)|$($x.r.i)|$($x.r.s.GetType().Name)"
foreach ($item in $x.r) { $item.Name }
($x.r.i | Where-Object n -eq 'y').InnerText
$x.r.s = 'new'; $x.r.a = '9'; $x.r.c.d = 7; $x.OuterXml
try { $x.r.nope = 1 } catch { "$_" }
try { $x.r.i = 'a' } catch { "$_" }
try { [xml]'<a>' } catch { "$_" }
$added = $x.CreateElement('added'); $added.InnerText = 'v'; $null = $x.r.AppendChild($added); $x.r.added
if ($x.r.e) { 'full' } else { 'empty' }
(Select-Xml -Xml $x -XPath '//i').Node.n
'<?xml version="1.0"?>', '<a>', '<b>1</b></a>' | Set-Content t.xml
[xml]$read = Get-Content t.xml; $read.a.b
$loaded = [System.Xml.XmlDocument]::new(); $loaded.Load("$PWD/t.xml"); $loaded.a.b
$x.r.i

# Secrets
$secret = ConvertTo-SecureString 'pa ss' -AsPlainText -Force
$secret.Length
"$secret"
ConvertFrom-SecureString $secret -AsPlainText
$key = [byte[]](1..16)
$text = ConvertFrom-SecureString $secret -Key $key
$text.Substring(0, 32)
ConvertFrom-SecureString (ConvertTo-SecureString $text -Key $key) -AsPlainText
$credential = New-Object System.Management.Automation.PSCredential('DOM\ann', $secret)
"$($credential.UserName) $($credential.GetNetworkCredential().UserName) $($credential.GetNetworkCredential().Domain) $($credential.GetNetworkCredential().Password)"
function Show-Name { param([PSCredential] $Credential) $Credential.UserName }
Show-Name $credential
try { ConvertTo-SecureString 'zz' } catch { "$_" }

# HTML
$rows = [pscustomobject]@{ A = 1; B = 'x<y&"' }, [pscustomobject]@{ A = 2; B = $null }
$rows | ConvertTo-Html -Title T -PreContent '<p>a</p>' -PostContent 'z'
$rows | ConvertTo-Html -Fragment -As List
$rows | ConvertTo-Html -Head '<style>s</style>' -Property @{ n = 'Q'; e = { $_.A * 2 } }, B
ConvertTo-Html -Body 'only'

# Bytes, parts of files and archives
Set-Content b.bin ([byte[]](1, 2, 255)) -AsByteStream
"$(Get-Content b.bin -AsByteStream) $((Get-Content b.bin -AsByteStream -Raw).GetType().Name)"
Set-Content l.txt 1, 2, 3, 4, 5
"$(Get-Content l.txt -TotalCount 2) $(Get-Content l.txt -Tail 2)"
Clear-Content l.txt; (Get-Item l.txt).Length
$null = New-Item z/s -ItemType Directory; 'a' | Set-Content z/a.txt; 'b' | Set-Content z/s/b.txt
Compress-Archive z z.zip
Compress-Archive z/* flat.zip
foreach ($file in 'z.zip', 'flat.zip') { $zip = [IO.Compression.ZipFile]::OpenRead("$PWD/$file"); ($zip.Entries | ForEach-Object FullName | Sort-Object) -join ','; $zip.Dispose() }
try { Compress-Archive z z.zip -ErrorAction Stop } catch { $_.Exception.Message.Replace("$PWD", '') }
Expand-Archive z.zip out; Get-Content out/z/s/b.txt
'changed' | Set-Content out/z/a.txt
Expand-Archive z.zip out -ErrorAction SilentlyContinue; Get-Content out/z/a.txt
Expand-Archive z.zip out -Force; Get-Content out/z/a.txt
# An archive cannot write outside its folder.
$zip = [IO.Compression.ZipFile]::Open("$PWD/bad.zip", 'Create'); $entry = $zip.CreateEntry('../outside.txt').Open(); $entry.WriteByte(65); $entry.Dispose(); $zip.Dispose()
try { Expand-Archive bad.zip inside -Force -ErrorAction Stop } catch { }
Test-Path outside.txt

Set-Location ..
Remove-Item $folder -Recurse -Force
