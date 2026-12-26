# Dot-sourced by the check scripts in this folder. Says which build a result is about: the hash and the time of the
# assembly, or empty values when it does not exist yet, so the caller can fail with its own text.
function Get-TestedAssembly {
    param([string]$Path)
    if (-not [IO.File]::Exists($Path)) { return [ordered]@{ sha256 = $null; writtenUtc = $null } }
    return [ordered]@{
        sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($Path)))
        writtenUtc = [IO.File]::GetLastWriteTimeUtc($Path).ToString("O")
    }
}
