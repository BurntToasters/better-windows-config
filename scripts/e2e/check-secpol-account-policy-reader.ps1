[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$AssemblyPath,
    [string]$ArtifactRoot,
    [string]$ReferencePath
)

$ErrorActionPreference = "Stop"

# Failure inventory before the lockout comparison change:
# - A hard-coded effective Unknown can hide a readable SAM DOMAIN_LOCKOUT_ADMINS bit.
# - A configured GPO value must not be mistaken for the native effective value.
# - Unsupported, denied, and failed SAM reads must retain their availability and typed error.
# - Adjacent duration, threshold, and reset values must continue matching their references.

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $releasePath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\ship\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
    $debugPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\ship\x64\Debug\net10.0-windows\Bwc.SecurityPolicy.dll"
    $AssemblyPath = if (Test-Path -LiteralPath $releasePath -PathType Leaf) { $releasePath } else { $debugPath }
}

if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = Join-Path $RepositoryRoot "artifacts\e2e\secpol-account-policy-reader"
}

$runId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
[void][System.IO.Directory]::CreateDirectory($ArtifactRoot)
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$referenceRoot = [System.IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\oracle\secpol\reference"))
$referencePrefix = $referenceRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
$requiredReferenceKeys = @(
    "MinimumPasswordAge",
    "MaximumPasswordAge",
    "MinimumPasswordLength",
    "PasswordComplexity",
    "PasswordHistorySize",
    "LockoutBadCount",
    "ResetLockoutCount",
    "LockoutDuration",
    "AllowAdministratorLockout",
    "ClearTextPassword"
)

function Read-ValidReferenceExport {
    param([string]$Path)

    try {
        $export = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
        if ($export.exit -ne 0 -or
            $export.type -notlike "*local security database export*" -or
            $null -eq $export.accountSettings -or
            [string]::IsNullOrWhiteSpace([string]$export.capturedUtc) -or
            [string]::IsNullOrWhiteSpace([string]$export.sourceSHA256)) {
            return $null
        }

        foreach ($key in $requiredReferenceKeys) {
            if (-not $export.accountSettings.PSObject.Properties.Name.Contains($key)) {
                return $null
            }
        }

        $capturedAt = [DateTimeOffset]::MinValue
        if (-not [DateTimeOffset]::TryParse(
                [string]$export.capturedUtc,
                [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::AssumeUniversal,
                [ref]$capturedAt)) {
            return $null
        }

        return [pscustomobject]@{
            Path = $Path
            Export = $export
            CapturedAt = $capturedAt
        }
    }
    catch {
        return $null
    }
}

if (-not [string]::IsNullOrWhiteSpace($ReferencePath)) {
    $referencePath = [System.IO.Path]::GetFullPath($ReferencePath)
    if (-not $referencePath.StartsWith($referencePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "ReferencePath must stay inside artifacts\oracle\secpol\reference."
    }
    if (-not (Test-Path -LiteralPath $referencePath -PathType Leaf)) {
        throw "The requested Secpol reference export was not found: $referencePath"
    }
    $selectedReference = Read-ValidReferenceExport $referencePath
    if ($null -eq $selectedReference) {
        throw "The requested file is not a valid dated local security database export: $referencePath"
    }
}
else {
    $validReferences = [System.Collections.Generic.List[object]]::new()
    if (Test-Path -LiteralPath $referenceRoot -PathType Container) {
        foreach ($candidate in Get-ChildItem -LiteralPath $referenceRoot -Directory -Filter "*-secedit" -ErrorAction SilentlyContinue) {
            $candidatePath = Join-Path $candidate.FullName "reference.json"
            if (Test-Path -LiteralPath $candidatePath -PathType Leaf) {
                $record = Read-ValidReferenceExport $candidatePath
                if ($null -ne $record) { $validReferences.Add($record) }
            }
        }
    }

    $selectedReference = $validReferences | Sort-Object -Property CapturedAt -Descending | Select-Object -First 1
    if ($null -eq $selectedReference) {
        throw "No valid dated local security database export reference was found under artifacts\oracle\secpol\reference. Pass -ReferencePath to a dated *-secedit\reference.json file when creating a fresh oracle capture."
    }
    $referencePath = $selectedReference.Path
}
$comparisons = [System.Collections.Generic.List[object]]::new()
$snapshots = [System.Collections.Generic.List[object]]::new()
$failures = [System.Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-account-policy-reader"
    runId = $runId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    osArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    powershellVersion = $PSVersionTable.PSVersion.ToString()
    assemblyPath = $AssemblyPath
    referenceExport = $null
    netAccounts = $null
    configuredTemplate = $null
    adminLockoutCapability = $null
    snapshots = @()
    comparisons = @()
    failures = @()
    outcome = "failed"
}

function Add-Comparison {
    param(
        [string]$Name,
        [object]$Expected,
        [object]$Actual,
        [bool]$Passed,
        [string]$Source
    )

    $comparison = [ordered]@{
        name = $Name
        expected = $Expected
        actual = $Actual
        passed = $Passed
    }
    if (-not [string]::IsNullOrWhiteSpace($Source)) {
        $comparison.source = $Source
    }
    $comparisons.Add($comparison)

    if (-not $Passed) {
        $failures.Add("$Name comparison failed.")
    }
}

function Get-NetAccountsValue {
    param([string]$Label)

    $pattern = "^\s*{0}\s*:\s*(.*?)\s*$" -f [regex]::Escape($Label)
    $matches = @($script:netAccountsLines | ForEach-Object { [regex]::Match($_, $pattern) } | Where-Object Success)
    if ($matches.Count -ne 1) {
        throw "Expected exactly one '$Label' line in net accounts output; found $($matches.Count)."
    }

    return $matches[0].Groups[1].Value.Trim()
}

function Convert-NetAccountsInteger {
    param([string]$Value, [string]$Field)

    $parsed = 0L
    if (-not [long]::TryParse($Value, [Globalization.NumberStyles]::Integer, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsed)) {
        throw "The '$Field' net accounts value '$Value' is not an integer or a documented sentinel."
    }

    return $parsed
}

function Get-AdministratorLockoutCapability {
    $build = $null
    $ubr = $null
    try {
        $version = Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion" -ErrorAction Stop
        $parsedBuild = 0
        $parsedUbr = 0
        if (-not [int]::TryParse([string]$version.CurrentBuildNumber, [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsedBuild) -or
            -not [int]::TryParse([string]$version.UBR, [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsedUbr)) {
            throw "The Windows build or UBR value is missing or invalid."
        }
        $build = $parsedBuild
        $ubr = $parsedUbr
    }
    catch {
        return [pscustomobject]@{
            Status = "Unknown"
            Build = $build
            Ubr = $ubr
            Reason = "Windows capability metadata could not be read or parsed ($($_.Exception.GetType().Name))."
        }
    }

    $minimumUbr = $null
    if ($build -eq 20348) {
        $minimumUbr = 1129
    }
    elseif ($build -eq 22000) {
        $minimumUbr = 1098
    }
    elseif ($build -eq 22621) {
        $minimumUbr = 674
    }
    elseif ($build -ge 19042 -and $build -le 19045) {
        $minimumUbr = 2130
    }
    elseif ($build -ge 22631) {
        return [pscustomobject]@{
            Status = "Supported"
            Build = $build
            Ubr = $ubr
            Reason = "A later supported Windows build meets the Administrator lockout capability gate."
        }
    }
    else {
        return [pscustomobject]@{
            Status = "Unknown"
            Build = $build
            Ubr = $ubr
            Reason = "This build is outside the explicitly classified capability branches."
        }
    }

    $status = if ($ubr -ge $minimumUbr) { "Supported" } else { "Unsupported" }
    return [pscustomobject]@{
        Status = $status
        Build = $build
        Ubr = $ubr
        MinimumUbr = $minimumUbr
        Reason = if ($status -eq "Supported") { "The documented update threshold is met." } else { "The documented update threshold is not met." }
    }
}

function Get-Outcome {
    param($Snapshot, [string]$EntryId)

    $matches = @($Snapshot.Entries | Where-Object EntryId -EQ $EntryId)
    if ($matches.Count -ne 1) {
        throw "Expected exactly one provider outcome for '$EntryId'; found $($matches.Count)."
    }

    return $matches[0]
}

function Get-TemplateKey {
    param([string]$EntryId)

    switch ($EntryId) {
        "password.enforce-history" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("PasswordHistorySize") }
        "password.maximum-age" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MaximumPasswordAge") }
        "password.minimum-age" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MinimumPasswordAge") }
        "password.minimum-length" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("MinimumPasswordLength") }
        "password.minimum-length-audit" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit") }
        "password.complexity" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("PasswordComplexity") }
        "password.relax-minimum-length-limits" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::RegistryValue("MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits") }
        "password.reversible-encryption" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("ClearTextPassword") }
        "lockout.duration" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("LockoutDuration") }
        "lockout.threshold" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("LockoutBadCount") }
        "lockout.allow-administrator-lockout" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("AllowAdministratorLockout") }
        "lockout.reset-counter-after" { return [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::SystemAccess("ResetLockoutCount") }
        default { throw "No independent template key mapping exists for '$EntryId'." }
    }
}

