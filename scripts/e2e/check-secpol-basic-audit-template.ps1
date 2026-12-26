[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$AssemblyPath,
    [string]$ArtifactRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")
$ScriptRepositoryRoot = [System.IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if (-not [System.IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this check."
}
$RepositoryRoot = $ScriptRepositoryRoot
$AllowedArtifactRoot = [System.IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-basic-audit-template"))
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) { $ArtifactRoot = $AllowedArtifactRoot }
$resolvedArtifactRoot = [System.IO.Path]::GetFullPath($ArtifactRoot)
$artifactPrefix = $AllowedArtifactRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
if (-not $resolvedArtifactRoot.Equals($AllowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay inside the isolated Basic Audit artifact folder."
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

$runId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
$runRoot = Join-Path $ArtifactRoot $runId
$gpoRoot = Join-Path $runRoot "GroupPolicy"
$backupRoot = Join-Path $runRoot "Backups"
$templatePath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [System.Collections.Generic.List[object]]::new()
$snapshots = [System.Collections.Generic.List[object]]::new()
$failures = [System.Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-basic-audit-template-provider"
    runId = $runId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    assemblyPath = [System.IO.Path]::GetRelativePath($RepositoryRoot, $AssemblyPath)
    assembly = Get-TestedAssembly $AssemblyPath
    sandboxRelativeRoot = [System.IO.Path]::GetRelativePath($RepositoryRoot, $runRoot)
    snapshots = @()
    comparisons = @()
    files = @()
    refreshJournal = @()
    failures = @()
    outcome = "failed"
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
    $resolvedArtifactPrefix = [System.IO.Path]::GetFullPath($ArtifactRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    $resolvedRun = [System.IO.Path]::GetFullPath($runRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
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

function Add-Comparison {
    param([string]$Name, [object]$Expected, [object]$Actual, [bool]$Passed)
    $comparisons.Add([ordered]@{ name = $Name; expected = $Expected; actual = $Actual; passed = $Passed })
    if (-not $Passed) { $failures.Add("$Name comparison failed.") }
}

function Get-TemplateValue {
    param($Entry)
    if (-not $Entry.OverridePresent) { return "absent" }
    if ($Entry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]) { return "integer:$($Entry.Value.Value)" }
    if ($Entry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValue]) { return "registry:$($Entry.Value.Kind):$($Entry.Value.DwordValue)" }
    return "$($Entry.Value.GetType().Name):$($Entry.Value)"
}

function Convert-PolicyValue {
    param($Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyEnumValue]) { return [ordered]@{ type = "Enum"; value = $Value.ValueId } }
    if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) { return [ordered]@{ type = "Boolean"; value = [bool]$Value.Value } }
    return [ordered]@{ type = $Value.GetType().Name; value = $Value.ToString() }
}

function Add-Snapshot {
    param($Snapshot)
    $items = [System.Collections.Generic.List[object]]::new()
    foreach ($outcome in $Snapshot.Entries) {
        $items.Add([ordered]@{
            entryId = $outcome.EntryId
            readStatus = $outcome.Status.ToString()
            configuredStatus = if ($null -ne $outcome.Entry) { $outcome.Entry.Configured.Status.ToString() } else { $null }
            configuredValue = if ($null -ne $outcome.Entry) { Convert-PolicyValue $outcome.Entry.Configured.Value } else { $null }
            effectiveAvailability = if ($null -ne $outcome.Entry) { $outcome.Entry.Effective.Availability.ToString() } else { $null }
            effectiveValue = if ($null -ne $outcome.Entry) { Convert-PolicyValue $outcome.Entry.Effective.Value } else { $null }
            errorKind = if ($null -ne $outcome.Error?.NativeErrorCode) { $outcome.Error.NativeErrorCode.Kind.ToString() } else { $null }
            errorCode = if ($null -ne $outcome.Error?.NativeErrorCode) { $outcome.Error.NativeErrorCode.Code } else { $null }
            operation = if ($null -ne $outcome.Error) { $outcome.Error.Operation } else { $null }
        })
    }
    $snapshots.Add([ordered]@{
        family = $Snapshot.Family.ToString()
        revision = $Snapshot.Revision
        observedAt = $Snapshot.ObservedAt.ToString("O")
        entries = $items.ToArray()
    })
}

function New-ProviderChangeSet {
    param([string]$Revision, [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]$Changes)
    $immutable = [System.Collections.Immutable.ImmutableArray]::CreateRange[Bwc.SecurityPolicy.SecurityPolicyEntryChange]($Changes)
    return [Bwc.SecurityPolicy.SecurityPolicyChangeSet]::new(
        [Bwc.SecurityPolicy.SecurityPolicyFamily]::BasicAudit,
        [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine,
        $Revision,
        $immutable)
}

function New-TemplateChangeSet {
    param([string]$Revision, [Bwc.Gpo.SecurityTemplates.SecurityTemplateChange[]]$Changes)
    return [Bwc.Gpo.SecurityTemplates.SecurityTemplateChangeSet]::new($Revision, $Changes)
}

function Assert-Apply {
    param($Result, [string]$ExpectedStatus, [bool]$ExpectedWrote, [string]$Name)
    Add-Comparison "$Name status" $ExpectedStatus $Result.Status.ToString() ($Result.Status.ToString() -eq $ExpectedStatus)
    Add-Comparison "$Name wrote" $ExpectedWrote ([bool]$Result.Wrote) ([bool]$Result.Wrote -eq $ExpectedWrote)
}

function Get-ProviderOutcome {
    param($Snapshot, [string]$EntryId)
    $matches = @($Snapshot.Entries | Where-Object EntryId -EQ $EntryId)
    if ($matches.Count -ne 1) { throw "Expected exactly one Basic Audit outcome for '$EntryId'; found $($matches.Count)." }
    return $matches[0]
}

function Assert-NativeSnapshotUnchanged {
    param($Before, $After)
    foreach ($entryId in $policyIds) {
        $left = Get-ProviderOutcome $Before $entryId
        $right = Get-ProviderOutcome $After $entryId
        $leftValue = if ($null -eq $left.Entry) { $null } else { Convert-PolicyValue $left.Entry.Effective.Value | ConvertTo-Json -Compress -Depth 5 }
        $rightValue = if ($null -eq $right.Entry) { $null } else { Convert-PolicyValue $right.Entry.Effective.Value | ConvertTo-Json -Compress -Depth 5 }
        $same = $left.Entry.Effective.Availability -eq $right.Entry.Effective.Availability -and $leftValue -ceq $rightValue
        Add-Comparison "native LSA unchanged $entryId" "$($left.Entry.Effective.Availability):$leftValue" "$($right.Entry.Effective.Availability):$rightValue" $same
    }
}

$policyIds = @(
    "basic-audit.account-logon",
    "basic-audit.account-management",
    "basic-audit.directory-service-access",
    "basic-audit.logon-events",
    "basic-audit.object-access",
    "basic-audit.policy-change",
    "basic-audit.privilege-use",
    "basic-audit.process-tracking",
    "basic-audit.system-events"
)

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) { throw "This check requires Windows." }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) { throw "This check requires PowerShell Core on .NET 10 or later." }
    if (-not (Test-Path -LiteralPath $AssemblyPath -PathType Leaf)) { throw "Build the E2E provider first: $AssemblyPath" }
    $assembly = [Reflection.Assembly]::LoadFrom($resolvedAssemblyPath)
    $metadata = $assembly.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq "System.Reflection.AssemblyMetadataAttribute" }
    $flavorMetadata = $metadata | Where-Object { $_.ConstructorArguments.Count -ge 2 -and $_.ConstructorArguments[0].Value -eq "BwcFlavor" } | Select-Object -First 1
    if ($null -eq $flavorMetadata) { throw "The assembly has no explicit BwcFlavor metadata; it cannot count as E2E proof." }
    if ([string]$flavorMetadata.ConstructorArguments[1].Value -ne "E2E") { throw "Sandbox mode requires the BwcFlavor=E2E assembly." }

    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    [void][System.IO.Directory]::CreateDirectory($ArtifactRoot)
    if (Test-Path -LiteralPath $runRoot) { throw "The unique Basic Audit sandbox already exists." }
    [void][System.IO.Directory]::CreateDirectory($runRoot)
    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    Assert-ContainedSandbox

    $gpoAssemblyPath = Join-Path ([System.IO.Path]::GetDirectoryName((Resolve-Path -LiteralPath $AssemblyPath).Path)) "Bwc.Gpo.dll"
    if (-not (Test-Path -LiteralPath $gpoAssemblyPath -PathType Leaf)) { throw "The Bwc.Gpo dependency was not found beside the provider assembly." }
    Add-Type -Path (Resolve-Path -LiteralPath $gpoAssemblyPath).Path
    Add-Type -Path (Resolve-Path -LiteralPath $AssemblyPath).Path

    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runRoot, $backupRoot)
    $policy.EnsureWriteAllowed($templatePath)
    $policy.EnsureWriteAllowed($gptPath)
    $store = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($policy)
    $token = [Threading.CancellationToken]::None
    $family = [Bwc.SecurityPolicy.SecurityPolicyFamily]::BasicAudit
    $request = [Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($family)
    $templateStart = $store.Read($token)

    $seed = [System.Collections.Generic.List[Bwc.Gpo.SecurityTemplates.SecurityTemplateChange]]::new()
    foreach ($templateKey in @(
        "AuditSystemEvents", "AuditLogonEvents", "AuditObjectAccess", "AuditPrivilegeUse",
        "AuditPolicyChange", "AuditAccountManage", "AuditProcessTracking", "AuditDSAccess", "AuditAccountLogon")) {
        $seed.Add([Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new(
            [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::EventAudit($templateKey),
            [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new([UInt64]0)))
    }
    $seed.Add([Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MinimumPasswordLength"),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]::new([UInt64]8)))
    $seed.Add([Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new(
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\Lsa\SCENoApplyLegacyAuditPolicy"),
        [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValue]::Dword([UInt32]0)))
    $seedResult = $store.Apply((New-TemplateChangeSet $templateStart.Revision $seed.ToArray()), $token)
    Add-Comparison "sandbox seed template" "Applied" $seedResult.Status.ToString() ($seedResult.Status.ToString() -eq "Applied")

    $provider = [Bwc.SecurityPolicy.BasicAudit.BasicAuditPolicyProvider]::new($policy)
    $readOnlyProvider = [Bwc.SecurityPolicy.BasicAudit.BasicAuditPolicyProvider]::new()
    $initial = $provider.ReadAsync($request, $token).GetAwaiter().GetResult()
    $blockedSnapshot = $readOnlyProvider.ReadAsync($request, $token).GetAwaiter().GetResult()
    Add-Snapshot $initial
    Add-Snapshot $blockedSnapshot
    $blockedChange = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "basic-audit.account-logon",
        [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("failure"))
    $blockedResult = $readOnlyProvider.ApplyAsync(
        (New-ProviderChangeSet $blockedSnapshot.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($blockedChange))),
        $token).GetAwaiter().GetResult()
    Assert-Apply $blockedResult "ValidationRefused" $false "default E2E write guard"

    foreach ($entryId in $policyIds) {
        $outcome = Get-ProviderOutcome $initial $entryId
        Add-Comparison "seeded configured $entryId" "Configured:none" "$($outcome.Entry.Configured.Status):$($outcome.Entry.Configured.Value.ValueId)" (
            $outcome.Entry.Configured.Status.ToString() -eq "Configured" -and
            $outcome.Entry.Configured.Value.ValueId -eq "none")
    }

    $templateBeforeEdit = $store.Read($token)
    $cancelSource = [Threading.CancellationTokenSource]::new()
    $cancelSource.Cancel()
    $cancelledEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "basic-audit.account-logon",
        [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("both"))
    $cancelledResult = $provider.ApplyAsync(
        (New-ProviderChangeSet $initial.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($cancelledEdit))),
        $cancelSource.Token).GetAwaiter().GetResult()
    $cancelSource.Dispose()
    Assert-Apply $cancelledResult "Cancelled" $false "pre-cancelled edit"
    $afterCancel = $store.Read($token)
    Add-Comparison "cancellation left template revision unchanged" $templateBeforeEdit.Revision $afterCancel.Revision ($templateBeforeEdit.Revision -ceq $afterCancel.Revision)

    $invalidEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "basic-audit.account-logon",
        [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("audit-everything"))
    $invalidResult = $provider.ApplyAsync(
        (New-ProviderChangeSet $initial.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($invalidEdit))),
        $token).GetAwaiter().GetResult()
    Assert-Apply $invalidResult "ValidationRefused" $false "invalid enum value"
    Add-Comparison "validation left template revision unchanged" $templateBeforeEdit.Revision $store.Read($token).Revision ($templateBeforeEdit.Revision -ceq $store.Read($token).Revision)

    $edit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "basic-audit.account-logon",
        [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("failure"))
    $editResult = $provider.ApplyAsync(
        (New-ProviderChangeSet $initial.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($edit))),
        $token).GetAwaiter().GetResult()
    Assert-Apply $editResult "Complete" $true "change one Event Audit override"
    $afterEdit = $provider.ReadAsync($request, $token).GetAwaiter().GetResult()
    Add-Snapshot $afterEdit
    $editedOutcome = Get-ProviderOutcome $afterEdit "basic-audit.account-logon"
    Add-Comparison "readback maps native Event Audit integer to failure" "Configured:failure" "$($editedOutcome.Entry.Configured.Status):$($editedOutcome.Entry.Configured.Value.ValueId)" (
        $editedOutcome.Entry.Configured.Status.ToString() -eq "Configured" -and
        $editedOutcome.Entry.Configured.Value.ValueId -eq "failure")
    Assert-NativeSnapshotUnchanged $initial $afterEdit

    $templateAfterEdit = $store.Read($token)
    foreach ($entry in $templateBeforeEdit.Entries) {
        if ($entry.Key.EntryId -eq "event-audit:AuditAccountLogon") { continue }
        $afterEntry = $templateAfterEdit.Get($entry.Key)
        $same = $entry.OverridePresent -eq $afterEntry.OverridePresent -and (Get-TemplateValue $entry) -ceq (Get-TemplateValue $afterEntry)
        Add-Comparison "preserve catalog entry $($entry.Key.EntryId)" (Get-TemplateValue $entry) (Get-TemplateValue $afterEntry) $same
    }

    $staleEdit = [Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        "basic-audit.account-logon",
        [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("both"))
    $staleResult = $provider.ApplyAsync(
        (New-ProviderChangeSet $initial.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($staleEdit))),
        $token).GetAwaiter().GetResult()
    Assert-Apply $staleResult "StaleRevision" $false "stale provider revision"

    $remove = [Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new("basic-audit.account-logon")
    $removeResult = $provider.ApplyAsync(
        (New-ProviderChangeSet $afterEdit.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@($remove))),
        $token).GetAwaiter().GetResult()
    Assert-Apply $removeResult "Complete" $true "remove one Event Audit override"
    $afterRemove = $provider.ReadAsync($request, $token).GetAwaiter().GetResult()
    Add-Snapshot $afterRemove
    $removedOutcome = Get-ProviderOutcome $afterRemove "basic-audit.account-logon"
    Add-Comparison "clear reads back absent override" "NotConfigured" $removedOutcome.Entry.Configured.Status.ToString() ($removedOutcome.Entry.Configured.Status.ToString() -eq "NotConfigured")
    Assert-NativeSnapshotUnchanged $initial $afterRemove

    $finalTemplate = $store.Read($token)
    foreach ($entry in $templateBeforeEdit.Entries) {
        $afterEntry = $finalTemplate.Get($entry.Key)
        if ($entry.Key.EntryId -eq "event-audit:AuditAccountLogon") {
            Add-Comparison "clear restores target absence" "absent" (Get-TemplateValue $afterEntry) (-not $afterEntry.OverridePresent)
            continue
        }
        $same = $entry.OverridePresent -eq $afterEntry.OverridePresent -and (Get-TemplateValue $entry) -ceq (Get-TemplateValue $afterEntry)
        Add-Comparison "preserve final catalog entry $($entry.Key.EntryId)" (Get-TemplateValue $entry) (Get-TemplateValue $afterEntry) $same
    }

    $systemGroupPolicy = [System.IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    $resolvedGpo = [System.IO.Path]::GetFullPath($gpoRoot)
    Add-Comparison "GPO store rooted in sandbox" $runRoot $resolvedGpo ($resolvedGpo.StartsWith([System.IO.Path]::GetFullPath($runRoot).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and -not $resolvedGpo.StartsWith($systemGroupPolicy, [StringComparison]::OrdinalIgnoreCase))
    $allFiles = @(Get-ChildItem -LiteralPath $runRoot -File -Recurse -Force)
    $artifact.files = @($allFiles | ForEach-Object {
        [ordered]@{
            relativePath = [System.IO.Path]::GetRelativePath($runRoot, $_.FullName)
            length = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    })
    $journal = Join-Path $gpoRoot "bwc-refresh.log"
    if (Test-Path -LiteralPath $journal -PathType Leaf) { $artifact.refreshJournal = @(Get-Content -LiteralPath $journal) }
    if ($failures.Count -gt 0) { throw "One or more Basic Audit sandbox comparisons failed." }
    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.error = [ordered]@{ type = $_.Exception.GetType().FullName; message = $_.Exception.Message }
}
finally {
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    $artifact.snapshots = $snapshots.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    Assert-NoReparseArtifactPath $RepositoryRoot $ArtifactRoot
    if (-not $artifactPath.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "The artifact path escaped its guarded root." }
    [void][System.IO.Directory]::CreateDirectory($ArtifactRoot)
    [System.IO.File]::WriteAllText($artifactPath, (ConvertTo-Json -InputObject $artifact -Depth 18), [System.Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
Write-Output "Sandbox: $runRoot"
Write-Output "Comparisons: $($comparisons.Count)"
if ($artifact.outcome -ne "passed") { throw "Basic Audit sandbox provider check failed: $($artifact.error.message)" }
