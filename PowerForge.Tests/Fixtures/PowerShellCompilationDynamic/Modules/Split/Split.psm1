# The loader that many script modules use.
$Public = @( Get-ChildItem -Path $PSScriptRoot\Public\*.ps1 -ErrorAction SilentlyContinue -Recurse )
$Private = @( Get-ChildItem -Path $PSScriptRoot\Private\*.ps1 -ErrorAction SilentlyContinue -Recurse )
$FoundErrors = @(
    foreach ($Import in @($Private + $Public)) {
        try { . $Import.FullName } catch { Write-Error -Message "Failed to import functions from $($Import.FullName): $_"; $true }
    }
)
if ($FoundErrors.Count -gt 0) { Write-Warning 'Importing the module failed.'; break }
$script:Count = 10; $Hidden = 'hidden'; $x = 'module x'
Write-Output 'this output is discarded'; Write-Host 'module is loading'
Set-Alias gmod Get-Mod
Export-ModuleMember -Function '*' -Alias '*'