function Convert-PolicyValueCanonical {
    param($Value)

    if ($null -eq $Value) { return "null" }
    $model = if ($Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
        [ordered]@{ type = "Boolean"; value = [bool]$Value.Value }
    }
    elseif ($Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
        [ordered]@{ type = "Integer"; value = [long]$Value.Value }
    }
    elseif ($Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
        [ordered]@{ type = "Duration"; ticks = [long]$Value.Value.Ticks }
    }
    elseif ($Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]) {
        [ordered]@{ type = "IndefiniteDuration"; value = "Forever" }
    }
    else {
        [ordered]@{ type = $Value.GetType().Name; value = $Value.ToString() }
    }
    return ConvertTo-Json -InputObject $model -Compress -Depth 4
}

function Convert-TemplateValueCanonical {
    param([string]$EntryId, $TemplateEntry)

    # A literal -1 is the "never" or "until an administrator unlocks" value. An existing 0 is read the same
    # way, so files written by 0.4.0 stay readable. The template reader returns -1 as a forever value.
    $indefinite = $false
    if ($TemplateEntry.Key.Section -eq [Bwc.Gpo.SecurityTemplates.SecurityTemplateSection]::RegistryValues) {
        if ($TemplateEntry.Value -isnot [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValue] -or
            $TemplateEntry.Value.Kind -ne [Bwc.Gpo.SecurityTemplates.SecurityTemplateRegistryValueKind]::Dword -or
            $null -eq $TemplateEntry.Value.DwordValue) {
            throw "The registered account override '$EntryId' did not read as a DWORD."
        }
        $raw = [ulong]$TemplateEntry.Value.DwordValue
    }
    else {
        if ($TemplateEntry.Value -is [Bwc.Gpo.SecurityTemplates.SecurityTemplateIntegerValue]) {
            $raw = [ulong]$TemplateEntry.Value.Value
        }
        elseif ($null -ne $TemplateEntry.Value -and [string]$TemplateEntry.Value.GetType().Name -match 'Forever|Indefinite') {
            $indefinite = $true
            $raw = [ulong]0
        }
        else {
            throw "The account override '$EntryId' did not read as a System Access integer."
        }
    }
    if ($indefinite -and $EntryId -notin @("password.maximum-age", "lockout.duration")) {
        throw "The account override '$EntryId' cannot be indefinite."
    }

    switch ($EntryId) {
        { $_ -in "password.complexity", "password.reversible-encryption", "password.relax-minimum-length-limits", "lockout.allow-administrator-lockout" } {
            if ($raw -gt 1) { throw "The account override '$EntryId' is not a boolean." }
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Boolean"; value = ($raw -eq 1) }) -Compress -Depth 4
        }
        "password.maximum-age" {
            if ($indefinite -or $raw -eq 0) { return '{"type":"IndefiniteDuration","value":"Forever"}' }
            $duration = [TimeSpan]::FromDays($raw)
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Duration"; ticks = [long]$duration.Ticks }) -Compress -Depth 4
        }
        "password.minimum-age" {
            $duration = [TimeSpan]::FromDays($raw)
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Duration"; ticks = [long]$duration.Ticks }) -Compress -Depth 4
        }
        "lockout.duration" {
            if ($indefinite -or $raw -eq 0) { return '{"type":"IndefiniteDuration","value":"Forever"}' }
            $duration = [TimeSpan]::FromMinutes($raw)
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Duration"; ticks = [long]$duration.Ticks }) -Compress -Depth 4
        }
        "lockout.reset-counter-after" {
            $duration = [TimeSpan]::FromMinutes($raw)
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Duration"; ticks = [long]$duration.Ticks }) -Compress -Depth 4
        }
        default {
            return ConvertTo-Json -InputObject ([ordered]@{ type = "Integer"; value = [long]$raw }) -Compress -Depth 4
        }
    }
}

