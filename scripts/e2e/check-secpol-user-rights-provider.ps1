[CmdletBinding()]
param(
    [ValidateSet("Sandbox", "NativeReadOnly")]
    [string]$Mode = "Sandbox",
    [switch]$CompareReferenceVm,
    [string]$RepositoryRoot,
    [string]$AssemblyPath,
    [string]$ArtifactRoot
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "tested-assembly.ps1")
$ScriptRepositoryRoot = [IO.Path]::GetFullPath((Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path)
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) { $RepositoryRoot = $ScriptRepositoryRoot }
if (-not [IO.Path]::GetFullPath($RepositoryRoot).Equals($ScriptRepositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "RepositoryRoot must resolve to the repository containing this check."
}
$RepositoryRoot = $ScriptRepositoryRoot
$AllowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-user-rights-provider"))
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) { $ArtifactRoot = $AllowedArtifactRoot }
$resolvedArtifactRoot = [IO.Path]::GetFullPath($ArtifactRoot)
$artifactPrefix = $AllowedArtifactRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedArtifactRoot.Equals($AllowedArtifactRoot, [StringComparison]::OrdinalIgnoreCase) -and
    -not $resolvedArtifactRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactRoot must stay inside the isolated User Rights artifact folder."
}
$ArtifactRoot = $resolvedArtifactRoot

if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $flavor = if ($Mode -eq "Sandbox") { "E2E" } else { "ship" }
    if ($flavor -eq "E2E") {
        $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\E2E\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
    }
    else {
        $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\ship\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
    }
}
$resolvedAssemblyPath = [IO.Path]::GetFullPath($AssemblyPath)
$repositoryPrefix = $RepositoryRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedAssemblyPath.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedAssemblyPath) -ne "Bwc.SecurityPolicy.dll") {
    throw "AssemblyPath must name Bwc.SecurityPolicy.dll inside this repository."
}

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
$runRoot = Join-Path $ArtifactRoot $runId
$gpoRoot = Join-Path $runRoot "gpo"
$backupRoot = Join-Path $runRoot "backup"
$templatePath = Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"
$gptPath = Join-Path $gpoRoot "gpt.ini"
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-user-rights-provider"
    mode = $Mode
    runId = $runId
    assemblyPath = $resolvedAssemblyPath
    assembly = Get-TestedAssembly $AssemblyPath
    assemblyFlavor = $null
    sandbox = [ordered]@{ runRoot = $runRoot; gpoRoot = $gpoRoot; backupRoot = $backupRoot; policyType = $null }
    catalog = $null
    reads = $null
    edits = @()
    stale = $null
    invalid = $null
    rollback = $null
    defaultWriter = $null
    nativeReadOnly = $null
    machineState = $null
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
    $resolvedPath = [IO.Path]::GetFullPath($Path)
    $resolvedRunRoot = [IO.Path]::GetFullPath($runRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedPath.StartsWith($resolvedRunRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Assert-NoReparseArtifactPath $RepositoryRoot $resolvedPath
    }
    if (-not [IO.File]::Exists($Path)) { return [ordered]@{ exists = $false; sha256 = $null; bytesBase64 = $null } }
    $bytes = [IO.File]::ReadAllBytes($Path)
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { $digest = $hasher.ComputeHash($bytes) } finally { $hasher.Dispose() }
    return [ordered]@{ exists = $true; sha256 = [BitConverter]::ToString($digest).Replace("-", ""); bytesBase64 = [Convert]::ToBase64String($bytes) }
}

