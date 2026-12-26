$ExecutionContext.SessionState.PSVariable.GetValue('PID') -eq $PID; "$($ExecutionContext.SessionState.PSVariable.GetValue('PWD'))" -eq "$PWD"; $ExecutionContext.SessionState.PSVariable.GetValue('true'); $ExecutionContext.SessionState.PSVariable.GetValue('HOME') -eq $HOME; "[$($ExecutionContext.SessionState.PSVariable.GetValue('nope'))] $($ExecutionContext.SessionState.PSVariable.GetValue('nope', 'other')) $($ExecutionContext.SessionState.PSVariable.GetValue('PID', 'other') -eq $PID)"; $ExecutionContext.SessionState.PSVariable.GetValue('IsWindows') -eq $IsWindows; $ExecutionContext.SessionState.PSVariable.GetValue('ErrorActionPreference'); "[$($ExecutionContext.SessionState.PSVariable.GetValue('null', 'x'))]"; $ExecutionContext.SessionState.PSVariable.GetValue('global:PID') -eq $PID
function Show { [CmdletBinding()] param($A) "$($ExecutionContext.SessionState.PSVariable.GetValue('A'))" }; Show 5
$zero = $null; "[$($ExecutionContext.SessionState.PSVariable.GetValue('zero', 'fallback'))]"; try { $ExecutionContext.SessionState.PSVariable.Set('PID', 1); 'set' } catch { 'refused' }; try { $ExecutionContext.SessionState.PSVariable.Set('true', 1); 'set' } catch { 'refused' }; try { $ExecutionContext.SessionState.PSVariable.Remove('PID'); 'removed' } catch { 'kept' }; $PID -gt 1
$f = New-TemporaryFile; $n = "`n"
# In these texts ~ stands for a backtick and | for the end of a line.
foreach ($end in "`n", "`r`n") {
  foreach ($text in '@{ a = "ab~|cd" }', '@{ a = "ab~|" }', '@{ a = "~|~|cd~|~n" }', '@{ a = "p|q" }', "@{ a = 'x~|y' }", '@{ a = "~n~t~0~e~u{41}~q~$ ~" ~~" }', "@{ a = @'|h~|i|'@ }", '@{ a = @"|h~|i|"@ }', '@{ a = @"|h~||i|"@ }', '@{ a = @"|h~|"@ }', '@{ a = ~| 5 }', '@{ a = 5 ~| }', '@{ a ~| = 6 }', "@{ a = 'q', ~| 'r' }") {
    [IO.File]::WriteAllText($f, $text.Replace('~', "``").Replace('|', $end))
    try { $t = Import-PowerShellDataFile $f -ErrorAction Stop; "$text " + (([string]$t['a']).ToCharArray().ForEach({ [int]$_ }) -join ' ') } catch { "$text refused" }
  }
}
Remove-Item $f
function f { [CmdletBinding()] param($Value, $Other) "[$Value][$Other]" }
foreach ($key in 'f:Val*', 'f:*', 'f:V?lue', 'f:[VO]*', 'f:Val', 'f:*e*', '*:Oth*', 'f:x*', 'f:VAL*') { $PSDefaultParameterValues = @{ $key = 42 }; "$key $(f) $(f -Value 1) $(f -Other 2)" }
function g { [CmdletBinding()] param([Alias('Nick')]$Name, $Deep) "[$Name][$Deep]" }
foreach ($key in 'g:Nick', 'g:Ni*', 'g:N*', 'g:Na*', 'g:D*') { $PSDefaultParameterValues = @{ $key = 7 }; "$key $(g)" }
# Which of the names a warning mentions depends on the order in which PowerShell reads the table.
$PSDefaultParameterValues = @{ 'g:Name' = 1; 'g:Na*' = 2 }; @(g 3>&1) -replace 'alias: \S+', 'alias'; $PSDefaultParameterValues = [ordered]@{ 'g:De*' = 1; 'g:Dee*' = 2 }; g
$PSDefaultParameterValues = @{ 'Get-Date:For*' = 'yyyy' }; Get-Date 2020-01-02; $PSDefaultParameterValues = @{ 'Join-Path:Child*' = 'kid' }; (Join-Path top) -replace '\\', '/'
$PSDefaultParameterValues = @{ 'ForEach-Object:Input*' = 9 }; ForEach-Object { "i$_" }; $PSDefaultParameterValues = @{ 'f:Out*' = 'kept' }; f | Out-Null; "[$kept]"; $PSDefaultParameterValues = @{ 'Write-Output:OutV*' = 'kept2' }; Write-Output 5 | Out-Null; "[$kept2]"
$PSDefaultParameterValues = @{ 'New-Object:Arg*' = 77 }; (New-Object System.Text.StringBuilder).Capacity; $PSDefaultParameterValues = @{ 'Write-Error:ErrorA*' = 'SilentlyContinue' }; Write-Error hush; 'end'
$PSDefaultParameterValues.Clear()
function g { [CmdletBinding()] param([Alias('Nick')]$Name, $Deep) "[$Name][$Deep]" }
$PSDefaultParameterValues = [ordered]@{ '*:Name' = 1; 'g:Name' = 2 }; @(g 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = [ordered]@{ 'g:Name' = 2; '*:Name' = 1 }; @(g 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = [ordered]@{ 'g:Name' = 2; 'g:Nick' = 2 }; @(g 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = [ordered]@{ 'g:Name' = 1; 'g:Nick' = 2; 'g:Na*' = 3 }; @(g 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = [ordered]@{ 'g:Name' = 1; 'g:Nick' = 2 }; @(g -Name 5 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = [ordered]@{ 'g:Name' = 'a'; 'g:Nick' = 'A' }; @(g 3>&1) -replace 'alias: \S+', 'alias'
$PSDefaultParameterValues = @{ 'g:*' = 1 }; $WarningPreference = 'SilentlyContinue'; g; $WarningPreference = 'Continue'; g -WarningAction SilentlyContinue; g -WarningVariable w; "w $($w.Count)"; @(g 3>&1).Count
$PSDefaultParameterValues = @{ '*:*' = 1 }; g; 'x' | Write-Output; 1 | ForEach-Object { $_ }; $null = New-Object System.Text.StringBuilder; Get-Date -Date 2020-01-01 -Format yyyy
$PSDefaultParameterValues = @{ 'g:Error*' = 1; 'g:Warning*' = 2 }; $both = @(g 3>&1); ($both | ForEach-Object { "$_" } | Sort-Object) -join '|'
$PSDefaultParameterValues = @{ 'g:nope*' = 1; 'g:Nam' = 1; 'Get-Date:Form' = 'yyyy'; 'ForEach-Object:Input' = 5; 'New-Object:Argument' = 5 }; g; (Get-Date 2020-01-02).Year; ForEach-Object { "[$_]" }; (New-Object System.Text.StringBuilder).Capacity
$PSDefaultParameterValues = @{ 'g:ov' = 'kept' }; $null = g; "$kept"; $PSDefaultParameterValues = @{ 'g:o[v]' = 'kept3' }; $null = g; "$kept3"
$PSDefaultParameterValues = @{ 'g:Na`*' = 1 }; g; $PSDefaultParameterValues = @{ "'g':Name" = 1 }; g; $PSDefaultParameterValues = @{ "g:'Name'" = 1 }; g; $PSDefaultParameterValues = @{ 'g : Name ' = 1 }; g
