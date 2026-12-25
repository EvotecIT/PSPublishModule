param([string]$Name = 'none')
"helper $Name [$($MyInvocation.InvocationName)] $($MyInvocation.MyCommand.Name) $($args.Count) $(Split-Path -Leaf $PSScriptRoot) $(Split-Path -Leaf $PSCommandPath)"
$shared = 'from the helper'
$script:viaScript = 'set'
function Get-Helped { "$shared, $Name, $(Split-Path -Leaf $PSCommandPath)" }
. $PSScriptRoot/deeper/nested.ps1
