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
$AllowedArtifactRoot = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot "artifacts\e2e\secpol-firewall-e2e-no-write"))
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $RepositoryRoot "src\Bwc.SecurityPolicy\bin\E2E\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll"
}
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = $AllowedArtifactRoot
}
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
    throw "ArtifactRoot must stay inside the repository's isolated firewall guard artifact folder."
}
$ArtifactRoot = $resolvedArtifactRoot

$runId = "{0}-{1}" -f [DateTime]::UtcNow.ToString("yyyyMMddTHHmmssfffZ"), [Guid]::NewGuid().ToString("N")
$artifactPath = Join-Path $ArtifactRoot "$runId.json"
$comparisons = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$artifact = [ordered]@{
    schemaVersion = 1
    check = "secpol-firewall-e2e-no-write"
    runId = $runId
    assemblyPath = $resolvedAssemblyPath
    assembly = Get-TestedAssembly $resolvedAssemblyPath
    artifactPath = $artifactPath
    assemblyFlavor = $null
    e2eApply = $null
    cancelledApply = $null
    mutationMethodChecks = @()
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
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "This compiled guard check requires Windows."
    }
    if ($PSVersionTable.PSEdition -ne "Core" -or [Environment]::Version.Major -lt 10) {
        throw "This check requires PowerShell Core running on .NET 10 or later."
    }
    if (-not [IO.File]::Exists($resolvedAssemblyPath)) {
        throw "Build Bwc.SecurityPolicy with BwcFlavor=E2E before running this check: $resolvedAssemblyPath"
    }

    [void][IO.Directory]::CreateDirectory($ArtifactRoot)
    $assembly = [Reflection.Assembly]::LoadFrom($resolvedAssemblyPath)
    $metadata = $assembly.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq "System.Reflection.AssemblyMetadataAttribute" }
    $flavorMetadata = $metadata | Where-Object { $_.ConstructorArguments.Count -ge 2 -and $_.ConstructorArguments[0].Value -eq "BwcFlavor" } | Select-Object -First 1
    $flavor = if ($null -ne $flavorMetadata) { [string]$flavorMetadata.ConstructorArguments[1].Value } else { $null }
    $artifact.assemblyFlavor = $flavor
    if ($flavor -ne "E2E") { throw "This check requires the BwcFlavor=E2E assembly; found '$flavor'." }

    $providerType = $assembly.GetType("Bwc.SecurityPolicy.Firewall.FirewallPolicyProvider", $true)
    $sessionType = $assembly.GetType("Bwc.SecurityPolicy.Firewall.LocalNetSecurityCimSession", $true)
    $applyCore = $providerType.GetMethod("ApplyCore", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $modifyProfile = $sessionType.GetMethod("ModifyFirewallProfile", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $artifact.mutationMethodChecks = @(
        [ordered]@{ method = "FirewallPolicyProvider.ApplyCore"; present = ($null -ne $applyCore) },
        [ordered]@{ method = "LocalNetSecurityCimSession.ModifyFirewallProfile"; present = ($null -ne $modifyProfile) }
    )
    Add-Comparison "native-apply-core-compiled-out" $false ($null -ne $applyCore) ($null -eq $applyCore)
    Add-Comparison "native-profile-mutator-compiled-out" $false ($null -ne $modifyProfile) ($null -eq $modifyProfile)

    $familyType = $assembly.GetType("Bwc.SecurityPolicy.SecurityPolicyFamily", $true)
    $targetType = $assembly.GetType("Bwc.SecurityPolicy.SecurityPolicyTarget", $true)
    $changeType = $assembly.GetType("Bwc.SecurityPolicy.SecurityPolicyEntryChange", $true)
    $removeType = $assembly.GetType("Bwc.SecurityPolicy.SecurityPolicyRemoveValueChange", $true)
    $changeSetType = $assembly.GetType("Bwc.SecurityPolicy.SecurityPolicyChangeSet", $true)
    $applyFirewallRules = $providerType.GetMethod("ApplyFirewallRuleCore", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $modifyRule = $sessionType.GetMethod("ModifyFirewallRule", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $createRule = $sessionType.GetMethod("CreateFirewallRule", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $deleteRule = $sessionType.GetMethod("DeleteRule", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $invokeRuleMethod = $sessionType.GetMethod("InvokeRuleMethod", [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    $artifact.mutationMethodChecks += @(
        [ordered]@{ method = "FirewallPolicyProvider.ApplyFirewallRuleCore"; present = ($null -ne $applyFirewallRules) },
        [ordered]@{ method = "LocalNetSecurityCimSession.ModifyFirewallRule"; present = ($null -ne $modifyRule) },
        [ordered]@{ method = "LocalNetSecurityCimSession.CreateFirewallRule"; present = ($null -ne $createRule) },
        [ordered]@{ method = "LocalNetSecurityCimSession.DeleteRule"; present = ($null -ne $deleteRule) },
        [ordered]@{ method = "LocalNetSecurityCimSession.InvokeRuleMethod"; present = ($null -ne $invokeRuleMethod) }
    )
    Add-Comparison "native-rule-apply-core-compiled-out" $false ($null -ne $applyFirewallRules) ($null -eq $applyFirewallRules)
    Add-Comparison "native-rule-modifier-compiled-out" $false ($null -ne $modifyRule) ($null -eq $modifyRule)
    Add-Comparison "native-rule-creator-compiled-out" $false ($null -ne $createRule) ($null -eq $createRule)
    Add-Comparison "native-rule-deleter-compiled-out" $false ($null -ne $deleteRule) ($null -eq $deleteRule)
    Add-Comparison "native-rule-method-invoker-compiled-out" $false ($null -ne $invokeRuleMethod) ($null -eq $invokeRuleMethod)

    $provider = [Activator]::CreateInstance($providerType, [object[]]@([Enum]::Parse($familyType, "Firewall")))
    $entryChange = [Activator]::CreateInstance($removeType, [object[]]@("firewall.profile.public.enabled"))
    $changeArray = [Array]::CreateInstance($changeType, 1)
    $changeArray[0] = $entryChange
    $createRange = [System.Collections.Immutable.ImmutableArray].GetMethods([Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::Static) |
        Where-Object {
            $_.Name -eq "CreateRange" -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1
        } | Select-Object -First 1
    if ($null -eq $createRange) { throw "Could not construct the typed immutable change array." }
    $immutableArgs = [object[]]::new(1)
    $immutableArgs[0] = $changeArray
    $immutableChanges = $createRange.MakeGenericMethod($changeType).Invoke($null, $immutableArgs)
    $changeSetCtor = $changeSetType.GetConstructors() | Where-Object { $_.GetParameters().Length -eq 4 } | Select-Object -First 1
    if ($null -eq $changeSetCtor) { throw "Could not find the public typed change-set constructor." }
    $changeSet = $changeSetCtor.Invoke([object[]]@(
        [Enum]::Parse($familyType, "Firewall"),
        [Enum]::Parse($targetType, "LocalMachine"),
        "e2e-no-write-proof",
        $immutableChanges
    ))
    $applyMethod = $providerType.GetMethod("ApplyAsync")
    $task = $applyMethod.Invoke($provider, [object[]]@($changeSet, [Threading.CancellationToken]::None))
    $task.Wait()
    $applyResult = $task.Result
    $artifact.e2eApply = [ordered]@{ status = $applyResult.Status.ToString(); wrote = $applyResult.Wrote; validationValid = if ($null -ne $applyResult.Validation) { $applyResult.Validation.IsValid } else { $null } }
    Add-Comparison "nonempty-apply-is-refused" "ValidationRefused" $applyResult.Status.ToString() ($applyResult.Status.ToString() -eq "ValidationRefused")
    Add-Comparison "nonempty-apply-does-not-write" $false $applyResult.Wrote (-not $applyResult.Wrote)

    $cancelledSource = [Threading.CancellationTokenSource]::new()
    $cancelledSource.Cancel()
    $cancelledTask = $applyMethod.Invoke($provider, [object[]]@($changeSet, $cancelledSource.Token))
    $cancelledTask.Wait()
    $cancelledResult = $cancelledTask.Result
    $artifact.cancelledApply = [ordered]@{ status = $cancelledResult.Status.ToString(); wrote = $cancelledResult.Wrote }
    Add-Comparison "cancelled-apply-stays-cancelled" "Cancelled" $cancelledResult.Status.ToString() ($cancelledResult.Status.ToString() -eq "Cancelled")
    Add-Comparison "cancelled-apply-does-not-write" $false $cancelledResult.Wrote (-not $cancelledResult.Wrote)

    $artifact.comparisons = $comparisons.ToArray()
    $artifact.failures = $failures.ToArray()
    if ($failures.Count -gt 0) { throw "One or more E2E firewall no-write checks failed." }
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
    [IO.File]::WriteAllText($artifactPath, (ConvertTo-Json -InputObject $artifact -Depth 12), [Text.UTF8Encoding]::new($false))
}

Write-Output "Outcome: $($artifact.outcome)"
Write-Output "Artifact: $artifactPath"
if ($artifact.outcome -ne "passed") { exit 1 }
