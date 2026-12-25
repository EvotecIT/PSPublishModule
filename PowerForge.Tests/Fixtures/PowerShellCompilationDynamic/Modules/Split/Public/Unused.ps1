# Nothing calls this function, so what it needs does not stop the script.
function Get-Unused { [adsisearcher]'x'; Get-Service; Get-Content "$PSScriptRoot\x.txt" }
