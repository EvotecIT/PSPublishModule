@{
    RootModule        = 'Split.psm1'
    ModuleVersion     = '1.2.3'
    RequiredModules   = @()
    FunctionsToExport = 'Get-*', 'Set-Counter', 'Use-Block', 'Show-Scope', 'Test-*', 'Stop-It'
    AliasesToExport   = '*'
    CmdletsToExport   = @()
}