function Add-ConfiguredSourceComparison {
    param($Snapshot, [string]$EntryId)

    $outcome = Get-Outcome $Snapshot $EntryId
    $templateEntry = $script:configuredTemplateSnapshot.Get((Get-TemplateKey $EntryId))
    $configured = $outcome.Entry.Configured
    $templateStatus = $templateEntry.ReadStatus.ToString()
    $providerStatus = $configured.Status.ToString()
    $passed = $false
    $expected = $null
    $actual = $null
    if ($templateStatus -eq "Read" -and $templateEntry.OverridePresent) {
        $expected = Convert-TemplateValueCanonical $EntryId $templateEntry
        $actual = Convert-PolicyValueCanonical $configured.Value
        $passed = $providerStatus -eq "Configured" -and $actual -ceq $expected
    }
    elseif ($templateStatus -eq "Read") {
        $expected = "NotConfigured"
        $actual = $providerStatus
        $passed = $providerStatus -eq "NotConfigured" -and $null -eq $configured.Value
    }
    elseif ($templateStatus -eq "Failed") {
        $expected = "Unknown or Denied"
        $actual = $providerStatus
        $passed = $providerStatus -in @("Unknown", "Denied") -and $null -eq $configured.Value
    }
    else {
        $expected = "Unknown"
        $actual = $providerStatus
        $passed = $providerStatus -eq "Unknown" -and $null -eq $configured.Value
    }
    Add-Comparison -Name "configured-source:$EntryId" -Expected $expected -Actual "$templateStatus -> $actual" -Passed $passed
}

