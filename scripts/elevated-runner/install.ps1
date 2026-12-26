<#
.SYNOPSIS
  Installs the "BWC Elevated E2E" scheduled task. Run once from an elevated PowerShell.

.DESCRIPTION
  This script never elevates itself. It refuses to run unless the shell is already elevated.

  It copies run-elevated.ps1 to %ProgramData%\BwcElevatedRunner, where only Administrators and
  SYSTEM can change it, and records this checkout and the node path in config.json. Then it
  registers the task for the current user only, interactive, with highest privileges. The task
  has no triggers, so it runs only when started with schtasks /Run. It is disabled unless -Enable
  is given.

.PARAMETER Enable
  Enable the task after it is registered.

.PARAMETER Disable
  Disable an installed task and leave the runner files in place. Needs an elevated shell.

.PARAMETER Marker
  Write %ProgramData%\BwcElevatedRunner\real-save.marker, the administrator marker that lets the
  elevated gpedit interop tests save the real policy. An install without -Marker removes it.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\elevated-runner\install.ps1 -Marker -Enable
#>
[CmdletBinding()]
param(
    [switch]$Enable,
    [switch]$Disable,
    [switch]$Marker
)

# Only module folders that an administrator controls. The default list starts with a folder in the user profile, and the
# first command of a module loads it from there. This statement comes first and uses no command, for the same reason.
$env:PSModulePath = $PSHOME + '\Modules;' + [Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules'

$ErrorActionPreference = 'Stop'
$TaskName = 'BWC Elevated E2E'

$principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'install.ps1 must run from an elevated PowerShell (Run as administrator).'
    Write-Host 'Nothing was changed. This script does not elevate itself.'
    exit 1
}

if ($Enable -and $Disable) {
    Write-Host 'Use either -Enable or -Disable, not both.'
    exit 2
}

if ($Marker -and $Disable) {
    Write-Host 'Use -Marker with an install or -Enable, not -Disable.'
    exit 2
}

$RunnerRoot = Join-Path $env:ProgramData 'BwcElevatedRunner'
$LogDir = Join-Path $RunnerRoot 'logs'
$RunnerTarget = Join-Path $RunnerRoot 'run-elevated.ps1'
$ConfigPath = Join-Path $RunnerRoot 'config.json'
$MarkerPath = Join-Path $RunnerRoot 'real-save.marker'
$RunnerSource = Join-Path $PSScriptRoot 'run-elevated.ps1'
$PowerShellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

function Get-TaskState {
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($null -eq $task) { return $null }
    return [string]$task.State
}

if ($Disable) {
    if ($null -eq (Get-TaskState)) {
        Write-Host ('Task "{0}" is not installed. Nothing to disable.' -f $TaskName)
        exit 0
    }
    Disable-ScheduledTask -TaskName $TaskName | Out-Null
    Write-Host ('Task "{0}" is disabled. Runner files were kept. Uninstall with uninstall.ps1.' -f $TaskName)
    exit 0
}

# --- locate this checkout and node ---------------------------------------------------------

$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
foreach ($required in @('scripts\test-e2e.js', 'scripts\flavor-metadata.js', 'BetterWindowsConfig.slnx')) {
    if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $required) -PathType Leaf)) {
        Write-Host ('This does not look like a BWC checkout: {0} is missing.' -f $required)
        exit 1
    }
}

$nodeCommand = Get-Command node -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $nodeCommand) {
    Write-Host 'node was not found on PATH in this elevated shell. Install Node.js, then run install.ps1 again.'
    exit 1
}
$NodePath = $nodeCommand.Source

