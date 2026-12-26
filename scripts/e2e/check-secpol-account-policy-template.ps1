[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$AssemblyPath,
    [string]$ArtifactRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")

# Failure inventory before extending the disposable lockout checks:
# - An initially absent template must remain NotConfigured for Administrator lockout.
# - An explicit template override must affect configured state, not native effective state.
# - A default-constructor write attempt must remain refused with no files written.
# - Removing the override must restore NotConfigured without changing adjacent lockout values.
# - Unsupported or denied effective reads must remain Unknown/Denied with their typed errors.
$ScriptRepositoryRoot = [System.IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if (-not [string]::IsNullOrWhiteSpace($RepositoryRoot) -and
    -not [System.IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this script."
}
$RepositoryRoot = $ScriptRepositoryRoot
$AllowedArtifactRoot = [System.IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-account-policy-template"))
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = $AllowedArtifactRoot
}
$resolvedArtifactRoot = [System.IO.Path]::GetFullPath($ArtifactRoot)
$artifactPrefix = $AllowedArtifactRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if (-not $resolvedArtifactRoot.Equals($AllowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay inside the isolated account-policy artifact folder."
}
$ArtifactRoot = $resolvedArtifactRoot

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\E2E\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
}

$resolvedAssemblyPath = [System.IO.Path]::GetFullPath($AssemblyPath)
$repositoryPrefix = $RepositoryRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if (-not $resolvedAssemblyPath.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    [System.IO.Path]::GetFileName($resolvedAssemblyPath) -ne "Bwc.SecurityPolicy.dll") {
    throw "AssemblyPath must name Bwc.SecurityPolicy.dll inside this repository."
}
$artifactRoot = $ArtifactRoot
$runId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
$runRoot = Join-Path $artifactRoot $runId
$gpoRoot = Join-Path $runRoot "GroupPolicy"
$backupRoot = Join-Path $runRoot "Backups"
$templatePath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$refreshPath = Join-Path $gpoRoot "bwc-refresh.log"
$artifactPath = Join-Path $artifactRoot "$runId.json"
$comparisons = [System.Collections.Generic.List[object]]::new()
$failures = [System.Collections.Generic.List[string]]::new()
$snapshots = [System.Collections.Generic.List[object]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-account-policy-template"
    runId = $runId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    assemblyPath = [System.IO.Path]::GetRelativePath($RepositoryRoot, $AssemblyPath)
    assembly = Get-TestedAssembly $AssemblyPath
    sandboxRelativeRoot = [System.IO.Path]::GetRelativePath($RepositoryRoot, $runRoot)
    operations = @()
    snapshots = @()
    comparisons = @()
    files = @()
    refreshJournal = @()
    failures = @()
    outcome = "failed"
}

function Test-PathUnder {
    param([string]$Parent, [string]$Candidate)

    $parentFull = [System.IO.Path]::GetFullPath($Parent).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $candidateFull = [System.IO.Path]::GetFullPath($Candidate)
    return $candidateFull.StartsWith($parentFull, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-NoReparseArtifactPath {
    param([string]$Root, [string]$Path)

    $current = [System.IO.Path]::GetFullPath($Path)
    while ($current.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) {
        if ([System.IO.Directory]::Exists($current) -or [System.IO.File]::Exists($current)) {
            if (([System.IO.File]::GetAttributes($current) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "The isolated artifact path contains a reparse point."
            }
        }
        if ($current.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) { break }
        $parent = [System.IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent.Equals($current, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = $parent
    }
}

function Assert-ContainedSandbox {
    $resolvedRun = [System.IO.Path]::GetFullPath($runRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $resolvedArtifactPrefix = [System.IO.Path]::GetFullPath($ArtifactRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $resolvedRunRoot = [System.IO.Path]::GetFullPath($runRoot)
    $resolvedGpo = [System.IO.Path]::GetFullPath($gpoRoot)
    $resolvedBackup = [System.IO.Path]::GetFullPath($backupRoot)
    if (-not $resolvedRunRoot.StartsWith($resolvedArtifactPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        -not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase) -or
        -not $resolvedBackup.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The unique run, GPO, and backup roots must stay in their guarded artifact hierarchy."
    }
    $systemGroupPolicy = [System.IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    $systemPrefix = $systemGroupPolicy.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    if ($resolvedGpo.Equals($systemGroupPolicy, [StringComparison]::OrdinalIgnoreCase) -or
        $resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The fixture GPO root resolved inside the real Group Policy folder."
    }
}

Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot

function Add-Comparison {
    param([string]$Name, [object]$Expected, [object]$Actual, [bool]$Passed)

    $comparisons.Add([ordered]@{
        name = $Name
        expected = $Expected
        actual = $Actual
        passed = $Passed
    })
    if (-not $Passed) {
        $failures.Add("$Name comparison failed.")
    }
}

function Get-Outcome {
    param($Snapshot, [string]$EntryId)

    $matches = @($Snapshot.Entries | Where-Object EntryId -EQ $EntryId)
    if ($matches.Count -ne 1) {
        throw "Expected exactly one account-policy outcome for '$EntryId'; found $($matches.Count)."
    }
    return $matches[0]
}

function Get-EffectiveFingerprint {
    param($Snapshot, [string]$EntryId)

    $outcome = Get-Outcome $Snapshot $EntryId
    $entry = $outcome.Entry
    $availability = if ($null -ne $entry) { $entry.Effective.Availability.ToString() } else { $outcome.Status.ToString() }
    $value = if ($null -ne $entry -and $null -ne $entry.Effective.Value) {
        Convert-PolicyValue $entry.Effective.Value | ConvertTo-Json -Compress -Depth 4
    }
    else {
        "null"
    }
    $errorOperation = if ($null -ne $outcome.Error) { [string]$outcome.Error.Operation } else { "" }
    $errorKind = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { $outcome.Error.NativeErrorCode.Kind.ToString() } else { "" }
    $errorCode = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { [string]$outcome.Error.NativeErrorCode.Code } else { "" }
    return "$availability|$value|$errorOperation|$errorKind|$errorCode"
}

function Convert-PolicyValue {
    param($Value)

    if ($null -eq $Value) { return $null }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
        return [ordered]@{ type = "Boolean"; value = [bool]$Value.Value }
    }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
        return [ordered]@{ type = "Integer"; value = [long]$Value.Value }
    }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
        return [ordered]@{ type = "Duration"; ticks = [long]$Value.Value.Ticks }
    }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]) {
        return [ordered]@{ type = "IndefiniteDuration"; value = "Forever" }
    }
    return [ordered]@{ type = $Value.GetType().Name; value = $Value.ToString() }
}

function Get-ConfiguredEntry {
    param($Snapshot, [string]$EntryId)

    $outcome = Get-Outcome $Snapshot $EntryId
    if ($null -eq $outcome.Entry) {
        throw "Provider returned no typed entry for '$EntryId' ($($outcome.Status))."
    }
    return $outcome.Entry
}

function Assert-ConfiguredValue {
    param($Snapshot, [string]$EntryId, [string]$ExpectedCanonical)

    $entry = Get-ConfiguredEntry $Snapshot $EntryId
    $actualStatus = $entry.Configured.Status.ToString()
    $actualCanonical = Convert-PolicyValue $entry.Configured.Value | ConvertTo-Json -Compress -Depth 4
    $passed = $actualStatus -eq "Configured" -and $actualCanonical -eq $ExpectedCanonical
    Add-Comparison -Name "$($Snapshot.Family):${EntryId}:configured" -Expected $ExpectedCanonical -Actual "$actualStatus $actualCanonical" -Passed $passed
}

function Get-SnapshotRecord {
    param($Snapshot)

    $items = [System.Collections.Generic.List[object]]::new()
    foreach ($outcome in $Snapshot.Entries) {
        $configured = $null
        $effective = $null
        if ($null -ne $outcome.Entry) {
            $configured = [ordered]@{
                status = $outcome.Entry.Configured.Status.ToString()
                value = Convert-PolicyValue $outcome.Entry.Configured.Value
            }
            $effective = [ordered]@{
                availability = $outcome.Entry.Effective.Availability.ToString()
                value = Convert-PolicyValue $outcome.Entry.Effective.Value
            }
        }
        $items.Add([ordered]@{
            entryId = $outcome.EntryId
            displayName = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::GetDisplayName($outcome.EntryId)
            readStatus = $outcome.Status.ToString()
            configured = $configured
            effective = $effective
            nativeErrorOperation = if ($null -ne $outcome.Error) { $outcome.Error.Operation } else { $null }
            nativeErrorKind = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { $outcome.Error.NativeErrorCode.Kind.ToString() } else { $null }
            nativeErrorCode = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { $outcome.Error.NativeErrorCode.Code } else { $null }
        })
    }
    return [ordered]@{
        family = $Snapshot.Family.ToString()
        revision = $Snapshot.Revision
        observedAt = $Snapshot.ObservedAt.ToString("O")
        entries = $items.ToArray()
    }
}

function New-ImmutableChangeArray {
    param([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]$Changes)
    $immutable = [System.Collections.Immutable.ImmutableArray]::CreateRange[Bwc.SecurityPolicy.SecurityPolicyEntryChange]($Changes)
    return ,$immutable
}

function New-ChangeSet {
    param(
        [Bwc.SecurityPolicy.SecurityPolicyFamily]$Family,
        [string]$Revision,
        [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]$Changes
    )
    return [Bwc.SecurityPolicy.SecurityPolicyChangeSet]::new(
        $Family,
        [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine,
        $Revision,
        (New-ImmutableChangeArray $Changes))
}

function Invoke-Apply {
    param($Provider, $ChangeSet, [string]$Name)

    $result = $Provider.ApplyAsync($ChangeSet, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    $artifact.operations += [ordered]@{
        name = $Name
        status = $result.Status.ToString()
        wrote = [bool]$result.Wrote
        operationNames = @($result.Operations | ForEach-Object Operation)
        entryIds = @($ChangeSet.Changes | ForEach-Object EntryId)
        validationErrors = if ($null -eq $result.Validation) { @() } else { @($result.Validation.Errors | ForEach-Object { [ordered]@{ code = $_.Code.ToString(); entryId = $_.EntryId } }) }
        errorKind = if ($null -ne $result.Error -and $null -ne $result.Error.NativeErrorCode) { $result.Error.NativeErrorCode.Kind.ToString() } else { $null }
        errorCode = if ($null -ne $result.Error -and $null -ne $result.Error.NativeErrorCode) { $result.Error.NativeErrorCode.Code } else { $null }
    }
    return $result
}

function Assert-ApplyStatus {
    param($Result, [string]$ExpectedStatus, [bool]$ExpectedWrote, [string]$Name)

    Add-Comparison -Name "$Name status" -Expected $ExpectedStatus -Actual $Result.Status.ToString() -Passed ($Result.Status.ToString() -eq $ExpectedStatus)
    Add-Comparison -Name "$Name wrote" -Expected $ExpectedWrote -Actual ([bool]$Result.Wrote) -Passed ([bool]$Result.Wrote -eq $ExpectedWrote)
}

function Get-TemplateValue {
    param($Entry)

    if ($null -eq $Entry.Value) { return "absent" }
    if ($Entry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]) {
        return "integer:$($Entry.Value.Value)"
    }
    if ($Entry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValue]) {
        return "registry:$($Entry.Value.Kind):$($Entry.Value.DwordValue):$($Entry.Value.Text)"
    }
    if ($Entry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateStringValue]) {
        return "string:$($Entry.Value.Value)"
    }
    return "$($Entry.Value.GetType().Name):$($Entry.Value)"
}

function Add-ProviderSnapshot {
    param($Snapshot)
    $snapshots.Add((Get-SnapshotRecord $Snapshot))
}

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "This check requires Windows."
    }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) {
        throw "This check requires PowerShell Core running on .NET 10 or later."
    }
    if (-not (Test-Path -LiteralPath $AssemblyPath -PathType Leaf)) {
        throw "The E2E provider assembly was not found. Build with -p:BwcFlavor=E2E first: $AssemblyPath"
    }
    $assembly = [Reflection.Assembly]::LoadFrom($resolvedAssemblyPath)
    $metadata = $assembly.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq "System.Reflection.AssemblyMetadataAttribute" }
    $flavorMetadata = $metadata | Where-Object { $_.ConstructorArguments.Count -ge 2 -and $_.ConstructorArguments[0].Value -eq "BwcFlavor" } | Select-Object -First 1
    if ($null -eq $flavorMetadata) { throw "The assembly has no explicit BwcFlavor metadata; it cannot count as E2E proof." }
    if ([string]$flavorMetadata.ConstructorArguments[1].Value -ne "E2E") { throw "Sandbox mode requires the BwcFlavor=E2E assembly." }

    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    [void][System.IO.Directory]::CreateDirectory($ArtifactRoot)
    if (Test-Path -LiteralPath $runRoot) {
        throw "The unique sandbox run root already exists."
    }
    [void][System.IO.Directory]::CreateDirectory($runRoot)
    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    Assert-ContainedSandbox

    $gpoAssemblyPath = Join-Path ([System.IO.Path]::GetDirectoryName((Resolve-Path -LiteralPath $AssemblyPath).Path)) "Bwc.Gpo.dll"
    if (-not (Test-Path -LiteralPath $gpoAssemblyPath -PathType Leaf)) {
        throw "The E2E Bwc.Gpo dependency is missing beside the provider: $gpoAssemblyPath"
    }
    Add-Type -Path (Resolve-Path -LiteralPath $gpoAssemblyPath).Path
    Add-Type -Path (Resolve-Path -LiteralPath $AssemblyPath).Path

    $token = [Threading.CancellationToken]::None
    $passwordFamily = [Bwc.SecurityPolicy.SecurityPolicyFamily]::AccountPassword
    $lockoutFamily = [Bwc.SecurityPolicy.SecurityPolicyFamily]::AccountLockout
    $passwordRequest = [Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($passwordFamily)
    $lockoutRequest = [Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($lockoutFamily)

    # An E2E provider with its ordinary constructor can observe the machine but must refuse every write.
    $readOnlyProvider = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::new($passwordFamily)
    $readOnlySnapshot = $readOnlyProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    $blockedEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "password.minimum-length",
        [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]1))
    $blockedSet = New-ChangeSet $passwordFamily $readOnlySnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($blockedEdit))
    $blockedResult = Invoke-Apply $readOnlyProvider $blockedSet "default E2E provider write guard"
    Assert-ApplyStatus $blockedResult "ValidationRefused" $false "default E2E provider write guard"

    $readOnlyLockoutProvider = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::new($lockoutFamily)
    $readOnlyLockoutSnapshot = $readOnlyLockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    Add-ProviderSnapshot $readOnlyLockoutSnapshot
    $blockedAdminLockoutEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "lockout.allow-administrator-lockout",
        [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]::new($true))
    $blockedAdminLockoutSet = New-ChangeSet $lockoutFamily $readOnlyLockoutSnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($blockedAdminLockoutEdit))
    $readOnlyEntriesBefore = @(Get-ChildItem -LiteralPath $runRoot -Recurse -Force | ForEach-Object FullName | Sort-Object)
    $blockedAdminLockoutResult = Invoke-Apply $readOnlyLockoutProvider $blockedAdminLockoutSet "default E2E lockout provider write guard"
    Assert-ApplyStatus $blockedAdminLockoutResult "ValidationRefused" $false "default E2E lockout provider write guard"
    $readOnlyEntriesAfter = @(Get-ChildItem -LiteralPath $runRoot -Recurse -Force | ForEach-Object FullName | Sort-Object)
    $readOnlyFootprintUnchanged = $readOnlyEntriesBefore.Count -eq 0 -and
        $readOnlyEntriesAfter.Count -eq 0 -and
        (($readOnlyEntriesBefore -join "`n") -ceq ($readOnlyEntriesAfter -join "`n"))
    Add-Comparison -Name "default lockout provider left sandbox footprint empty" -Expected $readOnlyEntriesBefore -Actual $readOnlyEntriesAfter -Passed $readOnlyFootprintUnchanged

    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runRoot, $backupRoot)
    $policy.EnsureWriteAllowed($templatePath)
    $policy.EnsureWriteAllowed($gptPath)
    $passwordProvider = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::new($passwordFamily, $policy)
    $lockoutProvider = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::new($lockoutFamily, $policy)
    $templateStore = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($policy)

    $initialPassword = $passwordProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    $initialLockout = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    Add-ProviderSnapshot $initialPassword
    Add-ProviderSnapshot $initialLockout
    $initialTemplate = $templateStore.Read($token)
    Add-Comparison -Name "initial template absent" -Expected $false -Actual ([bool]$initialTemplate.TemplateExists) -Passed (-not $initialTemplate.TemplateExists)
    $initialAdminLockout = Get-ConfiguredEntry $initialLockout "lockout.allow-administrator-lockout"
    Add-Comparison -Name "initial administrator-lockout override absent" -Expected "NotConfigured" -Actual $initialAdminLockout.Configured.Status.ToString() -Passed ($initialAdminLockout.Configured.Status.ToString() -eq "NotConfigured")
    $readOnlyAdminFingerprint = Get-EffectiveFingerprint $readOnlyLockoutSnapshot "lockout.allow-administrator-lockout"
    $initialAdminFingerprint = Get-EffectiveFingerprint $initialLockout "lockout.allow-administrator-lockout"
    Add-Comparison -Name "initial administrator-lockout effective matches ordinary read-only provider" -Expected $readOnlyAdminFingerprint -Actual $initialAdminFingerprint -Passed ($readOnlyAdminFingerprint -ceq $initialAdminFingerprint)

    $passwordEdits = [System.Collections.Generic.List[Bwc.SecurityPolicy.SecurityPolicyEntryChange]]::new()
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.enforce-history", [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]6)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.maximum-age", [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]::new()))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.minimum-age", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::Zero)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.minimum-length", [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]12)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.minimum-length-audit", [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]18)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.complexity", [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]::new($true)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.relax-minimum-length-limits", [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]::new($true)))
    $passwordEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.reversible-encryption", [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]::new($false)))
    $passwordSet = New-ChangeSet $passwordFamily $initialPassword.Revision $passwordEdits.ToArray()
    $passwordResult = Invoke-Apply $passwordProvider $passwordSet "save password settings"
    Assert-ApplyStatus $passwordResult "Complete" $true "save password settings"

    $passwordSnapshot = $passwordProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    Add-ProviderSnapshot $passwordSnapshot
    Assert-ConfiguredValue $passwordSnapshot "password.enforce-history" '{"type":"Integer","value":6}'
    Assert-ConfiguredValue $passwordSnapshot "password.maximum-age" '{"type":"IndefiniteDuration","value":"Forever"}'
    Assert-ConfiguredValue $passwordSnapshot "password.minimum-age" '{"type":"Duration","ticks":0}'
    Assert-ConfiguredValue $passwordSnapshot "password.minimum-length" '{"type":"Integer","value":12}'
    Assert-ConfiguredValue $passwordSnapshot "password.minimum-length-audit" '{"type":"Integer","value":18}'
    Assert-ConfiguredValue $passwordSnapshot "password.complexity" '{"type":"Boolean","value":true}'
    Assert-ConfiguredValue $passwordSnapshot "password.relax-minimum-length-limits" '{"type":"Boolean","value":true}'
    Assert-ConfiguredValue $passwordSnapshot "password.reversible-encryption" '{"type":"Boolean","value":false}'

    $passwordValuesBeforeInvalid = $templateStore.Read($token)
    $invalidAgeEdits = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@(
        [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.minimum-age", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromDays(3))),
        [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("password.maximum-age", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromDays(3))))
    $invalidAgeSet = New-ChangeSet $passwordFamily $passwordSnapshot.Revision $invalidAgeEdits
    $invalidAgeResult = Invoke-Apply $passwordProvider $invalidAgeSet "reject equal password ages"
    Assert-ApplyStatus $invalidAgeResult "ValidationRefused" $false "reject equal password ages"
    Add-Comparison -Name "invalid age did not write" -Expected $passwordValuesBeforeInvalid.Revision -Actual ($templateStore.Read($token).Revision) -Passed ($passwordValuesBeforeInvalid.Revision -eq $templateStore.Read($token).Revision)

    $invalidAudit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "password.minimum-length-audit",
        [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]0))
    $invalidAuditSet = New-ChangeSet $passwordFamily $passwordSnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($invalidAudit))
    $invalidAuditResult = Invoke-Apply $passwordProvider $invalidAuditSet "reject audit range"
    Assert-ApplyStatus $invalidAuditResult "ValidationRefused" $false "reject audit range"

    $catalogBeforeEdit = $templateStore.Read($token)
    $staleSnapshot = $passwordSnapshot
    $historyEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "password.enforce-history",
        [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]7))
    $historySet = New-ChangeSet $passwordFamily $passwordSnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($historyEdit))
    $historyResult = Invoke-Apply $passwordProvider $historySet "edit one password setting"
    Assert-ApplyStatus $historyResult "Complete" $true "edit one password setting"
    $catalogAfterEdit = $templateStore.Read($token)
    foreach ($entry in $catalogBeforeEdit.Entries) {
        if ($entry.Key.EntryId -eq "system-access:PasswordHistorySize") { continue }
        $afterEntry = $catalogAfterEdit.Get($entry.Key)
        $same = $entry.OverridePresent -eq $afterEntry.OverridePresent -and (Get-TemplateValue $entry) -ceq (Get-TemplateValue $afterEntry)
        Add-Comparison -Name "preserve $($entry.Key.EntryId)" -Expected (Get-TemplateValue $entry) -Actual (Get-TemplateValue $afterEntry) -Passed $same
    }

    $staleEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "password.enforce-history",
        [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]8))
    $staleSet = New-ChangeSet $passwordFamily $staleSnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($staleEdit))
    $staleResult = Invoke-Apply $passwordProvider $staleSet "reject stale password revision"
    Assert-ApplyStatus $staleResult "StaleRevision" $false "reject stale password revision"

    $lockoutStart = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    $startAdminLockout = (Get-ConfiguredEntry $lockoutStart "lockout.allow-administrator-lockout").Effective
    $adminLockoutOverride = if ($startAdminLockout.Availability.ToString() -eq "Available" -and
        $startAdminLockout.Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
        -not [bool]$startAdminLockout.Value.Value
    }
    else {
        $true
    }
    $overrideSeparatesFromAvailableEffective = $startAdminLockout.Availability.ToString() -ne "Available" -or
        $startAdminLockout.Value -isnot [Bwc.SecurityPolicy.SecurityPolicyBooleanValue] -or
        $adminLockoutOverride -ne [bool]$startAdminLockout.Value.Value
    Add-Comparison -Name "sandbox administrator-lockout override differs from available effective value" -Expected $true -Actual $overrideSeparatesFromAvailableEffective -Passed $overrideSeparatesFromAvailableEffective
    $lockoutEdits = [System.Collections.Generic.List[Bwc.SecurityPolicy.SecurityPolicyEntryChange]]::new()
    $lockoutEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.duration", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromMinutes(30))))
    $lockoutEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.threshold", [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]::new([long]5)))
    $lockoutEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.allow-administrator-lockout", [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]::new($adminLockoutOverride)))
    $lockoutEdits.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.reset-counter-after", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromMinutes(15))))
    $lockoutSet = New-ChangeSet $lockoutFamily $lockoutStart.Revision $lockoutEdits.ToArray()
    $lockoutResult = Invoke-Apply $lockoutProvider $lockoutSet "save lockout settings"
    Assert-ApplyStatus $lockoutResult "Complete" $true "save lockout settings"

    $lockoutSnapshot = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    Add-ProviderSnapshot $lockoutSnapshot
    Assert-ConfiguredValue $lockoutSnapshot "lockout.duration" '{"type":"Duration","ticks":18000000000}'
    Assert-ConfiguredValue $lockoutSnapshot "lockout.threshold" '{"type":"Integer","value":5}'
    $adminLockoutOverrideCanonical = ConvertTo-Json -InputObject ([ordered]@{ type = "Boolean"; value = [bool]$adminLockoutOverride }) -Compress -Depth 4
    Assert-ConfiguredValue $lockoutSnapshot "lockout.allow-administrator-lockout" $adminLockoutOverrideCanonical
    Assert-ConfiguredValue $lockoutSnapshot "lockout.reset-counter-after" '{"type":"Duration","ticks":9000000000}'

    $invalidLockoutEdits = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@(
        [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.duration", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromMinutes(10))),
        [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("lockout.reset-counter-after", [Bwc.SecurityPolicy.SecurityPolicyDurationValue]::new([TimeSpan]::FromMinutes(15))))
    $invalidLockoutSet = New-ChangeSet $lockoutFamily $lockoutSnapshot.Revision $invalidLockoutEdits
    $invalidLockoutResult = Invoke-Apply $lockoutProvider $invalidLockoutSet "reject inconsistent lockout times"
    Assert-ApplyStatus $invalidLockoutResult "ValidationRefused" $false "reject inconsistent lockout times"

    $passwordAfter = $passwordProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    $lockoutAfter = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    foreach ($comparison in @(
        @{ Snapshot = $passwordAfter; Before = $initialPassword },
        @{ Snapshot = $lockoutAfter; Before = $initialLockout }
    )) {
        foreach ($outcome in $comparison.Snapshot.Entries) {
            $beforeFingerprint = Get-EffectiveFingerprint $comparison.Before $outcome.EntryId
            $afterFingerprint = Get-EffectiveFingerprint $comparison.Snapshot $outcome.EntryId
            Add-Comparison -Name "sandbox left effective $($outcome.EntryId) unchanged" -Expected $beforeFingerprint -Actual $afterFingerprint -Passed ($beforeFingerprint -ceq $afterFingerprint)
        }
    }

    $ownedIds = @(
        "system-access:PasswordHistorySize",
        "system-access:MaximumPasswordAge",
        "system-access:MinimumPasswordAge",
        "system-access:MinimumPasswordLength",
        "system-access:PasswordComplexity",
        "system-access:ClearTextPassword",
        "system-access:LockoutDuration",
        "system-access:LockoutBadCount",
        "system-access:AllowAdministratorLockout",
        "system-access:ResetLockoutCount",
        "registry-values:MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit",
        "registry-values:MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits"
    )
    $currentTemplate = $templateStore.Read($token)
    $removePassword = [System.Collections.Generic.List[Bwc.SecurityPolicy.SecurityPolicyEntryChange]]::new()
    foreach ($entryId in @("password.enforce-history", "password.maximum-age", "password.minimum-age", "password.minimum-length", "password.minimum-length-audit", "password.complexity", "password.relax-minimum-length-limits", "password.reversible-encryption")) {
        $removePassword.Add([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new($entryId))
    }
    $currentPassword = $passwordProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    $removePasswordSet = New-ChangeSet $passwordFamily $currentPassword.Revision $removePassword.ToArray()
    $removePasswordResult = Invoke-Apply $passwordProvider $removePasswordSet "remove sandbox password overrides"
    Assert-ApplyStatus $removePasswordResult "Complete" $true "remove sandbox password overrides"

    $currentLockout = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    $removeLockout = [System.Collections.Generic.List[Bwc.SecurityPolicy.SecurityPolicyEntryChange]]::new()
    foreach ($entryId in @("lockout.duration", "lockout.threshold", "lockout.allow-administrator-lockout", "lockout.reset-counter-after")) {
        $removeLockout.Add([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new($entryId))
    }
    $removeLockoutSet = New-ChangeSet $lockoutFamily $currentLockout.Revision $removeLockout.ToArray()
    $removeLockoutResult = Invoke-Apply $lockoutProvider $removeLockoutSet "remove sandbox lockout overrides"
    Assert-ApplyStatus $removeLockoutResult "Complete" $true "remove sandbox lockout overrides"

    $emptyPassword = $passwordProvider.ReadAsync($passwordRequest, $token).GetAwaiter().GetResult()
    $emptyLockout = $lockoutProvider.ReadAsync($lockoutRequest, $token).GetAwaiter().GetResult()
    Add-ProviderSnapshot $emptyPassword
    Add-ProviderSnapshot $emptyLockout
    foreach ($snapshot in @($emptyPassword, $emptyLockout)) {
        foreach ($outcome in $snapshot.Entries) {
            Add-Comparison -Name "readback absent $($outcome.EntryId)" -Expected "NotConfigured" -Actual $outcome.Entry.Configured.Status.ToString() -Passed ($outcome.Entry.Configured.Status.ToString() -eq "NotConfigured")
        }
    }

    foreach ($outcome in $emptyLockout.Entries) {
        $beforeFingerprint = Get-EffectiveFingerprint $initialLockout $outcome.EntryId
        $emptyFingerprint = Get-EffectiveFingerprint $emptyLockout $outcome.EntryId
        Add-Comparison -Name "removed override left effective $($outcome.EntryId) unchanged" -Expected $beforeFingerprint -Actual $emptyFingerprint -Passed ($beforeFingerprint -ceq $emptyFingerprint)
    }

    $finalTemplate = $templateStore.Read($token)
    foreach ($entry in $finalTemplate.Entries) {
        Add-Comparison -Name "final template no override $($entry.Key.EntryId)" -Expected $false -Actual ([bool]$entry.OverridePresent) -Passed (-not $entry.OverridePresent)
    }

    $expectedGptFiles = @(
        "GroupPolicy\Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf",
        "GroupPolicy\gpt.ini",
        "GroupPolicy\bwc-refresh.log"
    )
    $allFiles = @(Get-ChildItem -LiteralPath $runRoot -File -Recurse -Force)
    foreach ($file in $allFiles) {
        if (-not (Test-PathUnder -Parent $runRoot -Candidate $file.FullName)) {
            throw "A sandbox file escaped the run root."
        }
        $relative = [System.IO.Path]::GetRelativePath($runRoot, $file.FullName)
        if ($relative.StartsWith("GroupPolicy\", [StringComparison]::OrdinalIgnoreCase) -and
            $relative -notin $expectedGptFiles) {
            throw "The provider wrote an unexpected GroupPolicy file: $relative"
        }
        if (-not $relative.StartsWith("GroupPolicy\", [StringComparison]::OrdinalIgnoreCase) -and
            -not $relative.StartsWith("Backups\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "The provider wrote outside the GPO and backup roots: $relative"
        }
    }
    $artifact.files = @($allFiles | ForEach-Object {
        [ordered]@{
            relativePath = [System.IO.Path]::GetRelativePath($runRoot, $_.FullName)
            length = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    })
    $journalPath = Join-Path $gpoRoot "bwc-refresh.log"
    if (Test-Path -LiteralPath $journalPath -PathType Leaf) {
        $artifact.refreshJournal = @(Get-Content -LiteralPath $journalPath)
    }
    Add-Comparison -Name "sandbox wrote inside unique run root" -Expected $true -Actual $allFiles.Count -Passed ($allFiles.Count -gt 0 -and @($allFiles | Where-Object { -not (Test-PathUnder -Parent $runRoot -Candidate $_.FullName) }).Count -eq 0)
    Add-Comparison -Name "sandbox refresh journal exists" -Expected $true -Actual (Test-Path -LiteralPath $journalPath -PathType Leaf) -Passed (Test-Path -LiteralPath $journalPath -PathType Leaf)

    $artifact.snapshots = $snapshots.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) {
        throw "One or more account-policy sandbox assertions failed."
    }
    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.snapshots = $snapshots.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    $artifact.error = [ordered]@{
        type = $_.Exception.GetType().FullName
        message = $_.Exception.Message
    }
}
finally {
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    if (-not (Test-PathUnder -Parent $ArtifactRoot -Candidate $artifactPath)) {
        throw "The verification artifact path escaped the account-policy artifact root."
    }
    [void][System.IO.Directory]::CreateDirectory($ArtifactRoot)
    $json = ConvertTo-Json -InputObject $artifact -Depth 16
    [System.IO.File]::WriteAllText($artifactPath, $json, [System.Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
Write-Output "Sandbox: $runRoot"
if ($artifact.outcome -ne "passed") {
    exit 1
}
