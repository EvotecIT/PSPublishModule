# The order that folders and files are listed in.
$d = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()); $null = New-Item $d -ItemType Directory; Push-Location $d
try {
    foreach ($name in 'b-1', 'b1', 'b_1', 'a10', 'a2', 'Z', 'f', '~x', 'co-op', 'coop', 'B2', 'B-3') { Set-Content "$name.txt" 1; $null = New-Item "D$name" -ItemType Directory; Set-Content "D$name/k.txt" 1 }
    "$((Get-ChildItem).Name)"; "$(Get-ChildItem -Name)"; "$((Get-Item *).Name)"; "$((Get-ChildItem -Filter *.txt).Name)"; "$((Resolve-Path *.txt | Split-Path -Leaf))"
    "$((Get-ChildItem -Recurse -Name) -replace '\\', '/')"; "$((Get-ChildItem -Recurse -Name -Depth 1 -Filter *.txt) -replace '\\', '/')"
    "$((Get-ChildItem * -Include *.txt).Name)"; "$((Get-ChildItem -Recurse -Name -Include k*) -replace '\\', '/')"
    "$((Get-ChildItem -Recurse -Include k*).Directory.Name)"; "$((Get-ChildItem -Recurse -Exclude b*).FullName.Replace($d, ''))"
    # A plain search enters the folders in the order of the file system, which is only the same every time on Windows.
    if ($IsWindows) { "$((Get-ChildItem -Recurse).FullName.Replace($d, ''))" }
    $null = New-Item copy -ItemType Directory; "$((Copy-Item *.txt copy -PassThru).Name)"
    Remove-Item *.txt -Verbose 4>&1 | ForEach-Object { ("$_".TrimEnd('".') -split '[\\/]')[-1] }
} finally { Pop-Location; Remove-Item $d -Recurse -Force }
