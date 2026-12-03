$ModuleAssembly = [PowerForge.ModuleLoader.V2.ModuleAssemblyLoadContext]::LoadModuleFromGroup(
    [string[]]{{ModuleAssemblyPaths}},
    {{ModuleAssemblyPath}},
    '{{ContextName}}',
    [string[]]{{SharedAssemblyNames}})
# On a repeat import (Import-Module -Force, or after Remove-Module) PowerShell returns its cached module
# for this assembly without importing the commands here. Drop the cached copy so they import again.
# A registration is cached only when nothing loaded still owns it: keep modules imported directly
# and modules nested in another loaded module, which can share this assembly through the loader cache.
$OwnedModules = [System.Collections.Generic.HashSet[object]]::new()
$PendingModules = [System.Collections.Generic.Queue[object]]::new()
foreach ($LoadedModule in @(Get-Module)) {
    $PendingModules.Enqueue($LoadedModule)
}
while ($PendingModules.Count -gt 0) {
    $LoadedModule = $PendingModules.Dequeue()
    if ($OwnedModules.Add($LoadedModule)) {
        foreach ($NestedModule in @($LoadedModule.NestedModules)) {
            $PendingModules.Enqueue($NestedModule)
        }
    }
}
foreach ($StaleModule in @(Get-Module -All | Where-Object { [object]::ReferenceEquals($_.ImplementingAssembly, $ModuleAssembly) -and -not $OwnedModules.Contains($_) })) {
    Remove-Module -ModuleInfo $StaleModule -Force -ErrorAction SilentlyContinue
}
$InnerModule = & $ImportModule -Assembly $ModuleAssembly -Force -PassThru -ErrorAction Stop
{{TypeAcceleratorBlock}}
if ($InnerModule) {
{{ImportedAliasesBlock}}
{{ExportBridgeBlock}}
}