function Get-MachinePolicyState {
    $root = [IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    return [ordered]@{
        template = Get-FileState (Join-Path $root "Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf")
        gptIni = Get-FileState (Join-Path $root "gpt.ini")
    }
}

function Assert-ContainedSandbox {
    $resolvedRun = [IO.Path]::GetFullPath($runRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $resolvedGpo = [IO.Path]::GetFullPath($gpoRoot)
    if (-not $resolvedGpo.StartsWith($resolvedRun, [StringComparison]::OrdinalIgnoreCase)) { throw "The fixture GPO root is outside its unique run root." }
    $systemRoot = [IO.Path]::GetFullPath((Join-Path $env:WINDIR "System32\GroupPolicy"))
    $systemPrefix = $systemRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($resolvedGpo.Equals($systemRoot, [StringComparison]::OrdinalIgnoreCase) -or $resolvedGpo.StartsWith($systemPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "The fixture resolved inside the real Group Policy root." }
}

function New-SandboxPolicy {
    Assert-ContainedSandbox
    Assert-NoReparseArtifactPath $RepositoryRoot $runRoot
    $policy = [Bwc.Gpo.Store.SandboxGpoStorePolicy]::new($gpoRoot, $runRoot, $backupRoot)
    if ($policy.GetType().FullName -ne "Bwc.Gpo.Store.SandboxGpoStorePolicy") { throw "Fixture policy is not SandboxGpoStorePolicy." }
    Assert-ContainedSandbox
    Assert-NoReparseArtifactPath $RepositoryRoot $runRoot
    $policy.EnsureWriteAllowed($templatePath)
    $policy.EnsureWriteAllowed($gptPath)
    [void][IO.Directory]::CreateDirectory((Join-Path $gpoRoot "Machine\Microsoft\Windows NT\SecEdit"))
    Assert-NoReparseArtifactPath $RepositoryRoot $runRoot
    return $policy
}

function New-ChangeSet {
    param([Bwc.SecurityPolicy.SecurityPolicyFamily]$Family, [string]$Revision, [object[]]$Changes)
    $changeType = [Bwc.SecurityPolicy.SecurityPolicyEntryChange]
    $typed = [Array]::CreateInstance($changeType, $Changes.Count)
    for ($index = 0; $index -lt $Changes.Count; $index++) { $typed[$index] = $Changes[$index] }
    $createRange = [System.Collections.Immutable.ImmutableArray].GetMethods([Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::Static) |
        Where-Object { $_.Name -eq "CreateRange" -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 } |
        Select-Object -First 1
    $createRangeArguments = [object[]]::new(1)
    $createRangeArguments[0] = $typed
    $immutable = $createRange.MakeGenericMethod($changeType).Invoke($null, $createRangeArguments)
    return [Bwc.SecurityPolicy.SecurityPolicyChangeSet]::new($Family, [Bwc.SecurityPolicy.SecurityPolicyTarget]::LocalMachine, $Revision, $immutable)
}

function New-PrincipalListValue {
    param([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]$Principals)
    $principalType = [Bwc.SecurityPolicy.SecurityPolicyPrincipal]
    $typed = [Array]::CreateInstance($principalType, $Principals.Length)
    for ($index = 0; $index -lt $Principals.Length; $index++) { $typed[$index] = $Principals[$index] }
    $createRange = [System.Collections.Immutable.ImmutableArray].GetMethods([Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::Static) |
        Where-Object { $_.Name -eq "CreateRange" -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 } |
        Select-Object -First 1
    $createRangeArguments = [object[]]::new(1)
    $createRangeArguments[0] = $typed
    $immutable = $createRange.MakeGenericMethod($principalType).Invoke($null, $createRangeArguments)
    return [Bwc.SecurityPolicy.SecurityPolicyPrincipalListValue]::new($immutable)
}

function Invoke-Read {
    param($Provider)
    $task = $Provider.ReadAsync([Bwc.SecurityPolicy.SecurityPolicyReadRequest]::new([Bwc.SecurityPolicy.SecurityPolicyFamily]::UserRights), [Threading.CancellationToken]::None)
    $task.Wait()
    return $task.Result
}

function Invoke-Apply {
    param($Provider, [Bwc.SecurityPolicy.SecurityPolicyChangeSet]$Changes, [Threading.CancellationToken]$Token = [Threading.CancellationToken]::None)
    $task = $Provider.ApplyAsync($Changes, $Token)
    $task.Wait()
    return $task.Result
}

function Get-Outcome {
    param($Snapshot, [string]$EntryId)
    return $Snapshot.Entries | Where-Object { $_.EntryId -eq $EntryId } | Select-Object -First 1
}

function Get-PrincipalSids {
    param($Outcome, [string]$Source)
    if ($Source -eq "configured") { $value = $Outcome.Entry.Configured.Value }
    else { $value = $Outcome.Entry.Effective.Value }
    if ($null -eq $value) { return @() }
    return @($value.Principals | ForEach-Object Sid)
}

function Complete-Artifact {
    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    $artifact.completedAtUtc = [DateTime]::UtcNow.ToString("O")
    $artifact.outcome = if ($failures.Count -eq 0) { "passed" } else { "failed" }
    Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath
    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath
    $artifact | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $artifactPath -Encoding utf8
    Assert-NoReparseArtifactPath $RepositoryRoot $artifactPath
    Write-Output "Outcome: $($artifact.outcome)"
    Write-Output "Artifact: $artifactPath"
}

try {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) { throw "This check requires Windows." }
    if (-not [IO.File]::Exists($resolvedAssemblyPath)) { throw "Build the requested Security Policy assembly first: $resolvedAssemblyPath" }

    $machineBefore = Get-MachinePolicyState
    $assembly = [Reflection.Assembly]::LoadFrom($resolvedAssemblyPath)
    $metadata = $assembly.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq "System.Reflection.AssemblyMetadataAttribute" }
    $flavorMetadata = $metadata | Where-Object { $_.ConstructorArguments.Count -ge 2 -and $_.ConstructorArguments[0].Value -eq "BwcFlavor" } | Select-Object -First 1
    if ($null -eq $flavorMetadata) { throw "The assembly has no explicit BwcFlavor metadata; it cannot count as ship or E2E proof." }
    $assemblyFlavor = [string]$flavorMetadata.ConstructorArguments[1].Value
    if ($assemblyFlavor -notin @("ship", "E2E")) { throw "Unrecognized BwcFlavor metadata '$assemblyFlavor'." }
    $artifact.assemblyFlavor = $assemblyFlavor

    if ($Mode -eq "NativeReadOnly") {
        if ($assemblyFlavor -ne "ship") { throw "NativeReadOnly mode requires the shipping assembly." }
        Add-Type -Path $resolvedAssemblyPath
        $provider = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::new()
        $snapshot = Invoke-Read $provider
        $catalogPath = Join-Path $RepositoryRoot "docs\parity\oracle\secpol\user-rights.json"
        Assert-NoReparseArtifactPath $RepositoryRoot $catalogPath
        $catalog = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
        $allRights = @($catalog.matches)
        $allRowsPresent = $snapshot.Entries.Length -eq $allRights.Count -and $allRights.Count -eq 45
        $expectedOrderedIds = @($allRights | ForEach-Object {
            [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetEntryId([string]$_.id)
        })
        $readRows = foreach ($right in $allRights) {
            $id = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetEntryId($right.id)
            $actual = Get-Outcome $snapshot $id
            $code = if ($null -ne $actual.Error) { $actual.Error.NativeErrorCode.Code } else { $null }
            $allRowsPresent = $allRowsPresent -and $actual.EntryId -eq $id
            [ordered]@{ right = $right.id; entryId = $id; status = $actual.Status.ToString(); effective = $actual.Entry.Effective.Availability.ToString(); configured = $actual.Entry.Configured.Status.ToString(); win32 = $code; ntStatus = if ($null -ne $actual.Error.InnerException) { $actual.Error.InnerException.Message } else { $null } }
        }
        $actualOrderedIds = @($snapshot.Entries | ForEach-Object { [string]$_.EntryId })
        $expectedOrderedText = [string]::Join("`n", $expectedOrderedIds)
        $actualOrderedText = [string]::Join("`n", $actualOrderedIds)
        $orderMatches = $allRights.Count -eq 45 -and $expectedOrderedIds.Count -eq 45 -and $actualOrderedIds.Count -eq 45 -and
            [string]::Equals($expectedOrderedText, $actualOrderedText, [StringComparison]::Ordinal)
        $machineAfter = Get-MachinePolicyState
        $artifact.nativeReadOnly = [ordered]@{ catalogPath = $catalogPath; expectedOrderedEntryIds = $expectedOrderedIds; actualOrderedEntryIds = $actualOrderedIds; orderedRowsMatchParityCatalog = $orderMatches; count = $snapshot.Entries.Length; rights = $readRows; referenceVmComparisonRequested = [bool]$CompareReferenceVm; machinePolicyUnchanged = $machineBefore.template.sha256 -eq $machineAfter.template.sha256 -and $machineBefore.gptIni.sha256 -eq $machineAfter.gptIni.sha256 }
        Add-Comparison "ship-native-read-returns-all-45-catalog-rows" 45 $snapshot.Entries.Length $allRowsPresent
        Add-Comparison "ship-native-read-matches-ordered-parity-catalog" $expectedOrderedIds $actualOrderedIds $orderMatches
        if ($CompareReferenceVm) {
            $inventoryRelativePath = [string]$catalog.inventory
            if ([string]::IsNullOrWhiteSpace($inventoryRelativePath) -or [IO.Path]::IsPathRooted($inventoryRelativePath)) {
                throw "The parity catalog must specify a repository-relative native inventory path."
            }
            $inventoryPath = Join-Path $RepositoryRoot $inventoryRelativePath
            Assert-NoReparseArtifactPath $RepositoryRoot $inventoryPath
            if (-not [IO.File]::Exists($inventoryPath)) { throw "Reference VM comparison requires the captured User Rights inventory: $inventoryPath" }
            $inventory = Get-Content -LiteralPath $inventoryPath -Raw | ConvertFrom-Json
            $capturedNodes = @($inventory.nodes | Where-Object { $_.pathLabel -ceq "Security Settings > Local Policies > User Rights Assignment" })
            $capturedRows = @()
            $inventorySequenceValid = $capturedNodes.Count -eq 1
            if ($inventorySequenceValid) {
                $capturedNode = $capturedNodes[0]
                $inventorySequenceValid = $capturedNode.resultLists.status -eq "captured" -and
                    -not $capturedNode.resultLists.truncated -and $capturedNode.resultLists.lists.Count -eq 1
                if ($inventorySequenceValid) {
                    $capturedList = $capturedNode.resultLists.lists[0]
                    $capturedRows = @($capturedList.rows)
                    $inventorySequenceValid = -not $capturedList.truncated -and $capturedRows.Count -eq 45
                }
            }
            $capturedNames = @($capturedRows | ForEach-Object { [string]$_.name })
            $catalogNames = @($allRights | ForEach-Object { [string]$_.caption })
            $catalogNamesText = [string]::Join("`n", $catalogNames)
            $capturedNamesText = [string]::Join("`n", $capturedNames)
            $inventoryNamesMatchCatalog = $inventorySequenceValid -and
                [string]::Equals($catalogNamesText, $capturedNamesText, [StringComparison]::Ordinal)
            $catalogByCaption = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
            foreach ($right in $allRights) { $catalogByCaption.Add([string]$right.caption, $right) }
            $capturedOrderedIds = [Collections.Generic.List[string]]::new()
            foreach ($row in $capturedRows) {
                $caption = [string]$row.name
                if (-not $catalogByCaption.ContainsKey($caption)) {
                    $inventorySequenceValid = $false
                    continue
                }
                $right = $catalogByCaption[$caption]
                $capturedOrderedIds.Add([Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetEntryId([string]$right.id))
            }
            $capturedOrderedText = [string]::Join("`n", $capturedOrderedIds.ToArray())
            $capturedOrderMatchesActual = $inventorySequenceValid -and $inventoryNamesMatchCatalog -and
                $capturedOrderedIds.Count -eq 45 -and $actualOrderedIds.Count -eq 45 -and
                [string]::Equals($capturedOrderedText, $actualOrderedText, [StringComparison]::Ordinal)
            $artifact.nativeReadOnly.capturedInventory = [ordered]@{ path = $inventoryPath; rowCount = $capturedRows.Count; rowNames = $capturedNames; namesMatchParityCatalog = $inventoryNamesMatchCatalog; expectedOrderedEntryIds = $capturedOrderedIds.ToArray(); orderMatchesActualProvider = $capturedOrderMatchesActual }
            Add-Comparison "captured-user-rights-inventory-matches-ordered-parity-catalog" $catalogNames $capturedNames $inventoryNamesMatchCatalog
            Add-Comparison "ship-native-read-matches-captured-user-rights-row-order" $capturedOrderedIds.ToArray() $actualOrderedIds $capturedOrderMatchesActual
            $referencePath = Join-Path $RepositoryRoot "artifacts\oracle\secpol\reference\lsa-effective-right-counts-20261203T095412Z.json"
            if (-not [IO.File]::Exists($referencePath)) { throw "Reference VM comparison requires the dated local artifact: $referencePath" }
            Assert-NoReparseArtifactPath $RepositoryRoot $referencePath
            $reference = Get-Content -LiteralPath $referencePath -Raw | ConvertFrom-Json
            $referenceRows = @($reference.enumerations)
            $referencePass = $referenceRows.Count -eq $allRights.Count
            foreach ($row in $referenceRows) {
                $id = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetEntryId($row.right)
                $actual = Get-Outcome $snapshot $id
                $code = if ($null -ne $actual.Error) { $actual.Error.NativeErrorCode.Code } else { $null }
                $referencePass = $referencePass -and $actual.Status.ToString() -eq "Denied" -and $code -eq [string]$row.win32
            }
            $artifact.nativeReadOnly.referenceVm = [ordered]@{ referencePath = $referencePath; comparedRows = $referenceRows.Count; exactMatch = $referencePass }
            Add-Comparison "native-read-matches-explicit-reference-vm-observation" 45 $referenceRows.Count $referencePass
        }
        Add-Comparison "native-read-only-mode-left-machine-policy-unchanged" $true $artifact.nativeReadOnly.machinePolicyUnchanged $artifact.nativeReadOnly.machinePolicyUnchanged
        $artifact.machineState = [ordered]@{ before = $machineBefore; after = $machineAfter }
        if ($failures.Count -gt 0) { exit 1 }
        exit 0
    }

    if ($assemblyFlavor -ne "E2E") { throw "Sandbox mode requires the BwcFlavor=E2E assembly." }
    Add-Type -Path $resolvedAssemblyPath
    $gpoAssemblyPath = Join-Path ([IO.Path]::GetDirectoryName($resolvedAssemblyPath)) "Bwc.Gpo.dll"
    Add-Type -Path $gpoAssemblyPath
    $referencePackRoot = Join-Path $env:ProgramFiles "dotnet\packs\Microsoft.NETCore.App.Ref"
    $referencePack = Get-ChildItem -LiteralPath $referencePackRoot -Directory |
        Where-Object { $_.Name -match '^10\.0\.' } |
        Sort-Object { [version]$_.Name } |
        Select-Object -Last 1
    if ($null -eq $referencePack) { throw "The .NET 10 reference pack is required to compile the isolated fake reader." }
    $frameworkReferenceRoot = Join-Path $referencePack.FullName "ref\net10.0"
    if (-not [IO.Directory]::Exists($frameworkReferenceRoot)) { throw "The .NET 10 reference assemblies are missing: $frameworkReferenceRoot" }
    $frameworkReferences = @(Get-ChildItem -LiteralPath $frameworkReferenceRoot -Filter "*.dll" | ForEach-Object FullName)
    $fakeReaderSource = @'
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Bwc.SecurityPolicy.UserRights;

public sealed class E2EFakeUserRightsReader : IUserRightsNativeReaderForE2E
{
    private readonly Dictionary<string, UserRightsNativeEnumerationResult> _results = new(StringComparer.Ordinal);
    public int QueryCount { get; private set; }
    public string[] QueriedRightNames { get; private set; } = Array.Empty<string>();
    private readonly List<string> _queried = new();

    public void Set(string right, uint ntStatus, uint win32Error, string[] sids, string?[] displayNames)
    {
        if (sids.Length != displayNames.Length) throw new ArgumentException("SID and display-name counts differ.");
        var accounts = ImmutableArray.CreateBuilder<UserRightsNativeAccount>(sids.Length);
        for (var index = 0; index < sids.Length; index++) accounts.Add(new UserRightsNativeAccount(sids[index], displayNames[index]));
        _results[right] = new UserRightsNativeEnumerationResult(ntStatus, win32Error, accounts.ToImmutable());
    }

    public UserRightsNativeEnumerationResult EnumerateAccountsWithUserRight(string rightName)
    {
        QueryCount++;
        _queried.Add(rightName);
        return _results.TryGetValue(rightName, out var result)
            ? result
            : new UserRightsNativeEnumerationResult(0x8000001A, 259, ImmutableArray<UserRightsNativeAccount>.Empty);
    }

    public void CompleteQueries() => QueriedRightNames = _queried.ToArray();
}

public sealed class E2EThrowAfterTemplateWriteObserver
{
    private bool _pending = true;
    public Action<Bwc.Gpo.Store.GpoWriteEvent> Handler => Observe;
    private void Observe(Bwc.Gpo.Store.GpoWriteEvent writeEvent)
    {
        if (_pending && writeEvent.Kind.ToString() == "FileWritten" && writeEvent.Path.EndsWith("GptTmpl.inf", StringComparison.OrdinalIgnoreCase))
        {
            _pending = false;
            throw new InvalidOperationException("Injected sandbox failure after GptTmpl.inf replacement.");
        }
    }
}
'@
    # PowerShell may run on a newer .NET than the assemblies were built for. That is a warning (CS1701), and
    # Add-Type would stop on it.
    Add-Type -TypeDefinition $fakeReaderSource -CompilerOptions '/nowarn:1701' -ReferencedAssemblies (@($resolvedAssemblyPath, $gpoAssemblyPath) + $frameworkReferences)
    $policy = New-SandboxPolicy
    $artifact.sandbox.policyType = $policy.GetType().FullName
    $rightsReferencePath = Join-Path $RepositoryRoot "docs\parity\oracle\secpol\user-rights.json"
    Assert-NoReparseArtifactPath $RepositoryRoot $rightsReferencePath
    $rightsReference = Get-Content -LiteralPath $rightsReferencePath -Raw | ConvertFrom-Json
    $expectedRights = @($rightsReference.matches)
    $catalogPass = $expectedRights.Count -eq 45
    foreach ($right in $expectedRights) {
        $entryId = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetEntryId($right.id)
        $valid = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::IsPolicyEntry($entryId) -and
            [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetRightName($entryId) -eq $right.id -and
            [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::GetDisplayName($entryId) -eq $right.caption
        $catalogPass = $catalogPass -and $valid
        $artifact.catalog += @([ordered]@{ id = $right.id; entryId = $entryId; caption = $right.caption; passed = $valid })
    }
    Add-Comparison "all-45-captured-right-ids-and-captions-map" 45 $expectedRights.Count $catalogPass

    $store = [Bwc.Gpo.SecurityTemplates.SecurityTemplateStore]::new($policy)
    $storeSnapshot = $store.Read()
    $seed = [Collections.Generic.List[Bwc.Gpo.SecurityTemplates.SecurityTemplateChange]]::new()
    $sidA = "S-1-5-21-111111111-222222222-333333333-1001"
    $sidB = "S-1-5-21-111111111-222222222-333333333-1002"
    $sidNew = "S-1-5-21-111111111-222222222-333333333-3001"
    $explicitEmptyRight = "SeCreatePermanentPrivilege"
    $explicitEmptySource = "defltbase.inf:[Privilege Rights], line 181 (empty-privilege-rights-20261203T111701Z.json)"
    for ($index = 0; $index -lt 33; $index++) {
        $right = [string]$expectedRights[$index].id
        $key = [Bwc.Gpo.SecurityTemplates.SecurityTemplateSettingKey]::PrivilegeRight($right)
        if ($index -eq 1) {
            $principals = [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal[]]@(
                [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal]::UnresolvedName("LegacyUser"),
                [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal]::Sid("S-1-5-32-544"))
        }
        elseif ($right -eq $explicitEmptyRight) {
            $principals = [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal[]]@()
        }
        else {
            $sid = if ($index -eq 0) { $sidA } else { "S-1-5-32-544" }
            $principals = [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal[]]@([Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipal]::Sid($sid))
        }
        $seed.Add([Bwc.Gpo.SecurityTemplates.SecurityTemplateSetValueChange]::new($key, [Bwc.Gpo.SecurityTemplates.SecurityTemplatePrincipalListValue]::new($principals)))
    }
    $seedResult = $store.Apply([Bwc.Gpo.SecurityTemplates.SecurityTemplateChangeSet]::new($storeSnapshot.Revision, $seed.ToArray()))
    $fake = [E2EFakeUserRightsReader]::new()
    $fake.Set([string]$expectedRights[0].id, 0, 0, [string[]]@($sidA, $sidB), [string[]]@("Same display label", "Same display label"))
    $fake.Set([string]$expectedRights[1].id, 0, 0, [string[]]@("S-1-5-21-999999999-888888888-777777777-9999"), [string[]]@($null))
    $fake.Set([string]$expectedRights[3].id, [Convert]::ToUInt32("C0000022", 16), 5, [string[]]@(), [string[]]@())
    $fake.Set([string]$expectedRights[4].id, [Convert]::ToUInt32("C0000061", 16), 1314, [string[]]@(), [string[]]@())
    $fake.Set([string]$expectedRights[5].id, 0, 0, [string[]]@("S-1-5-18"), [string[]]@("NT AUTHORITY\SYSTEM"))
    $provider = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::new($policy, $null, $fake)
    $family = [Bwc.SecurityPolicy.SecurityPolicyFamily]::UserRights
    $initial = Invoke-Read $provider
    $fake.CompleteQueries()
    $expectedQueryNames = @($expectedRights | ForEach-Object id)
    $queriesMatch = $fake.QueryCount -eq 45 -and (@($fake.QueriedRightNames | Sort-Object) -join "|") -eq (@($expectedQueryNames | Sort-Object) -join "|")
    $systemEntries = $initial.Entries.Length -eq 45
    $configuredCount = @($initial.Entries | Where-Object { $_.Entry.Configured.Status.ToString() -eq "Configured" }).Count
    $right0 = Get-Outcome $initial "user-rights:$($expectedRights[0].id)"
    $right1 = Get-Outcome $initial "user-rights:$($expectedRights[1].id)"
    $right2 = Get-Outcome $initial "user-rights:$($expectedRights[2].id)"
    $right3 = Get-Outcome $initial "user-rights:$($expectedRights[3].id)"
    $right4 = Get-Outcome $initial "user-rights:$($expectedRights[4].id)"
    $rightEmpty = Get-Outcome $initial "user-rights:$explicitEmptyRight"
    $effectiveEmptyPass = $right2.Entry.Effective.Availability.ToString() -eq "Available" -and $right2.Entry.Effective.Value.Principals.Length -eq 0
    $unresolvedSid = Get-Outcome $initial "user-rights:$($expectedRights[1].id)"
    $unresolvedSidPass = $unresolvedSid.Entry.Effective.Value.Principals.Length -eq 1 -and
        $unresolvedSid.Entry.Effective.Value.Principals[0].Sid -eq "S-1-5-21-999999999-888888888-777777777-9999" -and
        $unresolvedSid.Entry.Effective.Value.Principals[0].DisplayName -eq $null
    $sameNamePass = $right0.Entry.Effective.Value.Principals.Length -eq 2 -and
        $right0.Entry.Effective.Value.Principals[0].Sid -ne $right0.Entry.Effective.Value.Principals[1].Sid -and
        $right0.Entry.Effective.Value.Principals[0].DisplayName -eq $right0.Entry.Effective.Value.Principals[1].DisplayName
    $unresolvedNamePass = $right1.Entry.Configured.Value.Principals.Length -eq 2 -and
        $right1.Entry.Configured.Value.Principals[0].UnresolvedName -eq "LegacyUser" -and $right1.Status.ToString() -eq "Unsupported"
    $mixedNameSidPass = $unresolvedNamePass -and
        $right1.Entry.Configured.Value.Principals[1].Sid -eq "S-1-5-32-544"
    $configuredEmptyPass = $rightEmpty.Entry.Configured.Status.ToString() -eq "Configured" -and
        $rightEmpty.Entry.Configured.Value.Principals.Length -eq 0
    $artifact.reads = [ordered]@{
        seedStatus = $seedResult.Status.ToString()
        totalRows = $initial.Entries.Length
        configuredRows = $configuredCount
        queriedRights = $fake.QueryCount
        queryNamesExact = $queriesMatch
        knownEmptyStatus = $right2.Entry.Effective.Availability.ToString()
        knownEmptyCount = $right2.Entry.Effective.Value.Principals.Length
        accessDenied = [ordered]@{ status = $right3.Entry.Effective.Availability.ToString(); code = $right3.Error.NativeErrorCode.Code }
        privilegeNotHeld = [ordered]@{ status = $right4.Entry.Effective.Availability.ToString(); code = $right4.Error.NativeErrorCode.Code }
        sameDisplayNameSidsRemainDistinct = $sameNamePass
        unresolvedSidPreserved = $unresolvedSidPass
        namePrincipalPreservedUnsupported = $unresolvedNamePass
        mixedNameAndSidPreserved = $mixedNameSidPass
        explicitEmptyConfigured = $configuredEmptyPass
        explicitEmptyEvidence = $explicitEmptySource
        configuredAbsent = (Get-Outcome $initial "user-rights:$($expectedRights[34].id)").Entry.Configured.Status.ToString()
    }
    Add-Comparison "provider-reads-all-45-rights-and-queries-exact-native-names" 45 $initial.Entries.Length ($systemEntries -and $queriesMatch)
    Add-Comparison "33-seeded-configured-overrides-remain-distinct-from-absent" 33 $configuredCount ($seedResult.Status.ToString() -eq "Applied" -and $configuredCount -eq 33 -and $artifact.reads.configuredAbsent -eq "NotConfigured")
    Add-Comparison "status-no-more-entries-is-an-available-empty-list" "Available empty" ("{0} {1}" -f $right2.Entry.Effective.Availability, $right2.Entry.Effective.Value.Principals.Length) $effectiveEmptyPass
    Add-Comparison "native-access-denied-and-privilege-not-held-are-per-right" "5;1314" ("{0};{1}" -f $right3.Error.NativeErrorCode.Code, $right4.Error.NativeErrorCode.Code) ($right3.Entry.Effective.Availability.ToString() -eq "Denied" -and $right4.Entry.Effective.Availability.ToString() -eq "Denied" -and $right3.Error.NativeErrorCode.Code -eq "5" -and $right4.Error.NativeErrorCode.Code -eq "1314")
    Add-Comparison "same-display-name-accounts-remain-distinct-by-sid" $true $sameNamePass $sameNamePass
    Add-Comparison "valid-unresolved-sid-is-retained" $true $unresolvedSidPass $unresolvedSidPass
    Add-Comparison "name-form-template-principal-is-preserved-and-unsupported" "LegacyUser" $right1.Entry.Configured.Value.Principals[0].UnresolvedName $unresolvedNamePass
    Add-Comparison "mixed-name-and-sid-row-roundtrips-without-blocking-other-rights" "LegacyUser;S-1-5-32-544" ("{0};{1}" -f $right1.Entry.Configured.Value.Principals[0].UnresolvedName, $right1.Entry.Configured.Value.Principals[1].Sid) $mixedNameSidPass
    Add-Comparison "observed-empty-privilege-right-is-configured-not-absent" "Configured;0" ("{0};{1}" -f $rightEmpty.Entry.Configured.Status, $rightEmpty.Entry.Configured.Value.Principals.Length) $configuredEmptyPass

    $targetId = "user-rights:$($expectedRights[0].id)"
    $updatedList = New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@(
        [Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidB),
        [Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidNew)
    ))
    $setChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, $updatedList))
    $beforeSet = Get-FileState $templatePath; $beforeGptSet = Get-FileState $gptPath
    $setResult = Invoke-Apply $provider (New-ChangeSet $family $initial.Revision $setChange)
    $afterSet = Invoke-Read $provider
    $setOutcome = Get-Outcome $afterSet $targetId
    $setSids = Get-PrincipalSids $setOutcome "configured"
    $setPass = $setResult.Status.ToString() -eq "Complete" -and $setResult.Wrote -and
        $setOutcome.Entry.Configured.Status.ToString() -eq "Configured" -and (@($setSids) -join "|") -eq "$sidB|$sidNew" -and
        (Get-PrincipalSids $setOutcome "effective").Count -eq 2
    $artifact.edits += [ordered]@{ operation = "set"; status = $setResult.Status.ToString(); wrote = $setResult.Wrote; configuredSids = $setSids; effectiveUnchanged = (Get-PrincipalSids $setOutcome "effective").Count -eq 2; templateBefore = $beforeSet; templateAfter = Get-FileState $templatePath; gptBefore = $beforeGptSet; gptAfter = Get-FileState $gptPath }
    Add-Comparison "set-writes-ordered-sids-and-rereads-configured-with-effective-separate" "$sidB|$sidNew" (@($setSids) -join "|") $setPass
    $preservedMixed = Get-Outcome $afterSet "user-rights:$($expectedRights[1].id)"
    $preservedMixedPass = $preservedMixed.Entry.Configured.Value.Principals.Length -eq 2 -and
        $preservedMixed.Entry.Configured.Value.Principals[0].UnresolvedName -eq "LegacyUser" -and
        $preservedMixed.Entry.Configured.Value.Principals[1].Sid -eq "S-1-5-32-544"
    Add-Comparison "editing-another-right-preserves-the-exact-mixed-name-and-sid-row" "LegacyUser;S-1-5-32-544" ("{0};{1}" -f $preservedMixed.Entry.Configured.Value.Principals[0].UnresolvedName, $preservedMixed.Entry.Configured.Value.Principals[1].Sid) $preservedMixedPass

    $nameEdit = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new("user-rights:$($expectedRights[1].id)", $updatedList))
    $nameBefore = Get-FileState $templatePath
    $nameEditResult = Invoke-Apply $provider (New-ChangeSet $family $afterSet.Revision $nameEdit)
    $nameAfter = Get-FileState $templatePath
    Add-Comparison "edit-does-not-drop-existing-name-form-principal" "ValidationRefused; unchanged" ("{0};{1}" -f $nameEditResult.Status, ($nameBefore.sha256 -eq $nameAfter.sha256)) ($nameEditResult.Status.ToString() -eq "ValidationRefused" -and -not $nameEditResult.Wrote -and $nameBefore.sha256 -eq $nameAfter.sha256)

    $duplicateList = New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@(
        [Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidA),
        [Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidA)
    ))
    $invalidSidList = New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@([Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new("not-a-sid")))
    $duplicateResult = Invoke-Apply $provider (New-ChangeSet $family $afterSet.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, $duplicateList))))
    $invalidResult = Invoke-Apply $provider (New-ChangeSet $family $afterSet.Revision ([Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, $invalidSidList))))
    $artifact.invalid = [ordered]@{ duplicateStatus = $duplicateResult.Status.ToString(); duplicateWrote = $duplicateResult.Wrote; invalidSidStatus = $invalidResult.Status.ToString(); invalidSidWrote = $invalidResult.Wrote }
    Add-Comparison "invalid-and-duplicate-sids-refused-before-any-write" "both validation refused" ("{0};{1}" -f $duplicateResult.Status, $invalidResult.Status) ($duplicateResult.Status.ToString() -eq "ValidationRefused" -and $invalidResult.Status.ToString() -eq "ValidationRefused" -and -not $duplicateResult.Wrote -and -not $invalidResult.Wrote)

    $beforeStale = Invoke-Read $provider
    $otherProvider = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::new($policy, $null, $fake)
    $concurrentId = "user-rights:$($expectedRights[10].id)"
    $concurrent = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($concurrentId, (New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@([Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidA))))))
    $concurrentResult = Invoke-Apply $otherProvider (New-ChangeSet $family $beforeStale.Revision $concurrent)
    $staleBefore = Get-FileState $templatePath
    $staleChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, $updatedList))
    $staleResult = Invoke-Apply $provider (New-ChangeSet $family $beforeStale.Revision $staleChange)
    $staleUnchanged = (Get-FileState $templatePath).sha256 -eq $staleBefore.sha256
    $artifact.stale = [ordered]@{ concurrent = $concurrentResult.Status.ToString(); stale = $staleResult.Status.ToString(); unchanged = $staleUnchanged }
    Add-Comparison "stale-snapshot-refuses-after-other-editor-change" "StaleRevision" $staleResult.Status.ToString() ($concurrentResult.Status.ToString() -eq "Complete" -and $staleResult.Status.ToString() -eq "StaleRevision" -and $staleUnchanged)

    $observerOptions = [Bwc.Gpo.Store.GpoStoreOptions]::new()
    $observer = [E2EThrowAfterTemplateWriteObserver]::new()
    $observerOptions.WriteObserver = $observer.Handler
    $rollbackProvider = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::new($policy, $observerOptions, $fake)
    $rollbackSnapshot = Invoke-Read $rollbackProvider
    $rollbackTemplateBefore = Get-FileState $templatePath; $rollbackGptBefore = Get-FileState $gptPath
    $rollbackId = "user-rights:$($expectedRights[12].id)"
    $rollbackChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($rollbackId, (New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@([Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidNew))))))
    $rollbackResult = Invoke-Apply $rollbackProvider (New-ChangeSet $family $rollbackSnapshot.Revision $rollbackChange)
    $rollbackTemplateAfter = Get-FileState $templatePath; $rollbackGptAfter = Get-FileState $gptPath
    $rollbackExact = $rollbackTemplateBefore.sha256 -eq $rollbackTemplateAfter.sha256 -and $rollbackGptBefore.sha256 -eq $rollbackGptAfter.sha256
    $artifact.rollback = [ordered]@{ status = $rollbackResult.Status.ToString(); wrote = $rollbackResult.Wrote; exactPairRestoration = $rollbackExact; templateBefore = $rollbackTemplateBefore; templateAfter = $rollbackTemplateAfter; gptBefore = $rollbackGptBefore; gptAfter = $rollbackGptAfter }
    Add-Comparison "injected-template-save-failure-reports-partial-and-restores-exact-pair" "PartialFailure; exact" ("{0};{1}" -f $rollbackResult.Status, $rollbackExact) ($rollbackResult.Status.ToString() -eq "PartialFailure" -and $rollbackResult.Wrote -and $rollbackExact)

    $emptySetSnapshot = Invoke-Read $provider
    $emptySetId = "user-rights:$explicitEmptyRight"
    $emptySetValue = New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@(
        [Bwc.SecurityPolicy.SecurityPolicyPrincipal]::new($sidNew)
    ))
    $emptySetToPrincipal = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($emptySetId, $emptySetValue))
    $setEmptySeeded = Invoke-Apply $provider (New-ChangeSet $family $emptySetSnapshot.Revision $emptySetToPrincipal)
    $emptyBeforeRemoval = Invoke-Read $provider
    $emptyNow = Get-Outcome $emptyBeforeRemoval $emptySetId
    $clearToEmpty = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new(
        $emptySetId,
        (New-PrincipalListValue ([Bwc.SecurityPolicy.SecurityPolicyPrincipal[]]@()))))
    $setExplicitEmpty = Invoke-Apply $provider (New-ChangeSet $family $emptyBeforeRemoval.Revision $clearToEmpty)
    $emptyAfterApply = Invoke-Read $provider
    $emptyConfiguredOutcome = Get-Outcome $emptyAfterApply $emptySetId
    $emptyStillConfigured = $setEmptySeeded.Status.ToString() -eq "Complete" -and
        $setExplicitEmpty.Status.ToString() -eq "Complete" -and
        $emptyConfiguredOutcome.Entry.Configured.Status.ToString() -eq "Configured" -and
        $emptyConfiguredOutcome.Entry.Configured.Value.Principals.Length -eq 0 -and
        $emptyConfiguredOutcome.Entry.Effective.Availability.ToString() -eq "Available"
    $emptyRemove = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new($emptySetId))
    $removeExplicitEmpty = Invoke-Apply $provider (New-ChangeSet $family $emptyAfterApply.Revision $emptyRemove)
    $afterEmptyRemoval = Invoke-Read $provider
    $absentAfterRemoval = Get-Outcome $afterEmptyRemoval $emptySetId
    $emptyDeleteDistinct = $removeExplicitEmpty.Status.ToString() -eq "Complete" -and
        $absentAfterRemoval.Entry.Configured.Status.ToString() -eq "NotConfigured" -and
        $absentAfterRemoval.Entry.Effective.Availability.ToString() -eq "Available"
    $artifact.explicitEmpty = [ordered]@{
        source = $explicitEmptySource
        seedStatus = $seedResult.Status.ToString()
        initialConfiguredEmpty = $configuredEmptyPass
        setLastPrincipalToEmpty = $setExplicitEmpty.Status.ToString()
        stillConfiguredEmpty = $emptyStillConfigured
        removeOverride = $removeExplicitEmpty.Status.ToString()
        absentAfterRemove = $absentAfterRemoval.Entry.Configured.Status.ToString()
        removeIsDistinct = $emptyDeleteDistinct
        effectiveAvailabilityAfterConfiguredEmpty = $emptyConfiguredOutcome.Entry.Effective.Availability.ToString()
    }
    Add-Comparison "last-principal-to-empty-remains-an-explicit-configured-override" "Configured;0" ("{0};{1}" -f $emptyConfiguredOutcome.Entry.Configured.Status, $emptyConfiguredOutcome.Entry.Configured.Value.Principals.Length) $emptyStillConfigured
    Add-Comparison "removing-explicit-empty-override-restores-not-configured" "NotConfigured;Complete" ("{0};{1}" -f $absentAfterRemoval.Entry.Configured.Status, $removeExplicitEmpty.Status) $emptyDeleteDistinct

    $removeSnapshot = Invoke-Read $provider
    $removeChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange]::new($targetId))
    $removeResult = Invoke-Apply $provider (New-ChangeSet $family $removeSnapshot.Revision $removeChange)
    $afterRemove = Invoke-Read $provider
    $removedOutcome = Get-Outcome $afterRemove $targetId
    Add-Comparison "remove-clears-only-local-override-keeps-effective-sids" "NotConfigured;2 effective" ("{0};{1}" -f $removedOutcome.Entry.Configured.Status, $removedOutcome.Entry.Effective.Value.Principals.Length) ($removeResult.Status.ToString() -eq "Complete" -and $removedOutcome.Entry.Configured.Status.ToString() -eq "NotConfigured" -and $removedOutcome.Entry.Effective.Value.Principals.Length -eq 2)

    $defaultProvider = [Bwc.SecurityPolicy.UserRights.UserRightsPolicyProvider]::new()
    $defaultChange = [Bwc.SecurityPolicy.SecurityPolicyEntryChange[]]@([Bwc.SecurityPolicy.SecurityPolicySetValueChange]::new($targetId, $updatedList))
    $defaultResult = Invoke-Apply $defaultProvider (New-ChangeSet $family "e2e-default-no-writer" $defaultChange)
    $artifact.defaultWriter = [ordered]@{ status = $defaultResult.Status.ToString(); wrote = $defaultResult.Wrote }
    Add-Comparison "default-e2e-provider-has-no-machine-writer" "ValidationRefused; false" ("{0};{1}" -f $defaultResult.Status, $defaultResult.Wrote) ($defaultResult.Status.ToString() -eq "ValidationRefused" -and -not $defaultResult.Wrote)

    $machineAfter = Get-MachinePolicyState
    $artifact.machineState = [ordered]@{ before = $machineBefore; after = $machineAfter; unchanged = $machineBefore.template.sha256 -eq $machineAfter.template.sha256 -and $machineBefore.gptIni.sha256 -eq $machineAfter.gptIni.sha256 }
    Add-Comparison "sandbox-provider-left-machine-policy-unchanged" $true $artifact.machineState.unchanged $artifact.machineState.unchanged
}
catch {
    $artifact.error = [ordered]@{ type = $_.Exception.GetType().FullName; message = $_.Exception.Message; scriptStackTrace = $_.ScriptStackTrace }
    $failures.Add($_.Exception.Message)
}
finally {
    Complete-Artifact
}

if ($failures.Count -gt 0) { exit 1 }
exit 0
