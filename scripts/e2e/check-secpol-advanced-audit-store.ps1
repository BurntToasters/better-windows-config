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
$AllowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-advanced-audit-store"))
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.Gpo\bin\ship\x64\Release\net10.0-windows\Bwc.Gpo.dll"
}
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) { $ArtifactRoot = $AllowedArtifactRoot }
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
    throw "ArtifactRoot must stay inside the repository's isolated advanced audit artifact folder."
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
$auditPath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\Audit\audit.csv"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$refreshPath = Join-Path $gpoRoot "bwc-refresh.log"
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-advanced-audit-store-sandbox"
    runId = $runId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    assemblyPath = $AssemblyPath
    assembly = Get-TestedAssembly $AssemblyPath
    sandbox = [ordered]@{ runDataRoot = $runDataRoot; gpoRoot = $gpoRoot; backupRoot = $backupRoot; policyType = $null }
    catalog = $null
    save = $null
    translated = $null
    noOp = $null
    invalidInputs = $null
    stale = $null
    cancellation = $null
    duplicate = $null
    rollback = $null
    absentRollback = $null
    concurrentRollback = $null
    concurrentForward = $null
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
    if (-not [IO.File]::Exists($Path)) { return [ordered]@{ exists = $false; sha256 = $null; bytesBase64 = $null } }
    $bytes = [IO.File]::ReadAllBytes($Path)
    return [ordered]@{ exists = $true; sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)); bytesBase64 = [Convert]::ToBase64String($bytes) }
}

function Assert-ContainedSandbox {
    param([string]$RunRoot, [string]$GpoRoot)
    $resolvedRun = [IO.Path]::GetFullPath($RunRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $resolvedGpo = [IO.Path]::GetFullPath($GpoRoot)
    if (-not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) { throw "The fixture GPO root is not inside the unique run root." }
    $systemGroupPolicy = [IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    $systemPrefix = $systemGroupPolicy.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedGpo.Equals($systemGroupPolicy, [StringComparison]::OrdinalIgnoreCase) -or $resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "The fixture resolved inside the real Group Policy root." }
}

function New-Sandbox {
    param([string]$Name)
    $root = Join-Path $runDataRoot $Name
    $gpo = Join-Path $root "gpo"
    $backup = Join-Path $root "backup"
    $audit = Join-Path $gpo "Machine\Microsoft\Windows NT\Audit\audit.csv"
    $gptPath = Join-Path $gpo "gpt.ini"
    $gpt = $gptPath
    [void][IO.Directory]::CreateDirectory((Join-Path $gpo "Machine\Microsoft\Windows NT\Audit"))
    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpo, $runDataRoot, $backup)
    if ($policy.GetType().FullName -ne "Bwc.Gpo.Store.SandboxGpoStorePolicy") { throw "Fixture policy is not SandboxGpoStorePolicy." }
    Assert-ContainedSandbox $runDataRoot $gpo
    Assert-NoReparseArtifactPath $RepositoryRoot $root
    $policy.EnsureWriteAllowed($audit)
    $policy.EnsureWriteAllowed($gptPath)
    return [pscustomobject]@{ Root = $root; Gpo = $gpo; Backup = $backup; Audit = $audit; Gpt = $gpt; Policy = $policy }
}

function Write-Fixture {
    param(
        $Fixture,
        [string[]]$Rows,
        [Text.Encoding]$Encoding = [Text.UTF8Encoding]::new($true),
        [string]$Header = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting,Setting Value"
    )
    $text = (@($Header) + $Rows) -join "`r`n"; $text += "`r`n"
    [IO.File]::WriteAllBytes($Fixture.Audit, $Encoding.GetPreamble() + $Encoding.GetBytes($text))
    $gpt = "[General]`r`nVersion=65538`r`ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-3407-48AE-BA88-E8213C6761F1}]`r`ngPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]`r`n"
    [IO.File]::WriteAllText($Fixture.Gpt, $gpt, [Text.Encoding]::ASCII)
}

