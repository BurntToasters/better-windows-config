[CmdletBinding()]
param(
    [ValidateSet("x64", "ARM64")]
    [string]$Architecture = "x64",
    [string]$RepositoryRoot,
    [string]$AssemblyPath,
    [string]$ArtifactRoot,
    [ValidateRange(1, 96)]
    [int]$RepeatReads = 1,
    [switch]$RequireReferenceNativeSources
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")
$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
    $scriptDirectory = [IO.Path]::GetDirectoryName($MyInvocation.MyCommand.Path)
}
$expectedRepo = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $scriptDirectory "..\..")).Path)
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    $RepositoryRoot = $expectedRepo
}
$repo = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $RepositoryRoot).Path)
if (-not $repo.Equals($expectedRepo, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this check."
}

$allowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $repo "artifacts\e2e\secpol-security-options"))
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = Join-Path $allowedArtifactRoot "native"
}
$ArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)
$allowedPrefix = $allowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $ArtifactRoot.Equals($allowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $ArtifactRoot.StartsWith($allowedPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay under artifacts\e2e\secpol-security-options."
}

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $repo "src\Bwc.SecurityPolicy\bin\ship\$Architecture\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
}
$AssemblyPath = [IO.Path]::GetFullPath($AssemblyPath)
$repoPrefix = $repo.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $AssemblyPath.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($AssemblyPath) -ne "Bwc.SecurityPolicy.dll") {
    throw "AssemblyPath must name Bwc.SecurityPolicy.dll inside this repository."
}

