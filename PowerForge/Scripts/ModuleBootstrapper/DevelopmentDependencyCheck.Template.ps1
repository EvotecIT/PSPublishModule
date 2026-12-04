if ($PSEdition -ne 'Core') {
    # The same check the packaged module runs on Windows PowerShell: reuse a compatible copy another module
    # already loaded and say so, or stop with one clear message when that copy cannot work.
    $script:PowerForgeDependencyCheck = [PowerForge.ModuleLoader.V2.DependencyConflictCheck]::Evaluate(
        $PowerForgeModuleName,
        $PSScriptRoot,
        [string[]]@([IO.Path]::GetDirectoryName($PowerForgeDevelopmentBinaryPath)),
        [string[]]{{IgnoredLibraryFileNames}})
    foreach ($DependencyWarning in $PowerForgeDependencyCheck.Warnings) {
        Write-Warning -Message $DependencyWarning
    }
    if ($null -ne $PowerForgeDependencyCheck.Error) {
        throw $PowerForgeDependencyCheck.Error
    }
}
