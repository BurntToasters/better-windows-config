# Fixed runner for the "BWC Elevated E2E" scheduled task.
#
# install.ps1 copies this file to %ProgramData%\BwcElevatedRunner\run-elevated.ps1, where only
# Administrators and SYSTEM can change it. The task runs that copy elevated with no arguments.
#
# It runs exactly one test command, from the repo recorded in config.json at install time:
#   node scripts/test-e2e.js --rid <host rid> --flavor e2e --filter "TestCategory=Elevated"
# It disables the scheduled task before any check, then checks the E2E and the ship publish
# folders with scripts/flavor-metadata.js. It writes its log to %ProgramData%\BwcElevatedRunner\logs
# and its state to last-run.txt, then exits.
#
# Exit codes: 0 pass, 1 fail, 2 refused before the tests ran, 3 not run.
# Windows PowerShell 5.1 compatible. Keep this file ASCII.

# Only module folders that an administrator controls. The default list starts with a folder in the user profile, and the
# first command of a module loads it from there. This statement comes first and uses no command, for the same reason.
$env:PSModulePath = $PSHOME + '\Modules;' + [Environment]::SystemDirectory + '\WindowsPowerShell\v1.0\Modules'

$ErrorActionPreference = 'Continue'

$script:LogPath = $null
$script:TaskDisabled = 'no'
$script:TaskDisableError = ''

function Write-RunRecord([System.Collections.IDictionary]$Fields) {
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($key in $Fields.Keys) {
        $value = [string]$Fields[$key]
        $lines.Add(('{0}={1}' -f $key, ($value -replace "[\r\n]", ' ')))
    }
    $temp = $LastRunPath + '.tmp'
    [System.IO.File]::WriteAllLines($temp, $lines.ToArray(), $Utf8NoBom)
    Move-Item -LiteralPath $temp -Destination $LastRunPath -Force -ErrorAction Stop
}

