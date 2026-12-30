$script:Prefix = 'base'
function Get-BaseName { param($N) "$script:Prefix-$N" }
