<#
.SYNOPSIS
Proves command help is exported for a module that resolves assemblies with a script block and imports slowly.
.PARAMETER ModulePath
Path to the Desktop PSPublishModule bootstrapper, packaged with its dependencies.
.PARAMETER WorkPath
Empty directory that the calling test owns and removes.
.OUTPUTS
Writes DOCUMENTATION_COMMAND_HELP_OK on success and throws on a contract failure.
#>
param(
    [Parameter(Mandatory = $true)]
    [string] $ModulePath,
    [Parameter(Mandatory = $true)]
    [string] $WorkPath
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'This regression requires Windows PowerShell 5.1.'
}
Import-Module -Name $ModulePath -ErrorAction Stop

# While a script block handles AssemblyResolve, opening a runspace on a thread that has none can overflow the stack
# and end the process. PowerShell shortens the script block's text for its error, and loading the string for that
# asks the same handler again, so the handler below must stay longer than 40 characters. The import also outlasts
# the default help timeout, and the module exports its own Get-Help. Neither may cost any command help.
$moduleRoot = Join-Path $WorkPath 'DocumentationResolver'
$null = New-Item -ItemType Directory -Path $moduleRoot
[IO.File]::WriteAllText((Join-Path $moduleRoot 'DocumentationResolver.psd1'), @'
@{
    RootModule = 'DocumentationResolver.psm1'
    ModuleVersion = '1.0.0'
    GUID = '0b7a3f0e-6a5c-4c59-9d0e-3a1c2f6b8d47'
    Author = 'Documentation regression fixture'
    FunctionsToExport = @('Get-FirstResolverCommand', 'Get-SecondResolverCommand', 'Get-Help')
}
'@)
[IO.File]::WriteAllText((Join-Path $moduleRoot 'DocumentationResolver.psm1'), @'
$resolver = [ResolveEventHandler] {
    param($Source, $Request)
    # Resolves nothing, like a module resolver that is asked for an assembly it does not own.
    return $null
}
[AppDomain]::CurrentDomain.SetData('DocumentationResolver', $resolver)
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
Start-Sleep -Seconds 4
function Get-FirstResolverCommand {
    <#
    .SYNOPSIS
    First command help survives the import.
    #>
    [CmdletBinding()]
    param()
}
function Get-SecondResolverCommand {
    <#
    .SYNOPSIS
    Second command help survives the import.
    #>
    [CmdletBinding()]
    param()
}
function Get-Help {
    'The module replaced the built-in help command.'
}
'@)
# Only these modules are needed. Searching every installed module could use up the help timeout before the import.
$env:PSModulePath = $WorkPath + [IO.Path]::PathSeparator + (Join-Path $PSHOME 'Modules')
$htmlPath = Join-Path $WorkPath 'resolver.html'
try {
    $records = @(Show-ModuleDocumentation -ModuleBase $moduleRoot -OutputPath $htmlPath -DoNotShow -Verbose 4>&1)
}
finally {
    $resolver = [AppDomain]::CurrentDomain.GetData('DocumentationResolver')
    if ($null -ne $resolver) {
        [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver)
    }
}
if ($null -eq $resolver) {
    throw 'Collecting command help did not import the module.'
}
$html = [IO.File]::ReadAllText($htmlPath)
foreach ($name in 'First', 'Second') {
    if ($html -notmatch "$name command help survives the import\.") {
        throw "The exported documentation lost the help of Get-${name}ResolverCommand."
    }
    # The plain text fallback also contains the synopsis, so check that the structured help was used.
    if (-not ($records -match "^Rendering help for Get-${name}ResolverCommand\.\.\. \(structured:")) {
        throw "The exported documentation fell back to plain text for Get-${name}ResolverCommand."
    }
}
'DOCUMENTATION_COMMAND_HELP_OK'
