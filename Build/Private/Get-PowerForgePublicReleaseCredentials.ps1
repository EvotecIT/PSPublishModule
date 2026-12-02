function Get-PowerForgePublicReleaseSigningCertificate {
    param(
        [psobject] $ReleaseConfig,
        [string] $ReleaseConfigPath,
        [psobject] $ModuleConfig,
        [string] $ModuleConfigPath
    )

    $packageSettings = $ReleaseConfig.Packages.PSObject.Properties
    $certificateThumbprint = [string] ($packageSettings | Where-Object Name -eq 'CertificateThumbprint' | ForEach-Object Value)
    $certificateStore = [string] ($packageSettings | Where-Object Name -eq 'CertificateStore' | ForEach-Object Value)
    if ([string]::IsNullOrWhiteSpace($certificateThumbprint) -or [string]::IsNullOrWhiteSpace($certificateStore)) {
        throw 'The release configuration must specify the package signing certificate thumbprint and store.'
    }
    $certificatePath = "Cert:\$certificateStore\My\$certificateThumbprint"
    $certificate = Get-Item -LiteralPath $certificatePath -ErrorAction SilentlyContinue
    if ($null -eq $certificate -or -not $certificate.HasPrivateKey) {
        throw "Signing certificate '$certificateThumbprint' with a private key was not found in $certificateStore\My."
    }
    if ($certificate.NotAfter -le [DateTime]::UtcNow.AddDays(7)) {
        throw "Signing certificate '$certificateThumbprint' expires on $($certificate.NotAfter.ToUniversalTime().ToString('O'))."
    }

    $segments = $ModuleConfig.PSObject.Properties['Segments']
    $moduleGalleryPublish = if ($null -ne $segments) {
        @($segments.Value) |
            Where-Object { $_.Type -eq 'GalleryNuget' -and $_.Configuration.Enabled -eq $true } |
            Select-Object -First 1
    }
    $releaseConfigDirectory = Split-Path -Parent $ReleaseConfigPath
    $configuredFiles = @(
        $ReleaseConfig.Packages.PSObject.Properties |
            Where-Object Name -in 'PublishApiKeyFilePath', 'GitHubAccessTokenFilePath' |
            ForEach-Object Value
        $ReleaseConfig.GitHub.PSObject.Properties |
            Where-Object Name -eq 'TokenFilePath' |
            ForEach-Object Value
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    $credentialPaths = @(foreach ($configuredFile in $configuredFiles) {
        Resolve-PowerForgePublicReleasePath $releaseConfigDirectory $configuredFile
    })
    if ($null -ne $moduleGalleryPublish) {
        $galleryCredential = $moduleGalleryPublish.Configuration.PSObject.Properties['ApiKeyFilePath']
        if ($null -ne $galleryCredential -and -not [string]::IsNullOrWhiteSpace($galleryCredential.Value)) {
            $moduleConfigDirectory = Split-Path -Parent $ModuleConfigPath
            $moduleSource = Resolve-PowerForgePublicReleasePath $moduleConfigDirectory $ModuleConfig.Build.SourcePath
            $credentialPaths += Resolve-PowerForgePublicReleasePath $moduleSource $galleryCredential.Value
        }
    }
    foreach ($credentialPath in $credentialPaths) {
        $credentialFile = Get-Item -LiteralPath $credentialPath -ErrorAction SilentlyContinue
        if ($null -eq $credentialFile -or $credentialFile.Length -le 0) {
            throw "Required release credential file is missing or empty: $credentialPath"
        }
    }
    $certificate
}

function Get-PowerForgePublicReleaseGitHubToken {
    param([psobject] $GitHub, [string] $ReleaseConfigPath)

    $tokenFile = $GitHub.PSObject.Properties['TokenFilePath']
    $environmentVariable = $GitHub.PSObject.Properties['TokenEnvName']
    $token = if ($null -ne $tokenFile -and -not [string]::IsNullOrWhiteSpace([string] $tokenFile.Value)) {
        $credentialPath = Resolve-PowerForgePublicReleasePath (Split-Path -Parent $ReleaseConfigPath) $tokenFile.Value
        Get-Content -Raw -LiteralPath $credentialPath
    } elseif ($null -ne $environmentVariable -and $environmentVariable.Value) {
        [Environment]::GetEnvironmentVariable([string] $environmentVariable.Value)
    }
    if ([string]::IsNullOrWhiteSpace($token)) {
        throw 'The unified GitHub release requires a non-empty token from its configured file or environment variable.'
    }
    $token.Trim()
}
