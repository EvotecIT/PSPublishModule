param(
  [string]$Path,
  [string]$Repository,
  [string]$ApiKey,
  [string]$CredentialUser,
  [string]$CredentialSecret
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# POWERFORGE_REPOSITORY_DIAGNOSTICS

function Enc([string]$s) {
  return [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(([string]$s)))
}

try {
  Import-Module PowerShellGet -ErrorAction Stop | Out-Null
} catch {
  Write-PFRepositoryDiagnostic -Repository $Repository -Tool PowerShellGet
  $msg = 'PowerShellGet not available: ' + $_.Exception.Message
  $b64 = Enc $msg
  Write-Output ('PFPWSGET::ERROR::' + $b64)
  exit 3
}

# POWERFORGE_NUGET_BOOTSTRAP

try {
  Initialize-PFNuGetProvider
} catch {
  $msg = 'NuGet package provider is not available for PowerShellGet: ' + $_.Exception.Message
  Write-Output ('PFPWSGET::ERROR::' + (Enc $msg))
  exit 4
}

try {
  Initialize-PFNuGetExe
} catch {
  $msg = 'NuGet.exe is not available for PowerShellGet publishing: ' + $_.Exception.Message
  Write-Output ('PFPWSGET::ERROR::' + (Enc $msg))
  exit 4
}

$params = @{ ErrorAction = 'Stop' }
$params.Path = $Path
if (-not [string]::IsNullOrWhiteSpace($Repository)) { $params.Repository = $Repository }
if (-not [string]::IsNullOrWhiteSpace($ApiKey)) { $params.NuGetApiKey = $ApiKey }
if (-not [string]::IsNullOrWhiteSpace($CredentialUser) -and -not [string]::IsNullOrWhiteSpace($CredentialSecret)) {
  $sec = ConvertTo-SecureString -String $CredentialSecret -AsPlainText -Force
  $params.Credential = New-Object System.Management.Automation.PSCredential($CredentialUser, $sec)
}

try {
  Write-PFRepositoryDiagnostic -Repository $Repository -Tool PowerShellGet
  Write-Output 'PFPWSGET::PUBLISH::START'
  Publish-Module @params | Out-Null
  Write-Output 'PFPWSGET::PUBLISH::OK'
  exit 0
} catch {
  $msg = $_.Exception.Message
  $b64 = Enc $msg
  Write-Output ('PFPWSGET::ERROR::' + $b64)
  exit 1
}

