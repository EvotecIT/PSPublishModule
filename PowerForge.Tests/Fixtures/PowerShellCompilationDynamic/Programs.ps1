# Running programs: output, exit codes, errors, input and how arguments are passed. Uses cmd and pwsh, so it runs on Windows.
function T($Name, $Action) { try { $r = & $Action; "$Name => $(($r | ForEach-Object { "$_" }) -join '|')" } catch { "$Name !! $_" } }
"before [$LASTEXITCODE]"; cmd /c 'exit 3'; "code $LASTEXITCODE"; cmd /c 'echo hi& echo there'
$o = cmd /c 'echo a& echo b'; $o.Count; $o.GetType().Name; "$LASTEXITCODE"; $o = cmd /c 'echo one'; $o.GetType().Name
$x = cmd /c 'echo e>&2' 2>$null; $null -eq $x; $m = cmd /c 'echo e>&2' 2>&1; "$m"; cmd /c 'echo out& echo err>&2& exit 2' *> $null; $LASTEXITCODE; cmd /c 'echo gone' > $null
cmd /c 'echo x>&2' 2>&1 | ForEach-Object { "merged $_" }; $nothing = cmd /c 'exit 0'; $null -eq $nothing; $blank = cmd /c 'echo.& echo z'; $blank.Count
T missing { nosuchprogram.exe a }; T missingpath { & 'C:\nope\x.exe' }; $blankName = ''; T empty { & $blankName }
"in text: $(cmd /c 'echo q')"; if (cmd /c 'exit 1') { 't' } else { 'f' }; cmd /c 'echo t1& echo t2' | Select-Object -First 1
function Set-Code { cmd /c 'exit 9' }; Set-Code; $LASTEXITCODE; $global:LASTEXITCODE
"a`nb" | findstr.exe /N .; 'x', 'y' | findstr.exe /N .; [pscustomobject]@{ p = 1 } | findstr.exe /N .; 1.5, 'q' | findstr.exe /N .
$show = [IO.Path]::Combine([IO.Path]::GetTempPath(), "pf-$([guid]::NewGuid())"); Set-Content "$show.ps1" '$args | ForEach-Object { "[$_]" }'; Set-Content "$show.cmd" '@echo [%1] [%2] [%3] [%4]'
$a = 'x', 'y z'; $path = 'C:\some dir\'; pwsh -NoProfile -File "$show.ps1" a 'b c' 'd"e' $null 1.50 0x10 $true $a a,b --k=v '-q w' 'tr\' 'tr s\' @a *.txt (1 + 1) $undefinedValue "x$a" -y:5 -p:Name=$a "$path" /p:Dir=$path
$batch = "$show.cmd"; & $batch a 'b c' 'q"r'; & "$show.cmd" 'x=1' 'a,b' 'c;d'; cmd /c echo 'a b' c 'd'; Remove-Item "$show.*"
$name = 'Show-It'; function Show-It($p) { "shown $p" }; & $name 5; & 'Show-It' 6; $n = 'Join-Path'; & $n a b; $exe = 'cmd'; & $exe /c 'echo amp'; & (Join-Path $env:SystemRoot 'System32\cmd.exe') /c 'echo full'; $b = { param($q) "block $q" }; & $b 7
function Test-Stop { $ErrorActionPreference = 'Stop'; cmd /c 'exit 5'; "still here $LASTEXITCODE" }; Test-Stop
$PSNativeCommandUseErrorActionPreference = $true; cmd /c 'exit 5'; 'next'; T native { $ErrorActionPreference = 'Stop'; cmd /c 'exit 5'; 'no' }; $PSNativeCommandUseErrorActionPreference = $false
cmd /c 'exit 6'; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
'never'
