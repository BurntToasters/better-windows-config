[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$AssemblyPath,
    [string]$ArtifactRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")
$ScriptRepositoryRoot = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if (-not [string]::IsNullOrWhiteSpace($RepositoryRoot) -and
    -not [IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this script."
}
$RepositoryRoot = $ScriptRepositoryRoot
$AllowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-security-template"))
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.Gpo\bin\ship\x64\Release\net10.0-windows\Bwc.Gpo.dll"
}
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = $AllowedArtifactRoot
}
$resolvedAssemblyPath = [IO.Path]::GetFullPath($AssemblyPath)
$repositoryPrefix = $RepositoryRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedAssemblyPath.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedAssemblyPath) -ne "Bwc.Gpo.dll") {
    throw "AssemblyPath must name Bwc.Gpo.dll inside this repository."
}
$resolvedArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)
$artifactPrefix = $AllowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedArtifactRoot.Equals($AllowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay inside the repository's isolated secpol template artifact folder."
}
$ArtifactRoot = $resolvedArtifactRoot

function Assert-NoReparseArtifactPath {
    param([string]$Root, [string]$Path)
    $current = [IO.Path]::GetFullPath($Path)
    while ($current.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) {
        if ([IO.Directory]::Exists($current) -or [IO.File]::Exists($current)) {
            if (([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "The isolated artifact path contains a reparse point: $current"
            }
        }
        if ($current.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) { break }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent.Equals($current, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = $parent
    }
}
Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot

$runId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
$runDataRoot = Join-Path $ArtifactRoot $runId
$gpoRoot = Join-Path $runDataRoot "gpo"
$backupRoot = Join-Path $runDataRoot "backup"
$templatePath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$refreshPath = Join-Path $gpoRoot "bwc-refresh.log"
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-security-template-sandbox"
    runId = $runId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    assemblyPath = $AssemblyPath
    assembly = Get-TestedAssembly $AssemblyPath
    sandbox = [ordered]@{
        runDataRoot = $runDataRoot
        gpoRoot = $gpoRoot
        backupRoot = $backupRoot
        policyType = $null
    }
    initial = $null
    edits = @()
    noOp = $null
    stale = $null
    injectedFailure = $null
    concurrentRollback = $null
    concurrentForwardWrite = $null
    final = $null
    comparisons = @()
    failures = @()
    outcome = "failed"
}

function Add-Comparison {
    param([string]$Name, [object]$Expected, [object]$Actual, [bool]$Passed)
    $comparisons.Add([ordered]@{ name = $Name; expected = $Expected; actual = $Actual; passed = $Passed })
    if (-not $Passed) { $failures.Add("$Name comparison failed.") }
}

function Get-FileState {
    param([string]$Path)
    if (-not [IO.File]::Exists($Path)) {
        return [ordered]@{ exists = $false; sha256 = $null; bytesBase64 = $null }
    }
    $bytes = [IO.File]::ReadAllBytes($Path)
    return [ordered]@{
        exists = $true
        sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
        bytesBase64 = [Convert]::ToBase64String($bytes)
    }
}

function Get-Entry {
    param($Snapshot, $Key)
    return $Snapshot.Get($Key)
}

function New-ChangeSet {
    param([string]$Revision, [object[]]$Changes)
    return [Bwc.Gpo.SecurityTemplates.SecurityTemplateChangeSet]::new($Revision, $Changes)
}

function Get-EntrySummary {
    param($Snapshot, $Key)
    $entry = Get-Entry $Snapshot $Key
    $value = $null
    if ($null -ne $entry.Value) {
        $value = switch ($entry.Value.GetType().Name) {
            "SecurityTemplateIntegerValue" { [ulong]$entry.Value.Value; break }
            "SecurityTemplateStringValue" { [string]$entry.Value.Value; break }
            "SecurityTemplatePrincipalListValue" {
                @($entry.Value.Principals | ForEach-Object { [ordered]@{ kind = $_.Kind.ToString(); value = $_.Value } })
                break
            }
            "SecurityTemplateRegistryValue" { [ordered]@{ kind = $entry.Value.Kind.ToString(); data = $entry.Value.ToString() }; break }
            default { $entry.Value.ToString() }
        }
    }
    return [ordered]@{
        entryId = $entry.Key.EntryId
        nativeName = $entry.Key.NativeName
        registryKind = if ($null -ne $entry.Key.RegistryKind) { $entry.Key.RegistryKind.ToString() } else { $null }
        readStatus = $entry.ReadStatus.ToString()
        overridePresent = $entry.OverridePresent
        value = $value
    }
}

function Get-GptVersion {
    $line = [IO.File]::ReadAllLines($gptPath, [Text.Encoding]::ASCII) | Where-Object { $_ -match '^\s*Version\s*=' } | Select-Object -First 1
    if ($null -eq $line) { throw "gpt.ini has no Version key." }
    return [uint32]($line.Substring($line.IndexOf('=') + 1).Trim())
}

function Get-RefreshCount {
    if (-not [IO.File]::Exists($refreshPath)) { return 0 }
    return @([IO.File]::ReadAllLines($refreshPath) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
}

function Assert-ContainedSandbox {
    $resolvedRun = [IO.Path]::GetFullPath($runDataRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $resolvedGpo = [IO.Path]::GetFullPath($gpoRoot)
    if (-not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The fixture GPO root is not inside the unique run root."
    }
    $systemGroupPolicy = [IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    $systemPrefix = $systemGroupPolicy.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedGpo.Equals($systemGroupPolicy, [StringComparison]::OrdinalIgnoreCase) -or
        $resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The fixture resolved inside the real Group Policy root."
    }
}

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "This sandbox check requires Windows."
    }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) {
        throw "This check requires PowerShell Core running on .NET 10 or later."
    }
    if (-not [IO.File]::Exists($AssemblyPath)) {
        throw "Build Bwc.Gpo before running this check: $AssemblyPath"
    }

    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    Assert-ContainedSandbox
    Add-Type -Path $resolvedAssemblyPath
    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runDataRoot, $backupRoot)
    $artifact.sandbox.policyType = $policy.GetType().FullName
    if ($artifact.sandbox.policyType -ne "Bwc.Gpo.Store.SandboxGpoStorePolicy") {
        throw "The check must use SandboxGpoStorePolicy."
    }

    [void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit"))
    [void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot "User"))
    $policy.EnsureWriteAllowed($templatePath)
    $policy.EnsureWriteAllowed($gptPath)

    # Seed only an isolated GPO tree. Its unknown data and comments are preservation sentinels.
    $fixtureText = @'
[Unicode]
Unicode=yes
[Version]
signature="$CHICAGO$"
Revision=1
[System Access]
; keep this section comment
MinimumPasswordLength = 0
MaximumPasswordAge = 42
PasswordHistorySize = 0
NewAdministratorName = "Administrator"
NewGuestName = "Guest"
[Event Audit]
AuditSystemEvents = 0
AuditLogonEvents = 0
[Privilege Rights]
SeInteractiveLogonRight = Guest,*S-1-5-32-544
[Registry Values]
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableLUA=4,1
MACHINE\Software\BwcE2E\Sentinel=1,"preserve this value"
[Foreign Section]
ForeignKey=foreign-value
'@
    $fixtureEncoding = [Text.UnicodeEncoding]::new($false, $true, $true)
    [IO.File]::WriteAllBytes($templatePath, $fixtureEncoding.GetPreamble() + $fixtureEncoding.GetBytes($fixtureText.Replace("`n", "`r`n")))
    $gptText = "[General]`r`nVersion=65538`r`ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-3407-48AE-BA88-E8213C6761F1}]`r`ngPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]`r`n"
    [IO.File]::WriteAllText($gptPath, $gptText, [Text.Encoding]::ASCII)
    $initialTemplate = Get-FileState $templatePath
    $initialGpt = Get-FileState $gptPath

    $store = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($policy)

    $minimumLengthKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MinimumPasswordLength")
    $passwordHistoryKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("PasswordHistorySize")
    $adminLockoutKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("AllowAdministratorLockout")
    $auditSystemKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::EventAudit("AuditSystemEvents")
    $auditLogonKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::EventAudit("AuditLogonEvents")
    $interactiveKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::PrivilegeRight("SeInteractiveLogonRight")
    $delegateSessionKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::PrivilegeRight("SeDelegateSessionUserImpersonatePrivilege")
    $enableLuaKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableLUA")
    $lmCompatibilityKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\Lsa\LmCompatibilityLevel")
    $relaxMinimumLengthKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits")
    $minimumLengthAuditKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit")
    $supportedSettings = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SupportedSettings
    $catalogCounts = [ordered]@{
        total = $supportedSettings.Length
        systemAccess = @($supportedSettings | Where-Object { $_.Section.ToString() -eq "SystemAccess" }).Count
        eventAudit = @($supportedSettings | Where-Object { $_.Section.ToString() -eq "EventAudit" }).Count
        privilegeRights = @($supportedSettings | Where-Object { $_.Section.ToString() -eq "PrivilegeRights" }).Count
        registryValues = @($supportedSettings | Where-Object { $_.Section.ToString() -eq "RegistryValues" }).Count
    }

    $initial = $store.Read([Threading.CancellationToken]::None)
    $artifact.initial = [ordered]@{
        revision = $initial.Revision
        templateExists = $initial.TemplateExists
        template = $initialTemplate
        gptIni = $initialGpt
        minimumPasswordLength = Get-EntrySummary $initial $minimumLengthKey
        passwordHistorySize = Get-EntrySummary $initial $passwordHistoryKey
        administratorLockout = Get-EntrySummary $initial $adminLockoutKey
        auditSystemEvents = Get-EntrySummary $initial $auditSystemKey
        interactiveLogonRight = Get-EntrySummary $initial $interactiveKey
        delegateSessionUserImpersonatePrivilege = Get-EntrySummary $initial $delegateSessionKey
        enableLUA = Get-EntrySummary $initial $enableLuaKey
        lmCompatibilityLevel = Get-EntrySummary $initial $lmCompatibilityKey
        relaxMinimumPasswordLengthLimits = Get-EntrySummary $initial $relaxMinimumLengthKey
        minimumPasswordLengthAudit = Get-EntrySummary $initial $minimumLengthAuditKey
        catalogCounts = $catalogCounts
    }
    Add-Comparison "template-present" $true $initial.TemplateExists $initial.TemplateExists
    Add-Comparison "explicit-zero-preserved" $true ((Get-Entry $initial $minimumLengthKey).OverridePresent -and (Get-Entry $initial $minimumLengthKey).Value.Value -eq 0) ((Get-Entry $initial $minimumLengthKey).OverridePresent -and (Get-Entry $initial $minimumLengthKey).Value.Value -eq 0)
    Add-Comparison "missing-override-distinct-from-zero" $false (Get-Entry $initial $adminLockoutKey).OverridePresent (-not (Get-Entry $initial $adminLockoutKey).OverridePresent)
    Add-Comparison "captured-catalog-counts" ([ordered]@{ total = 174; systemAccess = 17; eventAudit = 9; privilegeRights = 45; registryValues = 103 }) $catalogCounts ($catalogCounts.total -eq 174 -and $catalogCounts.systemAccess -eq 17 -and $catalogCounts.eventAudit -eq 9 -and $catalogCounts.privilegeRights -eq 45 -and $catalogCounts.registryValues -eq 103)
    $lmCompatibilityEntry = Get-Entry $initial $lmCompatibilityKey
    Add-Comparison "registered-but-template-absent-option" "Dword / Read / no override" ("{0} / {1} / {2}" -f $lmCompatibilityKey.RegistryKind, $lmCompatibilityEntry.ReadStatus, (-not $lmCompatibilityEntry.OverridePresent)) ($lmCompatibilityKey.RegistryKind.ToString() -eq "Dword" -and $lmCompatibilityEntry.ReadStatus.ToString() -eq "Read" -and -not $lmCompatibilityEntry.OverridePresent)
    $delegateSessionEntry = Get-Entry $initial $delegateSessionKey
    Add-Comparison "captured-additional-user-right-absent" "Read / no override" ("{0} / {1}" -f $delegateSessionEntry.ReadStatus, (-not $delegateSessionEntry.OverridePresent)) ($delegateSessionEntry.ReadStatus.ToString() -eq "Read" -and -not $delegateSessionEntry.OverridePresent)
    foreach ($accountRegistryKey in @($relaxMinimumLengthKey, $minimumLengthAuditKey)) {
        $accountRegistryEntry = Get-Entry $initial $accountRegistryKey
        Add-Comparison "captured-account-registry-catalog-$($accountRegistryKey.EntryId)" "Dword / Read / no override" ("{0} / {1} / {2}" -f $accountRegistryKey.RegistryKind, $accountRegistryEntry.ReadStatus, (-not $accountRegistryEntry.OverridePresent)) ($accountRegistryKey.RegistryKind.ToString() -eq "Dword" -and $accountRegistryEntry.ReadStatus.ToString() -eq "Read" -and -not $accountRegistryEntry.OverridePresent)
    }

    $changes = [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]@(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($minimumLengthKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(1)),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateRemoveValueChange]::new($passwordHistoryKey),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($auditLogonKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(3)),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($interactiveKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipalListValue]::new([Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal[]]@(
            [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal]::UnresolvedName("Guest"),
            [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal]::Sid("S-1-5-32-544")
        ))),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($enableLuaKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValue]::Dword(0))
    )
    $result = $store.Apply((New-ChangeSet $initial.Revision $changes), [Threading.CancellationToken]::None)
    $afterApply = $store.Read([Threading.CancellationToken]::None)
    $artifact.edits = [ordered]@{
        status = $result.Status.ToString()
        wrote = $result.Wrote
        writtenPaths = @($result.WrittenPaths)
        backupFolder = $result.BackupFolder
        refreshed = $result.Refreshed
        revision = $afterApply.Revision
        templateAfter = Get-FileState $templatePath
        gptAfter = Get-FileState $gptPath
        refreshCount = Get-RefreshCount
        minimumPasswordLength = Get-EntrySummary $afterApply $minimumLengthKey
        passwordHistorySize = Get-EntrySummary $afterApply $passwordHistoryKey
        auditLogonEvents = Get-EntrySummary $afterApply $auditLogonKey
        interactiveLogonRight = Get-EntrySummary $afterApply $interactiveKey
        enableLUA = Get-EntrySummary $afterApply $enableLuaKey
    }
    Add-Comparison "apply-status" "Applied" $result.Status.ToString() ($result.Status.ToString() -eq "Applied")
    Add-Comparison "remove-only-target" $false (Get-Entry $afterApply $passwordHistoryKey).OverridePresent (-not (Get-Entry $afterApply $passwordHistoryKey).OverridePresent)
    $gptVersionAfterApply = Get-GptVersion
    $machineVersionAfterApply = [uint16]($gptVersionAfterApply -band 0xFFFF)
    $userVersionAfterApply = [uint16]($gptVersionAfterApply -shr 16)
    Add-Comparison "machine-version-half-incremented" 3 $machineVersionAfterApply ($machineVersionAfterApply -eq 3)
    Add-Comparison "user-version-half-preserved" 1 $userVersionAfterApply ($userVersionAfterApply -eq 1)
    $gptAfterText = [IO.File]::ReadAllText($gptPath, [Text.Encoding]::ASCII)
    $securityPairPattern = '\[{827D319E-6EAC-11D2-A4EA-00C04F79F83A}{803E14A0-B4FB-11D0-A0D0-00A0C90F574B}\]'
    Add-Comparison "machine-security-extension-registered-once" 1 ([regex]::Matches($gptAfterText, $securityPairPattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count) ([regex]::Matches($gptAfterText, $securityPairPattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count -eq 1)
    Add-Comparison "user-extension-line-preserved" $true ($gptAfterText.Contains("gPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]")) ($gptAfterText.Contains("gPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]"))
    $afterBytes = [IO.File]::ReadAllText($templatePath, [Text.Encoding]::Unicode)
    Add-Comparison "unrelated-lines-and-comments-preserved" $true ($afterBytes.Contains("; keep this section comment") -and $afterBytes.Contains("ForeignKey=foreign-value") -and $afterBytes.Contains("MACHINE\Software\BwcE2E\Sentinel=1,`"preserve this value`"")) ($afterBytes.Contains("; keep this section comment") -and $afterBytes.Contains("ForeignKey=foreign-value") -and $afterBytes.Contains("MACHINE\Software\BwcE2E\Sentinel=1,`"preserve this value`""))

    $refreshCountBeforeNoOp = Get-RefreshCount
    $noOpResult = $store.Apply((New-ChangeSet $afterApply.Revision $changes), [Threading.CancellationToken]::None)
    $artifact.noOp = [ordered]@{ status = $noOpResult.Status.ToString(); wrote = $noOpResult.Wrote; refreshCountBefore = $refreshCountBeforeNoOp; refreshCountAfter = Get-RefreshCount }
    Add-Comparison "no-op-does-not-write-or-refresh" "NoOp" $noOpResult.Status.ToString() ($noOpResult.Status.ToString() -eq "NoOp" -and -not $noOpResult.Wrote -and (Get-RefreshCount) -eq $refreshCountBeforeNoOp)

    # Simulate an outside administrator edit only inside this isolated fixture.
    [IO.File]::AppendAllText($templatePath, "; external concurrent edit`r`n", [Text.Encoding]::Unicode)
    $current = $store.Read([Threading.CancellationToken]::None)
    $staleChange = [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]@(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($minimumLengthKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(2))
    )
    $staleResult = $store.Apply((New-ChangeSet $afterApply.Revision $staleChange), [Threading.CancellationToken]::None)
    $afterStale = $store.Read([Threading.CancellationToken]::None)
    $artifact.stale = [ordered]@{
        status = $staleResult.Status.ToString()
        expectedRevision = $afterApply.Revision
        currentRevision = $current.Revision
        finalRevision = $afterStale.Revision
        minimumPasswordLength = (Get-Entry $afterStale $minimumLengthKey).Value.ToString()
        externalCommentPreserved = [IO.File]::ReadAllText($templatePath, [Text.Encoding]::Unicode).Contains("; external concurrent edit")
    }
    Add-Comparison "stale-change-refused" "Stale" $staleResult.Status.ToString() ($staleResult.Status.ToString() -eq "Stale" -and (Get-Entry $afterStale $minimumLengthKey).Value.Value -eq 1)

    # Inject one post-write failure in the sandbox to exercise file-pair recovery. The callback fails only once.
    $beforeFailureTemplate = Get-FileState $templatePath
    $beforeFailureGpt = Get-FileState $gptPath
    $failNext = $true
    $failureOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $failureOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{
        param($event)
        if ($script:failNext -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("GptTmpl.inf", [StringComparison]::OrdinalIgnoreCase)) {
            $script:failNext = $false
            throw [InvalidOperationException]::new("Injected sandbox failure after template replacement.")
        }
    }
    $failureStore = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($policy, $failureOptions)
    $preFailure = $failureStore.Read([Threading.CancellationToken]::None)
    $failureChange = [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]@(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($minimumLengthKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(3))
    )
    $failureResult = $failureStore.Apply((New-ChangeSet $preFailure.Revision $failureChange), [Threading.CancellationToken]::None)
    $afterFailureTemplate = Get-FileState $templatePath
    $afterFailureGpt = Get-FileState $gptPath
    $rollbackMatches = $beforeFailureTemplate.sha256 -ceq $afterFailureTemplate.sha256 -and $beforeFailureTemplate.exists -eq $afterFailureTemplate.exists -and $beforeFailureGpt.sha256 -ceq $afterFailureGpt.sha256 -and $beforeFailureGpt.exists -eq $afterFailureGpt.exists
    $artifact.injectedFailure = [ordered]@{
        status = $failureResult.Status.ToString()
        error = if ($null -ne $failureResult.Error) { $failureResult.Error.ToString() } else { $null }
        beforeTemplate = $beforeFailureTemplate
        afterTemplate = $afterFailureTemplate
        beforeGptIni = $beforeFailureGpt
        afterGptIni = $afterFailureGpt
        exactRollback = $rollbackMatches
        refreshCount = Get-RefreshCount
    }
    Add-Comparison "failure-restores-full-original-state" $true $rollbackMatches $rollbackMatches
    Add-Comparison "failure-reports-verified-rollback" "RolledBack" $failureResult.Status.ToString() ($failureResult.Status.ToString() -eq "RolledBack")

    # A second isolated fixture starts without GptTmpl.inf. An independent editor changes gpt.ini after this store's
    # template replacement, then the write hook fails. Recovery must restore the template's original absence and keep
    # the other editor's new gpt.ini bytes because this operation never replaced that file.
    $concurrentRoot = Join-Path $runDataRoot "concurrent-editor"
    $concurrentGpoRoot = Join-Path $concurrentRoot "gpo"
    $concurrentBackupRoot = Join-Path $concurrentRoot "backup"
    $concurrentTemplatePath = Join-Path $concurrentGpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
    $concurrentGptPath = Join-Path $concurrentGpoRoot "gpt.ini"
    $concurrentRefreshPath = Join-Path $concurrentGpoRoot "bwc-refresh.log"
    $concurrentPolicy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($concurrentGpoRoot, $runDataRoot, $concurrentBackupRoot)
    [void][IO.Directory]::CreateDirectory((Join-Path $concurrentGpoRoot "Machine\Microsoft\Windows NT\SecEdit"))
    $concurrentPolicy.EnsureWriteAllowed($concurrentTemplatePath)
    $concurrentPolicy.EnsureWriteAllowed($concurrentGptPath)
    $concurrentGptOriginalText = "[General]`r`nVersion=131074`r`n"
    $concurrentGptExternalText = $concurrentGptOriginalText + "; external editor change`r`n"
    [IO.File]::WriteAllText($concurrentGptPath, $concurrentGptOriginalText, [Text.Encoding]::ASCII)
    $concurrentInitialTemplate = Get-FileState $concurrentTemplatePath
    $concurrentInitialGpt = Get-FileState $concurrentGptPath
    $concurrentOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $script:concurrentGptPath = $concurrentGptPath
    $script:concurrentGptExternalText = $concurrentGptExternalText
    $script:concurrentExternalEditPending = $true
    $concurrentOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{
        param($event)
        if ($script:concurrentExternalEditPending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("GptTmpl.inf", [StringComparison]::OrdinalIgnoreCase)) {
            $script:concurrentExternalEditPending = $false
            [IO.File]::WriteAllText($script:concurrentGptPath, $script:concurrentGptExternalText, [Text.Encoding]::ASCII)
            throw [InvalidOperationException]::new("Injected failure after the independent editor changed gpt.ini.")
        }
    }
    $concurrentStore = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($concurrentPolicy, $concurrentOptions)
    $concurrentInitialSnapshot = $concurrentStore.Read([Threading.CancellationToken]::None)
    $concurrentAgeKey = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MinimumPasswordAge")
    $concurrentChange = [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]@(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($concurrentAgeKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(7))
    )
    $concurrentResult = $concurrentStore.Apply((New-ChangeSet $concurrentInitialSnapshot.Revision $concurrentChange), [Threading.CancellationToken]::None)
    $concurrentFinalTemplate = Get-FileState $concurrentTemplatePath
    $concurrentFinalGpt = Get-FileState $concurrentGptPath
    $externalGptPreserved = [IO.File]::ReadAllText($concurrentGptPath, [Text.Encoding]::ASCII) -ceq $concurrentGptExternalText
    $artifact.concurrentRollback = [ordered]@{
        status = $concurrentResult.Status.ToString()
        wrote = $concurrentResult.Wrote
        writtenPaths = @($concurrentResult.WrittenPaths)
        originalTemplate = $concurrentInitialTemplate
        finalTemplate = $concurrentFinalTemplate
        originalGptIni = $concurrentInitialGpt
        finalGptIni = $concurrentFinalGpt
        externalEditorBytesPreserved = $externalGptPreserved
        refreshCount = if ([IO.File]::Exists($concurrentRefreshPath)) { @([IO.File]::ReadAllLines($concurrentRefreshPath)).Count } else { 0 }
    }
    Add-Comparison "rollback-preserves-initial-template-absence" $false $concurrentFinalTemplate.exists (-not $concurrentFinalTemplate.exists)
    Add-Comparison "rollback-preserves-concurrent-gpt-bytes" $true $externalGptPreserved $externalGptPreserved
    Add-Comparison "rollback-reports-concurrent-divergence" "PartialFailure" $concurrentResult.Status.ToString() ($concurrentResult.Status.ToString() -eq "PartialFailure")

    # Repeat the outside edit without throwing from the observer. The store must detect the changed gpt.ini immediately
    # before its next replacement and refuse to overwrite it, then selectively remove its own template file.
    $forwardRoot = Join-Path $runDataRoot "concurrent-forward-write"
    $forwardGpoRoot = Join-Path $forwardRoot "gpo"
    $forwardBackupRoot = Join-Path $forwardRoot "backup"
    $forwardTemplatePath = Join-Path $forwardGpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
    $forwardGptPath = Join-Path $forwardGpoRoot "gpt.ini"
    [void][IO.Directory]::CreateDirectory((Join-Path $forwardGpoRoot "Machine\Microsoft\Windows NT\SecEdit"))
    $forwardGptOriginalText = "[General]`r`nVersion=196610`r`n"
    $forwardGptExternalText = $forwardGptOriginalText + "; external editor change without an exception`r`n"
    $forwardPolicy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($forwardGpoRoot, $runDataRoot, $forwardBackupRoot)
    $forwardPolicy.EnsureWriteAllowed($forwardTemplatePath)
    $forwardPolicy.EnsureWriteAllowed($forwardGptPath)
    [IO.File]::WriteAllText($forwardGptPath, $forwardGptOriginalText, [Text.Encoding]::ASCII)
    $forwardOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $script:forwardGptPath = $forwardGptPath
    $script:forwardGptExternalText = $forwardGptExternalText
    $script:forwardExternalEditPending = $true
    $forwardOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{
        param($event)
        if ($script:forwardExternalEditPending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("GptTmpl.inf", [StringComparison]::OrdinalIgnoreCase)) {
            $script:forwardExternalEditPending = $false
            [IO.File]::WriteAllText($script:forwardGptPath, $script:forwardGptExternalText, [Text.Encoding]::ASCII)
        }
    }
    $forwardStore = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($forwardPolicy, $forwardOptions)
    $forwardSnapshot = $forwardStore.Read([Threading.CancellationToken]::None)
    $forwardChange = [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]@(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($concurrentAgeKey, [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new(9))
    )
    $forwardResult = $forwardStore.Apply((New-ChangeSet $forwardSnapshot.Revision $forwardChange), [Threading.CancellationToken]::None)
    $forwardFinalTemplate = Get-FileState $forwardTemplatePath
    $forwardFinalGpt = Get-FileState $forwardGptPath
    $forwardExternalGptPreserved = [IO.File]::ReadAllText($forwardGptPath, [Text.Encoding]::ASCII) -ceq $forwardGptExternalText
    $forwardDidNotWriteGpt = @($forwardResult.WrittenPaths | Where-Object { $_.Equals($forwardGptPath, [StringComparison]::OrdinalIgnoreCase) }).Count -eq 0
    $artifact.concurrentForwardWrite = [ordered]@{
        status = $forwardResult.Status.ToString()
        wrote = $forwardResult.Wrote
        writtenPaths = @($forwardResult.WrittenPaths)
        finalTemplate = $forwardFinalTemplate
        finalGptIni = $forwardFinalGpt
        externalEditorBytesPreserved = $forwardExternalGptPreserved
        providerDidNotReplaceGptIni = $forwardDidNotWriteGpt
    }
    Add-Comparison "forward-write-restores-initial-absence" $false $forwardFinalTemplate.exists (-not $forwardFinalTemplate.exists)
    Add-Comparison "forward-write-preserves-concurrent-gpt-bytes" $true $forwardExternalGptPreserved $forwardExternalGptPreserved
    Add-Comparison "forward-write-does-not-replace-diverged-file" $true $forwardDidNotWriteGpt $forwardDidNotWriteGpt
    Add-Comparison "forward-write-reports-concurrent-divergence" "PartialFailure" $forwardResult.Status.ToString() ($forwardResult.Status.ToString() -eq "PartialFailure")

    $finalSnapshot = $store.Read([Threading.CancellationToken]::None)
    $finalTemplateText = [IO.File]::ReadAllText($templatePath, [Text.Encoding]::Unicode)
    $artifact.final = [ordered]@{
        revision = $finalSnapshot.Revision
        template = Get-FileState $templatePath
        gptIni = Get-FileState $gptPath
        refreshRecord = if ([IO.File]::Exists($refreshPath)) { [IO.File]::ReadAllText($refreshPath) } else { $null }
        templateHasExternalComment = $finalTemplateText.Contains("; external concurrent edit")
        gptHasSecurityCse = ([IO.File]::ReadAllText($gptPath, [Text.Encoding]::ASCII)).Contains("{827D319E-6EAC-11D2-A4EA-00C04F79F83A}{803E14A0-B4FB-11D0-A0D0-00A0C90F574B}")
    }
    Add-Comparison "sandbox-policy-only" "SandboxGpoStorePolicy" $artifact.sandbox.policyType ($artifact.sandbox.policyType -eq "Bwc.Gpo.Store.SandboxGpoStorePolicy")
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) { throw "One or more sandbox security-template checks failed." }
    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    $artifact.error = [ordered]@{
        type = $_.Exception.GetType().FullName
        message = $_.Exception.Message
        scriptStackTrace = $_.ScriptStackTrace
        positionMessage = $_.InvocationInfo.PositionMessage
    }
}
finally {
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    [IO.File]::WriteAllText($artifactPath, (ConvertTo-Json -InputObject $artifact -Depth 16), [Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
if ($artifact.outcome -ne "passed") { exit 1 }