function Add-IntegerComparison {
    param($Snapshot, [string]$EntryId, [string]$NetLabel, [string]$FieldName, [switch]$NoneIsZero)

    $rawExpected = Get-NetAccountsValue $NetLabel
    $expected = if ($NoneIsZero -and $rawExpected -eq "None") { 0L } else { Convert-NetAccountsInteger $rawExpected $FieldName }
    $outcome = Get-Outcome $Snapshot $EntryId
    $entry = $outcome.Entry
    $actual = $null
    $passed = $false
    if ($null -ne $entry -and $entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
        $actual = [long]$entry.Effective.Value.Value
        $passed = $entry.Effective.Availability.ToString() -eq "Available" -and $actual -eq $expected
    }

    Add-Comparison -Name $FieldName -Expected $expected -Actual $actual -Passed $passed
}

function Add-DurationComparison {
    param($Snapshot, [string]$EntryId, [string]$NetLabel, [string]$FieldName, [long]$SecondsPerUnit, [switch]$NeverIsIndefinite, [switch]$ZeroIsIndefinite)

    $rawExpected = Get-NetAccountsValue $NetLabel
    $outcome = Get-Outcome $Snapshot $EntryId
    $entry = $outcome.Entry
    if ($rawExpected -eq "Never" -or ($ZeroIsIndefinite -and $rawExpected -eq "0")) {
        $isIndefinite = $null -ne $entry -and $entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]
        $passed = $NeverIsIndefinite -and $isIndefinite -and $entry.Effective.Availability.ToString() -eq "Available"
        if ($ZeroIsIndefinite) {
            $passed = $isIndefinite -and $entry.Effective.Availability.ToString() -eq "Available"
        }
        Add-Comparison -Name $FieldName -Expected "Forever" -Actual $(if ($isIndefinite) { "Forever" } else { $null }) -Passed $passed
        return
    }

    $expected = (Convert-NetAccountsInteger $rawExpected $FieldName) * $SecondsPerUnit
    $actual = $null
    $passed = $false
    if ($null -ne $entry -and $entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
        $actual = [long]$entry.Effective.Value.Value.TotalSeconds
        $passed = $entry.Effective.Availability.ToString() -eq "Available" -and $actual -eq $expected
    }

    Add-Comparison -Name $FieldName -Expected $expected -Actual $actual -Passed $passed
}