function Assert-NoReparsePath {
    param([string]$Root, [string]$Path)
    $current = [IO.Path]::GetFullPath($Path)
    while ($current.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) {
        if ([IO.Directory]::Exists($current) -or [IO.File]::Exists($current)) {
            if (([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "A reparse point was found in the isolated artifact path: $current"
            }
        }
        if ($current.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) { break }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent.Equals($current, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = $parent
    }
}

function Get-FileState {
    param([string]$Path)
    if (-not [IO.File]::Exists($Path)) {
        return [ordered]@{ exists = $false; sha256 = $null; length = $null }
    }
    $bytes = [IO.File]::ReadAllBytes($Path)
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { $hash = $hasher.ComputeHash($bytes) } finally { $hasher.Dispose() }
    return [ordered]@{
        exists = $true
        sha256 = [Convert]::ToHexString($hash)
        length = $bytes.Length
    }
}

function Convert-PolicyValue {
    param([object]$Value)
    if ($null -eq $Value) { return $null }
    switch ($Value.GetType().Name) {
        "SecurityPolicyBooleanValue" { return [ordered]@{ kind = "Boolean"; value = $Value.Value } }
        "SecurityPolicyIntegerValue" { return [ordered]@{ kind = "Integer"; value = $Value.Value } }
        "SecurityPolicyEnumValue" { return [ordered]@{ kind = "Enum"; value = $Value.ValueId } }
        "SecurityPolicyDurationValue" { return [ordered]@{ kind = "Duration"; value = $Value.Value.ToString("c", [Globalization.CultureInfo]::InvariantCulture) } }
        "SecurityPolicyIndefiniteDurationValue" { return [ordered]@{ kind = "IndefiniteDuration" } }
        "SecurityPolicyStringValue" { return [ordered]@{ kind = "String"; value = $Value.Value } }
        "SecurityPolicyStringListValue" { return [ordered]@{ kind = "StringList"; values = @($Value.Values | ForEach-Object { [string]$_ }) } }
        "SecurityPolicyPrincipalListValue" {
            return [ordered]@{ kind = "PrincipalList"; values = @($Value.Principals | ForEach-Object {
                [ordered]@{ sid = $_.Sid; name = $_.DisplayName; unresolvedName = $_.UnresolvedName }
            }) }
        }
        default { return [ordered]@{ kind = $Value.GetType().FullName; value = [string]$Value } }
    }
}

$artifactId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
$artifactPath = Join-Path $ArtifactRoot "$artifactId.json"
Assert-NoReparsePath $repo $ArtifactRoot
[void][IO.Directory]::CreateDirectory($ArtifactRoot)
Assert-NoReparsePath $repo $artifactPath
$referenceInventoryPath = Join-Path $repo "docs\parity\oracle\secpol\security-options.json"
$gpoRoot = Join-Path $env:WINDIR "System32\GroupPolicy"
$machineTemplatePath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
$machineIniPath = Join-Path $gpoRoot "gpt.ini"
$machineStateBefore = [ordered]@{
    template = Get-FileState $machineTemplatePath
    gptIni = Get-FileState $machineIniPath
}
$process = Get-Process -Id $PID
$handleCountBefore = $process.HandleCount
$rows = [Collections.Generic.List[object]]::new()
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-security-options-native-read"
    runId = $artifactId
    startedAtUtc = [DateTime]::UtcNow.ToString("O")
    architecture = $Architecture
    assemblyPath = $AssemblyPath
    assembly = Get-TestedAssembly $AssemblyPath
    repeatsRequested = $RepeatReads
    repeatHandleCounts = @()
    machineGpoBefore = $machineStateBefore
    machineGpoAfter = $null
    rows = @()
    comparisons = @()
    failures = @()
    outcome = "failed"
}

function Add-Comparison {
    param([string]$Name, [object]$Expected, [object]$Actual, [bool]$Passed)
    $comparisons.Add([ordered]@{ name = $Name; expected = $Expected; actual = $Actual; passed = $Passed })
    if (-not $Passed) { $failures.Add("$Name comparison failed.") }
}

try {
    if (-not [IO.File]::Exists($AssemblyPath)) {
        throw "Build the shipping SecurityPolicy assembly before running this read-only check: $AssemblyPath"
    }
    $gpoAssemblyPath = Join-Path (Split-Path -Parent $AssemblyPath) "Bwc.Gpo.dll"
    if (-not [IO.File]::Exists($gpoAssemblyPath)) {
        $gpoAssemblyPath = Join-Path $repo "src\Bwc.Gpo\bin\ship\$Architecture\Release\net10.0-windows\Bwc.Gpo.dll"
    }
    if (-not [IO.File]::Exists($gpoAssemblyPath)) {
        throw "The Bwc.Gpo dependency was not found beside the provider assembly."
    }

    Add-Type -Path $gpoAssemblyPath
    Add-Type -Path $AssemblyPath
    $expected = Get-Content -LiteralPath $referenceInventoryPath -Raw | ConvertFrom-Json
    $settings = @([Bwc.SecurityPolicy.SecurityOptions.SecurityOptionsPolicyProvider]::SupportedSettings)
    Add-Comparison "catalog-row-count" 106 $settings.Count ($settings.Count -eq 106)
    Add-Comparison "reference-row-count" 106 @($expected.rows).Count (@($expected.rows).Count -eq 106)

    $token = [Threading.CancellationToken]::None
    $provider = [Bwc.SecurityPolicy.SecurityOptions.SecurityOptionsPolicyProvider]::new()
    $family = [Bwc.SecurityPolicy.SecurityPolicyFamily]::SecurityOptions
    $target = [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine
    $request = [Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($family, $target)
    $snapshot = $null
    for ($round = 1; $round -le $RepeatReads; $round++) {
        $snapshot = $provider.ReadAsync($request, $token).GetAwaiter().GetResult()
        $rowsThisRound = @($snapshot.Entries)
        $current = Get-Process -Id $PID
        $artifact.repeatHandleCounts += [ordered]@{
            round = $round
            handleCount = $current.HandleCount
            entryCount = $rowsThisRound.Count
        }
        if ($rowsThisRound.Count -ne 106) {
            $failures.Add("Read round $round returned $($rowsThisRound.Count) rows.")
        }
    }

    $actualRows = @($settings)
    $expectedRows = @($expected.rows)
    $catalogMatches = $settings.Count -eq $expectedRows.Count
    $registryCount = 0
    $systemAccessCount = 0
    for ($index = 0; $index -lt [Math]::Min($settings.Count, $expectedRows.Count); $index++) {
        $setting = $settings[$index]
        $reference = $expectedRows[$index]
        $section = [string]$setting.Section
        if ($section -eq "Registry Values") { $registryCount++ }
        if ($section -eq "System Access") { $systemAccessCount++ }
        $matches = ([string]$setting.Caption -ceq [string]$reference.caption) -and
            ($section -ceq [string]$reference.section) -and
            ([string]$setting.Key -ceq [string]$reference.key)
        if (-not $matches) {
            $catalogMatches = $false
            $failures.Add("Catalog row $($index + 1) differs from the captured oracle inventory.")
        }

        $outcome = $snapshot.Entries[$index]
        $entry = $outcome.Entry
        $nativeError = $null
        if ($null -ne $outcome.Error) {
            $nativeError = [ordered]@{
                operation = $outcome.Error.Operation
                kind = $outcome.Error.NativeErrorCode.Kind.ToString()
                code = $outcome.Error.NativeErrorCode.Code
                message = $outcome.Error.Message
            }
        }
        $rows.Add([ordered]@{
            order = $index + 1
            entryId = $setting.EntryId
            caption = $setting.Caption
            section = $section
            key = $setting.Key
            effectiveSource = $setting.EffectiveSource
            editorKind = $setting.EditorKind.ToString()
            storageKind = $setting.StorageKind
            displayUnit = $setting.DisplayUnit
            status = $outcome.Status.ToString()
            configuredStatus = if ($null -ne $entry) { $entry.Configured.Status.ToString() } else { $null }
            configured = if ($null -ne $entry) { Convert-PolicyValue $entry.Configured.Value } else { $null }
            effectiveAvailability = if ($null -ne $entry) { $entry.Effective.Availability.ToString() } else { $null }
            effective = if ($null -ne $entry) { Convert-PolicyValue $entry.Effective.Value } else { $null }
            nativeError = $nativeError
        })
    }

    Add-Comparison "captured-inventory-order" $true $catalogMatches $catalogMatches
    Add-Comparison "registry-values-count" 100 $registryCount ($registryCount -eq 100)
    Add-Comparison "system-access-count" 6 $systemAccessCount ($systemAccessCount -eq 6)

    if ($RequireReferenceNativeSources) {
        $find = {
            param([string]$Caption)
            $rows | Where-Object { $_.caption -ceq $Caption } | Select-Object -First 1
        }
        $nativeRegistryReaderSource = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

public static class SecurityOptionsReferenceRegistryReader
{
    private const uint RegistryTypeString = 1;

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(
        SafeRegistryHandle key,
        string valueName,
        IntPtr reserved,
        out uint valueType,
        [Out] byte[] data,
        ref uint dataSize);

    public static string ReadMachineString(string subKeyPath, string valueName, out uint valueType, out uint byteCount)
    {
        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default))
        using (RegistryKey key = baseKey.OpenSubKey(subKeyPath, writable: false))
        {
            if (key == null) throw new InvalidOperationException("The reference machine registry key is absent.");

            byteCount = 0;
            int status = RegQueryValueExW(key.Handle, valueName, IntPtr.Zero, out valueType, null, ref byteCount);
            if (status != 0) throw new Win32Exception(status, "The native registry string size query failed.");
            if (valueType != RegistryTypeString) throw new InvalidOperationException("The reference value is not REG_SZ.");
            if ((byteCount & 1) != 0 || byteCount > int.MaxValue) throw new InvalidOperationException("The reference REG_SZ has an invalid UTF-16 byte count.");

            byte[] data = new byte[(int)byteCount];
            if (byteCount != 0)
            {
                uint bytesRead = byteCount;
                status = RegQueryValueExW(key.Handle, valueName, IntPtr.Zero, out valueType, data, ref bytesRead);
                if (status != 0) throw new Win32Exception(status, "The native registry string read failed.");
                if (valueType != RegistryTypeString || (bytesRead & 1) != 0 || bytesRead > byteCount)
                    throw new InvalidOperationException("The reference REG_SZ changed or has an invalid UTF-16 byte count during read.");
                byteCount = bytesRead;
            }

            string value = Encoding.Unicode.GetString(data, 0, (int)byteCount);
            return value.TrimEnd('\0');
        }
    }
}
'@
        Add-Type -TypeDefinition $nativeRegistryReaderSource -Language CSharp
        $smb = & $find "Microsoft network server: Disconnect clients when logon hours expire"
        $dcomAccess = & $find "DCOM: Machine Access Restrictions in Security Descriptor Definition Language (SDDL) syntax"
        $dcomLaunch = & $find "DCOM: Machine Launch Restrictions in Security Descriptor Definition Language (SDDL) syntax"
        $legalNotice = & $find "Interactive logon: Message text for users attempting to log on"
        $legalCaption = & $find "Interactive logon: Message title for users attempting to log on"
        [uint32]$nativeNoticeType = 0
        [uint32]$nativeNoticeByteCount = 0
        [uint32]$nativeCaptionType = 0
        [uint32]$nativeCaptionByteCount = 0
        $nativeNoticeText = [SecurityOptionsReferenceRegistryReader]::ReadMachineString(
            "Software\Microsoft\Windows\CurrentVersion\Policies\System", "LegalNoticeText",
            [ref]$nativeNoticeType, [ref]$nativeNoticeByteCount)
        $nativeCaptionText = [SecurityOptionsReferenceRegistryReader]::ReadMachineString(
            "Software\Microsoft\Windows\CurrentVersion\Policies\System", "LegalNoticeCaption",
            [ref]$nativeCaptionType, [ref]$nativeCaptionByteCount)
        $legalNoticeTextMatches = $null -ne $legalNotice -and $legalNotice.effectiveAvailability -eq "Available" -and
            $legalNotice.effective.kind -eq "String" -and
            [string]::Equals([string]$nativeNoticeText, [string]$legalNotice.effective.value, [StringComparison]::Ordinal)
        $legalCaptionTextMatches = $null -ne $legalCaption -and $legalCaption.effectiveAvailability -eq "Available" -and
            $legalCaption.effective.kind -eq "String" -and
            [string]::Equals([string]$nativeCaptionText, [string]$legalCaption.effective.value, [StringComparison]::Ordinal)
        Add-Comparison "reference-smb-effective-boolean" "Available Boolean" "$($smb.effectiveAvailability) $($smb.effective.kind)" (
            $null -ne $smb -and $smb.effectiveAvailability -eq "Available" -and $smb.effective.kind -eq "Boolean")
        Add-Comparison "reference-dcom-access-descriptor" "Available String" "$($dcomAccess.effectiveAvailability) $($dcomAccess.effective.kind)" (
            $null -ne $dcomAccess -and $dcomAccess.effectiveAvailability -eq "Available" -and $dcomAccess.effective.kind -eq "String")
        Add-Comparison "reference-dcom-launch-descriptor" "Available String" "$($dcomLaunch.effectiveAvailability) $($dcomLaunch.effective.kind)" (
            $null -ne $dcomLaunch -and $dcomLaunch.effectiveAvailability -eq "Available" -and $dcomLaunch.effective.kind -eq "String")
        Add-Comparison "reference-legal-notice-effective-string" "Available String" "$($legalNotice.effectiveAvailability) $($legalNotice.effective.kind)" (
            $null -ne $legalNotice -and $legalNotice.effectiveAvailability -eq "Available" -and $legalNotice.effective.kind -eq "String")
        Add-Comparison "reference-legal-notice-text-exact-native-reg-sz" $nativeNoticeText $legalNotice.effective.value $legalNoticeTextMatches
        Add-Comparison "reference-legal-notice-caption-exact-native-reg-sz" $nativeCaptionText $legalCaption.effective.value $legalCaptionTextMatches
        Add-Comparison "reference-legal-notice-values-are-reg-sz" "1;1" "$nativeNoticeType;$nativeCaptionType" ($nativeNoticeType -eq 1 -and $nativeCaptionType -eq 1)
    }

    $handleCountAfter = (Get-Process -Id $PID).HandleCount
    $machineStateAfter = [ordered]@{
        template = Get-FileState $machineTemplatePath
        gptIni = Get-FileState $machineIniPath
    }
    $artifact.rows = $rows.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    $artifact.machineGpoAfter = $machineStateAfter
    $artifact.handleCountBefore = $handleCountBefore
    $artifact.handleCountAfter = $handleCountAfter
    $machineUnchanged = ($machineStateBefore.template.exists -eq $machineStateAfter.template.exists) -and
        ($machineStateBefore.template.sha256 -ceq $machineStateAfter.template.sha256) -and
        ($machineStateBefore.gptIni.exists -eq $machineStateAfter.gptIni.exists) -and
        ($machineStateBefore.gptIni.sha256 -ceq $machineStateAfter.gptIni.sha256)
    Add-Comparison "real-machine-gpo-unchanged" $true $machineUnchanged $machineUnchanged
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    $artifact.outcome = if ($failures.Count -eq 0) { "passed" } else { "failed" }
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.failures = $failures.ToArray()
}
finally {
    $artifact.finishedAtUtc = [DateTime]::UtcNow.ToString("O")
    $artifact.rows = $rows.ToArray()
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($artifact.outcome -ne "passed") { $artifact.outcome = "failed" }
    $json = $artifact | ConvertTo-Json -Depth 20
    Assert-NoReparsePath $repo $artifactPath
    [IO.File]::WriteAllText($artifactPath, $json, [Text.UTF8Encoding]::new($false))
    Assert-NoReparsePath $repo $artifactPath
}

Write-Host "Security Options native read: $($artifact.outcome) ($($rows.Count) rows, $($comparisons.Count) comparisons)"
Write-Host "Artifact: $artifactPath"
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Error $_ }
    exit 1
}
