param(
    [string]$AssemblyPath,
    [string]$ArtifactDirectory,
    [ValidateRange(1, 100)]
    [int]$RepeatReadCount = 25,
    [string]$E2EAssemblyPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tested-assembly.ps1')
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ([string]::IsNullOrWhiteSpace($AssemblyPath)) {
    $AssemblyPath = Join-Path $repositoryRoot 'src\Bwc.SecurityPolicy\bin\ship\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll'
}
if ([string]::IsNullOrWhiteSpace($E2EAssemblyPath)) {
    $E2EAssemblyPath = Join-Path $repositoryRoot 'src\Bwc.SecurityPolicy\bin\E2E\x64\Release\net10.0-windows\Bwc.SecurityPolicy.dll'
}
if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) {
    $ArtifactDirectory = Join-Path $repositoryRoot 'artifacts\oracle\secpol\reference'
}

$AssemblyPath = (Resolve-Path -LiteralPath $AssemblyPath).Path
$E2EAssemblyPath = (Resolve-Path -LiteralPath $E2EAssemblyPath).Path
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
if (-not [Environment]::Is64BitProcess) {
    throw 'Run this comparison from 64-bit PowerShell.'
}
if ($PSVersionTable.PSVersion.Major -lt 7 -or [Environment]::Version.Major -lt 10) {
    throw 'Run this comparison from PowerShell 7 on .NET 10 or later.'
}

Import-Module NetSecurity -ErrorAction Stop

$checks = [Collections.Generic.List[object]]::new()
$providerEntries = @()
$nativeProfiles = @()
$nativeFirewallRules = @()
$nativeConnectionSecurityRules = @()
$nativeActiveConnectionSecurityRules = @()
$nativeActiveConnectionSecurityRead = $null
$nativeActiveConnectionSecurityError = $null
$activeStoreDiagnostic = $null
$providerRevision = $null
$repeatReadInfo = $null
$nativeCreatePlan = $null
$nativeRuleClassMetadata = $null
$associationVerification = $null
$nativeRuleKeyVerification = $null
$nativeRuleKeySchemaVerification = $null
$connectionSecurityDescriptionPlan = $null
$e2eApplyGuardVerification = $null
$fatalError = $null

function Add-Check {
    param(
        [string]$Name,
        [object]$Expected,
        [object]$Actual,
        [bool]$Passed,
        [string]$Detail = '',
        [ValidateSet('', 'Passed', 'Failed', 'Unverified')]
        [string]$Status = ''
    )

    if ([string]::IsNullOrWhiteSpace($Status)) {
        $Status = if ($Passed) { 'Passed' } else { 'Failed' }
    }

    $checks.Add([pscustomobject]@{
        name = $Name
        expected = $Expected
        actual = $Actual
        passed = if ($Status -eq 'Unverified') { $null } else { $Passed }
        status = $Status
        detail = $Detail
    })
}

function Get-UniqueProviderEntry {
    param($Snapshot, [string]$EntryId)
    $matches = @($Snapshot.Entries | Where-Object EntryId -CEQ $EntryId)
    if ($matches.Count -ne 1) {
        throw "Expected one provider outcome for '$EntryId'; found $($matches.Count)."
    }
    if ($matches[0].Status -ne 'Read' -or $null -eq $matches[0].Entry) {
        $nativeCode = $matches[0].Error.NativeErrorCode.Code
        throw "Provider outcome '$EntryId' was $($matches[0].Status) ($nativeCode)."
    }
    return $matches[0].Entry
}

function Get-ConfiguredToken {
    param($Entry)
    if ($Entry.Configured.Status -eq 'NotConfigured') {
        return 'not-configured'
    }
    if ($Entry.Configured.Status -ne 'Configured' -or $null -eq $Entry.Configured.Value) {
        return $Entry.Configured.Status.ToString().ToLowerInvariant()
    }

    $value = $Entry.Configured.Value
    switch ($value.GetType().Name) {
        'SecurityPolicyBooleanValue' { if ($value.Value) { return 'true' } else { return 'false' } }
        'SecurityPolicyIntegerValue' { return [string]$value.Value }
        'SecurityPolicyEnumValue' { return $value.ValueId }
        'SecurityPolicyRuleReferenceValue' { return $value.RuleId }
        'SecurityPolicyStringValue' { return $value.Value }
        default { return $value.GetType().Name }
    }
}

function Get-NativeProfileToken {
    param([string]$Field, [object]$Value)
    $raw = [Convert]::ToUInt16($Value)
    if ($Field -eq 'Enabled') {
        switch ([int]$raw) {
            0 { return 'false' }
            1 { return 'true' }
            2 { return 'not-configured' }
            default { return "native-$raw" }
        }
    }

    switch ([int]$raw) {
        0 { return 'not-configured' }
        2 { return 'allow' }
        4 { return 'block' }
        default { return "native-$raw" }
    }
}

function Get-EffectiveToken {
    param($Entry)
    if ($Entry.Effective.Availability -ne 'Available' -or $null -eq $Entry.Effective.Value) {
        return $Entry.Effective.Availability.ToString().ToLowerInvariant()
    }

    $value = $Entry.Effective.Value
    switch ($value.GetType().Name) {
        'SecurityPolicyBooleanValue' { if ($value.Value) { return 'true' } else { return 'false' } }
        'SecurityPolicyEnumValue' { return $value.ValueId }
        default { return $value.GetType().Name }
    }
}

function Get-CurrentProcessHandleCount {
    $process = [Diagnostics.Process]::GetCurrentProcess()
    try {
        return $process.HandleCount
    }
    finally {
        $process.Dispose()
    }
}

function Complete-CimWrapperFinalization {
    # Microsoft.Management.Infrastructure releases its native MI handles when its
    # wrapper/native SafeHandle graph is finalized, even after wrapper Dispose.
    [GC]::Collect([GC]::MaxGeneration, [GCCollectionMode]::Forced, $true, $true)
    [GC]::WaitForPendingFinalizers()
    [GC]::Collect([GC]::MaxGeneration, [GCCollectionMode]::Forced, $true, $true)
}

function Get-NativeRuleIdentity {
    param($Rule)
    $keyNames = @('SystemName', 'SystemCreationClassName', 'CreationClassName', 'PolicyRuleName')
    $properties = @($Rule.CimInstanceProperties)
    $keyProperties = @($properties | Where-Object { [string]$_.Flags -match '(?i)Key' })
    if ($keyProperties.Count -ne $keyNames.Count) {
        throw 'A native rule did not expose exactly four schema key properties.'
    }

    $keyValues = [Collections.Generic.List[string]]::new()
    foreach ($keyName in $keyNames) {
        $matchedProperties = @($properties | Where-Object { [string]$_.Name -ieq $keyName })
        if ($matchedProperties.Count -ne 1 -or
            [string]$matchedProperties[0].CimType -cne 'String' -or
            ([string]$matchedProperties[0].Flags).IndexOf('Key', [StringComparison]::OrdinalIgnoreCase) -lt 0 -or
            $null -eq $matchedProperties[0].Value -or
            $matchedProperties[0].Value -isnot [string]) {
            throw "A native rule did not expose one non-null string key named '$keyName'."
        }
        $keyValues.Add([string]$matchedProperties[0].Value)
    }

    if (@($keyProperties | Where-Object { $keyNames -notcontains [string]$_.Name }).Count -gt 0 -or
        @($keyValues | Where-Object { $_.Length -gt 0 }).Count -eq 0) {
        throw 'A native rule exposed an unexpected or entirely empty schema key tuple.'
    }

    $escapedValues = foreach ($value in $keyValues) {
        $value.Replace('%', '%25', [StringComparison]::Ordinal).Replace('|', '%7C', [StringComparison]::Ordinal)
    }
    return 'key:' + [string]::Join('|', [string[]]$escapedValues)
}

