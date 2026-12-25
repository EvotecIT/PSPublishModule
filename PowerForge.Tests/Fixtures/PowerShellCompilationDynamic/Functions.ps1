# Function binding, scopes and script blocks.
function Add([int]$A, [int]$B = 10) { $A + $B }
Add 1; Add 1 2; Add -B 5 -A 6; Add '7' '8'
function Pipe { param([Parameter(ValueFromPipeline)]$X, [string]$P='p') begin { "b$P" } process { "i$X" } end { 'e' } }
1..3 | Pipe -P q; Pipe -X 9; @() | Pipe
function Names { param([Parameter(ValueFromPipelineByPropertyName)][string]$Name, [Parameter(ValueFromPipelineByPropertyName)][Alias('Y')][int]$Years) process { "$Name/$Years" } }
[pscustomobject]@{Name='a';Y=3},[pscustomobject]@{Name='b';Years=4} | Names
function Outer { $v = 'outer'; Inner; $v }; function Inner { $v; $v = 'inner'; $v }; Outer
$script:count = 0; function Bump { $script:count++ }; Bump; Bump; $count
function Ret { 'a'; return 'b'; 'c' }; (Ret).Count; Ret
function None {}; $r = None; $null -eq $r; @(None).Count; @($null).Count; (None | ForEach-Object { 'x' }); ($null | ForEach-Object { 'n' })
function Sw([switch]$On) { if ($On) {'on'} else {'off'}; $On.IsPresent }; Sw -On; Sw; Sw -On:$false
function Splat($A,$B,[switch]$C) { "$A|$B|$C" }; $p = @{A=1;B=2;C=$true}; Splat @p; $l = 3,4; Splat @l
function Args2 { $args.Count; $args[1] }; Args2 a b c
function Fact($n) { if ($n -le 1) { return 1 }; $n * (Fact ($n - 1)) }; Fact 10; Fact 20
function V { param([ValidateSet('A','B')]$S, [ValidateRange(1,5)][int]$R=1) "$S$R" }; V A; try { V C } catch { 'bad set' }; try { V A 9 } catch { 'bad range' }
function M { param([Parameter(Mandatory)]$Q) "q$Q" }; try { M -Q $null } catch { "$_" }
function Bound { param($A,$B) $PSBoundParameters.Count; $PSBoundParameters.ContainsKey('A') }; Bound -A 1
$sb = { param($x) $x * 2 }; & $sb 4; & { 'inline' }; $sb.Invoke(5); $v = 'x'; & { $v; $v = 'y' }; $v
filter Dbl { $_ * 2 }; 1,2 | Dbl; function InputF { $input.Count }; 1,2,3 | InputF
function Get-Nested { function Local { 'local' }; Local }; Get-Nested; try { Local } catch { 'not found' }
function Arr { ,@(1,2,3) }; (Arr).Count; $g = Arr; $g.Count; function Emp { return @() }; $null -eq (Emp)
function Named { param([string]$First, [string]$Second) "$First-$Second" }; Named -Second 2 1; Named -F a -S b

'-- aliases and scopes'
Set-Alias LoopA LoopB; Set-Alias LoopB LoopA; try { LoopA } catch { "caught $_" }
function Reg { function global:Get-V { 42 }; function script:Get-S { 43 }; function local:Get-L { 44 }; Get-L }; Reg; Get-V; Get-S; try { Get-L } catch { 'no L' }
function Install-Alias { Set-Alias MyEcho Write-Host -Scope Global; Set-Alias Mine Write-Host }
Install-Alias; MyEcho 'ok'; try { Mine 'x' } catch { 'gone' }
Set-Alias Once Write-Host; try { New-Alias Once Write-Warning -ErrorAction Stop } catch { "$_" }; Once 'kept'
function Write-Output { param($x) "custom:$x" }; Set-Alias mine echo; mine hello; echo there
