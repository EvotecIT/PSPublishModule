Set-StrictMode -Version Latest

Describe 'Standalone PowerForge installer host compatibility' {
    BeforeAll {
        $script:RepositoryRoot = [IO.Path]::GetFullPath(
            (Join-Path $PSScriptRoot '..\..'))
        $script:ToolInstallerPath = [IO.Path]::GetFullPath(
            (Join-Path $PSScriptRoot '..\..\Build\Install-PowerForgeTool.ps1'))
    }

    It 'parses without errors in the current PowerShell host' {
        $tokens = $null
        $errors = $null
        [System.Management.Automation.Language.Parser]::ParseFile(
            $script:ToolInstallerPath,
            [ref] $tokens,
            [ref] $errors) | Out-Null

        @($errors).Count | Should -Be 0
    }

    It 'uses the shared Windows PowerShell 5.1 and PowerShell 7 surface' {
        $content = Get-Content -Raw -LiteralPath $script:ToolInstallerPath
        $content | Should -Not -Match 'ConvertFrom-Json\s+-Depth'
        $content | Should -Not -Match '\$(?:IsWindows|IsMacOS|IsLinux)\b'
        $content | Should -Match '\$PSVersionTable\.PSEdition'
    }

    It 'accepts schema version 2 without commit metadata' {
        $testRoot = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N'))
        try {
            New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
            $isWindowsHost = $PSVersionTable.PSEdition -eq 'Desktop' -or
                [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
                    [Runtime.InteropServices.OSPlatform]::Windows)
            $isMacOSHost = -not $isWindowsHost -and
                [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
                    [Runtime.InteropServices.OSPlatform]::OSX)
            $platform = if ($isWindowsHost) { 'win' } elseif ($isMacOSHost) { 'osx' } else { 'linux' }
            $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
            $rid = "$platform-$architecture"
            $manifestPath = Join-Path $testRoot 'PowerForge-tool-manifest.json'
            [ordered]@{
                schemaVersion = 2
                version = '3.0.118'
                assets = [ordered]@{
                    $rid = [ordered]@{
                        sha256 = 'invalid'
                        executableSha256 = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
                    }
                }
            } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

            {
                & $script:ToolInstallerPath `
                    -ManifestPath $manifestPath `
                    -CacheRoot (Join-Path $testRoot 'cache') `
                    -ArtifactRoot $testRoot
            } | Should -Throw "*asset '$rid' requires a 64-character SHA-256 digest*"
        } finally {
            if (Test-Path -LiteralPath $testRoot) {
                Remove-Item -LiteralPath $testRoot -Recurse -Force
            }
        }
    }

    It 'publishes a native standalone CLI asset for every installer host RID' {
        $releaseConfig = Get-Content -Raw -LiteralPath (
            Join-Path $script:RepositoryRoot 'Build\release.json') | ConvertFrom-Json
        $powerForgeTarget = @($releaseConfig.Tools.Targets) |
            Where-Object Name -EQ 'PowerForge' |
            Select-Object -First 1

        $powerForgeTarget | Should -Not -BeNullOrEmpty
        @($powerForgeTarget.Runtimes) | Should -Be @(
            'win-x64',
            'win-arm64',
            'linux-x64',
            'linux-arm64',
            'osx-x64',
            'osx-arm64'
        )
    }
}