function Add-ReferenceComparison {
    param($Snapshot, [string]$EntryId, [string]$ReferenceKey, [long]$Multiplier = 1, [switch]$ZeroIsIndefinite)

    $raw = $script:referenceExport.accountSettings.$ReferenceKey
    if ($null -eq $raw) {
        throw "The captured local security export does not contain '$ReferenceKey'."
    }
    $parsed = Convert-NetAccountsInteger $raw $ReferenceKey
    $outcome = Get-Outcome $Snapshot $EntryId
    $entry = $outcome.Entry
    $expected = if ($ZeroIsIndefinite -and ($parsed -eq 0 -or $parsed -eq -1)) { "Forever" } else { $parsed * $Multiplier }
    $actual = $null
    $passed = $false
    if ($null -ne $entry -and $entry.Effective.Availability.ToString() -eq "Available") {
        if ($expected -eq "Forever" -and $entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]) {
            $actual = "Forever"
            $passed = $true
        }
        elseif ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
            $actual = [long]$entry.Effective.Value.Value
            $passed = $actual -eq $expected
        }
        elseif ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
            $actual = [long]$entry.Effective.Value.Value.TotalSeconds
            $passed = $actual -eq $expected
        }
    }
    Add-Comparison -Name "reference:$EntryId" -Expected $expected -Actual $actual -Passed $passed
}

function Add-ReferenceBooleanComparison {
    param($Snapshot, [string]$EntryId, [string]$ReferenceKey, [switch]$AcceptTypedUnavailable)

    $raw = $script:referenceExport.accountSettings.$ReferenceKey
    $parsed = 0L
    if (-not [long]::TryParse([string]$raw, [Globalization.NumberStyles]::Integer, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsed) -or $parsed -notin 0, 1) {
        throw "The dated local security export has an invalid Boolean '$ReferenceKey' value."
    }

    $expected = $parsed -eq 1
    $outcome = Get-Outcome $Snapshot $EntryId
    $entry = $outcome.Entry
    $availability = if ($null -ne $entry) { $entry.Effective.Availability.ToString() } else { "NoEntry" }
    $actual = $availability
    $passed = $false
    $checkName = "reference:$EntryId"
    if ($null -ne $entry -and $availability -eq "Available" -and
        $entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
        $actual = [bool]$entry.Effective.Value.Value
        $passed = $actual -eq $expected
    }
    elseif ($null -ne $entry -and $availability -eq "Denied" -and
        $null -eq $entry.Effective.Value -and $null -ne $outcome.Error -and
        $null -ne $outcome.Error.NativeErrorCode) {
        $nativeCode = $outcome.Error.NativeErrorCode
        $actual = "Denied ($($outcome.Error.Operation); $($nativeCode.Kind) $($nativeCode.Code))"
        $checkName = "reference:$EntryId:typed-denial"
        $passed = $true
    }
    elseif ($null -ne $entry -and $availability -in @("Unknown", "NotApplicable") -and
        $null -eq $entry.Effective.Value -and $null -ne $outcome.Error -and
        $null -ne $outcome.Error.NativeErrorCode) {
        $nativeCode = $outcome.Error.NativeErrorCode
        $actual = "$availability ($($outcome.Error.Operation); $($nativeCode.Kind) $($nativeCode.Code))"
        $checkName = "reference:$EntryId:typed-unavailable"
        $passed = $AcceptTypedUnavailable.IsPresent
    }

    $source = "Dated local security export '$($script:artifact.referenceExport.relativePath)' capturedUtc=$($script:referenceExport.capturedUtc), sourceSHA256=$($script:referenceExport.sourceSHA256), accountSettings.$ReferenceKey"
    Add-Comparison -Name $checkName -Expected $expected -Actual $actual -Passed $passed -Source $source
}

