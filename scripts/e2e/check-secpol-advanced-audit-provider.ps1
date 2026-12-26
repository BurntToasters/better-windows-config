[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$AssemblyPath,
    [string]$ArtifactRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")
$ScriptRepositoryRoot = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if (-not [IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this script."
}
$RepositoryRoot = $ScriptRepositoryRoot
$AllowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-advanced-audit-provider"))
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\E2E\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
}
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) { $ArtifactRoot = $AllowedArtifactRoot }
$resolvedAssemblyPath = [IO.Path]::GetFullPath($AssemblyPath)
$repositoryPrefix = $RepositoryRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedAssemblyPath.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedAssemblyPath) -ne "Bwc.SecurityPolicy.dll") {
    throw "AssemblyPath must name Bwc.SecurityPolicy.dll inside this repository."
}
$resolvedArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)
$artifactPrefix = $AllowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedArtifactRoot.Equals($AllowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay inside the repository's isolated advanced audit provider artifact folder."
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
$audit = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\Audit\audit.csv"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-advanced-audit-provider"
    runId = $runId
    assemblyPath = $resolvedAssemblyPath
    assembly = Get-TestedAssembly $AssemblyPath
    sandbox = [ordered]@{ runDataRoot = $runDataRoot; gpoRoot = $gpoRoot; backupRoot = $backupRoot; policyType = $null }
    catalog = $null
    configuredAndEffective = $null
    singleEntrySave = $null
    stale = $null
    rollback = $null
    denied = $null
    invalidNative = $null
    defaultWriter = $null
    readOnlyMachineObservation = $null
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

function Get-MachineGpoReadOnlyState {
    $realGpoRoot = [IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    return [ordered]@{
        auditCsv = Get-FileState (Join-Path $realGpoRoot "Machine\Microsoft\Windows NT\Audit\audit.csv")
        gptIni = Get-FileState (Join-Path $realGpoRoot "gpt.ini")
    }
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

function New-SandboxPolicy {
    [void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot "Machine\Microsoft\Windows NT\Audit"))
    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runDataRoot, $backupRoot)
    if ($policy.GetType().FullName -ne "Bwc.Gpo.Store.SandboxGpoStorePolicy") { throw "Fixture policy is not SandboxGpoStorePolicy." }
    Assert-ContainedSandbox $runDataRoot $gpoRoot
    Assert-NoReparseArtifactPath $RepositoryRoot $runDataRoot
    $policy.EnsureWriteAllowed($audit)
    $policy.EnsureWriteAllowed($gptPath)
    $header = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting,Setting Value"
    $foreignRow = "ARC,Future Policy,Retained Vendor Row,{11111111-2222-3333-4444-555555555555},,,opaque-value"
    [IO.File]::WriteAllText($audit, "$header`r`n$foreignRow`r`n", [Text.UTF8Encoding]::new($false))
    return $policy
}

function Read-AdvancedAuditCsv {
    $parser = [Microsoft.VisualBasic.FileIO.TextFieldParser]::new($audit)
    try {
        $parser.TextFieldType = [Microsoft.VisualBasic.FileIO.FieldType]::Delimited
        $parser.SetDelimiters(',')
        $parser.HasFieldsEnclosedInQuotes = $true
        $header = $parser.ReadFields()
        $rows = [Collections.Generic.List[object]]::new()
        while (-not $parser.EndOfData) {
            $fields = $parser.ReadFields()
            if ($null -ne $fields) { $rows.Add($fields) }
        }
        return [pscustomobject]@{ Header = $header; Rows = $rows.ToArray() }
    }
    finally {
        $parser.Dispose()
    }
}

function Get-AuditSettingRow {
    param($Csv, [string]$SettingName)
    $rows = @($Csv.Rows | Where-Object { $_.Length -eq 7 -and $_[2] -eq $SettingName })
    return [pscustomobject]@{
        Count = $rows.Count
        Fields = if ($rows.Count -eq 1) { $rows[0] } else { $null }
        Value = if ($rows.Count -eq 1) { $rows[0][6] } else { $null }
    }
}

function Get-AuditRowsExceptSetting {
    param($Csv, [string]$SettingName)
    return @($Csv.Rows | Where-Object { $_.Length -ne 7 -or $_[2] -ne $SettingName } | ForEach-Object { [string]::Join([char]0, [string[]]$_) })
}

function Test-StringRowsExact {
    param([string[]]$Before, [string[]]$After)
    return [string]::Join("`n", $Before) -ceq [string]::Join("`n", $After)
}

function New-ChangeSet {
    param([Bwc.SecurityPolicy.SecurityPolicyFamily]$Family, [string]$Revision, [object[]]$Changes)
    $changeType = [Bwc.SecurityPolicy.SecurityPolicyEntryChange]
    $array = [Array]::CreateInstance($changeType, $Changes.Count)
    for ($index = 0; $index -lt $Changes.Count; $index++) { $array[$index] = $Changes[$index] }
    $createRange = [System.Collections.Immutable.ImmutableArray].GetMethods([Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::Static) |
        Where-Object { $_.Name -eq "CreateRange" -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 } |
        Select-Object -First 1
    if ($null -eq $createRange) { throw "Could not create typed immutable security-policy changes." }
    $createRangeArguments = [object[]]::new(1)
    $createRangeArguments[0] = $array
    $immutable = $createRange.MakeGenericMethod($changeType).Invoke($null, $createRangeArguments)
    return [Bwc.SecurityPolicy.SecurityPolicyChangeSet]::new($Family, [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine, $Revision, $immutable)
}

function Invoke-Read {
    param($Provider, [Bwc.SecurityPolicy.SecurityPolicyFamily]$Family)
    $task = $Provider.ReadAsync([Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new($Family), [Threading.CancellationToken]::None)
    $task.Wait()
    return $task.Result
}

function Invoke-Apply {
    param($Provider, [Bwc.SecurityPolicy.SecurityPolicyChangeSet]$Changes)
    $task = $Provider.ApplyAsync($Changes, [Threading.CancellationToken]::None)
    $task.Wait()
    return $task.Result
}

function Get-Outcome {
    param($Snapshot, [string]$EntryId)
    return $Snapshot.Entries | Where-Object { $_.EntryId -eq $EntryId } | Select-Object -First 1
}

function Get-AclBytes {
    param([string]$Sddl)
    $descriptor = [System.Security.AccessControl.RawSecurityDescriptor]::new($Sddl)
    $acl = $descriptor.SystemAcl
    $bytes = [byte[]]::new($acl.BinaryLength)
    $acl.GetBinaryForm($bytes, 0)
    return ,$bytes
}

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) { throw "This sandbox check requires Windows." }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) { throw "This check requires PowerShell Core running on .NET 10 or later." }
    if (-not [IO.File]::Exists($resolvedAssemblyPath)) { throw "Build Bwc.SecurityPolicy with BwcFlavor=E2E before running this check: $resolvedAssemblyPath" }
    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    Add-Type -Path $resolvedAssemblyPath
    $gpoAssemblyPath = Join-Path ([IO.Path]::GetDirectoryName($resolvedAssemblyPath)) "Bwc.Gpo.dll"
    $fakeNativeSource = @'
#nullable enable
using System;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy.AdvancedAudit;

public sealed class E2EFakeAuditPolicyReader : IAdvancedAuditNativeReaderForE2E
{
    private readonly byte[] _fileAcl;
    private readonly byte[] _registryAcl;

    public E2EFakeAuditPolicyReader(byte[] fileAcl, byte[] registryAcl)
    {
        _fileAcl = fileAcl;
        _registryAcl = registryAcl;
    }

    public bool DenySystem { get; set; }
    public bool DenyFile { get; set; }
    public int UnknownIndex { get; set; } = -1;
    public int SystemQueryCount { get; private set; }
    public Guid[] LastSystemQuery { get; private set; } = Array.Empty<Guid>();

    public AdvancedAuditNativePolicyEntry[] QuerySystemPolicy(Guid[] subcategoryGuids)
    {
        SystemQueryCount++;
        LastSystemQuery = (Guid[])subcategoryGuids.Clone();
        if (DenySystem) throw new AdvancedAuditNativeWin32Exception(1314);
        var result = new AdvancedAuditNativePolicyEntry[subcategoryGuids.Length];
        for (var index = 0; index < result.Length; index++)
        {
            uint flags = (uint)(index % 5);
            if (index == UnknownIndex) flags = 8;
            result[index] = new AdvancedAuditNativePolicyEntry(subcategoryGuids[index], flags);
        }
        return result;
    }

    public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind)
    {
        if (kind == AdvancedAuditGlobalSaclKind.File && DenyFile) throw new AdvancedAuditNativeWin32Exception(5);
        return kind switch
        {
            AdvancedAuditGlobalSaclKind.File => (byte[])_fileAcl.Clone(),
            AdvancedAuditGlobalSaclKind.Registry => (byte[])_registryAcl.Clone(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }
}

public sealed class E2EThrowAfterAuditWriteObserver
{
    private bool _pending = true;

    public Action<GpoWriteEvent> Handler => Observe;

    private void Observe(GpoWriteEvent writeEvent)
    {
        if (_pending && writeEvent.Kind.ToString() == "FileWritten" && writeEvent.Path.EndsWith("audit.csv", StringComparison.OrdinalIgnoreCase))
        {
            _pending = false;
            throw new InvalidOperationException("Injected sandbox failure after audit.csv replacement.");
        }
    }
}
'@
    # PowerShell may run on a newer .NET than the assemblies were built for. That is a warning (CS1701), and
    # Add-Type would stop on it.
    Add-Type -TypeDefinition $fakeNativeSource -CompilerOptions '/nowarn:1701' -ReferencedAssemblies @($resolvedAssemblyPath, $gpoAssemblyPath)

    $machineBefore = Get-MachineGpoReadOnlyState
    $artifact.readOnlyMachineObservation = [ordered]@{ before = $machineBefore; after = $null }
    $assembly = [Reflection.Assembly]::LoadFrom($resolvedAssemblyPath)
    $metadata = $assembly.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq "System.Reflection.AssemblyMetadataAttribute" }
    $flavorMetadata = $metadata | Where-Object { $_.ConstructorArguments.Count -ge 2 -and $_.ConstructorArguments[0].Value -eq "BwcFlavor" } | Select-Object -First 1
    $flavor = if ($null -ne $flavorMetadata) { [string]$flavorMetadata.ConstructorArguments[1].Value } else { $null }
    Add-Comparison "assembly-is-e2e-flavor" "E2E" $flavor ($flavor -eq "E2E")

    $nativeType = $assembly.GetType("Bwc.SecurityPolicy.AdvancedAudit.WindowsAuditPolicyNativeReader", $false)
    $setterImports = @()
    if ($null -ne $nativeType) {
        $setterImports = @($nativeType.GetMethods([Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Public) |
            Where-Object { $_.Name -match "SetSystemPolicy|SetGlobalSacl" })
    }
    Add-Comparison "native-audit-setters-absent" 0 $setterImports.Count ($setterImports.Count -eq 0)

    $catalogReferencePath = Join-Path $RepositoryRoot "docs\parity\oracle\secpol\audit-subcategories.json"
    $reference = Get-Content -LiteralPath $catalogReferencePath -Raw | ConvertFrom-Json
    $systemKeys = [Bwc.Gpo.AuditPolicies.AdvancedAuditSettingKey]::SupportedSystemSettings
    $artifact.catalog = [ordered]@{ referencePath = $catalogReferencePath; referenceRows = $reference.rows.Count; providerRows = $systemKeys.Length; globalRows = 2; mappings = @() }
    $catalogPass = $systemKeys.Length -eq 60 -and $reference.rows.Count -eq 60
    foreach ($row in $reference.rows) {
        $match = $systemKeys | Where-Object { $_.SubcategoryGuid -eq $row.native.guid } | Select-Object -First 1
        $entryId = if ($null -ne $match) { [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetEntryId($row.native.guid) } else { "missing" }
        $caption = if ($null -ne $match) { [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetDisplayName($entryId) } else { "missing" }
        $group = if ($null -ne $match) { [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetGroupName($entryId) } else { "missing" }
        $expectedNativeName = if ($null -ne $match -and -not [string]::IsNullOrWhiteSpace($row.native.name)) { $row.native.name } elseif ($null -ne $match) { $match.DisplayName } else { $null }
        $nativeNameMatches = $null -ne $match -and $match.DisplayName -eq $expectedNativeName
        $passed = $null -ne $match -and $nativeNameMatches -and $caption -eq $row.classicCaption -and $group -eq $row.classicCategory
        $catalogPass = $catalogPass -and $passed
        $artifact.catalog.mappings += [ordered]@{ guid = $row.native.guid; entryId = $entryId; nativeCsvName = if ($null -ne $match) { $match.DisplayName } else { $null }; expectedNativeName = $expectedNativeName; alias = -not [string]::IsNullOrWhiteSpace($row.native.name); nativeNameMatches = $nativeNameMatches; caption = $caption; expectedCaption = $row.classicCaption; group = $group; expectedGroup = $row.classicCategory; passed = $passed }
    }
    Add-Comparison "all-60-captured-guid-caption-group-mappings" "60 matches" ("{0} matches" -f @($artifact.catalog.mappings | Where-Object passed).Count) $catalogPass
    $aliasMappings = @($artifact.catalog.mappings | Where-Object alias)
    $aliasesPass = $aliasMappings.Count -eq 3 -and @($aliasMappings | Where-Object { -not $_.nativeNameMatches -or $_.caption -ne $_.expectedCaption }).Count -eq 0
    $artifact.catalog.aliases = $aliasMappings
    Add-Comparison "all-three-native-name-aliases-retain-csv-name-and-classic-caption" 3 $aliasMappings.Count $aliasesPass
    $globalCatalogIds = (([Bwc.Gpo.AuditPolicies.AdvancedAuditSettingKey]::All | Where-Object { $_.Kind.ToString() -eq "GlobalSacl" } | ForEach-Object EntryId) -join ",")
    Add-Comparison "global-keys-are-separate" "FileGlobalSacl,RegistryGlobalSacl" $globalCatalogIds ($globalCatalogIds -eq "FileGlobalSacl,RegistryGlobalSacl")

    $fileAclBytes = Get-AclBytes "S:(AU;SA;FA;;;WD)"
    $registryAclBytes = Get-AclBytes "S:(AU;FA;0x12019f;;;SY)"
    $fakeNative = [E2EFakeAuditPolicyReader]::new($fileAclBytes, $registryAclBytes)
    $fakeNative.UnknownIndex = $systemKeys.Length - 1

    $policy = New-SandboxPolicy
    $artifact.sandbox.policyType = $policy.GetType().FullName
    $advancedProvider = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new($policy, $null, $fakeNative)
    $globalProvider = [Bwc.SecurityPolicy.GlobalObjectAccessAuditPolicyProvider]::new($policy, $null, $fakeNative)
    $advancedFamily = [Bwc.SecurityPolicy.SecurityPolicyFamily]::AdvancedAudit
    $globalFamily = [Bwc.SecurityPolicy.SecurityPolicyFamily]::GlobalObjectAccessAudit
    $emptySystemSnapshot = Invoke-Read $advancedProvider $advancedFamily
    $emptyGlobalSnapshot = Invoke-Read $globalProvider $globalFamily
    $systemChanges = [Collections.Generic.List[object]]::new()
    $expectedConfigured = @{}
    for ($i = 0; $i -lt $systemKeys.Length; $i++) {
        $key = $systemKeys[$i]
        $entryId = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetEntryId($key.SubcategoryGuid)
        $valueId = @("success", "none", "failure", "success-and-failure")[$i % 4]
        $expectedConfigured[$entryId] = $valueId
        $systemChanges.Add([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($entryId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new($valueId)))
    }
    $systemChangeSet = New-ChangeSet $advancedFamily $emptySystemSnapshot.Revision $systemChanges.ToArray()
    $firstSystemChange = $systemChangeSet.Changes[0]
    $artifact.systemChangeSet = [ordered]@{ family = $systemChangeSet.Family.ToString(); target = $systemChangeSet.Target.ToString(); count = $systemChangeSet.Changes.Length; firstType = $firstSystemChange.GetType().FullName; firstEntryId = $firstSystemChange.EntryId; firstValueType = if ($firstSystemChange -is [Bwc.SecurityPolicy.SecurityPolicySetValueChange]) { $firstSystemChange.Value.GetType().FullName } else { $null }; firstValueId = if ($firstSystemChange.Value -is [Bwc.SecurityPolicy.SecurityPolicyEnumValue]) { $firstSystemChange.Value.ValueId } else { $null }; recognized = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::IsPolicyEntry($firstSystemChange.EntryId) }
    $systemSeed = Invoke-Apply $advancedProvider $systemChangeSet
    $systemAfterSeed = Invoke-Read $advancedProvider $advancedFamily
    # The system policy save updates the shared audit.csv revision; read the global provider after it.
    $emptyGlobalSnapshot = Invoke-Read $globalProvider $globalFamily
    $fileSddl = "S:(AU;SA;FA;;;WD)"
    $registrySddl = "S:(AU;FA;0x12019f;;;SY)"
    $globalOps = [Collections.Generic.List[object]]::new()
    $globalBeforeFileSetCsv = Read-AdvancedAuditCsv
    $fileSet = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("global-object-access-audit.file", [Bwc.SecurityPolicy.SecurityPolicyStringValue]::new($fileSddl)))
    $fileSetResult = Invoke-Apply $globalProvider (New-ChangeSet $globalFamily $emptyGlobalSnapshot.Revision $fileSet)
    $afterFileSet = Invoke-Read $globalProvider $globalFamily
    $afterFileSetCsv = Read-AdvancedAuditCsv
    $fileSetRow = Get-AuditSettingRow $afterFileSetCsv "FileGlobalSacl"
    $registryAfterFileSet = Get-Outcome $afterFileSet "global-object-access-audit.registry"
    $fileSetNonTargetExact = Test-StringRowsExact (Get-AuditRowsExceptSetting $globalBeforeFileSetCsv "FileGlobalSacl") (Get-AuditRowsExceptSetting $afterFileSetCsv "FileGlobalSacl")
    $fileSetReadback = (Get-Outcome $afterFileSet "global-object-access-audit.file").Entry.Configured.Value.Value -eq $fileSddl -and
        $registryAfterFileSet.Entry.Configured.Status.ToString() -eq "NotConfigured" -and $fileSetRow.Count -eq 1 -and $fileSetRow.Value -eq $fileSddl
    $globalOps.Add([ordered]@{ operation = "set-file"; status = $fileSetResult.Status.ToString(); wrote = $fileSetResult.Wrote; readback = $fileSetReadback; nonTargetRowsExact = $fileSetNonTargetExact })

    $beforeRegistrySetCsv = $afterFileSetCsv
    $registrySet = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("global-object-access-audit.registry", [Bwc.SecurityPolicy.SecurityPolicyStringValue]::new($registrySddl)))
    $registrySetResult = Invoke-Apply $globalProvider (New-ChangeSet $globalFamily $afterFileSet.Revision $registrySet)
    $afterRegistrySet = Invoke-Read $globalProvider $globalFamily
    $afterRegistrySetCsv = Read-AdvancedAuditCsv
    $registrySetRow = Get-AuditSettingRow $afterRegistrySetCsv "RegistryGlobalSacl"
    $fileAfterRegistrySet = Get-Outcome $afterRegistrySet "global-object-access-audit.file"
    $registrySetNonTargetExact = Test-StringRowsExact (Get-AuditRowsExceptSetting $beforeRegistrySetCsv "RegistryGlobalSacl") (Get-AuditRowsExceptSetting $afterRegistrySetCsv "RegistryGlobalSacl")
    $registrySetReadback = (Get-Outcome $afterRegistrySet "global-object-access-audit.registry").Entry.Configured.Value.Value -eq $registrySddl -and
        $fileAfterRegistrySet.Entry.Configured.Value.Value -eq $fileSddl -and $registrySetRow.Count -eq 1 -and $registrySetRow.Value -eq $registrySddl
    $globalOps.Add([ordered]@{ operation = "set-registry"; status = $registrySetResult.Status.ToString(); wrote = $registrySetResult.Wrote; readback = $registrySetReadback; nonTargetRowsExact = $registrySetNonTargetExact })

    $beforeFileRemoveCsv = $afterRegistrySetCsv
    $fileRemove = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new("global-object-access-audit.file"))
    $fileRemoveResult = Invoke-Apply $globalProvider (New-ChangeSet $globalFamily $afterRegistrySet.Revision $fileRemove)
    $afterFileRemove = Invoke-Read $globalProvider $globalFamily
    $afterFileRemoveCsv = Read-AdvancedAuditCsv
    $registryAfterFileRemove = Get-Outcome $afterFileRemove "global-object-access-audit.registry"
    $fileRemoveNonTargetExact = Test-StringRowsExact (Get-AuditRowsExceptSetting $beforeFileRemoveCsv "FileGlobalSacl") (Get-AuditRowsExceptSetting $afterFileRemoveCsv "FileGlobalSacl")
    $fileRemoveReadback = (Get-Outcome $afterFileRemove "global-object-access-audit.file").Entry.Configured.Status.ToString() -eq "NotConfigured" -and
        $registryAfterFileRemove.Entry.Configured.Value.Value -eq $registrySddl -and (Get-AuditSettingRow $afterFileRemoveCsv "FileGlobalSacl").Count -eq 0
    $globalOps.Add([ordered]@{ operation = "remove-file"; status = $fileRemoveResult.Status.ToString(); wrote = $fileRemoveResult.Wrote; readback = $fileRemoveReadback; nonTargetRowsExact = $fileRemoveNonTargetExact })

    $beforeRegistryRemoveCsv = $afterFileRemoveCsv
    $registryRemove = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new("global-object-access-audit.registry"))
    $registryRemoveResult = Invoke-Apply $globalProvider (New-ChangeSet $globalFamily $afterFileRemove.Revision $registryRemove)
    $globalAfterSeed = Invoke-Read $globalProvider $globalFamily
    $afterRegistryRemoveCsv = Read-AdvancedAuditCsv
    $registryRemoveNonTargetExact = Test-StringRowsExact (Get-AuditRowsExceptSetting $beforeRegistryRemoveCsv "RegistryGlobalSacl") (Get-AuditRowsExceptSetting $afterRegistryRemoveCsv "RegistryGlobalSacl")
    $registryRemoveReadback = (Get-Outcome $globalAfterSeed "global-object-access-audit.registry").Entry.Configured.Status.ToString() -eq "NotConfigured" -and
        (Get-Outcome $globalAfterSeed "global-object-access-audit.file").Entry.Configured.Status.ToString() -eq "NotConfigured" -and
        (Get-AuditSettingRow $afterRegistryRemoveCsv "RegistryGlobalSacl").Count -eq 0
    $globalOps.Add([ordered]@{ operation = "remove-registry"; status = $registryRemoveResult.Status.ToString(); wrote = $registryRemoveResult.Wrote; readback = $registryRemoveReadback; nonTargetRowsExact = $registryRemoveNonTargetExact })
    $globalOpsPass = $globalOps.Count -eq 4 -and @($globalOps | Where-Object { $_.status -ne "Complete" -or -not $_.wrote -or -not $_.readback -or -not $_.nonTargetRowsExact }).Count -eq 0
    $artifact.globalObjectOperations = $globalOps
    Add-Comparison "global-file-and-registry-set-remove-roundtrip-preserves-other-csv-rows" 4 $globalOps.Count $globalOpsPass
    $systemAfterSeed = Invoke-Read $advancedProvider $advancedFamily
    $csvLines = [IO.File]::ReadAllLines($audit)
    $csvAliasRows = @()
    foreach ($aliasRow in $reference.rows | Where-Object { -not [string]::IsNullOrWhiteSpace($_.native.name) }) {
        $guidText = [string]$aliasRow.native.guid
        $csvMatches = @($csvLines | Where-Object {
            $columns = $_.Split(',')
            $columns.Length -ge 4 -and $columns[1] -eq "System" -and $columns[3] -eq $guidText
        })
        $columns = if ($csvMatches.Count -eq 1) { $csvMatches[0].Split(',') } else { @() }
        $nativeNamePreserved = $columns.Length -ge 3 -and $columns[2] -eq $aliasRow.native.name
        $csvAliasRows += [ordered]@{ guid = $guidText; csvName = if ($columns.Length -ge 3) { $columns[2] } else { $null }; nativeName = $aliasRow.native.name; classicCaption = $aliasRow.classicCaption; nativeNamePreserved = $nativeNamePreserved; captionIsDistinct = $aliasRow.classicCaption -ne $aliasRow.native.name; passed = $nativeNamePreserved -and $aliasRow.classicCaption -ne $aliasRow.native.name }
    }
    $artifact.catalog.csvAliases = $csvAliasRows
    $csvAliasesPass = $csvAliasRows.Count -eq 3 -and @($csvAliasRows | Where-Object { -not $_.passed }).Count -eq 0
    Add-Comparison "sandbox-csv-retains-native-names-separate-from-three-classic-caption-aliases" 3 $csvAliasRows.Count $csvAliasesPass
    $effectiveSystemPass = $systemAfterSeed.Entries.Length -eq 60 -and $systemAfterSeed.Entries.Where({ $_.Entry.Effective.Availability.ToString() -eq "Available" }).Count -eq 59
    $configuredSystemPass = $systemAfterSeed.Entries.Length -eq 60
    foreach ($entryId in $expectedConfigured.Keys) {
        $outcome = Get-Outcome $systemAfterSeed $entryId
        $configuredSystemPass = $configuredSystemPass -and $null -ne $outcome.Entry -and $outcome.Entry.Configured.Status.ToString() -eq "Configured" -and $outcome.Entry.Configured.Value.ValueId -eq $expectedConfigured[$entryId]
    }
    $fileEffective = Get-Outcome $globalAfterSeed "global-object-access-audit.file"
    $registryEffective = Get-Outcome $globalAfterSeed "global-object-access-audit.registry"
    $globalPass = $globalAfterSeed.Entries.Length -eq 2 -and
        $fileEffective.Entry.Effective.Value.Value -eq $fileSddl -and
        $registryEffective.Entry.Effective.Value.Value -eq $registrySddl -and
        $fileEffective.Entry.Configured.Status.ToString() -eq "NotConfigured" -and
        $registryEffective.Entry.Configured.Status.ToString() -eq "NotConfigured"
    $systemSample = $systemAfterSeed.Entries | Select-Object -First 1
    $globalSample = $globalAfterSeed.Entries | Select-Object -First 1
    $artifact.configuredAndEffective = [ordered]@{
        systemSeedStatus = $systemSeed.Status.ToString()
        systemSeedValidation = if ($null -ne $systemSeed.Validation) { @($systemSeed.Validation.Errors | ForEach-Object { "$($_.Code):$($_.EntryId)" }) } else { @() }
        globalSetRemovePass = $globalOpsPass
        globalSetRemoveStatuses = @($globalOps | ForEach-Object { "$($_.operation):$($_.status)" })
        systemEntries = $systemAfterSeed.Entries.Length
        globalEntries = $globalAfterSeed.Entries.Length
        nativeSystemQueryCount = $fakeNative.SystemQueryCount
        nativeSystemQueryGuids = @($fakeNative.LastSystemQuery | ForEach-Object { $_.ToString("B").ToUpperInvariant() })
        sampleSystem = [ordered]@{ status = $systemSample.Status.ToString(); configured = $systemSample.Entry.Configured.Status.ToString(); effective = $systemSample.Entry.Effective.Availability.ToString(); error = if ($null -ne $systemSample.Error) { "$($systemSample.Error.Operation):$($systemSample.Error.NativeErrorCode.Kind):$($systemSample.Error.NativeErrorCode.Code):$($systemSample.Error.InnerException.GetType().FullName):$($systemSample.Error.InnerException.Message)" } else { $null } }
        sampleGlobal = [ordered]@{ status = $globalSample.Status.ToString(); configured = $globalSample.Entry.Configured.Status.ToString(); effective = $globalSample.Entry.Effective.Availability.ToString(); error = if ($null -ne $globalSample.Error) { "$($globalSample.Error.Operation):$($globalSample.Error.NativeErrorCode.Kind):$($globalSample.Error.NativeErrorCode.Code):$($globalSample.Error.InnerException.GetType().FullName):$($globalSample.Error.InnerException.Message)" } else { $null } }
        fileSddl = $fileEffective.Entry.Effective.Value.Value
        registrySddl = $registryEffective.Entry.Effective.Value.Value
        unknownNativeFlagsEntry = $systemAfterSeed.Entries[-1].EntryId
        unknownNativeFlagsStatus = $systemAfterSeed.Entries[-1].Entry.Effective.Availability.ToString()
    }
    Add-Comparison "provider-reads-all-configured-system-rows" 60 $systemAfterSeed.Entries.Length ($configuredSystemPass -and $systemSeed.Status.ToString() -eq "Complete")
    Add-Comparison "native-query-uses-only-60-system-subcategory-guids" 60 $artifact.configuredAndEffective.nativeSystemQueryGuids.Count ($artifact.configuredAndEffective.nativeSystemQueryGuids.Count -eq 60 -and $artifact.configuredAndEffective.nativeSystemQueryGuids.Count -eq $systemKeys.Length)
    Add-Comparison "native-flags-map-without-coercion" "59 supported; last unknown" ("{0}; {1}" -f $effectiveSystemPass, $artifact.configuredAndEffective.unknownNativeFlagsStatus) ($effectiveSystemPass -and $artifact.configuredAndEffective.unknownNativeFlagsStatus -eq "Unknown")
    Add-Comparison "provider-reads-two-independent-global-sacls-after-removal" 2 $globalAfterSeed.Entries.Length $globalPass

    $baseline = @{}
    foreach ($entry in $systemAfterSeed.Entries) { $baseline[$entry.EntryId] = [ordered]@{ configured = $entry.Entry.Configured.Value.ValueId; effective = $entry.Entry.Effective.Value.ValueId; availability = $entry.Entry.Effective.Availability.ToString() } }
    $targetId = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetEntryId($systemKeys[0].SubcategoryGuid)
    $singleChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("none")))
    $beforeSingleAudit = Get-FileState $audit; $beforeSingleGpt = Get-FileState $gptPath
    $singleResult = Invoke-Apply $advancedProvider (New-ChangeSet $advancedFamily $systemAfterSeed.Revision $singleChange)
    $afterSingle = Invoke-Read $advancedProvider $advancedFamily
    $unrelatedExact = $true
    foreach ($entry in $afterSingle.Entries) {
        if ($entry.EntryId -eq $targetId) { continue }
        $previous = $baseline[$entry.EntryId]
        $unrelatedExact = $unrelatedExact -and $entry.Entry.Configured.Value.ValueId -eq $previous.configured -and
            $entry.Entry.Effective.Availability.ToString() -eq $previous.availability -and
            $entry.Entry.Effective.Value.ValueId -eq $previous.effective
    }
    $artifact.singleEntrySave = [ordered]@{ status = $singleResult.Status.ToString(); wrote = $singleResult.Wrote; targetEntryId = $targetId; auditBefore = $beforeSingleAudit; auditAfter = Get-FileState $audit; gptBefore = $beforeSingleGpt; gptAfter = Get-FileState $gptPath; unrelatedCatalogEntriesExact = $unrelatedExact }
    Add-Comparison "single-entry-save-completes-with-readback" "Complete" $singleResult.Status.ToString() ($singleResult.Status.ToString() -eq "Complete" -and $singleResult.Wrote -and (Get-Outcome $afterSingle $targetId).Entry.Configured.Value.ValueId -eq "none")
    Add-Comparison "single-entry-save-leaves-other-59-config-and-effective-rows-exact" $true $unrelatedExact $unrelatedExact

    $staleBaseline = Invoke-Read $advancedProvider $advancedFamily
    $secondProvider = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new($policy, $null, $fakeNative)
    $concurrentId = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetEntryId($systemKeys[1].SubcategoryGuid)
    $concurrentSnapshot = Invoke-Read $secondProvider $advancedFamily
    $concurrentChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($concurrentId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("failure")))
    $concurrentResult = Invoke-Apply $secondProvider (New-ChangeSet $advancedFamily $concurrentSnapshot.Revision $concurrentChange)
    $staleBefore = Get-FileState $audit
    $staleChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("success")))
    $staleResult = Invoke-Apply $advancedProvider (New-ChangeSet $advancedFamily $staleBaseline.Revision $staleChange)
    $artifact.stale = [ordered]@{ concurrentStatus = $concurrentResult.Status.ToString(); staleStatus = $staleResult.Status.ToString(); bytesPreserved = (Get-FileState $audit).sha256 -eq $staleBefore.sha256 }
    Add-Comparison "stale-provider-revision-refuses-after-other-editor-save" "StaleRevision" $staleResult.Status.ToString() ($concurrentResult.Status.ToString() -eq "Complete" -and $staleResult.Status.ToString() -eq "StaleRevision")
    Add-Comparison "stale-apply-does-not-write" $true $artifact.stale.bytesPreserved $artifact.stale.bytesPreserved

    $rollbackOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $rollbackObserver = [E2EThrowAfterAuditWriteObserver]::new()
    $rollbackOptions.WriteObserver = $rollbackObserver.Handler
    $rollbackProvider = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new($policy, $rollbackOptions, $fakeNative)
    $rollbackSnapshot = Invoke-Read $rollbackProvider $advancedFamily
    $rollbackAuditBefore = Get-FileState $audit; $rollbackGptBefore = Get-FileState $gptPath
    $rollbackChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("failure")))
    $rollbackResult = Invoke-Apply $rollbackProvider (New-ChangeSet $advancedFamily $rollbackSnapshot.Revision $rollbackChange)
    $rollbackAuditAfter = Get-FileState $audit; $rollbackGptAfter = Get-FileState $gptPath
    $rollbackExact = $rollbackAuditBefore.sha256 -eq $rollbackAuditAfter.sha256 -and $rollbackGptBefore.sha256 -eq $rollbackGptAfter.sha256
    $rollbackError = if ($null -ne $rollbackResult.Error) { "$($rollbackResult.Error.Operation):$($rollbackResult.Error.NativeErrorCode.Kind):$($rollbackResult.Error.NativeErrorCode.Code):$($rollbackResult.Error.Message):$($rollbackResult.Error.InnerException.GetType().FullName):$($rollbackResult.Error.InnerException.Message)" } else { $null }
    $artifact.rollback = [ordered]@{ status = $rollbackResult.Status.ToString(); wrote = $rollbackResult.Wrote; error = $rollbackError; auditBefore = $rollbackAuditBefore; auditAfter = $rollbackAuditAfter; gptBefore = $rollbackGptBefore; gptAfter = $rollbackGptAfter; exactRestoration = $rollbackExact }
    Add-Comparison "injected-provider-save-failure-is-not-reported-as-complete" "PartialFailure" $rollbackResult.Status.ToString() ($rollbackResult.Status.ToString() -eq "PartialFailure" -and $rollbackResult.Wrote)
    Add-Comparison "rollback-proves-full-gpo-file-pair-restoration" $true $rollbackExact $rollbackExact

    $deniedNative = [E2EFakeAuditPolicyReader]::new($fileAclBytes, $registryAclBytes)
    $deniedNative.DenySystem = $true
    $deniedNative.DenyFile = $true
    $deniedAdvanced = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new($policy, $null, $deniedNative)
    $deniedGlobal = [Bwc.SecurityPolicy.GlobalObjectAccessAuditPolicyProvider]::new($policy, $null, $deniedNative)
    $deniedAdvancedSnapshot = Invoke-Read $deniedAdvanced $advancedFamily
    $deniedGlobalSnapshot = Invoke-Read $deniedGlobal $globalFamily
    $deniedSystemOutcomes = @($deniedAdvancedSnapshot.Entries | Where-Object { $_.Entry.Effective.Availability.ToString() -eq "Denied" })
    $fileDenied = Get-Outcome $deniedGlobalSnapshot "global-object-access-audit.file"
    $registryAvailable = Get-Outcome $deniedGlobalSnapshot "global-object-access-audit.registry"
    $deniedCodes = @($deniedSystemOutcomes | ForEach-Object { $_.Error.NativeErrorCode.Code } | Select-Object -Unique)
    $artifact.denied = [ordered]@{ systemDeniedCount = $deniedSystemOutcomes.Count; systemErrorCodes = $deniedCodes; systemConfiguredStillAvailable = (@($deniedAdvancedSnapshot.Entries | Where-Object { $_.Entry.Configured.Status.ToString() -eq "Configured" }).Count -eq 60); fileStatus = $fileDenied.Status.ToString(); fileErrorCode = $fileDenied.Error.NativeErrorCode.Code; registryStatus = $registryAvailable.Status.ToString() }
    Add-Comparison "privilege-not-held-1314-is-preserved-for-effective-system-read" "1314" ($deniedCodes -join ",") ($deniedSystemOutcomes.Count -eq 60 -and $deniedCodes.Count -eq 1 -and $deniedCodes[0] -eq "1314" -and $artifact.denied.systemConfiguredStillAvailable)
    Add-Comparison "access-denied-5-is-per-global-entry-and-other-sacl-survives" "File denied 5; Registry available" ("{0} {1}; {2}" -f $artifact.denied.fileStatus, $artifact.denied.fileErrorCode, $artifact.denied.registryStatus) ($fileDenied.Status.ToString() -eq "Denied" -and $artifact.denied.fileErrorCode -eq "5" -and $registryAvailable.Entry.Effective.Availability.ToString() -eq "Available")

    $invalidNative = [E2EFakeAuditPolicyReader]::new($fileAclBytes, $registryAclBytes)
    $invalidNative.UnknownIndex = 5
    $invalidNativeProvider = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new($policy, $null, $invalidNative)
    $invalidNativeSnapshot = Invoke-Read $invalidNativeProvider $advancedFamily
    $invalidNativeEntryId = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::GetEntryId($systemKeys[5].SubcategoryGuid)
    $invalidNativeOutcome = Get-Outcome $invalidNativeSnapshot $invalidNativeEntryId
    $artifact.invalidNative = [ordered]@{ entryId = $invalidNativeEntryId; status = $invalidNativeOutcome.Entry.Effective.Availability.ToString(); nativeErrorCode = if ($null -ne $invalidNativeOutcome.Error) { $invalidNativeOutcome.Error.NativeErrorCode.Code } else { $null } }
    Add-Comparison "unknown-native-flag-combination-stays-unknown" "Unknown" $artifact.invalidNative.status ($artifact.invalidNative.status -eq "Unknown")

    $defaultAdvanced = [Bwc.SecurityPolicy.AdvancedAudit.AdvancedAuditPolicyProvider]::new()
    $defaultGlobal = [Bwc.SecurityPolicy.GlobalObjectAccessAuditPolicyProvider]::new()
    $defaultChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, [Bwc.SecurityPolicy.SecurityPolicyEnumValue]::new("success")))
    $defaultAdvancedResult = Invoke-Apply $defaultAdvanced (New-ChangeSet $advancedFamily "e2e-default-no-writer" $defaultChange)
    $defaultGlobalChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("global-object-access-audit.file", [Bwc.SecurityPolicy.SecurityPolicyStringValue]::new("S:(AU;SA;FA;;;WD)")))
    $defaultGlobalResult = Invoke-Apply $defaultGlobal (New-ChangeSet $globalFamily "e2e-default-no-writer" $defaultGlobalChange)
    $artifact.defaultWriter = [ordered]@{ advancedStatus = $defaultAdvancedResult.Status.ToString(); advancedWrote = $defaultAdvancedResult.Wrote; globalStatus = $defaultGlobalResult.Status.ToString(); globalWrote = $defaultGlobalResult.Wrote }
    Add-Comparison "default-e2e-provider-has-no-writer" "both refused, no write" $artifact.defaultWriter ($defaultAdvancedResult.Status.ToString() -eq "ValidationRefused" -and -not $defaultAdvancedResult.Wrote -and $defaultGlobalResult.Status.ToString() -eq "ValidationRefused" -and -not $defaultGlobalResult.Wrote)

    $machineAfter = Get-MachineGpoReadOnlyState
    $artifact.readOnlyMachineObservation.after = $machineAfter
    $machineUnchanged = $machineBefore.auditCsv.sha256 -eq $machineAfter.auditCsv.sha256 -and $machineBefore.auditCsv.exists -eq $machineAfter.auditCsv.exists -and $machineBefore.gptIni.sha256 -eq $machineAfter.gptIni.sha256 -and $machineBefore.gptIni.exists -eq $machineAfter.gptIni.exists
    Add-Comparison "real-local-gpo-audit-files-unchanged" $true $machineUnchanged $machineUnchanged

    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) { throw "One or more advanced audit provider E2E comparisons failed." }
    $artifact.outcome = "passed"
}
catch {
    $failures.Add($_.Exception.Message)
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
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
