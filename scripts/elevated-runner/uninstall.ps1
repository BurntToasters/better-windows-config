<#
.SYNOPSIS
  Removes the "BWC Elevated E2E" scheduled task and %ProgramData%\BwcElevatedRunner.
  Run from an elevated PowerShell. This script never elevates itself.
#>
[CmdletBinding()]
param()

# Only module folders that an administrator controls. The default list starts with a folder in the user profile, and the
# first command of a module loads it from there. This statement comes first and uses no command, for the same reason.
$env:PSModulePath = $PSHOME + '\Modules;' + [Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules'

$ErrorActionPreference = 'Stop'
$TaskName = 'BWC Elevated E2E'

$principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'uninstall.ps1 must run from an elevated PowerShell (Run as administrator).'
    Write-Host 'Nothing was changed. This script does not elevate itself.'
    exit 1
}

$task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($null -ne $task) {
    if ([string]$task.State -eq 'Running') {
        Stop-ScheduledTask -TaskName $TaskName
    }
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    Write-Host ('Removed task "{0}".' -f $TaskName)
} else {
    Write-Host ('Task "{0}" is not installed.' -f $TaskName)
}

# The folder name is fixed. Refuse to delete anything else.
$RunnerRoot = Join-Path $env:ProgramData 'BwcElevatedRunner'
if ((Split-Path -Leaf $RunnerRoot) -ne 'BwcElevatedRunner') {
    Write-Host ('Refusing to delete an unexpected folder: {0}' -f $RunnerRoot)
    exit 1
}
$MarkerPath = Join-Path $RunnerRoot 'real-save.marker'
if (Test-Path -LiteralPath $MarkerPath) {
    Remove-Item -LiteralPath $MarkerPath -Force
}
if (Test-Path -LiteralPath $RunnerRoot) {
    Remove-Item -LiteralPath $RunnerRoot -Recurse -Force
    Write-Host ('Removed {0}.' -f $RunnerRoot)
} else {
    Write-Host ('{0} does not exist.' -f $RunnerRoot)
}
exit 0