function New-ChangeSet { param([string]$Revision, [object[]]$Changes); return [Bwc.Gpo.AuditPolicies.AdvancedAuditChangeSet]::new($Revision, $Changes) }
function New-SystemKey { param([string]$Guid); return [Bwc.Gpo.AuditPolicies.AdvancedAuditSettingKey]::System($Guid) }
function New-SaclKey { param($Kind); return [Bwc.Gpo.AuditPolicies.AdvancedAuditSettingKey]::GlobalSacl($Kind) }

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) { throw "This sandbox check requires Windows." }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) { throw "This check requires PowerShell Core running on .NET 10 or later." }
    if (-not [IO.File]::Exists($AssemblyPath)) { throw "Build Bwc.Gpo before running this check: $AssemblyPath" }
    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    Add-Type -Path $resolvedAssemblyPath

    $fixture = New-Sandbox "normal"
    $refreshPath = Join-Path $fixture.Gpo "bwc-refresh.log"
    $artifact.sandbox.policyType = $fixture.Policy.GetType().FullName
    $systemIntegrity = New-SystemKey "{0CCE9212-69AE-11D9-BED3-505054503030}"
    $processCreation = New-SystemKey "{0CCE922B-69AE-11D9-BED3-505054503030}"
    $logoff = New-SystemKey "{0CCE9216-69AE-11D9-BED3-505054503030}"
    $fileSacl = New-SaclKey ([Bwc.Gpo.AuditPolicies.AdvancedAuditGlobalSaclKind]::File)
    $registrySacl = New-SaclKey ([Bwc.Gpo.AuditPolicies.AdvancedAuditGlobalSaclKind]::Registry)
    $perUserRow = "E2E-MACHINE,S-1-5-21-100-200-300-1001,File System,{0CCE921D-69AE-11D9-BED3-505054503030},Success,Failure,9"
    $optionRow = "E2E-MACHINE,,Option:CrashOnAuditFail,,Enabled,,1"
    $registrySaclRow = "E2E-MACHINE,,RegistryGlobalSacl,,,,S:(AU;SA;FA;;;WD)"
    $unknownRow = "E2E-MACHINE,,FutureAuditSetting,,Future,,Keep-Me"
    $commentRow = "; preserved comment row"
    $knownSystemRow = "E2E-MACHINE,System,System Integrity,{0CCE9212-69AE-11D9-BED3-505054503030},Success,,1"
    $olderNoAuditingRow = "E2E-MACHINE,System,Logoff,{0CCE9216-69AE-11D9-BED3-505054503030},No Auditing,,4"
    Write-Fixture $fixture @($commentRow, "", $knownSystemRow, $olderNoAuditingRow, $perUserRow, $optionRow, $registrySaclRow, $unknownRow)
    $initialAudit = Get-FileState $fixture.Audit
    $initialGpt = Get-FileState $fixture.Gpt
    $store = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($fixture.Policy)
    $initial = $store.Read([Threading.CancellationToken]::None)
    $artifact.catalog = [ordered]@{ revision = $initial.Revision; auditCsvExists = $initial.AuditCsvExists; systemCatalogCount = [Bwc.Gpo.AuditPolicies.AdvancedAuditSettingKey]::SupportedSystemSettings.Length; editableEntryCount = $initial.Entries.Length }
    Add-Comparison "catalog-has-60-captured-system-entries" 60 $artifact.catalog.systemCatalogCount ($artifact.catalog.systemCatalogCount -eq 60)
    Add-Comparison "utf8-bom-observed" $true ([Convert]::FromBase64String($initialAudit.bytesBase64)[0] -eq 0xEF) ([Convert]::FromBase64String($initialAudit.bytesBase64)[0] -eq 0xEF)
    Add-Comparison "per-user-row-present" $true (($initial.RawRows -contains $perUserRow)) ($initial.RawRows -contains $perUserRow)
    Add-Comparison "absent-setting-distinct-from-explicit-zero" "Read / no override" ("{0} / {1}" -f $initial.Get($processCreation).ReadStatus, $initial.Get($processCreation).OverridePresent) ($initial.Get($processCreation).ReadStatus.ToString() -eq "Read" -and -not $initial.Get($processCreation).OverridePresent)
    Add-Comparison "value-four-reads-as-not-configured" "Unchanged" $initial.Get($logoff).Value.Setting.ToString() ($initial.Get($logoff).Value.Setting.ToString() -eq "Unchanged")

    $changes = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@(
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::SuccessAndFailure)),
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($processCreation, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)),
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($logoff, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)),
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSaclChange]::new($fileSacl, [Bwc.Gpo.AuditPolicies.AdvancedAuditSddlValue]::new("S:(AU;FA;FA;;;WD)"))
    )
    $save = $store.Apply((New-ChangeSet $initial.Revision $changes), [Threading.CancellationToken]::None)
    $saved = $store.Read([Threading.CancellationToken]::None)
    $savedAuditBytes = [IO.File]::ReadAllBytes($fixture.Audit)
    $savedText = [Text.UTF8Encoding]::new($true, $true).GetString($savedAuditBytes)
    $savedLines = @($savedText.TrimEnd("`r", "`n").Split("`r`n"))
    $machinePair = "[{f3ccc681-b74c-4060-9f26-cd84525dca2a}{0F3F3735-573D-9804-99E4-AB2A69BA5FD4}]"
    $gptText = [IO.File]::ReadAllText($fixture.Gpt, [Text.Encoding]::ASCII)
    $artifact.save = [ordered]@{ status = $save.Status.ToString(); wrote = $save.Wrote; writtenPaths = @($save.WrittenPaths); backupFolder = $save.BackupFolder; refreshed = $save.Refreshed; audit = Get-FileState $fixture.Audit; gptIni = Get-FileState $fixture.Gpt; opaqueRows = [ordered]@{ perUser = $savedLines -contains $perUserRow; option = $savedLines -contains $optionRow; registrySacl = $savedLines -contains $registrySaclRow; unknown = $savedLines -contains $unknownRow; comment = $savedLines -contains $commentRow }; refreshRecord = if ([IO.File]::Exists($refreshPath)) { [IO.File]::ReadAllText($refreshPath) } else { $null } }
    Add-Comparison "save-status" "Applied" $save.Status.ToString() ($save.Status.ToString() -eq "Applied")
    Add-Comparison "utf8-bom-preserved-after-save" $true ($savedAuditBytes[0] -eq 0xEF -and $savedAuditBytes[1] -eq 0xBB -and $savedAuditBytes[2] -eq 0xBF) ($savedAuditBytes[0] -eq 0xEF -and $savedAuditBytes[1] -eq 0xBB -and $savedAuditBytes[2] -eq 0xBF)
    Add-Comparison "system-subcategory-readback" "SuccessAndFailure" $saved.Get($systemIntegrity).Value.Setting.ToString() ($saved.Get($systemIntegrity).Value.Setting.ToString() -eq "SuccessAndFailure")
    $processCreationRow = @($savedLines | Where-Object { $_ -match "0CCE922B-69AE-11D9-BED3-505054503030" })
    $logoffRow = @($savedLines | Where-Object { $_ -match "0CCE9216-69AE-11D9-BED3-505054503030" })
    Add-Comparison "no-auditing-is-written-as-zero" "No Auditing,,0" ($processCreationRow -join "`n") ($processCreationRow.Count -eq 1 -and $processCreationRow[0].EndsWith(",No Auditing,,0") -and $saved.Get($processCreation).Value.Setting.ToString() -eq "None")
    Add-Comparison "value-four-row-is-replaced-by-zero" "E2E-MACHINE,System,Logoff,{0CCE9216-69AE-11D9-BED3-505054503030},No Auditing,,0" ($logoffRow -join "`n") ($logoffRow.Count -eq 1 -and $logoffRow[0] -ceq "E2E-MACHINE,System,Logoff,{0CCE9216-69AE-11D9-BED3-505054503030},No Auditing,,0" -and $saved.Get($logoff).Value.Setting.ToString() -eq "None")
    Add-Comparison "file-global-sacl-readback" "S:(AU;FA;FA;;;WD)" $saved.Get($fileSacl).Value.Sddl ($saved.Get($fileSacl).Value.Sddl -eq "S:(AU;FA;FA;;;WD)")
    Add-Comparison "per-user-row-untouched" $true $artifact.save.opaqueRows.perUser $artifact.save.opaqueRows.perUser
    Add-Comparison "audit-option-row-untouched" $true $artifact.save.opaqueRows.option $artifact.save.opaqueRows.option
    Add-Comparison "other-global-sacl-row-untouched" $true $artifact.save.opaqueRows.registrySacl $artifact.save.opaqueRows.registrySacl
    Add-Comparison "unknown-row-untouched" $true $artifact.save.opaqueRows.unknown $artifact.save.opaqueRows.unknown
    Add-Comparison "comment-and-blank-preserved" $true $artifact.save.opaqueRows.comment ($artifact.save.opaqueRows.comment -and $savedLines.Contains(""))
    Add-Comparison "machine-audit-cse-registered-once" 1 ([regex]::Matches($gptText, [regex]::Escape($machinePair), [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count) ([regex]::Matches($gptText, [regex]::Escape($machinePair), [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count -eq 1)
    Add-Comparison "user-extension-line-preserved" $true $gptText.Contains("gPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]") $gptText.Contains("gPCUserExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F73-3407-48AE-BA88-E8213C6761F1}]")
    $refreshContents = if ([IO.File]::Exists($refreshPath)) { [IO.File]::ReadAllText($refreshPath) } else { $null }
    Add-Comparison "machine-refresh-recorded-in-sandbox" "Machine" $refreshContents ($null -ne $refreshContents -and $refreshContents.Contains("Machine"))

    $registryFixture = New-Sandbox "registry-sacl"
    Write-Fixture $registryFixture @($perUserRow, $optionRow)
    $registryStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($registryFixture.Policy)
    $registryInitial = $registryStore.Read([Threading.CancellationToken]::None)
    $registryChanges = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSaclChange]::new($registrySacl, [Bwc.Gpo.AuditPolicies.AdvancedAuditSddlValue]::new("S:(AU;SA;FA;;;WD)")))
    $registrySave = $registryStore.Apply((New-ChangeSet $registryInitial.Revision $registryChanges), [Threading.CancellationToken]::None)
    $registryAfter = $registryStore.Read([Threading.CancellationToken]::None)
    Add-Comparison "registry-global-sacl-has-independent-typed-entry" "S:(AU;SA;FA;;;WD)" $registryAfter.Get($registrySacl).Value.Sddl ($registrySave.Status.ToString() -eq "Applied" -and $registryAfter.Get($registrySacl).Value.Sddl -eq "S:(AU;SA;FA;;;WD)")

    # The classic editor writes UTF-16 for a conditional global SACL, and the words of its display language.
    $translatedFixture = New-Sandbox "translated-utf16"
    $u = [char]0x00DC; $translatedHeader = "Computername,Richtlinienziel,Unterkategorie,Unterkategorie-GUID,Aufnahmeeinstellung,Ausschlusseinstellung,Festlegungswert"
    $conditionalSddl = 'S:(XU;SA;FA;;;WD;(@USER.Team Any_of {"HR","IT"}))'
    Write-Fixture $translatedFixture @(
        "E2E-MACHINE,System,Systemintegrit$([char]0x00E4)t,{0cce9212-69ae-11d9-bed3-505054503030},Erfolg,,1",
        "E2E-MACHINE,System,Prozesserstellung,{0cce922b-69ae-11d9-bed3-505054503030},Keine ${u}berwachung,,0",
        "E2E-MACHINE,,FileGlobalSacl,,,,$conditionalSddl") ([Text.UnicodeEncoding]::new($false, $true)) $translatedHeader
    $translatedStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($translatedFixture.Policy)
    $translatedInitial = $translatedStore.Read([Threading.CancellationToken]::None)
    $translatedRead = "{0} / {1} / {2}" -f $translatedInitial.Get($systemIntegrity).Value.Setting, $translatedInitial.Get($processCreation).Value.Setting, $translatedInitial.Get($fileSacl).Value.Sddl
    Add-Comparison "translated-utf16-file-is-read" "Success / None / $conditionalSddl" $translatedRead ($translatedRead -ceq "Success / None / $conditionalSddl")
    $translatedChanges = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Failure)))
    $translatedSave = $translatedStore.Apply((New-ChangeSet $translatedInitial.Revision $translatedChanges), [Threading.CancellationToken]::None)
    $translatedBytes = [IO.File]::ReadAllBytes($translatedFixture.Audit)
    $translatedText = [Text.UnicodeEncoding]::new($false, $true, $true).GetString($translatedBytes)
    $translatedExpected = @(
        $translatedHeader,
        "E2E-MACHINE,System,Systemintegrit$([char]0x00E4)t,{0cce9212-69ae-11d9-bed3-505054503030},Failure,,2",
        "E2E-MACHINE,System,Prozesserstellung,{0cce922b-69ae-11d9-bed3-505054503030},Keine ${u}berwachung,,0",
        "E2E-MACHINE,,FileGlobalSacl,,,,$conditionalSddl", "") -join "`r`n"
    $artifact.translated = [ordered]@{ status = $translatedSave.Status.ToString(); audit = Get-FileState $translatedFixture.Audit }
    Add-Comparison "translated-utf16-save-changes-only-its-row" $translatedExpected $translatedText.TrimStart([char]0xFEFF) ($translatedSave.Status.ToString() -eq "Applied" -and $translatedBytes[0] -eq 0xFF -and $translatedBytes[1] -eq 0xFE -and $translatedText.TrimStart([char]0xFEFF) -ceq $translatedExpected)

    $beforeNoOpAudit = Get-FileState $fixture.Audit; $beforeNoOpGpt = Get-FileState $fixture.Gpt
    $noopChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::SuccessAndFailure)))
    $noopResult = $store.Apply((New-ChangeSet $saved.Revision $noopChange), [Threading.CancellationToken]::None)
    $artifact.noOp = [ordered]@{ status = $noopResult.Status.ToString(); audit = Get-FileState $fixture.Audit; gptIni = Get-FileState $fixture.Gpt }
    Add-Comparison "noop-does-not-write" "NoOp" $noopResult.Status.ToString() ($noopResult.Status.ToString() -eq "NoOp" -and -not $noopResult.Wrote -and (Get-FileState $fixture.Audit).sha256 -eq $beforeNoOpAudit.sha256 -and (Get-FileState $fixture.Gpt).sha256 -eq $beforeNoOpGpt.sha256)

    $invalidBefore = Get-FileState $fixture.Audit
    $invalid = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSaclChange]::new($fileSacl, [Bwc.Gpo.AuditPolicies.AdvancedAuditSddlValue]::new("not-a-security-descriptor")))
    $invalidResult = $store.Apply((New-ChangeSet $saved.Revision $invalid), [Threading.CancellationToken]::None)
    $invalidNumericSetting = [Enum]::ToObject([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting], [int]99)
    $invalidEnum = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($processCreation, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new($invalidNumericSetting)))
    $invalidEnumResult = $store.Apply((New-ChangeSet $saved.Revision $invalidEnum), [Threading.CancellationToken]::None)
    $notConfigured = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($processCreation, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Unchanged)))
    $notConfiguredResult = $store.Apply((New-ChangeSet $saved.Revision $notConfigured), [Threading.CancellationToken]::None)
    Add-Comparison "not-configured-is-not-a-value-to-set" "ValidationRefused" $notConfiguredResult.Status.ToString() ($notConfiguredResult.Status.ToString() -eq "ValidationRefused" -and (Get-FileState $fixture.Audit).sha256 -eq $invalidBefore.sha256)
    $duplicateEdits = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@($noopChange[0], $noopChange[0])
    $duplicateEditResult = $store.Apply((New-ChangeSet $saved.Revision $duplicateEdits), [Threading.CancellationToken]::None)
    $artifact.invalidInputs = [ordered]@{ sddlStatus = $invalidResult.Status.ToString(); enumStatus = $invalidEnumResult.Status.ToString(); duplicateEditStatus = $duplicateEditResult.Status.ToString(); auditAfter = Get-FileState $fixture.Audit }
    Add-Comparison "invalid-sddl-refused-without-write" "ValidationRefused" $invalidResult.Status.ToString() ($invalidResult.Status.ToString() -eq "ValidationRefused" -and (Get-FileState $fixture.Audit).sha256 -eq $invalidBefore.sha256)
    Add-Comparison "invalid-enum-refused" "ValidationRefused" $invalidEnumResult.Status.ToString() ($invalidEnumResult.Status.ToString() -eq "ValidationRefused")
    Add-Comparison "duplicate-edit-refused" "ValidationRefused" $duplicateEditResult.Status.ToString() ($duplicateEditResult.Status.ToString() -eq "ValidationRefused")

    $staleSnapshot = $store.Read([Threading.CancellationToken]::None)
    [IO.File]::AppendAllText($fixture.Audit, "; independent editor`r`n", [Text.UTF8Encoding]::new($false))
    $staleExternal = Get-FileState $fixture.Audit
    $staleChanges = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($processCreation, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Success)))
    $staleResult = $store.Apply((New-ChangeSet $staleSnapshot.Revision $staleChanges), [Threading.CancellationToken]::None)
    $artifact.stale = [ordered]@{ status = $staleResult.Status.ToString(); externalBytesPreserved = (Get-FileState $fixture.Audit).sha256 -eq $staleExternal.sha256 }
    Add-Comparison "stale-revision-refused" "Stale" $staleResult.Status.ToString() ($staleResult.Status.ToString() -eq "Stale")
    Add-Comparison "stale-bytes-preserved" $true $artifact.stale.externalBytesPreserved $artifact.stale.externalBytesPreserved

    $cancelFixture = New-Sandbox "cancellation"
    Write-Fixture $cancelFixture @($knownSystemRow)
    $cancelAuditBefore = Get-FileState $cancelFixture.Audit; $cancelGptBefore = Get-FileState $cancelFixture.Gpt
    $script:cancelSource = [Threading.CancellationTokenSource]::new()
    $cancelOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $cancelOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{ param($event) if ($event.Kind.ToString() -eq "BackupCopied") { $script:cancelSource.Cancel() } }
    $cancelStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($cancelFixture.Policy, $cancelOptions)
    $cancelSnapshot = $cancelStore.Read([Threading.CancellationToken]::None)
    $cancelChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)))
    $cancelResult = $cancelStore.Apply((New-ChangeSet $cancelSnapshot.Revision $cancelChange), $script:cancelSource.Token)
    $cancelUnchanged = (Get-FileState $cancelFixture.Audit).sha256 -eq $cancelAuditBefore.sha256 -and (Get-FileState $cancelFixture.Gpt).sha256 -eq $cancelGptBefore.sha256
    $artifact.cancellation = [ordered]@{ status = $cancelResult.Status.ToString(); wrote = $cancelResult.Wrote; backupFolder = $cancelResult.BackupFolder; auditUnchanged = ((Get-FileState $cancelFixture.Audit).sha256 -eq $cancelAuditBefore.sha256); gptUnchanged = ((Get-FileState $cancelFixture.Gpt).sha256 -eq $cancelGptBefore.sha256) }
    Add-Comparison "cancel-before-first-replacement-is-honored" "Cancelled" $cancelResult.Status.ToString() ($cancelResult.Status.ToString() -eq "Cancelled" -and -not $cancelResult.Wrote -and $cancelUnchanged)
    Add-Comparison "cancelled-save-keeps-prewrite-backup-record" $true ($null -ne $cancelResult.BackupFolder) ($null -ne $cancelResult.BackupFolder)

    $malformedFixture = New-Sandbox "malformed-reserved-columns"
    $malformedSystemRow = "E2E-MACHINE,System,System Integrity,{0CCE9212-69AE-11D9-BED3-505054503030},Success,Failure,1"
    $malformedSaclRow = "E2E-MACHINE,,FileGlobalSacl,{0CCE9212-69AE-11D9-BED3-505054503030},,,S:(AU;SA;FA;;;WD)"
    Write-Fixture $malformedFixture @($malformedSystemRow, $malformedSaclRow)
    $malformedStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($malformedFixture.Policy)
    $malformedSnapshot = $malformedStore.Read([Threading.CancellationToken]::None)
    $malformedBefore = Get-FileState $malformedFixture.Audit
    $malformedChanges = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@(
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)),
        [Bwc.Gpo.AuditPolicies.AdvancedAuditSetSaclChange]::new($fileSacl, [Bwc.Gpo.AuditPolicies.AdvancedAuditSddlValue]::new("S:(AU;FA;FA;;;WD)"))
    )
    $malformedResult = $malformedStore.Apply((New-ChangeSet $malformedSnapshot.Revision $malformedChanges), [Threading.CancellationToken]::None)
    $malformedUnchanged = (Get-FileState $malformedFixture.Audit).sha256 -eq $malformedBefore.sha256
    $artifact.malformedRows = [ordered]@{ systemStatus = $malformedSnapshot.Get($systemIntegrity).ReadStatus.ToString(); saclStatus = $malformedSnapshot.Get($fileSacl).ReadStatus.ToString(); applyStatus = $malformedResult.Status.ToString(); bytesUnchanged = $malformedUnchanged }
    Add-Comparison "system-row-with-exclusion-is-known-and-failed" "Failed" $artifact.malformedRows.systemStatus ($artifact.malformedRows.systemStatus -eq "Failed")
    Add-Comparison "global-sacl-row-with-reserved-guid-is-failed" "Failed" $artifact.malformedRows.saclStatus ($artifact.malformedRows.saclStatus -eq "Failed")
    Add-Comparison "malformed-known-rows-refused-without-write" "ValidationRefused" $artifact.malformedRows.applyStatus ($artifact.malformedRows.applyStatus -eq "ValidationRefused" -and $malformedUnchanged)

    $duplicateFixture = New-Sandbox "duplicate"
    $duplicateRow = "E2E-MACHINE,System,System Integrity,{0CCE9212-69AE-11D9-BED3-505054503030},Failure,Failure,2"
    Write-Fixture $duplicateFixture @($knownSystemRow, $duplicateRow)
    $duplicateStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($duplicateFixture.Policy)
    $duplicateSnapshot = $duplicateStore.Read([Threading.CancellationToken]::None)
    $duplicateBefore = Get-FileState $duplicateFixture.Audit
    $duplicateChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)))
    $duplicateResult = $duplicateStore.Apply((New-ChangeSet $duplicateSnapshot.Revision $duplicateChange), [Threading.CancellationToken]::None)
    $artifact.duplicate = [ordered]@{ entryStatus = $duplicateSnapshot.Get($systemIntegrity).ReadStatus.ToString(); applyStatus = $duplicateResult.Status.ToString(); bytesUnchanged = ((Get-FileState $duplicateFixture.Audit).sha256 -eq $duplicateBefore.sha256) }
    Add-Comparison "duplicate-row-ambiguous" "Ambiguous" $artifact.duplicate.entryStatus ($artifact.duplicate.entryStatus -eq "Ambiguous")
    Add-Comparison "duplicate-row-edit-refused" "ValidationRefused" $duplicateResult.Status.ToString() ($duplicateResult.Status.ToString() -eq "ValidationRefused" -and $artifact.duplicate.bytesUnchanged)

    $failureFixture = New-Sandbox "rollback-existing"
    Write-Fixture $failureFixture @($knownSystemRow, $perUserRow, $optionRow, $unknownRow)
    $originalFailureAudit = Get-FileState $failureFixture.Audit; $originalFailureGpt = Get-FileState $failureFixture.Gpt
    $failurePending = $true; $failureOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $failureOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{ param($event) if ($script:failurePending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("audit.csv", [StringComparison]::OrdinalIgnoreCase)) { $script:failurePending = $false; throw [InvalidOperationException]::new("Injected sandbox failure after audit.csv replacement.") } }
    $failureStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($failureFixture.Policy, $failureOptions)
    $failureSnapshot = $failureStore.Read([Threading.CancellationToken]::None)
    $failureChanges = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::None)))
    $failureResult = $failureStore.Apply((New-ChangeSet $failureSnapshot.Revision $failureChanges), [Threading.CancellationToken]::None)
    $failureRollback = (Get-FileState $failureFixture.Audit).sha256 -eq $originalFailureAudit.sha256 -and (Get-FileState $failureFixture.Gpt).sha256 -eq $originalFailureGpt.sha256
    $artifact.rollback = [ordered]@{ status = $failureResult.Status.ToString(); originalAudit = $originalFailureAudit; finalAudit = Get-FileState $failureFixture.Audit; originalGptIni = $originalFailureGpt; finalGptIni = Get-FileState $failureFixture.Gpt; exactRollback = $failureRollback }
    Add-Comparison "failure-restores-existing-file-pair" $true $failureRollback $failureRollback
    Add-Comparison "failure-reports-verified-rollback" "RolledBack" $failureResult.Status.ToString() ($failureResult.Status.ToString() -eq "RolledBack")

    $absentFixture = New-Sandbox "rollback-absent"
    [IO.File]::WriteAllText($absentFixture.Gpt, "[General]`r`nVersion=65538`r`n", [Text.Encoding]::ASCII)
    $absentBefore = Get-FileState $absentFixture.Audit; $absentGptBefore = Get-FileState $absentFixture.Gpt
    $absentPending = $true; $absentOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $absentOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{ param($event) if ($script:absentPending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("audit.csv", [StringComparison]::OrdinalIgnoreCase)) { $script:absentPending = $false; throw [InvalidOperationException]::new("Injected sandbox failure after creating audit.csv.") } }
    $absentStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($absentFixture.Policy, $absentOptions)
    $absentSnapshot = $absentStore.Read([Threading.CancellationToken]::None)
    $absentChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Success)))
    $absentResult = $absentStore.Apply((New-ChangeSet $absentSnapshot.Revision $absentChange), [Threading.CancellationToken]::None)
    $absentRollback = -not [IO.File]::Exists($absentFixture.Audit) -and (Get-FileState $absentFixture.Gpt).sha256 -eq $absentGptBefore.sha256
    $artifact.absentRollback = [ordered]@{ status = $absentResult.Status.ToString(); originalAudit = $absentBefore; finalAudit = Get-FileState $absentFixture.Audit; originalGptIni = $absentGptBefore; finalGptIni = Get-FileState $absentFixture.Gpt; exactRollback = $absentRollback }
    Add-Comparison "rollback-restores-initial-audit-absence" $false ([IO.File]::Exists($absentFixture.Audit)) $absentRollback
    Add-Comparison "absent-rollback-restores-gpt-bytes" $true ((Get-FileState $absentFixture.Gpt).sha256 -eq $absentGptBefore.sha256) ((Get-FileState $absentFixture.Gpt).sha256 -eq $absentGptBefore.sha256)

    $concurrentFixture = New-Sandbox "concurrent-rollback"
    [IO.File]::WriteAllText($concurrentFixture.Gpt, "[General]`r`nVersion=65538`r`n", [Text.Encoding]::ASCII)
    $concurrentOriginalGpt = Get-FileState $concurrentFixture.Gpt; $concurrentExternalText = "[General]`r`nVersion=65538`r`n; outside editor`r`n"
    $concurrentPending = $true; $concurrentOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $concurrentOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{ param($event) if ($script:concurrentPending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("audit.csv", [StringComparison]::OrdinalIgnoreCase)) { $script:concurrentPending = $false; [IO.File]::WriteAllText($script:concurrentGpt, $script:concurrentExternalText, [Text.Encoding]::ASCII); throw [InvalidOperationException]::new("Injected concurrent gpt.ini edit.") } }
    $script:concurrentGpt = $concurrentFixture.Gpt; $script:concurrentExternalText = $concurrentExternalText
    $concurrentStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($concurrentFixture.Policy, $concurrentOptions)
    $concurrentSnapshot = $concurrentStore.Read([Threading.CancellationToken]::None)
    $concurrentChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Failure)))
    $concurrentResult = $concurrentStore.Apply((New-ChangeSet $concurrentSnapshot.Revision $concurrentChange), [Threading.CancellationToken]::None)
    $concurrentPreserved = [IO.File]::ReadAllText($concurrentFixture.Gpt, [Text.Encoding]::ASCII) -ceq $concurrentExternalText
    $artifact.concurrentRollback = [ordered]@{ status = $concurrentResult.Status.ToString(); auditAfter = Get-FileState $concurrentFixture.Audit; originalAudit = @{ exists = $false }; originalGpt = $concurrentOriginalGpt; finalGpt = Get-FileState $concurrentFixture.Gpt; externalBytesPreserved = $concurrentPreserved }
    Add-Comparison "rollback-preserves-concurrent-gpt-bytes" $true $concurrentPreserved $concurrentPreserved
    Add-Comparison "rollback-does-not-create-originally-absent-audit" $false ([IO.File]::Exists($concurrentFixture.Audit)) (-not [IO.File]::Exists($concurrentFixture.Audit))
    Add-Comparison "concurrent-rollback-reports-partial" "PartialFailure" $concurrentResult.Status.ToString() ($concurrentResult.Status.ToString() -eq "PartialFailure")

    $forwardFixture = New-Sandbox "concurrent-forward"
    [IO.File]::WriteAllText($forwardFixture.Gpt, "[General]`r`nVersion=65538`r`n", [Text.Encoding]::ASCII)
    $forwardExternalText = "[General]`r`nVersion=65538`r`n; outside editor without throw`r`n"; $forwardPending = $true
    $forwardOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new(); $script:forwardGpt = $forwardFixture.Gpt; $script:forwardExternalText = $forwardExternalText
    $forwardOptions.WriteObserver = [Action[Bwc.Gpo.Store.GpoWriteEvent]]{ param($event) if ($script:forwardPending -and $event.Kind.ToString() -eq "FileWritten" -and $event.Path.EndsWith("audit.csv", [StringComparison]::OrdinalIgnoreCase)) { $script:forwardPending = $false; [IO.File]::WriteAllText($script:forwardGpt, $script:forwardExternalText, [Text.Encoding]::ASCII) } }
    $forwardStore = [Bwc.Gpo.AuditPolicies.AdvancedAuditPolicyStore]::new($forwardFixture.Policy, $forwardOptions)
    $forwardSnapshot = $forwardStore.Read([Threading.CancellationToken]::None)
    $forwardChange = [Bwc.Gpo.AuditPolicies.AdvancedAuditChange[]]@([Bwc.Gpo.AuditPolicies.AdvancedAuditSetSystemChange]::new($systemIntegrity, [Bwc.Gpo.AuditPolicies.AdvancedAuditSystemValue]::new([Bwc.Gpo.AuditPolicies.AdvancedAuditSystemSetting]::Success)))
    $forwardResult = $forwardStore.Apply((New-ChangeSet $forwardSnapshot.Revision $forwardChange), [Threading.CancellationToken]::None)
    $forwardPreserved = [IO.File]::ReadAllText($forwardFixture.Gpt, [Text.Encoding]::ASCII) -ceq $forwardExternalText
    $forwardAuditAbsent = -not [IO.File]::Exists($forwardFixture.Audit)
    $artifact.concurrentForward = [ordered]@{ status = $forwardResult.Status.ToString(); auditAfter = Get-FileState $forwardFixture.Audit; finalGpt = Get-FileState $forwardFixture.Gpt; externalBytesPreserved = $forwardPreserved; auditAbsenceRestored = $forwardAuditAbsent }
    Add-Comparison "forward-write-preserves-diverged-gpt" $true $forwardPreserved $forwardPreserved
    Add-Comparison "forward-write-removes-only-owned-audit-file" $false ([IO.File]::Exists($forwardFixture.Audit)) $forwardAuditAbsent
    Add-Comparison "forward-concurrency-reports-partial" "PartialFailure" $forwardResult.Status.ToString() ($forwardResult.Status.ToString() -eq "PartialFailure")

    Add-Comparison "sandbox-policy-only" "SandboxGpoStorePolicy" $artifact.sandbox.policyType ($artifact.sandbox.policyType -eq "Bwc.Gpo.Store.SandboxGpoStorePolicy")
    $artifact.comparisons = $comparisons.ToArray(); $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) { throw "One or more advanced audit sandbox checks failed." }
    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.comparisons = $comparisons.ToArray(); $artifact.failures = $failures.ToArray()
    $artifact.error = [ordered]@{ type = $_.Exception.GetType().FullName; message = $_.Exception.Message; scriptStackTrace = $_.ScriptStackTrace; positionMessage = $_.InvocationInfo.PositionMessage }
}
finally {
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    [IO.File]::WriteAllText($artifactPath, (ConvertTo-Json -InputObject $artifact -Depth 16), [Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
if ($artifact.outcome -ne "passed") { exit 1 }
