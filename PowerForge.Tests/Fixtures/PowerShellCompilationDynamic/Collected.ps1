# What the common parameters collect while a command runs.
function show($n,$v){ "$n [" + $(if($null -eq $v){'null'}else{$v.GetType().Name + ' ' + @($v).Count + ': ' + (@($v|%{ "$($_.GetType().Name)=$_".Replace("$PWD", '~')}) -join ' ; ')}) + ']' }
Get-Item nope1 -ErrorAction SilentlyContinue -ErrorVariable e1; show e1 $e1
Get-Item nope2 -ErrorAction Ignore -ErrorVariable e2; show e2 $e2
Get-Item nope4 -EA SilentlyContinue -EV +e1; show e1plus $e1
Get-Item . -ErrorVariable e5 | out-null; show e5 $e5
1..3 | Where-Object { $_ -gt 1 } -OutVariable o1 | out-null; show o1 $o1
1..3 | ForEach-Object { $_ * 2 } -ov +o1 | Out-Null; show o1 $o1
$z = Write-Output 5 -OutVariable o2; show o2 $o2
Write-Output (1,2) -NoEnumerate -OutVariable o3 | Out-Null; show o3 $o3
function f { [CmdletBinding()] param([string]$A) Get-Item nopeA; Write-Warning w1; Write-Error 'mine'; Write-Host hosted; Write-Information info1; $PSBoundParameters.Keys | sort; 'out'; $PSCmdlet.WriteObject('obj') }
f -A x -ErrorVariable e6 -WarningVariable w6 -OutVariable o6 -InformationVariable i6 -ErrorAction SilentlyContinue -WarningAction SilentlyContinue; show e6 $e6; show w6 $w6; show o6 $o6; show i6 $i6
function g { [CmdletBinding()] param() try { throw 'inner' } catch { 'handled' } }
g -ErrorVariable e7; show e7 $e7
function hh { [CmdletBinding()] param() 1/0; 'after' }
hh -ErrorVariable e8 2>$null; show e8 $e8
function t { [CmdletBinding()] param() throw 'T' }
try { t -ErrorVariable e9 } catch { "c $_" }; show e9 $e9
function p { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$X) process { Write-Error "p$X"; $X } }
1..2 | p -ErrorVariable ea1 -ea SilentlyContinue | p -ErrorVariable ea2 -ea SilentlyContinue | out-null; show ea1 $ea1; show ea2 $ea2
1..3 | ForEach-Object { $_ * 10 } -PipelineVariable pv | ForEach-Object { "$pv/$_" }; show pv $pv
function q { [CmdletBinding()] param() 1; 2 }
q -PipelineVariable qq | ForEach-Object { "q $qq $_" }
Write-Warning hidden -WarningAction SilentlyContinue -WarningVariable w1; show w1 $w1
Write-Warning hidden -WarningAction Ignore -WarningVariable w2; show w2 $w2
Write-Host hello -InformationVariable i1; show i1 $i1
$h=@{ErrorVariable='sp';ErrorAction='SilentlyContinue'}; Get-Item nopeS @h; show sp $sp
function s2 { param($a) "simple $args" }; s2 1 -ErrorVariable zz
Get-Item nope9 -ErrorVariable script:sv -ea 0; show sv $script:sv
Get-ChildItem -Path nopeC,nopeD -ErrorVariable two -ErrorAction SilentlyContinue; show two $two
$e1.GetType().FullName
if ($e5) {'has'} else {'none'}
Write-Verbose vv -Verbose; Get-Date -Verbose:$false | Out-Null
$r = Write-Output a b c -OutVariable ob; $ob[1]; $ob.Count
function noout { [CmdletBinding()] param() }; noout -OutVariable no; show no $no
function text($n, $v) { "$n $(@($v).Count): " + ((@($v) | ForEach-Object { "$_".Replace("$PWD", '~') }) -join ' ; ') }
function k1 { [CmdletBinding()] param() try { 1/0 } catch { 'c' }; 'x'.Substring(9); 'go' }
k1 -ErrorVariable a1 2>$null; text a1 $a1
function k2 { [CmdletBinding()] param() Get-Item nope -ea 0; Get-Item nope2 -ea 4; k3 }
function k3 { [CmdletBinding()] param() Write-Error 'deep' }
k2 -ev a2 -ErrorAction 0; text a2 $a2
Get-Item nope -ErrorAction 0; $ErrorActionPreference = 0; Get-Item nope; Write-Error silent; $ErrorActionPreference = 'Continue'
try { Get-Item nope -ea 1 } catch { 'stopped' }
$WarningPreference = 0; Write-Warning no; $WarningPreference = 2; Write-Warning yes
Write-Warning no2 -WarningAction 0
function k4 { [CmdletBinding()] param() $PSCmdlet.ThrowTerminatingError([System.Management.Automation.ErrorRecord]::new([Exception]::new('tt'),'Id','NotSpecified',$null)) }
try { k4 -ev a4 } catch { "c $_" }; $a4.Count
function k6 { [CmdletBinding()] param([int]$N) $N }
try { k6 -N abc -ErrorVariable a6 } catch { 'bind' }; $a6.Count
$a7 = 'old'; Get-Item nope -ea 0 -ErrorVariable +a7; "$($a7.Count)"
function outer { [CmdletBinding()] param() $o = inner -OutVariable l; "l=$l o=$o" }
function inner { [CmdletBinding()] param() 1; 2 }
outer -OutVariable big | Out-Null; "$big"
1..5 | Select-Object -First 2 -OutVariable s1 | Out-Null; "$s1"
1..5 | Write-Output -OutVariable s2 | Select-Object -First 2; "$s2"
function pp { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$I) process { $I * 2 } }
1..3 | pp -PipelineVariable outerv | ForEach-Object { $_ + 1 } -PipelineVariable second | ForEach-Object { "$outerv $second $_" }
Get-Item . -ov files | Out-Null; $files.Count
$x = @(pp -I 4 -ov v1); "$($v1[0]) $($v1.GetType().Name)"
@{a=1} | ForEach-Object -OutVariable t1 { $_.a } ; $t1.Count
Write-Error 'e' -ErrorVariable we -ErrorAction SilentlyContinue; "$we"
# A program that writes to the console itself leaves nothing to collect.
function n { [CmdletBinding()] param() if ($IsWindows) { cmd /c echo direct } else { /bin/echo direct }; $(if ($IsWindows) { cmd /c echo inner } else { /bin/echo inner }); 'out' }
n -OutVariable o9; show o9 $o9; n -OutVariable o9 | ForEach-Object { $_ }; show o9 $o9; $z = n -OutVariable o9; show o9 $o9; show z $z
function n2 { [CmdletBinding()] param() n -OutVariable script:o10 }
n2 -OutVariable o9; show o9 $o9; show o10 $o10