function Add-AdministratorLockoutComparison {
    param($Snapshot)

    $outcome = Get-Outcome $Snapshot "lockout.allow-administrator-lockout"
    $entry = $outcome.Entry
    $availability = if ($null -ne $entry) { $entry.Effective.Availability.ToString() } else { "NoEntry" }
    $hasValue = $null -ne $entry -and $null -ne $entry.Effective.Value
    $hasTypedError = $null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode
    $typedError = if ($hasTypedError) {
        "$($outcome.Error.Operation) $($outcome.Error.NativeErrorCode.Kind) $($outcome.Error.NativeErrorCode.Code)"
    }
    else {
        "none"
    }
    $source = "Local Windows capability metadata: build=$($script:adminLockoutCapability.Build), UBR=$($script:adminLockoutCapability.Ubr); $($script:adminLockoutCapability.Reason)"

    if ($script:adminLockoutCapability.Status -eq "Supported") {
        Add-ReferenceBooleanComparison $Snapshot "lockout.allow-administrator-lockout" "AllowAdministratorLockout" -AcceptTypedUnavailable
        return
    }

    if ($script:adminLockoutCapability.Status -eq "Unsupported") {
        $passed = $outcome.Status.ToString() -eq "Unsupported" -and
            $availability -eq "Unknown" -and -not $hasValue -and -not $hasTypedError
        Add-Comparison -Name "lockout.allow-administrator-lockout:known-unsupported" -Expected "Unsupported; effective Unknown; SAM flag not queried" -Actual "$($outcome.Status); $availability; value=$hasValue; typedError=$typedError" -Passed $passed -Source $source
        return
    }

    $noSamQuery = $null -eq $outcome.Error -or $outcome.Error.Operation -notmatch "SamQueryInformationDomain"
    $unknownAvailability = $availability -eq "Unknown" -or ($availability -eq "Denied" -and $hasTypedError)
    $honestUnavailable = $unknownAvailability -and -not $hasValue -and $noSamQuery -and (
        ($outcome.Status.ToString() -eq "Unknown" -and $availability -eq "Unknown" -and -not $hasTypedError) -or
        ($outcome.Status.ToString() -eq "Failed" -and $hasTypedError))
    Add-Comparison -Name "lockout.allow-administrator-lockout:capability-unknown" -Expected "Unknown, or typed capability/role failure; SAM flag not queried" -Actual "$($outcome.Status); $availability; value=$hasValue; typedError=$typedError" -Passed $honestUnavailable -Source $source
}

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "This check requires Windows."
    }

    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) {
        throw "This check requires PowerShell Core running on .NET 10 or later."
    }

    $adminLockoutCapability = Get-AdministratorLockoutCapability
    $artifact.adminLockoutCapability = [ordered]@{
        status = $adminLockoutCapability.Status
        build = $adminLockoutCapability.Build
        ubr = $adminLockoutCapability.Ubr
        minimumUbr = $adminLockoutCapability.MinimumUbr
        reason = $adminLockoutCapability.Reason
    }

    if (-not (Test-Path -LiteralPath $AssemblyPath -PathType Leaf)) {
        throw "The provider assembly was not found. Build Bwc.SecurityPolicy before running this check: $AssemblyPath"
    }
    if (-not (Test-Path -LiteralPath $referencePath -PathType Leaf)) {
        throw "The captured local security export reference was not found: $referencePath"
    }
    $referenceExport = $selectedReference.Export
    $artifact.referenceExport = [ordered]@{
        relativePath = [System.IO.Path]::GetRelativePath($RepositoryRoot, $referencePath)
        capturedUtc = $referenceExport.capturedUtc
        sourceSHA256 = $referenceExport.sourceSHA256
        accountSettings = $referenceExport.accountSettings
    }

    $netExe = Join-Path $env:WINDIR "System32\net.exe"
    $netAccountsLines = @(& $netExe accounts 2>&1 | ForEach-Object { $_.ToString() })
    $netExitCode = $LASTEXITCODE
    $artifact.netAccounts = [ordered]@{
        command = "`"$netExe`" accounts"
        exitCode = $netExitCode
        output = $netAccountsLines
    }
    if ($netExitCode -ne 0) {
        throw "net accounts exited with code $netExitCode."
    }

    $gpoAssemblyPath = Join-Path ([System.IO.Path]::GetDirectoryName((Resolve-Path -LiteralPath $AssemblyPath).Path)) "Bwc.Gpo.dll"
    if (-not (Test-Path -LiteralPath $gpoAssemblyPath -PathType Leaf)) {
        throw "The Bwc.Gpo dependency was not found beside the provider assembly: $gpoAssemblyPath"
    }
    Add-Type -Path (Resolve-Path -LiteralPath $gpoAssemblyPath).Path
    Add-Type -Path (Resolve-Path -LiteralPath $AssemblyPath).Path
    $configuredTemplateStore = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new(
        [Bwc.Gpo.Store.SystemGpoStorePolicy]::new())
    $configuredTemplateSnapshot = $configuredTemplateStore.Read([Threading.CancellationToken]::None)
    $artifact.configuredTemplate = [ordered]@{
        revision = $configuredTemplateSnapshot.Revision
        templateExists = [bool]$configuredTemplateSnapshot.TemplateExists
        templateReadFailed = $null -ne $configuredTemplateSnapshot.TemplateError
        gptIniReadFailed = $null -ne $configuredTemplateSnapshot.GptIniError
    }
    $cancellationToken = [Threading.CancellationToken]::None
    $familySpecs = @(
        [ordered]@{ Name = "AccountPassword"; Family = [Bwc.SecurityPolicy.SecurityPolicyFamily]::AccountPassword },
        [ordered]@{ Name = "AccountLockout"; Family = [Bwc.SecurityPolicy.SecurityPolicyFamily]::AccountLockout }
    )

    foreach ($spec in $familySpecs) {
        $provider = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::new($spec.Family)
        $request = [Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($spec.Family, [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine)
        $snapshot = $provider.ReadAsync($request, $cancellationToken).GetAwaiter().GetResult()
        $serializedEntries = [System.Collections.Generic.List[object]]::new()

        foreach ($outcome in $snapshot.Entries) {
            $entry = $outcome.Entry
            $effectiveValue = $null
            $effectiveType = $null
            $configuredStatus = $null
            $configuredValue = $null
            $configuredType = $null
            $effectiveAvailability = $null
            $valueKind = $null
            if ($null -ne $entry) {
                $configuredStatus = $entry.Configured.Status.ToString()
                $effectiveAvailability = $entry.Effective.Availability.ToString()
                $valueKind = $entry.Definition.ValueKind.ToString()
                if ($null -ne $entry.Configured.Value) {
                    $configuredType = $entry.Configured.Value.GetType().Name
                    if ($entry.Configured.Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
                        $configuredValue = [long]$entry.Configured.Value.Value.Ticks
                    }
                    elseif ($entry.Configured.Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]) {
                        $configuredValue = "Forever"
                    }
                    elseif ($entry.Configured.Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
                        $configuredValue = [long]$entry.Configured.Value.Value
                    }
                    elseif ($entry.Configured.Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
                        $configuredValue = [bool]$entry.Configured.Value.Value
                    }
                    else {
                        $configuredValue = $entry.Configured.Value.ToString()
                    }
                }
                if ($null -ne $entry.Effective.Value) {
                    $effectiveType = $entry.Effective.Value.GetType().Name
                    if ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyDurationValue]) {
                        $effectiveValue = [long]$entry.Effective.Value.Value.TotalSeconds
                    }
                    elseif ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIndefiniteDurationValue]) {
                        $effectiveValue = "Forever"
                    }
                    elseif ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
                        $effectiveValue = [long]$entry.Effective.Value.Value
                    }
                    elseif ($entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyBooleanValue]) {
                        $effectiveValue = [bool]$entry.Effective.Value.Value
                    }
                    else {
                        $effectiveValue = $entry.Effective.Value.ToString()
                    }
                }
            }

            $serializedEntries.Add([ordered]@{
                entryId = $outcome.EntryId
                displayName = [Bwc.SecurityPolicy.AccountPolicies.AccountPolicyProvider]::GetDisplayName($outcome.EntryId)
                readStatus = $outcome.Status.ToString()
                configuredStatus = $configuredStatus
                configuredType = $configuredType
                configuredValue = $configuredValue
                effectiveAvailability = $effectiveAvailability
                valueKind = $valueKind
                effectiveType = $effectiveType
                effectiveValue = $effectiveValue
                nativeErrorOperation = if ($null -ne $outcome.Error) { $outcome.Error.Operation } else { $null }
                nativeErrorKind = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { $outcome.Error.NativeErrorCode.Kind.ToString() } else { $null }
                nativeErrorCode = if ($null -ne $outcome.Error -and $null -ne $outcome.Error.NativeErrorCode) { $outcome.Error.NativeErrorCode.Code } else { $null }
            })

            Add-ConfiguredSourceComparison $snapshot $outcome.EntryId
        }

        $snapshots.Add([ordered]@{
            family = $snapshot.Family.ToString()
            familyId = $snapshot.FamilyId
            target = $snapshot.Target.ToString()
            revision = $snapshot.Revision
            observedAt = $snapshot.ObservedAt.ToString("O")
            entries = $serializedEntries.ToArray()
        })

        if ($spec.Name -eq "AccountPassword") {
            foreach ($entryId in @("password.minimum-length-audit", "password.relax-minimum-length-limits")) {
                $unknownOutcome = Get-Outcome $snapshot $entryId
                $isUnknown = $unknownOutcome.Status.ToString() -eq "Unknown" -and $null -eq $unknownOutcome.Entry
                $effectiveUnknown = $null -ne $unknownOutcome.Entry -and
                    $unknownOutcome.Entry.Effective.Availability.ToString() -eq "Unknown" -and
                    $null -eq $unknownOutcome.Entry.Effective.Value
                $name = "{0}:{1}:effective-unknown" -f $spec.Name, $entryId
                Add-Comparison -Name $name -Expected "Unknown" -Actual $(if ($effectiveUnknown) { "Unknown" } else { $unknownOutcome.Entry.Effective.Availability.ToString() }) -Passed $effectiveUnknown
            }

            Add-ReferenceBooleanComparison $snapshot "password.complexity" "PasswordComplexity"
            Add-ReferenceBooleanComparison $snapshot "password.reversible-encryption" "ClearTextPassword"

            Add-IntegerComparison $snapshot "password.minimum-length" "Minimum password length" "password.minimum-length"
            Add-DurationComparison $snapshot "password.maximum-age" "Maximum password age (days)" "password.maximum-age" 86400 -NeverIsIndefinite
            Add-DurationComparison $snapshot "password.minimum-age" "Minimum password age (days)" "password.minimum-age" 86400
            Add-IntegerComparison $snapshot "password.enforce-history" "Length of password history maintained" "password.enforce-history" -NoneIsZero
            Add-ReferenceComparison $snapshot "password.minimum-length" "MinimumPasswordLength"
            Add-ReferenceComparison $snapshot "password.maximum-age" "MaximumPasswordAge" 86400 -ZeroIsIndefinite
            Add-ReferenceComparison $snapshot "password.minimum-age" "MinimumPasswordAge" 86400
            Add-ReferenceComparison $snapshot "password.enforce-history" "PasswordHistorySize"
        }
        else {
            Add-AdministratorLockoutComparison $snapshot

            Add-IntegerComparison $snapshot "lockout.threshold" "Lockout threshold" "lockout.threshold"
            Add-DurationComparison $snapshot "lockout.duration" "Lockout duration (minutes)" "lockout.duration" 60 -ZeroIsIndefinite
            Add-DurationComparison $snapshot "lockout.reset-counter-after" "Lockout observation window (minutes)" "lockout.reset-counter-after" 60
            Add-ReferenceComparison $snapshot "lockout.threshold" "LockoutBadCount"
            Add-ReferenceComparison $snapshot "lockout.duration" "LockoutDuration" 60 -ZeroIsIndefinite
            Add-ReferenceComparison $snapshot "lockout.reset-counter-after" "ResetLockoutCount" 60
        }
    }

    $artifact.snapshots = $snapshots.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) {
        throw "One or more account policy comparisons failed."
    }

    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.failures = $failures.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.snapshots = $snapshots.ToArray()
    $artifact.error = [ordered]@{
        type = $_.Exception.GetType().FullName
        message = $_.Exception.Message
    }
}
finally {
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    $json = ConvertTo-Json -InputObject $artifact -Depth 12
    [System.IO.File]::WriteAllText($artifactPath, $json, [System.Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
if ($artifact.outcome -ne "passed") {
    exit 1
}