function Test-Elevated {
    $principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Add-LogLine([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($script:LogPath)) {
        return
    }
    Add-Content -LiteralPath $script:LogPath -Value $Text -Encoding UTF8 -ErrorAction Stop
}

# Define the task finalizer before any startup state or log writes can fail.
function Disable-RunnerTask {
    if ($script:TaskDisabled -eq 'yes') {
        return 'yes'
    }
    try {
        Disable-ScheduledTask -TaskName 'BWC Elevated E2E' -ErrorAction Stop | Out-Null
        $script:TaskDisabled = 'yes'
        $script:TaskDisableError = ''
    } catch {
        $script:TaskDisabled = 'no'
        $script:TaskDisableError = $_.Exception.Message
    }
    try {
        if ($script:TaskDisabled -eq 'yes') {
            Add-LogLine '# task disabled for this run'
        } else {
            Add-LogLine ('# could not disable the task: ' + $script:TaskDisableError)
        }
    } catch {
        $script:TaskDisableLogError = $_.Exception.Message
    }
    return $script:TaskDisabled
}

function Complete-RunnerStatus([string]$Status, [string]$TaskDisabled) {
    if ($TaskDisabled -ne 'yes') {
        return 'fail'
    }
    return $Status
}

function Invoke-LoggedNode([string]$Label, [string[]]$Arguments) {
    Add-LogLine ('# {0}: node {1}' -f $Label, ($Arguments -join ' '))
    $output = & $script:NodePath @Arguments 2>&1
    $code = $LASTEXITCODE
    $output | ForEach-Object { [string]$_ } | Add-Content -LiteralPath $script:LogPath -Encoding UTF8 -ErrorAction Stop
    Add-LogLine ('# {0} exit={1}' -f $Label, $code)
    return $code
}

function Get-HostRid([string]$NodePath) {
    $arch = (& $NodePath -p 'process.arch' 2>$null | Select-Object -First 1)
    switch ([string]$arch) {
        'arm64' { return 'win-arm64' }
        'x64'   { return 'win-x64' }
        default { return $null }
    }
}

try {
    $RunnerRoot = Join-Path $env:ProgramData 'BwcElevatedRunner'
    $ConfigPath = Join-Path $RunnerRoot 'config.json'
    $LastRunPath = Join-Path $RunnerRoot 'last-run.txt'
    $LogDir = Join-Path $RunnerRoot 'logs'
    $Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
} catch {
    Write-Error ('Could not initialize runner paths: ' + $_.Exception.Message) -ErrorAction Continue
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'refused' $disabled
    if ($status -eq 'fail') { exit 1 }
    exit 2
}

if ($args.Count -gt 0) {
    Write-Error 'run-elevated.ps1 accepts no arguments.'
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'refused' $disabled
    if ($status -eq 'fail') {
        exit 1
    }
    exit 2
}

# --- start -------------------------------------------------------------------------------

try {
    $runId = '{0}-{1}' -f (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss'),
        ([guid]::NewGuid().ToString('N').Substring(0, 8))
    $startedUtc = (Get-Date).ToUniversalTime().ToString('o')
    $script:LogPath = Join-Path $LogDir ($runId + '.log')
    $script:NodePath = $null
    $rid = ''
    $repo = ''
    $resultArtifact = ''
} catch {
    Write-Error ('Could not initialize runner state: ' + $_.Exception.Message) -ErrorAction Continue
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'fail' $disabled
    exit 1
}

# Disable the task before any check, and before any repository code can run. install.ps1 registers
# the task disabled and the operator enables it for one run, so this turn-off must hold for the rest of
# the run. If it fails, nothing runs.
$disabled = Disable-RunnerTask
if ($disabled -ne 'yes') {
    $message = 'The task could not be disabled before the run, so nothing ran: ' + $script:TaskDisableError
    Write-Error $message -ErrorAction Continue
    try {
        Write-RunRecord ([ordered]@{
            runId = $runId; status = 'fail'; startedUtc = $startedUtc; finishedUtc = (Get-Date).ToUniversalTime().ToString('o');
            exitCode = 1; rid = ''; repo = ''; log = $script:LogPath; resultArtifact = ''; message = $message;
            taskDisabled = $disabled
        })
    } catch {
        Write-Error ('Could not write the runner failure record: ' + $_.Exception.Message) -ErrorAction Continue
    }
    exit 1
}

try {
    $isElevated = Test-Elevated
} catch {
    Write-Error ('Could not check elevation: ' + $_.Exception.Message)
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'refused' $disabled
    if ($status -eq 'fail') { exit 1 }
    exit 2
}
if (-not $isElevated) {
    Write-Error 'The elevated runner was started without elevation. Nothing ran.'
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'refused' $disabled
    if ($status -eq 'fail') { exit 1 }
    exit 2
}

try {
    New-Item -ItemType Directory -Force -Path $LogDir -ErrorAction Stop | Out-Null
    Set-Content -LiteralPath $script:LogPath -Value ('# BWC elevated runner ' + $runId) -Encoding UTF8 -ErrorAction Stop
    Add-LogLine ('# started ' + $startedUtc)
    Write-RunRecord ([ordered]@{
        runId = $runId; status = 'running'; startedUtc = $startedUtc; finishedUtc = '';
        exitCode = ''; rid = ''; repo = ''; log = $script:LogPath; resultArtifact = ''; message = 'started'
    })
} catch {
    $message = 'Could not write runner state: ' + $_.Exception.Message
    Write-Error $message
    $disabled = Disable-RunnerTask
    try {
        Write-RunRecord ([ordered]@{
            runId = $runId; status = (Complete-RunnerStatus 'fail' $disabled); startedUtc = $startedUtc; finishedUtc = (Get-Date).ToUniversalTime().ToString('o');
            exitCode = 1; rid = $rid; repo = $repo; log = $script:LogPath; resultArtifact = ''; message = $message;
            taskDisabled = $disabled
        })
    } catch {
        Write-Error ('Could not write the runner failure record: ' + $_.Exception.Message)
    }
    exit 1
}

function Stop-Refused([string]$Message) {
    $disabled = Disable-RunnerTask
    $status = Complete-RunnerStatus 'refused' $disabled
    try {
        Add-LogLine ('# refused: ' + $Message)
        Write-RunRecord ([ordered]@{
            runId = $runId; status = $status; startedUtc = $startedUtc; finishedUtc = (Get-Date).ToUniversalTime().ToString('o');
            exitCode = $(if ($status -eq 'fail') { 1 } else { 2 }); rid = $rid; repo = $repo; log = $script:LogPath; resultArtifact = ''; message = $Message;
            taskDisabled = $disabled
        })
    } catch {
        Write-Error ('Could not write the refused runner record: ' + $_.Exception.Message)
        exit 1
    }
    if ($status -eq 'fail') { exit 1 }
    exit 2
}

# The repo and node paths come only from config.json, which install.ps1 wrote.
try {
if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
    Stop-Refused 'config.json is missing. Run scripts/elevated-runner/install.ps1 again.'
}
try {
    $config = Get-Content -LiteralPath $ConfigPath -Raw -ErrorAction Stop | ConvertFrom-Json
} catch {
    Stop-Refused ('config.json is unreadable: ' + $_.Exception.Message)
}
$repo = [string]$config.repo
$script:NodePath = [string]$config.node

if ([string]::IsNullOrWhiteSpace($repo) -or -not [System.IO.Path]::IsPathRooted($repo)) {
    Stop-Refused 'config.json has no absolute repo path.'
}
if (-not (Test-Path -LiteralPath $repo -PathType Container)) {
    Stop-Refused ('The recorded repo folder is missing: ' + $repo)
}
$repoItem = Get-Item -LiteralPath $repo -Force -ErrorAction Stop
if ($repoItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
    Stop-Refused ('The recorded repo is a link or junction, which this runner does not follow: ' + $repo)
}
if (-not (Test-Path -LiteralPath (Join-Path $repo 'scripts\test-e2e.js') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $repo 'BetterWindowsConfig.slnx') -PathType Leaf)) {
    Stop-Refused ('The recorded repo is not a BWC checkout: ' + $repo)
}
if ([string]::IsNullOrWhiteSpace($script:NodePath) -or
    -not (Test-Path -LiteralPath $script:NodePath -PathType Leaf)) {
    Stop-Refused ('The recorded node executable is missing: ' + $script:NodePath)
}

Set-Location -LiteralPath $repo -ErrorAction Stop
# Only the machine PATH plus System32. The user PATH is not used: it can name folders that a normal
# account can write, and an elevated run must not load a tool from one of them.
$env:Path = (Join-Path $env:SystemRoot 'System32') + ';' + [Environment]::GetEnvironmentVariable('Path', 'Machine')
# The task's inherited environment must not steer node, dotnet or the E2E publish folder. NODE_OPTIONS and NODE_PATH
# load code, BWC_* (BWC_PUBLISH_DIR above all) moves the folder under test, and DOTNET_*, MSBuild*, COMPlus_* and
# CORECLR_* change how the build and the runtime start. TESTINGPLATFORM_* can make a run with failed tests exit 0. All of
# them are removed before the first node, dotnet or test process starts. The runner takes no parameters, so BWC_PUBLISH_DIR is never set here: test-e2e.js then uses
# its default publish folder.
$inheritedPattern = '^(BWC_|DOTNET_|MSBuild|COMPlus_|CORECLR_|TESTINGPLATFORM_)'
foreach ($inherited in @('NODE_OPTIONS', 'NODE_PATH')) {
    Remove-Item -LiteralPath ('Env:' + $inherited) -ErrorAction SilentlyContinue
}
Get-ChildItem -LiteralPath 'Env:' -ErrorAction Stop | Where-Object { $_.Name -match $inheritedPattern } | ForEach-Object {
    Remove-Item -LiteralPath ('Env:' + $_.Name) -ErrorAction SilentlyContinue
}
if (@(Get-ChildItem -LiteralPath 'Env:' -ErrorAction Stop | Where-Object { $_.Name -match $inheritedPattern }).Count -gt 0) {
    Stop-Refused 'Could not clear the inherited BWC, DOTNET, MSBuild, COMPlus, CORECLR or TESTINGPLATFORM settings. Nothing ran.'
}
# Only these two build settings are set, and only after the inherited ones are gone.
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'

$rid = Get-HostRid $script:NodePath
if ($null -eq $rid) {
    Stop-Refused 'Could not map the node process.arch to win-arm64 or win-x64.'
}
$resultArtifact = Join-Path $repo ('artifacts\e2e\result-' + $rid + '-e2e.json')

$flavorCode = Invoke-LoggedNode 'verify-flavor-e2e' @('scripts/flavor-metadata.js', '--rid', $rid, '--flavor', 'e2e')
if ($flavorCode -ne 0) {
    Stop-Refused ('The E2E publish folder is not verified as flavor E2E. Run: node scripts/dotnet-build.js --rid ' + $rid + ' --flavor e2e')
}

# The gpedit interop tests start BwcGpedit.exe from the ship publish, the real product on the real
# policy folder. It is checked before the tests so a stale or E2E folder fails here, not inside a test.
$shipCode = Invoke-LoggedNode 'verify-flavor-ship' @('scripts/flavor-metadata.js', '--rid', $rid, '--flavor', 'ship')
if ($shipCode -ne 0) {
    Stop-Refused ('The ship publish folder is not verified as flavor ship. Run: node scripts/dotnet-build.js --rid ' + $rid + ' --flavor ship')
}

$testCode = Invoke-LoggedNode 'e2e-elevated' @('scripts/test-e2e.js', '--rid', $rid, '--flavor', 'e2e', '--filter', 'TestCategory=Elevated')

switch ($testCode) {
    0 { $status = 'pass'; $message = 'Elevated E2E tests passed.' }
    3 { $status = 'not-run'; $message = 'NOT RUN: no elevated test ran. See the log.' }
    default { $status = 'fail'; $message = ('Elevated E2E tests failed (exit ' + $testCode + ').') }
}

$disabled = Disable-RunnerTask
$status = Complete-RunnerStatus $status $disabled
if ($disabled -ne 'yes') {
    $testCode = 1
    $message = $message + ' The task could not be disabled: ' + $script:TaskDisableError
}
Write-RunRecord ([ordered]@{
    runId = $runId; status = $status; startedUtc = $startedUtc; finishedUtc = (Get-Date).ToUniversalTime().ToString('o');
    exitCode = $testCode; rid = $rid; repo = $repo; log = $script:LogPath;
    resultArtifact = $(if (Test-Path -LiteralPath $resultArtifact -PathType Leaf) { $resultArtifact } else { '' });
    message = $message; taskDisabled = $disabled
})

switch ($status) {
    'pass' { exit 0 }
    'not-run' { exit 3 }
    default { exit 1 }
}
} catch {
    $message = 'Runner failed before completion: ' + $_.Exception.Message
    Write-Error $message -ErrorAction Continue
    $disabled = Disable-RunnerTask
    try {
        Add-LogLine ('# fail: ' + $message)
        Write-RunRecord ([ordered]@{
            runId = $runId; status = (Complete-RunnerStatus 'fail' $disabled); startedUtc = $startedUtc; finishedUtc = (Get-Date).ToUniversalTime().ToString('o');
            exitCode = 1; rid = $rid; repo = $repo; log = $script:LogPath;
            resultArtifact = $(if (Test-Path -LiteralPath $resultArtifact -PathType Leaf) { $resultArtifact } else { '' });
            message = $message; taskDisabled = $disabled
        })
    } catch {
        Write-Error ('Could not write the runner failure record: ' + $_.Exception.Message) -ErrorAction Continue
    }
    exit 1
}
