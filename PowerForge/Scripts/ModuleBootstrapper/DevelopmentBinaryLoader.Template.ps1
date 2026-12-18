# Source development binary loader
$PowerForgeDevelopmentBinaryRoot = {{BinaryRootExpression}}
$PowerForgeDevelopmentBinaryMode = '{{DevelopmentBinaryMode}}'
$PowerForgeDevelopmentBinaryEnvironmentVariable = '{{DevelopmentBinaryEnvironmentVariable}}'
$PowerForgeDevelopmentConfigurationEnvironmentVariable = '{{DevelopmentConfigurationEnvironmentVariable}}'
$PowerForgeDevelopmentCoreFrameworks = {{DevelopmentCoreFrameworks}}
$PowerForgeDevelopmentDesktopFrameworks = {{DevelopmentDesktopFrameworks}}
$PowerForgeDevelopmentEnabled = $false
if ($PowerForgeDevelopmentBinaryMode -eq 'Auto') {
    $PowerForgeDevelopmentEnabled = $true
} elseif ($PowerForgeDevelopmentBinaryMode -eq 'Environment') {
    $PowerForgeDevelopmentRequestedValue = [Environment]::GetEnvironmentVariable($PowerForgeDevelopmentBinaryEnvironmentVariable)
    $PowerForgeDevelopmentEnabled = [string]::Equals($PowerForgeDevelopmentRequestedValue, 'true', [StringComparison]::OrdinalIgnoreCase)
    if (-not $PowerForgeDevelopmentEnabled -and -not $PowerForgeDevelopmentPackagedFallback) {
        throw "This module has no packaged Lib and loads its binary from source only when the $PowerForgeDevelopmentBinaryEnvironmentVariable environment variable is 'true'."
    }
}

if ($PowerForgeDevelopmentEnabled) {
    $PowerForgeDevelopmentConfigurations = @()
    $PowerForgeDevelopmentRequestedConfiguration = [Environment]::GetEnvironmentVariable($PowerForgeDevelopmentConfigurationEnvironmentVariable)
    if (-not [string]::IsNullOrWhiteSpace($PowerForgeDevelopmentRequestedConfiguration)) {
        $PowerForgeDevelopmentConfigurations += $PowerForgeDevelopmentRequestedConfiguration
    }
    $PowerForgeDevelopmentConfigurations += 'Debug'
    $PowerForgeDevelopmentConfigurations += 'Release'
    $PowerForgeDevelopmentConfigurationSet = [System.Collections.Generic.HashSet[string]]::new()
    $PowerForgeDevelopmentConfigurations = @(foreach ($PowerForgeDevelopmentConfiguration in $PowerForgeDevelopmentConfigurations) {
        if (-not [string]::IsNullOrWhiteSpace($PowerForgeDevelopmentConfiguration) -and $PowerForgeDevelopmentConfigurationSet.Add($PowerForgeDevelopmentConfiguration)) {
            $PowerForgeDevelopmentConfiguration
        }
    })

    $PowerForgeDevelopmentFrameworks = if ($PSEdition -eq 'Core') { $PowerForgeDevelopmentCoreFrameworks } else { $PowerForgeDevelopmentDesktopFrameworks }
    $PowerForgeDevelopmentBinaryPath = $null
    foreach ($PowerForgeDevelopmentConfiguration in $PowerForgeDevelopmentConfigurations) {
        foreach ($PowerForgeDevelopmentFramework in $PowerForgeDevelopmentFrameworks) {
            $PowerForgeDevelopmentCandidate = [IO.Path]::Combine($PowerForgeDevelopmentBinaryRoot, $PowerForgeDevelopmentConfiguration, $PowerForgeDevelopmentFramework, '{{LibraryFileName}}')
            if ([IO.File]::Exists($PowerForgeDevelopmentCandidate)) {
                $PowerForgeDevelopmentBinaryPath = $PowerForgeDevelopmentCandidate
                break
            }
        }
        if ($PowerForgeDevelopmentBinaryPath) { break }
    }
    # A source bootstrapper without a packaged Lib has nothing else to load, and an import without the binary would
    # succeed with none of the module's commands.
    if (-not $PowerForgeDevelopmentBinaryPath -and -not $PowerForgeDevelopmentPackagedFallback) {
        throw "{{LibraryFileName}} was not found under $PowerForgeDevelopmentBinaryRoot for configuration $($PowerForgeDevelopmentConfigurations -join ', ') and framework $($PowerForgeDevelopmentFrameworks -join ', '). Build the module project (dotnet build) before importing the module from source."
    }

    if ($PowerForgeDevelopmentBinaryPath) {
        try {
            # A plain dotnet build only puts the loader here when the project references the PowerForge.ModuleLoader package.
            $PowerForgeDevelopmentLoaderPath = [IO.Path]::Combine($PowerForgeDevelopmentBinaryRoot, '{{LoaderFolderName}}', $(if ($PSEdition -eq 'Core') { 'Core' } else { 'Desktop' }), '{{LoaderFileName}}')
            if (-not ('{{LoaderProbeType}}' -as [type]) -and -not [IO.File]::Exists($PowerForgeDevelopmentLoaderPath)) {
                throw "The PowerForge module loader is missing: $PowerForgeDevelopmentLoaderPath. Reference the PowerForge.ModuleLoader package from the module project (the same version as the PSPublishModule that generated this file) so dotnet build copies it there, or run the module build once."
            }
{{ModuleLoaderImportBlock}}
{{DependencyCheckBlock}}
{{SharedAssembliesBlock}}
            $ImportModule = Get-Command -Name Import-Module -Module Microsoft.PowerShell.Core
{{RuntimeHandlerBlock}}
{{ImportBlock}}
{{DesktopTypeAcceleratorBlock}}
            $PowerForgeDevelopmentBinaryLoaded = $true
        } catch {
            # A dependency the packaged module would refuse stops the import here as well, and so does any failure
            # without a packaged Lib to fall back to: continuing would only leave the module without its commands.
            if ($ErrorActionPreference -eq 'Stop' -or -not $PowerForgeDevelopmentPackagedFallback -or ($null -ne $script:PowerForgeDependencyCheck -and $null -ne $script:PowerForgeDependencyCheck.Error)) {
                throw
            } else {
                Write-Warning -Message "Importing development binary $PowerForgeDevelopmentBinaryPath failed. Falling back to packaged loader when available. Error: $($_.Exception.Message)"
            }
        }
    }
}
