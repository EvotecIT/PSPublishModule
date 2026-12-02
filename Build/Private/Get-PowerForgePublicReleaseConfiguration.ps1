function Resolve-PowerForgePublicReleasePath {
    param([string] $BaseDirectory, [string] $Path)

    if ([IO.Path]::IsPathRooted($Path)) {
        return [IO.Path]::GetFullPath($Path)
    }
    [IO.Path]::GetFullPath((Join-Path $BaseDirectory $Path))
}

function Get-PowerForgePublicReleaseConfiguration {
    param([string] $ConfigPath, [string] $RepositoryRoot)

    $config = Get-Content -Raw -LiteralPath $ConfigPath | ConvertFrom-Json -Depth 100
    $configDirectory = Split-Path -Parent $ConfigPath
    $module = $config.PSObject.Properties['Module']
    $moduleSettings = if ($null -ne $module) { $module.Value }
    $moduleRootSetting = if ($null -ne $moduleSettings) { $moduleSettings.PSObject.Properties['RepositoryRoot'] }
    $moduleRoot = if ($null -ne $moduleRootSetting -and $moduleRootSetting.Value) {
        Resolve-PowerForgePublicReleasePath $configDirectory $moduleRootSetting.Value
    } else {
        $configDirectory
    }
    $moduleConfigSetting = if ($null -ne $moduleSettings) { $moduleSettings.PSObject.Properties['ConfigPath'] }
    $manifestSetting = if ($null -ne $moduleSettings) { $moduleSettings.PSObject.Properties['ManifestPath'] }
    $moduleConfig = if ($null -ne $moduleConfigSetting -and $moduleConfigSetting.Value) {
        Resolve-PowerForgePublicReleasePath $moduleRoot $moduleConfigSetting.Value
    } else {
        Join-Path $RepositoryRoot 'powerforge.json'
    }
    $manifest = if ($null -ne $manifestSetting -and $manifestSetting.Value) {
        Resolve-PowerForgePublicReleasePath $moduleRoot $manifestSetting.Value
    } else {
        Join-Path $RepositoryRoot 'Module/PSPublishModule.psd1'
    }
    $packageSettings = $config.PSObject.Properties['Packages']
    $packageRootSetting = if ($null -ne $packageSettings -and $null -ne $packageSettings.Value) {
        $packageSettings.Value.PSObject.Properties['RootPath']
    }
    $packageRoot = if ($null -ne $packageRootSetting -and $packageRootSetting.Value) {
        Resolve-PowerForgePublicReleasePath $configDirectory $packageRootSetting.Value
    } else {
        $RepositoryRoot
    }
    $sourceInputs = @(
        $ConfigPath
        if ($null -ne $moduleConfigSetting -and $moduleConfigSetting.Value) { $moduleConfig }
        if ($null -ne $manifestSetting -and $manifestSetting.Value) { $manifest }
        $tools = $config.PSObject.Properties['Tools']
        if ($null -ne $tools -and $null -ne $tools.Value) {
            $publishConfig = $tools.Value.PSObject.Properties['DotNetPublishConfigPath']
            if ($null -ne $publishConfig -and $publishConfig.Value) {
                Resolve-PowerForgePublicReleasePath $configDirectory $publishConfig.Value
            }
        }
    )
    [pscustomobject]@{
        Configuration = $config
        ModuleConfig = $moduleConfig
        ModuleManifest = $manifest
        PackageRoot = $packageRoot
        SourceInputs = [string[]] $sourceInputs
    }
}