function Invoke-NativeRuleKeyRoundtripCheck {
    param([Type]$SessionType, [Type]$ProviderType)

    $stores = @('SystemDefaults', 'PersistentStore', 'StaticServiceStore', 'ConfigurableServiceStore')
    $results = [Collections.Generic.List[object]]::new()
    $session = $null
    $statusFlags = [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic
    $staticFlags = [Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic
    $queryMethod = $SessionType.GetMethods($statusFlags) |
        Where-Object { $_.Name -eq 'Query' -and $_.GetParameters().Length -eq 2 } |
        Select-Object -First 1
    $createKeyMethod = $SessionType.GetMethods($staticFlags) |
        Where-Object { $_.Name -eq 'CreateKeyOnlyRule' -and $_.GetParameters().Length -eq 1 } |
        Select-Object -First 1
    $optionsFactory = $SessionType.GetMethods($staticFlags) |
        Where-Object { $_.Name -eq 'CreatePolicyStoreOptions' -and $_.GetParameters().Length -eq 1 } |
        Select-Object -First 1
    $identityMethod = $ProviderType.GetMethod('GetNativeRuleIdentity', $staticFlags)
    $sessionField = $SessionType.GetField('_session', $statusFlags)
    $cimSessionType = [Type]::GetType('Microsoft.Management.Infrastructure.CimSession, Microsoft.Management.Infrastructure', $true)
    $getInstanceMethod = $cimSessionType.GetMethods([Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::Public) |
        Where-Object {
            $_.Name -eq 'GetInstance' -and $_.GetParameters().Length -eq 3 -and
            [string]$_.GetParameters()[0].ParameterType.FullName -eq 'System.String' -and
            [string]$_.GetParameters()[1].ParameterType.FullName -eq 'Microsoft.Management.Infrastructure.CimInstance' -and
            [string]$_.GetParameters()[2].ParameterType.FullName -eq 'Microsoft.Management.Infrastructure.Options.CimOperationOptions'
        } |
        Select-Object -First 1

    if ($null -eq $queryMethod -or $null -eq $createKeyMethod -or $null -eq $optionsFactory -or
        $null -eq $identityMethod -or $null -eq $sessionField -or $null -eq $getInstanceMethod) {
        throw 'The Ship assembly does not expose the exact scoped key-only round-trip path.'
    }

    try {
        $session = [Activator]::CreateInstance($SessionType, $true)
        $cimSession = $sessionField.GetValue($session)
        foreach ($store in $stores) {
            $samples = [Collections.Generic.List[object]]::new()
            $storeStatus = 'Passed'
            $detail = 'Three compiled key-only GetInstance round trips matched source identities and InstanceIDs.'
            try {
                $queryResult = $queryMethod.Invoke($session, [object[]]@('MSFT_NetFirewallRule', $store))
                foreach ($queryResultItem in $queryResult) {
                    $samples.Add($queryResultItem.PSObject.BaseObject)
                }
            }
            catch {
                $storeStatus = 'Unverified'
                $detail = 'Read-only source enumeration unavailable (' + $_.Exception.GetType().Name + ').'
            }

            if ($storeStatus -eq 'Passed' -and $samples.Count -eq 0) {
                $storeStatus = 'Unverified'
                $detail = 'No pre-existing read-only firewall rule was available in this store.'
            }
            elseif ($storeStatus -eq 'Passed') {
                $sampleCount = [Math]::Min(3, $samples.Count)
                for ($sampleIndex = 0; $sampleIndex -lt $sampleCount; $sampleIndex++) {
                    $source = $samples[$sampleIndex]
                    $keyOnly = $null
                    $options = $null
                    $roundtrip = $null
                    try {
                        $keyOnly = $createKeyMethod.Invoke($null, [object[]]@($source))
                        $options = $optionsFactory.Invoke($null, [object[]]@($store)).PSObject.BaseObject
                        $roundtrip = $getInstanceMethod.Invoke(
                            $cimSession,
                            [object[]]@('root/StandardCimv2', $keyOnly, $options))

                        $sourceIdentity = [string]$identityMethod.Invoke($null, [object[]]@($source))
                        $roundtripIdentity = [string]$identityMethod.Invoke($null, [object[]]@($roundtrip))
                        $sourceInstanceId = [string]$source.CimInstanceProperties['InstanceID'].Value
                        $roundtripInstanceId = [string]$roundtrip.CimInstanceProperties['InstanceID'].Value
                        $keyProperties = @($keyOnly.CimInstanceProperties | Where-Object { [string]$_.Flags -match '(?i)Key' })
                        $keyShapeMatches = $keyProperties.Count -eq 4
                        foreach ($keyName in @('SystemName', 'SystemCreationClassName', 'CreationClassName', 'PolicyRuleName')) {
                            $sourceKey = $source.CimInstanceProperties[$keyName]
                            $outgoingKey = $keyOnly.CimInstanceProperties[$keyName]
                            $keyShapeMatches = $keyShapeMatches -and
                                $null -ne $sourceKey -and $null -ne $outgoingKey -and
                                [string]$sourceKey.CimType -ceq 'String' -and
                                [string]$outgoingKey.CimType -ceq 'String' -and
                                [string]$outgoingKey.Flags -match '(?i)Key' -and
                                [string]$sourceKey.Value -ceq [string]$outgoingKey.Value
                        }

                        if ($sourceIdentity -cne $roundtripIdentity -or
                            $sourceInstanceId -cne $roundtripInstanceId -or -not $keyShapeMatches -or
                            -not $sourceIdentity.StartsWith('key:', [StringComparison]::Ordinal)) {
                            $storeStatus = 'Failed'
                            $detail = "A compiled key-only round trip did not preserve all four exact keys and source identity (sample $($sampleIndex + 1))."
                            break
                        }
                    }
                    catch {
                        $innerException = $_.Exception
                        while ($null -ne $innerException.InnerException) {
                            $innerException = $innerException.InnerException
                        }
                        $storeStatus = 'Failed'
                        $detail = 'Compiled read-only key round trip failed (' + $innerException.GetType().FullName + ': ' + $innerException.Message + ').'
                        break
                    }
                    finally {
                        if ($null -ne $roundtrip) { $roundtrip.Dispose() }
                        if ($null -ne $options) { $options.Dispose() }
                        if ($null -ne $keyOnly) { $keyOnly.Dispose() }
                    }
                }
            }

            $results.Add([pscustomobject]@{
                store = $store
                sampleCount = if ($storeStatus -eq 'Passed') { [Math]::Min(3, $samples.Count) } else { 0 }
                status = $storeStatus
                detail = $detail
            })
            Add-Check "firewall.native-rule-key-roundtrip.$store" 'compiled four-key GetInstance returns same identity and InstanceID' $results[$results.Count - 1] `
                ($storeStatus -eq 'Passed') $detail -Status $storeStatus
        }
    }
    finally {
        if ($null -ne $session) { $session.Dispose() }
    }

    return [pscustomobject]@{
        policyStores = @($results)
        writes = 0
    }
}

function New-NativeRuleIdentityProbe {
    param(
        [string]$ClassName = 'MSFT_NetFirewallRule',
        [System.Collections.IDictionary]$Values = [ordered]@{
            SystemName = ''
            SystemCreationClassName = ''
            CreationClassName = 'MSFT|FW|FirewallRule'
            PolicyRuleName = 'identity-probe'
        },
        [string]$OmitName = '',
        [string]$WrongTypeName = '',
        [string]$NullName = '',
        [switch]$AddInstanceId
    )

    $flags = [Microsoft.Management.Infrastructure.CimFlags]::Property -bor [Microsoft.Management.Infrastructure.CimFlags]::Key
    $instance = [Microsoft.Management.Infrastructure.CimInstance]::new($ClassName, 'root/StandardCimv2')
    foreach ($keyName in @('SystemName', 'SystemCreationClassName', 'CreationClassName', 'PolicyRuleName')) {
        if ($keyName -ceq $OmitName) { continue }
        $keyType = [Microsoft.Management.Infrastructure.CimType]::String
        $value = [string]$Values[$keyName]
        if ($keyName -ceq $WrongTypeName) {
            $keyType = [Microsoft.Management.Infrastructure.CimType]::UInt32
            $value = [uint32]1
        }
        elseif ($keyName -ceq $NullName) {
            $value = $null
        }
        $instance.CimInstanceProperties.Add(
            [Microsoft.Management.Infrastructure.CimProperty]::Create($keyName, $value, $keyType, $flags))
    }
    if ($AddInstanceId) {
        $instance.CimInstanceProperties.Add([Microsoft.Management.Infrastructure.CimProperty]::Create(
            'InstanceID', 'must-not-be-used-as-fallback', [Microsoft.Management.Infrastructure.CimType]::String,
            [Microsoft.Management.Infrastructure.CimFlags]::Property))
    }
    return $instance
}

function Invoke-NativeRuleKeySchemaCheck {
    param([Reflection.Assembly]$EngineAssembly)

    $schemaType = $EngineAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallNativeRuleKeySchema', $true)
    $identityMethod = $schemaType.GetMethod(
        'GetIdentity', [Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic)
    if ($null -eq $identityMethod) {
        throw 'The Ship assembly does not expose the shared schema identity extractor.'
    }

    $probes = [Collections.Generic.List[object]]::new()
    $instances = [Collections.Generic.List[object]]::new()
    try {
        $partial = New-NativeRuleIdentityProbe
        $instances.Add($partial)
        $partialIdentity = [string]$identityMethod.Invoke($null, [object[]]@($partial))
        $probes.Add([pscustomobject]@{
            name = 'empty-present-keys-and-literal-delimiter'
            expected = 'key:||MSFT%7CFW%7CFirewallRule|identity-probe'
            actual = $partialIdentity
            passed = $partialIdentity -ceq 'key:||MSFT%7CFW%7CFirewallRule|identity-probe'
        })

        $ordinary = New-NativeRuleIdentityProbe -Values ([ordered]@{
            SystemName = 'host'
            SystemCreationClassName = 'machine'
            CreationClassName = 'class'
            PolicyRuleName = 'rule'
        })
        $instances.Add($ordinary)
        $ordinaryIdentity = [string]$identityMethod.Invoke($null, [object[]]@($ordinary))
        $probes.Add([pscustomobject]@{
            name = 'ordinary-fully-populated-identity-preserved'
            expected = 'key:host|machine|class|rule'
            actual = $ordinaryIdentity
            passed = $ordinaryIdentity -ceq 'key:host|machine|class|rule'
        })

        $delimiterA = New-NativeRuleIdentityProbe -Values ([ordered]@{
            SystemName = 'a|b'
            SystemCreationClassName = ''
            CreationClassName = 'class'
            PolicyRuleName = 'rule'
        })
        $instances.Add($delimiterA)
        $delimiterB = New-NativeRuleIdentityProbe -Values ([ordered]@{
            SystemName = 'a'
            SystemCreationClassName = 'b|'
            CreationClassName = 'class'
            PolicyRuleName = 'rule'
        })
        $instances.Add($delimiterB)
        $delimiterAIdentity = [string]$identityMethod.Invoke($null, [object[]]@($delimiterA))
        $delimiterBIdentity = [string]$identityMethod.Invoke($null, [object[]]@($delimiterB))
        $probes.Add([pscustomobject]@{
            name = 'literal-delimiters-are-collision-safe'
            expected = 'different schema identities'
            actual = @($delimiterAIdentity, $delimiterBIdentity)
            passed = $delimiterAIdentity -cne $delimiterBIdentity
        })

        $invalidCases = @(
            [pscustomobject]@{ name = 'missing-key'; parameters = @{ OmitName = 'PolicyRuleName'; AddInstanceId = $true } },
            [pscustomobject]@{ name = 'wrong-class'; parameters = @{ ClassName = 'MSFT_UnrelatedRule' } },
            [pscustomobject]@{ name = 'wrong-key-type'; parameters = @{ WrongTypeName = 'PolicyRuleName' } },
            [pscustomobject]@{ name = 'null-key'; parameters = @{ NullName = 'PolicyRuleName' } },
            [pscustomobject]@{ name = 'all-keys-empty'; parameters = @{ Values = [ordered]@{ SystemName = ''; SystemCreationClassName = ''; CreationClassName = ''; PolicyRuleName = '' } } }
        )
        $invalidResults = [Collections.Generic.List[object]]::new()
        foreach ($invalidCase in $invalidCases) {
            $instance = $null
            $actualIdentity = $null
            $refused = $false
            try {
                $probeParameters = $invalidCase.parameters
                $instance = New-NativeRuleIdentityProbe @probeParameters
                $instances.Add($instance)
                $actualIdentity = [string]$identityMethod.Invoke($null, [object[]]@($instance))
                $refused = $actualIdentity.StartsWith('unsupported-native-identity:', [StringComparison]::Ordinal)
            }
            catch {
                $refused = $true
                $actualIdentity = $_.Exception.GetType().Name
            }
            $invalidResults.Add([pscustomobject]@{
                name = $invalidCase.name
                refused = $refused
                actual = $actualIdentity
            })
        }
        $probes.Add([pscustomobject]@{
            name = 'malformed-key-tuples-rejected-without-instanceid-fallback'
            expected = 'missing, wrong-class, wrong-type and all-empty inputs refused'
            actual = @($invalidResults)
            passed = @($invalidResults | Where-Object { -not $_.refused }).Count -eq 0
        })

        $duplicateRejected = $false
        $duplicateDetail = ''
        $duplicate = New-NativeRuleIdentityProbe
        $instances.Add($duplicate)
        try {
            $duplicate.CimInstanceProperties.Add([Microsoft.Management.Infrastructure.CimProperty]::Create(
                'PolicyRuleName', 'second', [Microsoft.Management.Infrastructure.CimType]::String,
                [Microsoft.Management.Infrastructure.CimFlags]::Property -bor [Microsoft.Management.Infrastructure.CimFlags]::Key))
            $duplicateIdentity = [string]$identityMethod.Invoke($null, [object[]]@($duplicate))
            $duplicateRejected = $duplicateIdentity.StartsWith('unsupported-native-identity:', [StringComparison]::Ordinal)
            $duplicateDetail = $duplicateIdentity
        }
        catch {
            $duplicateRejected = $true
            $duplicateDetail = 'CimPropertyCollection refused a duplicate property name.'
        }
        $probes.Add([pscustomobject]@{
            name = 'duplicate-key-property-rejected'
            expected = 'duplicate refused before producing an identity'
            actual = $duplicateDetail
            passed = $duplicateRejected
        })
    }
    finally {
        foreach ($instance in $instances) {
            if ($null -ne $instance) { $instance.Dispose() }
        }
    }

    $passed = @($probes | Where-Object { -not $_.passed }).Count -eq 0
    Add-Check 'firewall.native-rule-key-schema' 'empty keys preserved; malformed keys rejected; delimiters collision-safe' @($probes) $passed
    return [pscustomobject]@{
        probes = @($probes)
        passed = $passed
        writes = 0
    }
}

function Test-ConnectionSecurityDescriptionPayloadRefusal {
    param([Reflection.MethodInfo]$Factory, [object[]]$Arguments)

    try {
        $payload = $Factory.Invoke($null, $Arguments)
        if ($null -ne $payload) { $payload.Dispose() }
        return [pscustomobject]@{ refused = $false; exceptionType = $null }
    }
    catch {
        $innerException = $_.Exception
        while ($null -ne $innerException.InnerException) {
            $innerException = $innerException.InnerException
        }
        return [pscustomobject]@{ refused = $true; exceptionType = $innerException.GetType().FullName }
    }
}

function Invoke-ConnectionSecurityDescriptionPlanCheck {
    param([Reflection.Assembly]$EngineAssembly, [Type]$SessionType)

    $keyNames = @('SystemName', 'SystemCreationClassName', 'CreationClassName', 'PolicyRuleName')
    $staticFlags = [Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic
    $factory = $SessionType.GetMethod('CreateConnectionSecurityDescriptionUpdate', $staticFlags)
    if ($null -eq $factory) {
        throw 'The compiled local provider does not expose the description-only payload planner.'
    }
    $providerType = $EngineAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallPolicyProvider', $true)
    $resolutionMethod = $providerType.GetMethod('ResolveConnectionSecurityDescriptionFailure', $staticFlags)
    $classificationMethod = $providerType.GetMethod('IsDefinitiveConnectionSecurityDescriptionRejection', $staticFlags)
    $applyStatusType = $EngineAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyApplyStatus', $true)
    if ($null -eq $resolutionMethod -or $null -eq $classificationMethod) {
        throw 'The compiled provider does not expose the detached dispatched-failure outcome resolver.'
    }

    $module = Get-Module NetSecurity | Select-Object -First 1
    if ($null -eq $module) { throw 'The installed NetSecurity module is unavailable.' }
    $cdxmlPath = Join-Path (Split-Path -Parent $module.Path) 'NetIPsecRule.cmdletDefinition.cdxml'
    $cdxmlPath = (Resolve-Path -LiteralPath $cdxmlPath -ErrorAction Stop).Path
    [xml]$cdxml = Get-Content -LiteralPath $cdxmlPath -Raw
    $namespace = [Xml.XmlNamespaceManager]::new($cdxml.NameTable)
    $namespace.AddNamespace('cim', 'http://schemas.microsoft.com/cmdlets-over-objects/2009/11')
    $modifyMethods = @($cdxml.SelectNodes('//cim:Method[@MethodName="cim:ModifyInstance"]', $namespace))
    $descriptionParameters = @()
    foreach ($method in $modifyMethods) {
        $descriptionParameters += @($method.SelectNodes('.//cim:Parameter[@ParameterName="Description"]', $namespace))
    }
    $descriptionNativeType = if ($descriptionParameters.Count -eq 1) {
        [string]$descriptionParameters[0].SelectSingleNode('./cim:Type', $namespace).GetAttribute('PSType')
    } else { $null }
    $nativeClass = Get-CimClass -Namespace root/StandardCimv2 -ClassName MSFT_NetConSecRule -ErrorAction Stop
    $nativeProperties = @($nativeClass.CimClassProperties)
    $nativeKeys = @($nativeProperties | Where-Object { [string]$_.Flags -match '(?i)Key' } | ForEach-Object Name)
    $nativeDescription = @($nativeProperties | Where-Object Name -CEQ 'Description')
    $contractMatches = $nativeClass.CimClassName -ceq 'MSFT_NetConSecRule' -and
        @($nativeKeys | Where-Object { $keyNames -notcontains $_ }).Count -eq 0 -and
        @($keyNames | Where-Object { $nativeKeys -notcontains $_ }).Count -eq 0 -and
        $nativeDescription.Count -eq 1 -and [string]$nativeDescription[0].CimType -ceq 'String' -and
        $modifyMethods.Count -eq 1 -and $descriptionParameters.Count -eq 1 -and $descriptionNativeType -ceq 'string'
    $contractResult = [pscustomobject]@{
        className = $nativeClass.CimClassName
        keyNames = @($nativeKeys | Sort-Object)
        descriptionCimType = if ($nativeDescription.Count -eq 1) { [string]$nativeDescription[0].CimType } else { $null }
        cdxmlFile = [IO.Path]::GetFileName($cdxmlPath)
        cdxmlSha256 = (Get-FileHash -LiteralPath $cdxmlPath -Algorithm SHA256).Hash
        modifyInstanceMethodCount = $modifyMethods.Count
        descriptionParameterCount = $descriptionParameters.Count
        descriptionParameterType = $descriptionNativeType
        writes = 0
    }
    Add-Check 'connection-security.description.installed-contract' `
        'MSFT_NetConSecRule with four string keys; string Description mapped by cim:ModifyInstance' `
        $contractResult $contractMatches 'Compared installed CIM class and NetIPsecRule CDXML; no cmdlet was invoked.'

    $probes = [Collections.Generic.List[object]]::new()
    $instances = [Collections.Generic.List[object]]::new()
    try {
        $source = New-NativeRuleIdentityProbe -ClassName 'MSFT_NetConSecRule'
        $instances.Add($source)
        $emptyPayload = $factory.Invoke($null, [object[]]@($source, ''))
        $propertyNames = @($emptyPayload.CimInstanceProperties | ForEach-Object Name)
        $keyProperties = @($emptyPayload.CimInstanceProperties | Where-Object { [string]$_.Flags -match '(?i)Key' })
        $payloadKeysMatch = $keyProperties.Count -eq $keyNames.Count
        foreach ($keyName in $keyNames) {
            $sourceKey = $source.CimInstanceProperties[$keyName]
            $payloadKey = $emptyPayload.CimInstanceProperties[$keyName]
            $payloadKeysMatch = $payloadKeysMatch -and $null -ne $sourceKey -and $null -ne $payloadKey -and
                [string]$payloadKey.CimType -ceq 'String' -and
                [string]$payloadKey.Flags -match '(?i)Key' -and
                [string]$sourceKey.Value -ceq [string]$payloadKey.Value
        }
        $description = $emptyPayload.CimInstanceProperties['Description']
        $exactShape = [string]$emptyPayload.CimSystemProperties.ClassName -ceq 'MSFT_NetConSecRule' -and
            $propertyNames.Count -eq 5 -and
            @($propertyNames | Where-Object { $keyNames -notcontains $_ -and $_ -cne 'Description' }).Count -eq 0 -and
            $payloadKeysMatch -and
            $null -ne $description -and [string]$description.CimType -ceq 'String' -and
            [string]$description.Flags -notmatch '(?i)Key' -and
            $description.Value -is [string] -and $description.Value.Length -eq 0
        $probes.Add([pscustomobject]@{
            name = 'empty-description-produces-exact-five-property-local-payload'
            passed = $exactShape
            className = [string]$emptyPayload.CimSystemProperties.ClassName
            propertyNames = $propertyNames
            keyFlagsAndValuesPreserved = $payloadKeysMatch
            descriptionValue = [string]$description.Value
            containsInstanceId = $propertyNames -ccontains 'InstanceID'
        })
        $emptyPayload.Dispose()

        $normalPayload = $factory.Invoke($null, [object[]]@($source, 'Description plan'))
        $normalDescription = $normalPayload.CimInstanceProperties['Description']
        $normalTextPreserved = $normalDescription.Value -ceq 'Description plan'
        $probes.Add([pscustomobject]@{
            name = 'nonempty-description-preserved-as-string'
            passed = [string]$normalDescription.CimType -ceq 'String' -and $normalTextPreserved
            cimType = [string]$normalDescription.CimType
            textPreserved = $normalTextPreserved
        })
        $normalPayload.Dispose()

        $wrongClass = New-NativeRuleIdentityProbe -ClassName 'MSFT_NetFirewallRule'
        $instances.Add($wrongClass)
        $missingKey = New-NativeRuleIdentityProbe -ClassName 'MSFT_NetConSecRule' -OmitName 'PolicyRuleName'
        $instances.Add($missingKey)
        $wrongKeyType = New-NativeRuleIdentityProbe -ClassName 'MSFT_NetConSecRule' -WrongTypeName 'PolicyRuleName'
        $instances.Add($wrongKeyType)
        $allEmptyKeys = New-NativeRuleIdentityProbe -ClassName 'MSFT_NetConSecRule' -Values ([ordered]@{
            SystemName = ''
            SystemCreationClassName = ''
            CreationClassName = ''
            PolicyRuleName = ''
        })
        $instances.Add($allEmptyKeys)
        $invalidProbes = @(
            [pscustomobject]@{ name = 'null-description'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($source, $null)) },
            [pscustomobject]@{ name = 'wrong-class'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($wrongClass, 'x')) },
            [pscustomobject]@{ name = 'missing-key'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($missingKey, 'x')) },
            [pscustomobject]@{ name = 'wrong-key-type'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($wrongKeyType, 'x')) },
            [pscustomobject]@{ name = 'all-keys-empty'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($allEmptyKeys, 'x')) },
            [pscustomobject]@{ name = 'control-character'; result = Test-ConnectionSecurityDescriptionPayloadRefusal $factory ([object[]]@($source, "bad`u{1}")) }
        )
        $probes.Add([pscustomobject]@{
            name = 'null-malformed-and-control-description-inputs-refused'
            passed = @($invalidProbes | Where-Object { -not $_.result.refused }).Count -eq 0
            cases = $invalidProbes
        })

        $partialFailure = [Enum]::Parse($applyStatusType, 'PartialFailure')
        $accessDenied = [Enum]::Parse($applyStatusType, 'AccessDenied')
        $resolutionCases = @(
            [pscustomobject]@{
                name = 'ambiguous-dispatch-requested-value-visible'
                arguments = [object[]]@($false, $partialFailure, $true, 'requested', 'previous', 'requested')
                expectedStatus = 'PartialFailure'
                expectedWrote = $true
            },
            [pscustomobject]@{
                name = 'ambiguous-dispatch-unchanged-value'
                arguments = [object[]]@($false, $partialFailure, $true, 'previous', 'previous', 'requested')
                expectedStatus = 'PartialFailure'
                expectedWrote = $false
            },
            [pscustomobject]@{
                name = 'ambiguous-dispatch-other-value'
                arguments = [object[]]@($false, $partialFailure, $true, 'external', 'previous', 'requested')
                expectedStatus = 'PartialFailure'
                expectedWrote = $false
            },
            [pscustomobject]@{
                name = 'ambiguous-dispatch-unreadable'
                arguments = [object[]]@($false, $partialFailure, $false, $null, 'previous', 'requested')
                expectedStatus = 'PartialFailure'
                expectedWrote = $false
            },
            [pscustomobject]@{
                name = 'definitive-access-denied-preserved-even-if-value-visible'
                arguments = [object[]]@($true, $accessDenied, $true, 'requested', 'previous', 'requested')
                expectedStatus = 'AccessDenied'
                expectedWrote = $false
            },
            [pscustomobject]@{
                name = 'explicit-empty-description-confirmed'
                arguments = [object[]]@($false, $partialFailure, $true, '', 'previous', '')
                expectedStatus = 'PartialFailure'
                expectedWrote = $true
            }
        )
        $resolutionResults = [Collections.Generic.List[object]]::new()
        foreach ($case in $resolutionCases) {
            $resolution = $resolutionMethod.Invoke($null, $case.arguments)
            $actualStatus = [string]$resolution.Item1
            $actualWrote = [bool]$resolution.Item2
            $resolutionResults.Add([pscustomobject]@{
                name = $case.name
                expectedStatus = $case.expectedStatus
                expectedWrote = $case.expectedWrote
                actualStatus = $actualStatus
                actualWrote = $actualWrote
                passed = $actualStatus -ceq $case.expectedStatus -and $actualWrote -eq $case.expectedWrote
                source = 'detached synthetic result values; no CIM call'
            })
        }

        $definiteDeniedClassifies = [bool]$classificationMethod.Invoke(
            $null,
            [object[]]@([UnauthorizedAccessException]::new('synthetic denied')))
        $definiteArgumentClassifies = [bool]$classificationMethod.Invoke(
            $null,
            [object[]]@([ArgumentException]::new('synthetic typed rejection')))
        $timeoutAmbiguous = -not [bool]$classificationMethod.Invoke(
            $null,
            [object[]]@([TimeoutException]::new('synthetic timeout')))
        $classifierPassed = $definiteDeniedClassifies -and $definiteArgumentClassifies -and $timeoutAmbiguous
        $probes.Add([pscustomobject]@{
            name = 'dispatched-failure-readback-resolution-detached'
            expected = 'typed rejection stays unwritten; ambiguous result uses readable exact value to set Wrote'
            passed = @($resolutionResults | Where-Object { -not $_.passed }).Count -eq 0 -and $classifierPassed
            cases = @($resolutionResults)
            classifier = [pscustomobject]@{
                accessDeniedDefinitive = $definiteDeniedClassifies
                argumentRejectionDefinitive = $definiteArgumentClassifies
                timeoutAmbiguous = $timeoutAmbiguous
            }
            readOnly = $true
            nativeCalls = 0
        })
    }
    finally {
        foreach ($instance in $instances) {
            if ($null -ne $instance) { $instance.Dispose() }
        }
    }

    $planPassed = @($probes | Where-Object { -not $_.passed }).Count -eq 0
    Add-Check 'connection-security.description.payload-plan' `
        'exact native keys plus Description only; empty distinct from null; invalid payloads refused' @($probes) $planPassed
    return [pscustomobject]@{
        nativeContract = $contractResult
        probes = @($probes)
        passed = $planPassed -and $contractMatches
        writes = 0
    }
}

function Invoke-E2EApplyGuardCheck {
    param([string]$AssemblyPath)

    if ($AssemblyPath -notmatch '(?i)\\bin\\E2E\\') {
        throw 'The public mutation-guard probe requires the explicitly built E2E flavor assembly.'
    }

    $e2eAssembly = [Reflection.Assembly]::LoadFile($AssemblyPath)
    $familyType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyFamily', $true)
    $targetType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyTarget', $true)
    $entryChangeType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyEntryChange', $true)
    $stringValueType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyStringValue', $true)
    $setChangeType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicySetValueChange', $true)
    $changeSetType = $e2eAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyChangeSet', $true)
    $providerType = $e2eAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallPolicyProvider', $true)
    $family = [Enum]::Parse($familyType, 'ConnectionSecurity')
    $target = [Enum]::Parse($targetType, 'LocalMachine')
    $syntheticIdentity = 'key:detached-missing-identity'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($syntheticIdentity)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $entryId = 'connection-security.rule.b64-' + $encoded + '.description'
    $value = [Activator]::CreateInstance($stringValueType, [object[]]@('synthetic description'))
    $setChange = [Activator]::CreateInstance($setChangeType, [object[]]@($entryId, $value))
    $immutableCreate = [System.Collections.Immutable.ImmutableArray].GetMethods(
        [Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::Public) |
        Where-Object {
            $_.Name -eq 'Create' -and $_.IsGenericMethodDefinition -and
            $_.GetParameters().Length -eq 1 -and $_.GetParameters()[0].ParameterType.IsGenericParameter
        } |
        Select-Object -First 1
    if ($null -eq $immutableCreate) { throw 'The immutable change-array constructor is unavailable.' }
    $changes = $immutableCreate.MakeGenericMethod($entryChangeType).Invoke($null, [object[]]@($setChange))
    $changeSet = [Activator]::CreateInstance($changeSetType, [object[]]@(
        $family, $target, 'synthetic-revision-no-native-lookup', $changes))
    $provider = [Activator]::CreateInstance($providerType, [object[]]@($family))
    $task = $provider.ApplyAsync($changeSet, [Threading.CancellationToken]::None)
    $result = $task.GetAwaiter().GetResult()
    $operationStatuses = @($result.Operations | ForEach-Object { [string]$_.Status })
    $passed = [string]$result.Status -ceq 'ValidationRefused' -and
        -not $result.Wrote -and $operationStatuses.Count -eq 1 -and
        $operationStatuses[0] -ceq 'NotStarted' -and
        $result.RefreshedSnapshots.Length -eq 0 -and
        $null -eq $result.Error
    $actual = [pscustomobject]@{
        assembly = $AssemblyPath
        syntheticEntryId = $entryId
        status = [string]$result.Status
        wrote = $result.Wrote
        operationStatuses = $operationStatuses
        refreshedSnapshotCount = $result.RefreshedSnapshots.Length
        hasError = $null -ne $result.Error
        nativeCimCall = $false
    }
    Add-Check 'connection-security.description.e2e-public-apply-guard' `
        'synthetic missing identity refused before reader or native writer' $actual $passed `
        'Invoked only the E2E-flavor public ApplyAsync compile-time refusal path.'
    return $actual
}

function Get-NativeCimIdentity {
    param($Instance)

    $className = [string]$Instance.CimSystemProperties.ClassName
    $keyProperties = @($Instance.CimInstanceProperties |
        Where-Object { [string]$_.Flags -match '(?i)Key' } |
        Sort-Object Name)
    if ($keyProperties.Count -eq 0) {
        throw "CIM filter '$className' exposed no key properties."
    }

    $keyValues = foreach ($property in $keyProperties) {
        if ($null -eq $property.Value) {
            throw "CIM filter '$className' has a null key property '$($property.Name)'."
        }
        '{0}={1}' -f $property.Name, [string]$property.Value
    }
    return $className + '|' + ($keyValues -join '|')
}

function Invoke-SystemDefaultsAssociationCheck {
    param([Type]$SessionType)

    $specifications = @(
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByAddress'; resultClass = 'MSFT_NetAddressFilter'; cmdlet = 'Get-NetFirewallAddressFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByApplication'; resultClass = 'MSFT_NetApplicationFilter'; cmdlet = 'Get-NetFirewallApplicationFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByInterface'; resultClass = 'MSFT_NetInterfaceFilter'; cmdlet = 'Get-NetFirewallInterfaceFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByInterfaceType'; resultClass = 'MSFT_NetInterfaceTypeFilter'; cmdlet = 'Get-NetFirewallInterfaceTypeFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByProtocolPort'; resultClass = 'MSFT_NetProtocolPortFilter'; cmdlet = 'Get-NetFirewallPortFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterBySecurity'; resultClass = 'MSFT_NetNetworkLayerSecurityFilter'; cmdlet = 'Get-NetFirewallSecurityFilter' },
        [pscustomobject]@{ association = 'MSFT_NetFirewallRuleFilterByService'; resultClass = 'MSFT_NetServiceFilter'; cmdlet = 'Get-NetFirewallServiceFilter' }
    )
    $comparisons = [Collections.Generic.List[object]]::new()
    $session = $null
    $cmdletSourceRule = $null
    $providerSourceRule = $null
    $sourceRuleIdentity = $null
    $setupStatus = 'Ready'
    $setupReason = $null

    try {
        $systemDefaultsRules = @(Get-NetFirewallRule -PolicyStore SystemDefaults -ErrorAction Stop)
        if ($systemDefaultsRules.Count -eq 0) {
            $setupStatus = 'Unverified'
            $setupReason = 'SystemDefaults returned no pre-existing firewall rule.'
        }
        else {
            $cmdletSourceRule = $systemDefaultsRules[0]
            $sourceRuleIdentity = Get-NativeRuleIdentity $cmdletSourceRule
            $session = [Activator]::CreateInstance($SessionType, $true)
            $nonPublicInstance = [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic
            $queryMethod = $SessionType.GetMethods($nonPublicInstance) |
                Where-Object { $_.Name -eq 'Query' -and $_.GetParameters().Length -eq 2 } |
                Select-Object -First 1
            $associationMethod = $SessionType.GetMethods($nonPublicInstance) |
                Where-Object { $_.Name -eq 'ReadAssociatedInstances' -and $_.GetParameters().Length -eq 4 } |
                Select-Object -First 1
            $optionsFactory = $SessionType.GetMethods([Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic) |
                Where-Object { $_.Name -eq 'CreatePolicyStoreOptions' -and $_.GetParameters().Length -eq 1 } |
                Select-Object -First 1
            if ($null -eq $queryMethod -or $null -eq $associationMethod -or $null -eq $optionsFactory) {
                throw 'The Ship reader does not expose its scoped read-only association path.'
            }

            $queriedRules = $queryMethod.Invoke($session, [object[]]@('MSFT_NetFirewallRule', 'SystemDefaults'))
            $nativeRules = [Collections.Generic.List[object]]::new()
            foreach ($rule in $queriedRules) {
                $nativeRules.Add($rule.PSObject.BaseObject)
            }
            $matchingSources = @($nativeRules | Where-Object {
                (Get-NativeRuleIdentity $_) -ceq $sourceRuleIdentity
            })
            if ($matchingSources.Count -ne 1) {
                $setupStatus = 'Unverified'
                $setupReason = "The first SystemDefaults rule matched $($matchingSources.Count) CIM source instances."
            }
            else {
                $providerSourceRule = $matchingSources[0].PSObject.BaseObject
            }
        }
    }
    catch {
        $innerException = $_.Exception
        while ($null -ne $innerException.InnerException) {
            $innerException = $innerException.InnerException
        }
        $setupStatus = 'Unverified'
        $setupReason = 'SystemDefaults source setup failed (' + $innerException.GetType().Name + ': ' + $innerException.Message + ').'
    }

    foreach ($specification in $specifications) {
        $status = 'Unverified'
        $nativeFilterCount = $null
        $nativeFilterIdentity = $null
        $providerFilterCount = $null
        $providerFilterIdentity = $null
        $providerException = $null
        $detail = $setupReason

        if ($setupStatus -eq 'Ready') {
            try {
                $nativeFilters = @(& $specification.cmdlet -AssociatedNetFirewallRule $cmdletSourceRule -ErrorAction Stop)
                $nativeFilterCount = $nativeFilters.Count
                if ($nativeFilterCount -ne 1) {
                    $detail = "The independent cmdlet returned $nativeFilterCount linked filters; one is required to compare identity."
                }
                else {
                    $nativeFilterIdentity = Get-NativeCimIdentity $nativeFilters[0]
                    $options = $optionsFactory.Invoke($null, [object[]]@('SystemDefaults')).PSObject.BaseObject
                    try {
                        $providerFiltersResult = $associationMethod.Invoke(
                            $session,
                            [object[]]@($providerSourceRule, $specification.association, $specification.resultClass, $options))
                        $providerFilters = [Collections.Generic.List[object]]::new()
                        foreach ($filter in $providerFiltersResult) {
                            $providerFilters.Add($filter)
                        }
                        $providerFilterCount = $providerFilters.Count
                        if ($providerFilterCount -eq 1) {
                            $providerFilterIdentity = Get-NativeCimIdentity $providerFilters[0]
                            if ($providerFilterIdentity -ceq $nativeFilterIdentity) {
                                $status = 'Passed'
                                $detail = 'The compiled reader returned the same unique CIM filter as the independent NetSecurity cmdlet.'
                            }
                            else {
                                $status = 'Failed'
                                $detail = 'The compiled reader returned a filter identity different from the independent cmdlet.'
                            }
                        }
                        else {
                            $status = 'Failed'
                            $detail = "The compiled reader returned $providerFilterCount filters while the independent cmdlet returned one."
                        }
                    }
                    finally {
                        if ($null -ne $options) { $options.Dispose() }
                    }
                }
            }
            catch {
                $innerException = $_.Exception
                while ($null -ne $innerException.InnerException) {
                    $innerException = $innerException.InnerException
                }
                $providerException = [pscustomobject]@{
                    type = $innerException.GetType().FullName
                    message = $innerException.Message
                    hresult = '0x{0:X8}' -f [int]$innerException.HResult
                }
                if ($null -eq $nativeFilterCount -or $nativeFilterCount -ne 1) {
                    $status = 'Unverified'
                    $detail = 'The independent NetSecurity comparison was unavailable (' + $providerException.type + ': ' + $providerException.message + ').'
                }
                else {
                    $status = 'Failed'
                    $detail = 'The compiled association reader or identity comparison failed (' + $providerException.type + ': ' + $providerException.message + ').'
                }
            }
        }

        $actual = [pscustomobject]@{
            status = $status
            nativeFilterCount = $nativeFilterCount
            nativeFilterIdentity = $nativeFilterIdentity
            providerFilterCount = $providerFilterCount
            providerFilterIdentity = $providerFilterIdentity
        }
        Add-Check "firewall.association.$($specification.association)" 'one identical linked-filter identity' $actual ($status -eq 'Passed') $detail -Status $status
        $comparisons.Add([pscustomobject]@{
            association = $specification.association
            resultClass = $specification.resultClass
            cmdlet = $specification.cmdlet
            status = $status
            nativeFilterCount = $nativeFilterCount
            nativeFilterIdentity = $nativeFilterIdentity
            providerFilterCount = $providerFilterCount
            providerFilterIdentity = $providerFilterIdentity
            providerException = $providerException
            detail = $detail
        })
    }

    if ($null -ne $session) {
        $session.Dispose()
    }

    $aggregateStatus = if (@($comparisons | Where-Object status -EQ 'Failed').Count -gt 0) {
        'Failed'
    }
    elseif (@($comparisons | Where-Object status -EQ 'Unverified').Count -gt 0) {
        'Unverified'
    }
    else {
        'Passed'
    }

    return [ordered]@{
        status = $aggregateStatus
        policyStore = 'SystemDefaults'
        sourceRuleIdentity = $sourceRuleIdentity
        sourceRuleDisplayName = if ($null -ne $cmdletSourceRule) { [string]$cmdletSourceRule.DisplayName } else { $null }
        setupReason = $setupReason
        comparisons = @($comparisons)
        writes = 0
    }
}

function Convert-ProviderEntry {
    param($Outcome)
    $configuredValue = $null
    if ($null -ne $Outcome.Entry) {
        $configuredValue = Get-ConfiguredToken $Outcome.Entry
    }
    [pscustomobject]@{
        entryId = $Outcome.EntryId
        status = $Outcome.Status.ToString()
        valueKind = if ($null -ne $Outcome.Entry) { $Outcome.Entry.Definition.ValueKind.ToString() } else { $null }
        configuredStatus = if ($null -ne $Outcome.Entry) { $Outcome.Entry.Configured.Status.ToString() } else { $null }
        configuredValue = $configuredValue
        effectiveAvailability = if ($null -ne $Outcome.Entry) { $Outcome.Entry.Effective.Availability.ToString() } else { $null }
        effectiveValue = if ($null -ne $Outcome.Entry) { Get-EffectiveToken $Outcome.Entry } else { $null }
        nativeErrorKind = if ($null -ne $Outcome.Error.NativeErrorCode) { $Outcome.Error.NativeErrorCode.Kind.ToString() } else { $null }
        nativeErrorCode = if ($null -ne $Outcome.Error.NativeErrorCode) { $Outcome.Error.NativeErrorCode.Code } else { $null }
    }
}

try {
    $engineAssembly = [Reflection.Assembly]::LoadFrom($AssemblyPath)
    $providerType = $engineAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallPolicyProvider', $true)
    $familyType = $engineAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyFamily', $true)
    $targetType = $engineAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyTarget', $true)
    $requestType = $engineAssembly.GetType('Bwc.SecurityPolicy.SecurityPolicyReadRequest', $true)
    $draftType = $engineAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallRuleDraft', $true)
    $sessionType = $engineAssembly.GetType('Bwc.SecurityPolicy.Firewall.LocalNetSecurityCimSession', $true)
    $firewallFamily = [Enum]::Parse($familyType, 'Firewall')
    $localTarget = [Enum]::Parse($targetType, 'LocalMachine')
    $request = [Activator]::CreateInstance($requestType, [object[]]@($firewallFamily, $localTarget))
    $provider = [Activator]::CreateInstance($providerType, [object[]]@($firewallFamily))

    $draftConstructor = $draftType.GetConstructors() | Where-Object { $_.GetParameters().Length -eq 12 } | Select-Object -First 1
    $createPlanFactory = $providerType.GetMethod(
        'CreateNativeValues',
        [Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic)
    $enableMethod = $sessionType.GetMethod(
        'InvokeRuleMethod',
        [Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic)
    if ($null -eq $draftConstructor -or $null -eq $createPlanFactory -or $null -eq $enableMethod) {
        throw 'The ship assembly is missing the typed firewall creation plan or rule-method API.'
    }
    $draft = $draftConstructor.Invoke([object[]]@(
        'BWC read-only create-plan probe',
        '',
        'inbound',
        'allow',
        'TCP',
        [string[]]@(),
        [string[]]@(),
        [string[]]@('Any'),
        [string[]]@('Any'),
        'Any',
        'Any',
        [string[]]@('private')))
    $createPlan = $createPlanFactory.Invoke($null, [object[]]@($draft))
    $rulePropertyNames = @($createPlan.Item1 | ForEach-Object { $_.Name })
    $nativeCreatePlan = [ordered]@{
        ruleProperties = $rulePropertyNames
        includesReadOnlyEnabled = $rulePropertyNames -ccontains 'Enabled'
        enableMethodAvailable = $true
    }
    $nativeRuleClass = Get-CimClass -Namespace root/StandardCimv2 -ClassName MSFT_NetFirewallRule
    $nativeEnabledProperty = $nativeRuleClass.CimClassProperties['Enabled']
    $nativeEnableMethod = $nativeRuleClass.CimClassMethods['Enable']
    $enabledIsReadOnly = [string]$nativeEnabledProperty.Flags -match 'ReadOnly'
    $enableReturnType = $nativeEnableMethod.ReturnType.ToString()
    $nativeRuleClassMetadata = [ordered]@{
        enabledPropertyFlags = [string]$nativeEnabledProperty.Flags
        enabledIsReadOnly = $enabledIsReadOnly
        enableMethodReturnType = $enableReturnType
    }
    Add-Check 'native-create-plan-omits-readonly-enabled-property' $false $nativeCreatePlan.includesReadOnlyEnabled (-not $nativeCreatePlan.includesReadOnlyEnabled)
    Add-Check 'native-enable-method-is-available' $true $nativeCreatePlan.enableMethodAvailable $nativeCreatePlan.enableMethodAvailable
    Add-Check 'native-enabled-property-is-read-only' $true $nativeRuleClassMetadata.enabledIsReadOnly $nativeRuleClassMetadata.enabledIsReadOnly
    Add-Check 'native-enable-method-returns-status' 'UInt32' $nativeRuleClassMetadata.enableMethodReturnType ($nativeRuleClassMetadata.enableMethodReturnType -eq 'UInt32')

    $readTask = $providerType.GetMethod('ReadAsync').Invoke(
        $provider,
        [object[]]@($request, [Threading.CancellationToken]::None))
    $snapshot = $readTask.GetAwaiter().GetResult()
    $providerRevision = $snapshot.Revision
    $providerEntries = @($snapshot.Entries | ForEach-Object { Convert-ProviderEntry $_ })

    $repeatReadCount = $RepeatReadCount
    $warmupReadCount = [Math]::Min(5, $repeatReadCount)
    for ($index = 0; $index -lt $warmupReadCount; $index++) {
        $warmupTask = $providerType.GetMethod('ReadAsync').Invoke(
            $provider,
            [object[]]@($request, [Threading.CancellationToken]::None))
        $null = $warmupTask.GetAwaiter().GetResult()
    }

    Complete-CimWrapperFinalization
    $handleCountBeforeBatches = Get-CurrentProcessHandleCount
    $repeatRevisionStable = $true
    $repeatEntryCountStable = $true
    $batchHandleCounts = [Collections.Generic.List[int]]::new()
    for ($batch = 1; $batch -le 2; $batch++) {
        for ($index = 0; $index -lt $repeatReadCount; $index++) {
            $repeatTask = $providerType.GetMethod('ReadAsync').Invoke(
                $provider,
                [object[]]@($request, [Threading.CancellationToken]::None))
            $repeatSnapshot = $repeatTask.GetAwaiter().GetResult()
            if ($repeatSnapshot.Revision -cne $providerRevision) {
                $repeatRevisionStable = $false
            }
            if ($repeatSnapshot.Entries.Length -ne $snapshot.Entries.Length) {
                $repeatEntryCountStable = $false
            }
        }
        Complete-CimWrapperFinalization
        $batchHandleCounts.Add((Get-CurrentProcessHandleCount))
    }
    $batch1HandleDelta = $batchHandleCounts[0] - $handleCountBeforeBatches
    $batch2HandleDelta = $batchHandleCounts[1] - $batchHandleCounts[0]
    $handleTrend = if ($batch2HandleDelta -eq 0) { 'plateau' } elseif ($batch2HandleDelta -gt 0) { 'growth' } else { 'decline' }
    $repeatReadInfo = [pscustomobject]@{
        warmupReadCount = $warmupReadCount
        batchReadCount = $repeatReadCount
        measuredBatchCount = 2
        totalReadCount = $warmupReadCount + (2 * $repeatReadCount)
        stableRevision = $repeatRevisionStable
        stableEntryCount = $repeatEntryCountStable
        entryCount = $snapshot.Entries.Length
        processHandlesBeforeBatches = $handleCountBeforeBatches
        processHandlesAfterBatch1 = $batchHandleCounts[0]
        processHandlesAfterBatch2 = $batchHandleCounts[1]
        batch1HandleDeltaAfterFinalization = $batch1HandleDelta
        batch2HandleDeltaAfterFinalization = $batch2HandleDelta
        handleTrend = $handleTrend
    }
    Add-Check 'provider.repeat-read-lifetime' 'stable snapshots across two equal warmed read batches' $repeatReadInfo ($repeatRevisionStable -and $repeatEntryCountStable)

    $nativeProfiles = @(Get-NetFirewallProfile -PolicyStore localhost | Sort-Object Name)
    $nativeFirewallRules = @(Get-NetFirewallRule -PolicyStore localhost)
    $nativeConnectionSecurityRules = @(Get-NetIPsecRule -PolicyStore localhost)
    try {
        $nativeActiveConnectionSecurityRules = @(Get-NetIPsecRule -PolicyStore ActiveStore -ErrorAction Stop)
        $nativeActiveConnectionSecurityRead = 'Available'
    }
    catch {
        $activeErrorCode = if ($_.Exception.GetType().FullName -eq 'Microsoft.Management.Infrastructure.CimException') {
            [string]$_.Exception.NativeErrorCode
        } else { $null }
        $activeErrorId = [string]$_.FullyQualifiedErrorId
        $activeErrorHResult = '0x{0:X8}' -f [int]$_.Exception.HResult
        $nativeActiveConnectionSecurityError = [pscustomobject]@{
            type = $_.Exception.GetType().FullName
            message = $_.Exception.Message
            hresult = $activeErrorHResult
            nativeErrorCode = $activeErrorCode
            fullyQualifiedErrorId = $activeErrorId
        }
        $message = [string]$_.Exception.Message
        $nativeAccessDenied = $activeErrorCode -eq 'AccessDenied' -or
            $activeErrorId -match '(?i)System Error 5|AccessDenied|0x80070005' -or
            $activeErrorHResult -eq '0x80070005' -or
            $message -match '(?i)System Error 5|Access is denied|AccessDenied|0x80070005'
        $nativeActiveConnectionSecurityRead = if ($nativeAccessDenied) { 'Denied' } else { 'Failed' }
    }
    $activeProfiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore | Sort-Object Name)
    $activeFirewallRules = @(Get-NetFirewallRule -PolicyStore ActiveStore)

    $providerProviderType = $engineAssembly.GetType('Bwc.SecurityPolicy.Firewall.FirewallPolicyProvider', $true)
    foreach ($profile in $nativeProfiles) {
        foreach ($field in @('Enabled', 'DefaultInboundAction', 'DefaultOutboundAction')) {
            $entryField = switch ($field) {
                'Enabled' { 'enabled' }
                'DefaultInboundAction' { 'default-inbound-action' }
                'DefaultOutboundAction' { 'default-outbound-action' }
            }
            $entryId = $providerProviderType.GetMethod('GetProfileEntryId').Invoke(
                $null,
                [object[]]@([string]$profile.Name, [string]$entryField))
            $providerEntry = Get-UniqueProviderEntry $snapshot $entryId
            $expected = Get-NativeProfileToken $field $profile.$field
            $actual = Get-ConfiguredToken $providerEntry
            Add-Check "profile.$($profile.Name).$entryField" $expected $actual ($expected -ceq $actual)

            $activeProfile = @($activeProfiles | Where-Object Name -CEQ $profile.Name)
            if ($activeProfile.Count -ne 1) {
                throw "Expected one ActiveStore profile '$($profile.Name)'; found $($activeProfile.Count)."
            }
            $effectiveExpected = Get-NativeProfileToken $field $activeProfile[0].$field
            $effectiveActual = Get-EffectiveToken $providerEntry
            Add-Check "profile-active.$($profile.Name).$entryField" $effectiveExpected $effectiveActual ($effectiveExpected -ceq $effectiveActual)
        }
    }

    $firewallEnumeration = Get-UniqueProviderEntry $snapshot 'firewall.rules.enumeration'
    $firewallRuleCount = [int]$firewallEnumeration.Configured.Value.Value
    Add-Check 'firewall.rule-count' $nativeFirewallRules.Count $firewallRuleCount ($nativeFirewallRules.Count -eq $firewallRuleCount)
    foreach ($rule in $nativeFirewallRules) {
        $identity = Get-NativeRuleIdentity $rule
        $identityEntryId = $providerProviderType.GetMethod('GetRuleIdentityEntryId').Invoke(
            $null,
            [object[]]@($firewallFamily, $identity))
        $identityEntry = Get-UniqueProviderEntry $snapshot $identityEntryId
        $actualIdentity = $identityEntry.Configured.Value.RuleId
        Add-Check "firewall.rule.$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($identity)))" $identity $actualIdentity ($identity -ceq $actualIdentity)

        $directionEntryId = $identityEntryId.Substring(0, $identityEntryId.Length - '.identity'.Length) + '.direction'
        $directionEntry = Get-UniqueProviderEntry $snapshot $directionEntryId
        $expectedDirection = ([string]$rule.Direction).ToLowerInvariant()
        $actualDirection = $directionEntry.Configured.Value.ValueId
        Add-Check "firewall.rule.direction.$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($identity)))" $expectedDirection $actualDirection ($expectedDirection -ceq $actualDirection)
    }

    $associationVerification = Invoke-SystemDefaultsAssociationCheck -SessionType $sessionType
    $nativeRuleKeyVerification = Invoke-NativeRuleKeyRoundtripCheck -SessionType $sessionType -ProviderType $providerProviderType
    $nativeRuleKeySchemaVerification = Invoke-NativeRuleKeySchemaCheck -EngineAssembly $engineAssembly
    $connectionSecurityDescriptionPlan = Invoke-ConnectionSecurityDescriptionPlanCheck `
        -EngineAssembly $engineAssembly -SessionType $sessionType
    $e2eApplyGuardVerification = Invoke-E2EApplyGuardCheck -AssemblyPath $E2EAssemblyPath

    $connectionFamily = [Enum]::Parse($familyType, 'ConnectionSecurity')
    $connectionProvider = [Activator]::CreateInstance($providerType, [object[]]@($connectionFamily))
    $connectionRequest = [Activator]::CreateInstance($requestType, [object[]]@($connectionFamily, $localTarget))
    $connectionTask = $providerType.GetMethod('ReadAsync').Invoke(
        $connectionProvider,
        [object[]]@($connectionRequest, [Threading.CancellationToken]::None))
    $connectionSnapshot = $connectionTask.GetAwaiter().GetResult()
    $providerEntries += @($connectionSnapshot.Entries | ForEach-Object { Convert-ProviderEntry $_ })
    $connectionEnumeration = Get-UniqueProviderEntry $connectionSnapshot 'connection-security.rules.enumeration'
    $connectionRuleCount = [int]$connectionEnumeration.Configured.Value.Value
    Add-Check 'connection-security.rule-count' $nativeConnectionSecurityRules.Count $connectionRuleCount ($nativeConnectionSecurityRules.Count -eq $connectionRuleCount)

    $activeConnectionEntryId = [string]$providerProviderType.GetField('ConnectionSecurityActiveRuleEnumerationEntryId').GetRawConstantValue()
    $activeConnectionMatches = @($connectionSnapshot.Entries | Where-Object EntryId -CEQ $activeConnectionEntryId)
    if ($activeConnectionMatches.Count -ne 1) {
        throw "Expected one provider outcome for '$activeConnectionEntryId'; found $($activeConnectionMatches.Count)."
    }
    $activeConnectionEntry = $activeConnectionMatches[0]
    if ($nativeActiveConnectionSecurityRead -eq 'Available') {
        $activeCount = if ($activeConnectionEntry.Entry.Effective.Availability -eq 'Available' -and
            $activeConnectionEntry.Entry.Effective.Value -is [Bwc.SecurityPolicy.SecurityPolicyIntegerValue]) {
            [int]$activeConnectionEntry.Entry.Effective.Value.Value
        } else { -1 }
        Add-Check 'connection-security.active-store-rule-count' $nativeActiveConnectionSecurityRules.Count $activeCount (
            $activeConnectionEntry.Status -eq 'Read' -and
            $activeConnectionEntry.Entry.Effective.Availability -eq 'Available' -and
            $activeCount -eq $nativeActiveConnectionSecurityRules.Count)
    }
    elseif ($nativeActiveConnectionSecurityRead -eq 'Denied') {
        $providerDenied = $activeConnectionEntry.Status -eq 'Denied' -and
            $activeConnectionEntry.Entry.Effective.Availability -eq 'Denied' -and
            ([string]$activeConnectionEntry.Error.NativeErrorCode.Code -match '(?i)AccessDenied|0x80070005')
        Add-Check 'connection-security.active-store-denied-stays-denied' 'Denied / no count' `
            "$($activeConnectionEntry.Status) / $($activeConnectionEntry.Entry.Effective.Availability) / $($activeConnectionEntry.Error.NativeErrorCode.Code)" $providerDenied
    }
    else {
        $providerFailedUnknown = $activeConnectionEntry.Status -eq 'Failed' -and
            $activeConnectionEntry.Entry.Effective.Availability -eq 'Unknown'
        Add-Check 'connection-security.active-store-failure-stays-unknown' 'Failed / Unknown' `
            "$($activeConnectionEntry.Status) / $($activeConnectionEntry.Entry.Effective.Availability)" $providerFailedUnknown
    }

    foreach ($rule in $nativeConnectionSecurityRules) {
        $identity = Get-NativeRuleIdentity $rule
        $identityEntryId = $providerProviderType.GetMethod('GetRuleIdentityEntryId').Invoke(
            $null,
            [object[]]@($connectionFamily, $identity))
        $identityEntry = Get-UniqueProviderEntry $connectionSnapshot $identityEntryId
        $actualIdentity = $identityEntry.Configured.Value.RuleId
        Add-Check "connection-security.rule.$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($identity)))" $identity $actualIdentity ($identity -ceq $actualIdentity)
    }

    $activeStoreDiagnostic = [pscustomobject]@{
        profiles = @($activeProfiles | ForEach-Object {
            [pscustomobject]@{
                name = $_.Name
                enabled = [string]$_.Enabled
                defaultInboundAction = [string]$_.DefaultInboundAction
                defaultOutboundAction = [string]$_.DefaultOutboundAction
            }
        })
        firewallRuleCount = $activeFirewallRules.Count
        connectionSecurityRead = $nativeActiveConnectionSecurityRead
        connectionSecurityRuleCount = if ($nativeActiveConnectionSecurityRead -eq 'Available') { $nativeActiveConnectionSecurityRules.Count } else { $null }
        connectionSecurityError = $nativeActiveConnectionSecurityError
        usedAsConfiguredState = $false
    }
}
catch {
    $fatalError = $_.Exception.Message
}

New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$timestamp = [DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$artifactPath = Join-Path $ArtifactDirectory "$timestamp-firewall-provider-check.json"
$failures = @($checks | Where-Object status -EQ 'Failed' | ForEach-Object { "$($_.name) failed. $($_.detail)".TrimEnd() })
if ($null -ne $fatalError) {
    $failures += $fatalError
}
$artifact = [ordered]@{
    schemaVersion = 3
    outcome = if ($failures.Count -eq 0) { 'passed' } else { 'failed' }
    capturedUtc = [DateTimeOffset]::UtcNow.ToString('O')
    machineScope = 'Local Group Policy Object'
    assembly = Get-TestedAssembly $AssemblyPath
    e2eAssembly = Get-TestedAssembly $E2EAssemblyPath
    providerRevision = $providerRevision
    repeatRead = $repeatReadInfo
    nativeCreatePlan = $nativeCreatePlan
    nativeRuleClassMetadata = $nativeRuleClassMetadata
    providerEntries = $providerEntries
    nativeLocal = [ordered]@{
        profiles = @($nativeProfiles | ForEach-Object {
            [pscustomobject]@{
                name = $_.Name
                enabled = [string]$_.Enabled
                defaultInboundAction = [string]$_.DefaultInboundAction
                defaultOutboundAction = [string]$_.DefaultOutboundAction
            }
        })
        firewallRuleCount = $nativeFirewallRules.Count
        connectionSecurityRuleCount = $nativeConnectionSecurityRules.Count
    }
    nativeActiveStore = [ordered]@{
        connectionSecurityRead = $nativeActiveConnectionSecurityRead
        connectionSecurityRuleCount = if ($nativeActiveConnectionSecurityRead -eq 'Available') { $nativeActiveConnectionSecurityRules.Count } else { $null }
        connectionSecurityError = $nativeActiveConnectionSecurityError
        usedAsConfiguredState = $false
    }
    readOnlySystemDefaultsAssociationVerification = $associationVerification
    readOnlyNativeRuleKeyVerification = $nativeRuleKeyVerification
    nativeRuleKeySchemaVerification = $nativeRuleKeySchemaVerification
    connectionSecurityDescriptionPlan = $connectionSecurityDescriptionPlan
    e2eApplyGuardVerification = $e2eApplyGuardVerification
    activeStoreDiagnosticOnly = $activeStoreDiagnostic
    comparisons = @($checks)
    failures = @($failures)
    unverifiedCheckCount = @($checks | Where-Object status -EQ 'Unverified').Count
    error = $fatalError
}
$artifactJson = ConvertTo-Json -InputObject $artifact -Depth 12
[IO.File]::WriteAllText($artifactPath, $artifactJson + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))

Write-Output "Artifact: $artifactPath"
Write-Output "Provider entries: $($providerEntries.Count)"
Write-Output "Checks passed: $(@($checks | Where-Object status -EQ 'Passed').Count) / $($checks.Count); unverified: $(@($checks | Where-Object status -EQ 'Unverified').Count)"
if ($null -ne $fatalError) {
    throw "Firewall provider comparison failed: $fatalError. Artifact: $artifactPath"
}
if (@($checks | Where-Object status -EQ 'Failed').Count -gt 0) {
    throw "Firewall provider comparison found mismatches. Artifact: $artifactPath"
}
