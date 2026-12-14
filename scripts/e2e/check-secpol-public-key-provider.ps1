[CmdletBinding()]
param(
    [string]$RepositoryRoot
)

$ErrorActionPreference = "Stop"
$scriptRepositoryRoot = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) { $RepositoryRoot = $scriptRepositoryRoot }
if (-not [IO.Path]::GetFullPath($RepositoryRoot).Equals($scriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this check."
}

Push-Location -LiteralPath $scriptRepositoryRoot
try {
    & node scripts/test-e2e.js --flavor e2e --filter "FullyQualifiedName~SecpolPublicKeyProviderTests"
    if ($LASTEXITCODE -ne 0) {
        throw "The focused Public Key E2E run failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}
