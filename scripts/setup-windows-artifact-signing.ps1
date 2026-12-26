#requires -Version 5.1
# One-time setup on the release VM: installs the Microsoft Artifact Signing Client Tools (SignTool and
# the Artifact Signing dlib). Run as Administrator: npm run setup:win:artifact-signing
# The script never starts UAC. It refuses in a session that is not elevated, unless the tools exist.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Artifact Signing Client Tools setup must run on Windows.' }

. (Join-Path $PSScriptRoot 'artifact-signing-tools.ps1')

try {
  $tools = Get-ArtifactSigningTools
  Write-Host 'Artifact Signing Client Tools are already installed.'
  Write-Host "SignTool: $($tools.SignToolPath)"
  Write-Host "Dlib: $($tools.DlibPath)"
  exit 0
} catch {
  Write-Host 'Installing official Microsoft Artifact Signing Client Tools...'
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw 'Installing Artifact Signing Client Tools requires an elevated PowerShell session. Run npm run setup:win:artifact-signing once as Administrator.'
}

$installed = $false
$winget = Get-Command winget.exe -ErrorAction SilentlyContinue
if ($winget) {
  & $winget.Source install -e --id Microsoft.Azure.ArtifactSigningClientTools --accept-package-agreements --accept-source-agreements --silent
  if ($LASTEXITCODE -eq 0) {
    $installed = $true
  } else {
    Write-Warning "winget failed with exit code $LASTEXITCODE; falling back to Microsoft's MSI."
  }
}

if (-not $installed) {
  # Only administrators can change a folder in Program Files, so nobody can swap the MSI between the check and msiexec.
  $programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
  $msiFolder = Join-Path $programFiles "BWC-signing-setup-$([Guid]::NewGuid().ToString('N'))"
  $msiPath = Join-Path $msiFolder 'ArtifactSigningClientTools.msi'
  $msiexec = Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'
  try {
    New-Item -ItemType Directory -Path $msiFolder | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing -Uri 'https://download.microsoft.com/download/70ad2c3b-761f-4aa9-a9de-e7405aa2b4c1/ArtifactSigningClientTools.msi' -OutFile $msiPath
    Import-BundledPowerShellSecurityModule
    $signature = Get-AuthenticodeSignature -LiteralPath $msiPath
    if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
      throw "Artifact Signing Client Tools MSI signature is not valid: $($signature.Status)"
    }
    if (-not $signature.SignerCertificate -or $signature.SignerCertificate.Subject -notmatch '(?i)(?:^|,\s*)O=Microsoft Corporation(?:,|$)') {
      throw 'Artifact Signing Client Tools MSI is not signed by Microsoft Corporation.'
    }
    $process = Start-Process $msiexec -Wait -PassThru -ArgumentList @('/i', ('"{0}"' -f $msiPath), '/quiet', '/norestart')
    if ($process.ExitCode -notin @(0, 1641, 3010)) { throw "Artifact Signing Client Tools MSI failed with exit code $($process.ExitCode)" }
    if ($process.ExitCode -in @(1641, 3010)) { Write-Warning 'Installation succeeded and Windows requested a restart.' }
  } finally {
    Remove-Item -LiteralPath $msiFolder -Recurse -Force -ErrorAction SilentlyContinue
  }
}

$tools = Get-ArtifactSigningTools
Write-Host 'Artifact Signing Client Tools are ready.'
Write-Host "SignTool: $($tools.SignToolPath)"
Write-Host "Dlib: $($tools.DlibPath)"