# The task runs node elevated. A node.exe in a folder a normal user can change would let that user
# supply the code the task runs as administrator, so only the program folders and the system folder
# are accepted. All checks before this one only read; nothing has been changed yet.
function Test-UnderAllowedNodeRoot([string]$Path, [string[]]$Roots) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    foreach ($root in $Roots) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $fullRoot = [System.IO.Path]::GetFullPath($root).TrimEnd('\')
        if ($fullPath.StartsWith($fullRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }
    return $false
}

$allowedNodeRoots = @(
    $env:ProgramFiles,
    [Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),
    $env:SystemRoot
)
if (-not (Test-UnderAllowedNodeRoot $NodePath $allowedNodeRoots)) {
    Write-Host ('Refusing: node is {0}, which is not under %ProgramFiles%, %ProgramFiles(x86)%, or %SystemRoot%.' -f $NodePath)
    Write-Host 'The task runs node elevated, so node must come from a folder that a normal user cannot change. Nothing was changed.'
    exit 1
}

# --- copy the fixed runner and write config --------------------------------------------------

function Set-RunnerAcl([string]$Path, [bool]$IsDirectory) {
    $admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
    $system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
    $currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().User

    if ($IsDirectory) {
        $acl = New-Object System.Security.AccessControl.DirectorySecurity
        $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    } else {
        $acl = New-Object System.Security.AccessControl.FileSecurity
        $inherit = [System.Security.AccessControl.InheritanceFlags]::None
    }
    $acl.SetOwner($admins)
    $acl.SetAccessRuleProtection($true, $false)
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($admins, 'FullControl', $inherit, $propagation, 'Allow')))
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($system, 'FullControl', $inherit, $propagation, 'Allow')))
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($currentUser, 'ReadAndExecute', $inherit, $propagation, 'Allow')))
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# A folder that already exists in ProgramData is trusted only if an administrator owns it and it is
# not a link. A link could point the runner at files a normal user controls, and a foreign owner
# could change the runner after install. Either case stops the install, and nothing is changed.
function Assert-RunnerPathIsSafe([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
        Write-Host ('Refusing: {0} is a link or junction. Nothing was changed. Run uninstall.ps1 from an elevated shell, then install again.' -f $Path)
        exit 1
    }
}

function Assert-RunnerOwnerIsAdministrators([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier])
    $admins = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
    $system = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
    if (-not ($owner.Equals($admins) -or $owner.Equals($system))) {
        Write-Host ('Refusing: {0} is owned by {1}, not Administrators or SYSTEM. Nothing was changed. Run uninstall.ps1 from an elevated shell, then install again.' -f $Path, $owner.Value)
        exit 1
    }
}

foreach ($existing in @($RunnerRoot, $LogDir, $RunnerTarget, $ConfigPath, $MarkerPath)) {
    Assert-RunnerPathIsSafe $existing
}
Assert-RunnerOwnerIsAdministrators $RunnerRoot

New-Item -ItemType Directory -Force -Path $RunnerRoot | Out-Null
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
Set-RunnerAcl $RunnerRoot $true

Copy-Item -LiteralPath $RunnerSource -Destination $RunnerTarget -Force
$config = [ordered]@{
    schema = 1
    repo = $RepoRoot
    node = $NodePath
    installedUtc = (Get-Date).ToUniversalTime().ToString('o')
    installedFor = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
}
$json = $config | ConvertTo-Json
[System.IO.File]::WriteAllText($ConfigPath, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))

foreach ($file in @($RunnerTarget, $ConfigPath)) {
    Set-RunnerAcl $file $false
}

# --- register the task ------------------------------------------------------------------------

$userId = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $PowerShellExe `
    -Argument ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $RunnerTarget) `
    -WorkingDirectory $RunnerRoot
$taskPrincipal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Hours 2) `
    -Disable

Register-ScheduledTask -TaskName $TaskName -Action $action -Principal $taskPrincipal -Settings $settings `
    -Description 'Runs the BWC elevated E2E tests from the checkout recorded in config.json. Manual start only.' `
    -Force | Out-Null

if ($Enable) {
    Enable-ScheduledTask -TaskName $TaskName | Out-Null
} else {
    Disable-ScheduledTask -TaskName $TaskName | Out-Null
}

# The real-save marker is the administrator's opt-in for the gpedit interop tests, which save the
# machine's real policy. The folder is admin-only, so only an elevated install can create it. An
# install without -Marker takes the opt-in away again.
if ($Marker) {
    [System.IO.File]::WriteAllText($MarkerPath, '')
    Set-RunnerAcl $MarkerPath $false
} elseif (Test-Path -LiteralPath $MarkerPath) {
    Remove-Item -LiteralPath $MarkerPath -Force
}

Write-Host ('Installed task "{0}" for {1}.' -f $TaskName, $userId)
Write-Host ('  repo:   {0}' -f $RepoRoot)
Write-Host ('  node:   {0}' -f $NodePath)
Write-Host ('  runner: {0}' -f $RunnerTarget)
Write-Host ('  state:  {0}' -f (Get-TaskState))
if ($Marker) {
    Write-Host ('  marker: {0} (the real-save gpedit tests may run)' -f $MarkerPath)
} else {
    Write-Host '  marker: absent (the real-save gpedit tests report Inconclusive)'
}
if ($Enable) {
    Write-Host 'The task is enabled. Disable it with: install.ps1 -Disable'
} else {
    Write-Host 'The task is disabled. Enable it with: install.ps1 -Enable'
}
exit 0
