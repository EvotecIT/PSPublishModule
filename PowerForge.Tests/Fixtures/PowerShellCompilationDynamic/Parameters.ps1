# What binds, what is checked and what stays checked. Every line reports a value or an error.
function Try-It([string]$Name, [scriptblock]$Code) { try { "$Name $(& $Code)" } catch { "$Name failed" } }
function Join-Both { [CmdletBinding()] param([Parameter(ValueFromPipelineByPropertyName)]$A = 'da', [Parameter(ValueFromPipelineByPropertyName)]$B = 'db') process { "$A|$B|$(($PSBoundParameters.Keys | Sort-Object) -join ',')" } }
[pscustomobject]@{ A = 1; B = 'first' }, [pscustomobject]@{ A = 2 }, [pscustomobject]@{ B = 3 } | Join-Both
[pscustomobject]@{ A = 1; B = 'first' }, [pscustomobject]@{ A = 2 } | Join-Both -B given
function Join-Whole { param([Parameter(ValueFromPipeline)]$Whole, [Parameter(ValueFromPipelineByPropertyName)][string]$Name) process { "$($Whole.Id)|$Name|$($PSBoundParameters.Count)" } }
[pscustomobject]@{ Id = 1; Name = 'alpha' }, [pscustomobject]@{ Id = 2 } | Join-Whole
function Show-Bound { param([Parameter(ValueFromPipeline)]$X) begin { $PSBoundParameters.ContainsKey('X') } process { "$X $($PSBoundParameters.ContainsKey('X'))" } }
1, 2 | Show-Bound
function Show-Input { process { "p:$input" } end { "e:$(@($input).Count)" } }
1, 2 | Show-Input
function Show-All { "all:$input" }
1, 2 | Show-All
function Set-Checked { param([ValidateSet('ok', 'fine')][string]$X, [ValidateRange(1, 5)][int]$N = 9) try { $X = 'bad' } catch { 'kept' }; $X; $X = 'fine'; $X; $N; try { $N = 7 } catch { 'range' }; $N }
Set-Checked ok
function Set-List([int[]]$X, [string]$S, [hashtable]$H) { "$($null -eq $X) $($S.Length) $($null -eq $H)"; $X = '7'; $X.GetType().Name; $S = 5; $S.GetType().Name }
Set-List
function Test-Flag { param([switch]$Flag, $Other) "$Flag $Other" }
Try-It twice { Test-Flag -Flag -Flag }
Try-It again { Test-Flag -Other 1 -Other 2 }
function Test-NotNull { param([ValidateNotNull()]$X) "ok[$X]" }
Try-It nn1 { Test-NotNull '' }
Try-It nn2 { Test-NotNull @() }
Try-It nn3 { Test-NotNull $null }
Try-It nn4 { Test-NotNull @(1, $null) }
function Test-NotEmpty { param([ValidateNotNullOrEmpty()][object[]]$X) "ok[$X]" }
Try-It ne1 { Test-NotEmpty @(1, $null) }
Try-It ne2 { Test-NotEmpty @(1, '') }
Try-It ne3 { Test-NotEmpty @(1, 2) }
Try-It ne4 { Test-NotEmpty @() }
function Test-Set { param([ValidateSet('a', 'b')]$X) "ok[$X]" }
Try-It s1 { Test-Set $null }
Try-It s2 { Test-Set @('a', 'b') }
Try-It s3 { Test-Set @() }
function Test-Range { param([ValidateRange(1, 5)]$X) "ok[$X]" }
Try-It r1 { Test-Range $null }
Try-It r2 { Test-Range @(1, 9) }
Try-It r3 { Test-Range '3' }
function Test-Pattern { param([ValidatePattern('^a')]$X) "ok[$X]" }
Try-It p1 { Test-Pattern $null }
Try-It p2 { Test-Pattern abc }
function Test-Length { param([ValidateLength(1, 3)]$X) "ok[$X]" }
Try-It l1 { Test-Length $null }
Try-It l2 { Test-Length 12 }
Try-It l3 { Test-Length 'ab' }
function Test-Count { param([ValidateCount(1, 2)]$X) "ok[$X]" }
Try-It c1 { Test-Count $null }
Try-It c2 { Test-Count @(1, 2) }
Try-It c3 { Test-Count @() }
Try-It c4 { Test-Count 1 }
function Test-AllowNull { param([Parameter(Mandatory)][AllowNull()][string]$X) "ok[$X]" }
Try-It a1 { Test-AllowNull '' }
Try-It a2 { Test-AllowNull $null }
function Test-AllowEmpty { param([Parameter(Mandatory)][AllowEmptyString()]$X) "ok[$X]" }
Try-It a3 { Test-AllowEmpty '' }
Try-It a4 { Test-AllowEmpty $null }
Try-It a5 { Test-AllowEmpty @() }
function Test-AllowNone { param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$X) "ok[$($X.Count)]" }
Try-It a6 { Test-AllowNone @() }
Try-It a7 { Test-AllowNone $null }
function Test-Strings { param([Parameter(Mandatory)][string[]]$X) "ok[$X]" }
Try-It a8 { Test-Strings @('a', '') }
Try-It a9 { Test-Strings @('a', 'b') }
function Test-Objects { param([Parameter(Mandatory)][object[]]$X) "ok[$X]" }
Try-It b1 { Test-Objects @('a', $null) }
Try-It b2 { Test-Range 1.4 }
Try-It b3 { Test-Range 5.6 }
function Show-Splat { param($A, [switch]$F) "$A $F" }
$given = @{ A = 1; F = $true }; Show-Splat @given -A 2; Show-Splat @given -F:$false
function Set-Mandatory([Parameter(Mandatory, ValueFromPipelineByPropertyName)]$B, [Parameter(ValueFromPipelineByPropertyName)]$A) { process { "$A $B" } }
[pscustomobject]@{ A = 1 }, [pscustomobject]@{ B = 2 } | Set-Mandatory
function Get-Checked { param([Parameter(ValueFromPipeline)][ValidateSet('a')]$X) process { "got $X" } }
'b', 'a' | Get-Checked
function Get-Typed { param([Parameter(ValueFromPipeline)][int]$X, [Parameter(ValueFromPipelineByPropertyName)][int]$Y = 3) process { "$X $Y" } }
[pscustomobject]@{ Y = 5 }, 'x', '6' | Get-Typed
