using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;

namespace Bwc.SecurityPolicy.Firewall;

internal sealed class LocalNetSecurityCimSession : IDisposable
{
    internal const string NamespaceName = "root/StandardCimv2";
    private const string PolicyStore = "localhost";
    private const string ActivePolicyStore = "ActiveStore";
    private const string FirewallProfileClass = "MSFT_NetFirewallProfile";
    private const string FirewallRuleClass = "MSFT_NetFirewallRule";
    private const string ConnectionSecurityRuleClass = "MSFT_NetConSecRule";
    private const string FirewallRuleAddressAssociation = "MSFT_NetFirewallRuleFilterByAddress";
    private const string FirewallRuleApplicationAssociation = "MSFT_NetFirewallRuleFilterByApplication";
    private const string FirewallRuleInterfaceAssociation = "MSFT_NetFirewallRuleFilterByInterface";
    private const string FirewallRuleInterfaceTypeAssociation = "MSFT_NetFirewallRuleFilterByInterfaceType";
    private const string FirewallRuleProtocolPortAssociation = "MSFT_NetFirewallRuleFilterByProtocolPort";
    private const string FirewallRuleSecurityAssociation = "MSFT_NetFirewallRuleFilterBySecurity";
    private const string FirewallRuleServiceAssociation = "MSFT_NetFirewallRuleFilterByService";
    private const string AddressFilterClass = "MSFT_NetAddressFilter";
    private const string ApplicationFilterClass = "MSFT_NetApplicationFilter";
    private const string InterfaceFilterClass = "MSFT_NetInterfaceFilter";
    private const string InterfaceTypeFilterClass = "MSFT_NetInterfaceTypeFilter";
    private const string ProtocolPortFilterClass = "MSFT_NetProtocolPortFilter";
    private const string SecurityFilterClass = "MSFT_NetNetworkLayerSecurityFilter";
    private const string ServiceFilterClass = "MSFT_NetServiceFilter";

    private readonly CimSession _session;
    private readonly List<CimInstance> _ownedInstances = [];

    internal LocalNetSecurityCimSession()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows Firewall policy requires the local Windows CIM provider.");
        }

        using var options = new DComSessionOptions();
        _session = CimSession.Create("localhost", options);
    }

    internal ImmutableArray<CimInstance> ReadProfiles() => Query(FirewallProfileClass);

    internal ImmutableArray<CimInstance> ReadActiveProfiles() => Query(FirewallProfileClass, ActivePolicyStore);

    internal ImmutableArray<CimInstance> ReadFirewallRules() => Query(FirewallRuleClass);

    internal ImmutableArray<CimInstance> ReadConnectionSecurityRules() => Query(ConnectionSecurityRuleClass);

    internal ImmutableArray<CimInstance> ReadActiveConnectionSecurityRules() => Query(ConnectionSecurityRuleClass, ActivePolicyStore);

    internal ImmutableArray<CimInstance> ReadAssociatedInstances(
        CimInstance source,
        string associationClass,
        string resultClass)
    {
        using var options = CreatePolicyStoreOptions();
        return ReadAssociatedInstances(source, associationClass, resultClass, options);
    }

    private ImmutableArray<CimInstance> ReadAssociatedInstances(
        CimInstance source,
        string associationClass,
        string resultClass,
        CimOperationOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ValidateAssociation(associationClass, resultClass);
        var instances = ImmutableArray.CreateBuilder<CimInstance>();
        foreach (var instance in _session.EnumerateAssociatedInstances(
            NamespaceName,
            source,
            associationClass,
            resultClass,
            "GroupComponent",
            "PartComponent",
            options))
        {
            _ownedInstances.Add(instance);
            instances.Add(instance);
        }

        return instances.ToImmutable();
    }

#if !BWC_E2E
    internal void ModifyFirewallProfile(CimInstance profile, IReadOnlyCollection<ProfilePropertyChange> changes)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            throw new ArgumentException("At least one profile property must be changed.", nameof(changes));
        }

        var instanceId = profile.CimInstanceProperties
            .FirstOrDefault(property => string.Equals(property.Name, "InstanceID", StringComparison.OrdinalIgnoreCase))?.Value as string;
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new InvalidOperationException("The local firewall profile did not expose its native instance key.");
        }

        using var modified = new CimInstance(FirewallProfileClass, NamespaceName);
        modified.CimInstanceProperties.Add(CimProperty.Create(
            "InstanceID",
            instanceId,
            CimType.String,
            CimFlags.Property | CimFlags.Key));
        foreach (var change in changes)
        {
            if (change.PropertyName is not ("Enabled" or "DefaultInboundAction" or "DefaultOutboundAction"))
            {
                throw new InvalidOperationException("The local firewall profile update contains an unsupported property.");
            }

            modified.CimInstanceProperties.Add(CimProperty.Create(
                change.PropertyName,
                change.Value,
                CimType.UInt16,
                CimFlags.Property));
        }

        var submittedProperties = modified.CimInstanceProperties
            .Select(property => property.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (submittedProperties.Count != changes.Count + 1 ||
            !submittedProperties.Contains("InstanceID") ||
            changes.Any(change => !submittedProperties.Contains(change.PropertyName)))
        {
            throw new InvalidOperationException("The local firewall profile update contains fields outside its explicit edit set.");
        }

        using var options = CreatePolicyStoreOptions();
        using var result = _session.ModifyInstance(NamespaceName, modified, options);
    }

    internal void ModifyFirewallRule(
        CimInstance rule,
        IReadOnlyCollection<FirewallNativeValue> ruleChanges,
        IReadOnlyCollection<FirewallNativeValue> filterChanges)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(ruleChanges);
        ArgumentNullException.ThrowIfNull(filterChanges);
        if (ruleChanges.Count == 0 && filterChanges.Count == 0)
        {
            throw new ArgumentException("At least one firewall rule field must be changed.");
        }

        using var modified = CreateKeyOnlyRule(rule);
        foreach (var value in ruleChanges)
        {
            ValidateRuleProperty(value);
            modified.CimInstanceProperties.Add(CimProperty.Create(value.Name, value.Value, value.Type, CimFlags.Property));
        }

        using var options = CreatePolicyStoreOptions();
        AddFirewallFilterOptions(options, filterChanges);
        using var result = _session.ModifyInstance(NamespaceName, modified, options);
    }

    internal void ModifyConnectionSecurityRuleDescription(CimInstance rule, string description)
    {
        using var modified = CreateConnectionSecurityDescriptionUpdate(rule, description);
        using var options = CreatePolicyStoreOptions();
        using var result = _session.ModifyInstance(NamespaceName, modified, options);
    }

    internal CimInstance CreateFirewallRule(
        string nativeName,
        IReadOnlyCollection<FirewallNativeValue> ruleValues,
        IReadOnlyCollection<FirewallNativeValue> filterValues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeName);
        ArgumentNullException.ThrowIfNull(ruleValues);
        ArgumentNullException.ThrowIfNull(filterValues);
        using var instance = new CimInstance(FirewallRuleClass, NamespaceName);
        instance.CimInstanceProperties.Add(CimProperty.Create("InstanceID", nativeName, CimType.String, CimFlags.Property));
        foreach (var value in ruleValues)
        {
            ValidateRuleProperty(value);
            if (string.Equals(value.Name, "InstanceID", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The rule identity is supplied separately from editable properties.");
            }

            instance.CimInstanceProperties.Add(CimProperty.Create(value.Name, value.Value, value.Type, CimFlags.Property));
        }

        using var options = CreatePolicyStoreOptions();
        AddFirewallFilterOptions(options, filterValues);
        var created = _session.CreateInstance(NamespaceName, instance, options);
        _ownedInstances.Add(created);
        return created;
    }

    internal void DeleteRule(CimInstance rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        using var options = CreatePolicyStoreOptions();
        _session.DeleteInstance(NamespaceName, rule, options);
    }

    /// <summary>
    /// Invokes a documented rule method. Returns the UInt32 status, or null when the provider answered without one:
    /// MI providers report a failed method through <see cref="CimException"/>, so an absent status is unknown, not an
    /// error, and the caller must prove the result by rereading the rule.
    /// </summary>
    internal uint? InvokeRuleMethod(CimInstance rule, string methodName, string? argumentName = null, string? argumentValue = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (methodName is not ("Enable" or "Disable" or "Rename"))
        {
            throw new ArgumentOutOfRangeException(nameof(methodName), "Only documented rule methods are supported.");
        }

        using var parameters = new CimMethodParametersCollection();
        if (methodName == "Rename")
        {
            if (!string.Equals(argumentName, "NewName", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(argumentValue))
            {
                throw new ArgumentException("Rename requires a non-empty NewName value.", nameof(argumentValue));
            }

            parameters.Add(CimMethodParameter.Create("NewName", argumentValue, CimType.String, CimFlags.In));
        }
        else if (argumentName is not null || argumentValue is not null)
        {
            throw new ArgumentException("Enable and Disable do not accept parameters.");
        }

        using var options = CreatePolicyStoreOptions();
        using var result = _session.InvokeMethod(NamespaceName, rule, methodName, parameters, options);
        var returnValue = result.ReturnValue?.Value;
        return returnValue is null
            ? null
            : Convert.ToUInt32(returnValue, System.Globalization.CultureInfo.InvariantCulture);
    }
#endif

    public void Dispose()
    {
        Exception? disposalError = null;
        foreach (var instance in _ownedInstances)
        {
            try
            {
                instance.Dispose();
            }
            catch (Exception error)
            {
                disposalError ??= error;
            }
        }

        _ownedInstances.Clear();
        try
        {
            _session.Dispose();
        }
        catch (Exception error)
        {
            disposalError ??= error;
        }

        if (disposalError is not null)
        {
            ExceptionDispatchInfo.Capture(disposalError).Throw();
        }
    }

    private ImmutableArray<CimInstance> Query(string className, string policyStore = PolicyStore)
    {
        using var options = CreatePolicyStoreOptions(policyStore);
        var instances = ImmutableArray.CreateBuilder<CimInstance>();
        foreach (var instance in _session.QueryInstances(NamespaceName, "WQL", $"SELECT * FROM {className}", options))
        {
            _ownedInstances.Add(instance);
            instances.Add(instance);
        }

        return instances.ToImmutable();
    }

    private static CimInstance CreateKeyOnlyRule(CimInstance rule)
        => FirewallNativeRuleKeySchema.CreateKeyOnlyInstance(rule, NamespaceName);

    internal static CimInstance CreateConnectionSecurityDescriptionUpdate(CimInstance? rule, string? description)
    {
        if (rule is null || !string.Equals(
            rule.CimSystemProperties.ClassName,
            ConnectionSecurityRuleClass,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The local connection-security rule must be an MSFT_NetConSecRule instance.", nameof(rule));
        }

        ArgumentNullException.ThrowIfNull(description);
        if (description.Length > 32768 || description.Any(char.IsControl))
        {
            throw new ArgumentException("The local connection-security description is outside the supported text range.", nameof(description));
        }

        CimInstance modified = CreateKeyOnlyRule(rule);
        try
        {
            modified.CimInstanceProperties.Add(CimProperty.Create(
                "Description",
                description,
                CimType.String,
                CimFlags.Property));

            var submittedProperties = modified.CimInstanceProperties.ToArray();
            var expectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SystemName",
                "SystemCreationClassName",
                "CreationClassName",
                "PolicyRuleName",
                "Description",
            };
            if (submittedProperties.Length != expectedNames.Count ||
                submittedProperties.Any(property => !expectedNames.Contains(property.Name)) ||
                submittedProperties.Count(property => string.Equals(property.Name, "Description", StringComparison.OrdinalIgnoreCase)) != 1 ||
                submittedProperties.Any(property =>
                    string.Equals(property.Name, "Description", StringComparison.OrdinalIgnoreCase)
                        ? (property.Flags & CimFlags.Key) != 0 || property.CimType != CimType.String || property.Value is not string value || value != description
                        : (property.Flags & CimFlags.Key) == 0 || property.CimType != CimType.String))
            {
                throw new InvalidOperationException("The local connection-security update contains fields outside its four keys and Description.");
            }

            return modified;
        }
        catch
        {
            modified.Dispose();
            throw;
        }
    }

    private static void ValidateRuleProperty(FirewallNativeValue value)
    {
        if (value.Name is not ("ElementName" or "Description" or "RuleGroup" or "Profiles" or "Direction" or
            "Action" or "EdgeTraversalPolicy" or "LooseSourceMapping" or "LocalOnlyMapping" or "Owner" or
            "Platforms" or "PackageFamilyName" or "PolicyAppId" or "RemoteDynamicKeywordAddresses" or
            "Mode" or "InboundSecurity" or "OutboundSecurity" or "Profiles" or "RequireAuthorization" or
            "Users" or "Machines" or "LocalTunnelEndpoint" or "RemoteTunnelEndpointDNSName" or
            "RemoteTunnelEndpoint" or "BypassTunnelIfEncrypted" or "AllowSetKey" or "AllowWatchKey" or
            "MaxReturnPathLifetimeSeconds" or "MainModeCryptoSet" or "QuickModeCryptoSet" or
            "Phase1AuthSet" or "Phase2AuthSet" or "LimitNegotiation" or "TunnelType"))
        {
            throw new InvalidOperationException($"The native firewall update field '{value.Name}' is not in the allowlist.");
        }
    }

    private static void AddFirewallFilterOptions(CimOperationOptions options, IReadOnlyCollection<FirewallNativeValue> values)
    {
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "LocalAddress", "RemoteAddress", "Protocol", "LocalPort", "RemotePort", "IcmpType",
            "DynamicTransport", "Program", "Package", "Service", "InterfaceAlias", "InterfaceType",
            "LocalUser", "RemoteUser", "RemoteMachine", "Authentication", "Encryption", "OverrideBlockRules"
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (!names.Contains(value.Name) || !seen.Add(value.Name))
            {
                throw new InvalidOperationException("The native firewall filter update contains an unsupported or duplicate option.");
            }

            options.SetCustomOption(value.Name, value.Value, value.Type, mustComply: true);
        }
    }

    private static void ValidateAssociation(string associationClass, string resultClass)
    {
        bool supported = (associationClass, resultClass) is
            (FirewallRuleAddressAssociation, AddressFilterClass) or
            (FirewallRuleApplicationAssociation, ApplicationFilterClass) or
            (FirewallRuleInterfaceAssociation, InterfaceFilterClass) or
            (FirewallRuleInterfaceTypeAssociation, InterfaceTypeFilterClass) or
            (FirewallRuleProtocolPortAssociation, ProtocolPortFilterClass) or
            (FirewallRuleSecurityAssociation, SecurityFilterClass) or
            (FirewallRuleServiceAssociation, ServiceFilterClass);
        if (!supported)
        {
            throw new ArgumentOutOfRangeException(nameof(associationClass), "The association is not an allowlisted firewall rule filter.");
        }
    }

    private static CimOperationOptions CreatePolicyStoreOptions(string policyStore = PolicyStore)
    {
        var options = new CimOperationOptions();
        options.SetCustomOption("PolicyStore", policyStore, CimType.String, mustComply: true);
        return options;
    }
}

internal sealed record ProfilePropertyChange(string PropertyName, object Value);

internal sealed record FirewallNativeValue(string Name, object Value, CimType Type);

internal static class FirewallNativeRuleKeySchema
{
    private static readonly ImmutableArray<string> KeyNames =
    [
        "SystemName",
        "SystemCreationClassName",
        "CreationClassName",
        "PolicyRuleName",
    ];

    private static readonly ImmutableHashSet<string> SupportedClassNames =
        ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "MSFT_NetFirewallRule", "MSFT_NetConSecRule");

    internal static bool TryExtract(
        CimInstance? instance,
        out string className,
        out ImmutableArray<string> values,
        out string failureCode)
    {
        className = string.Empty;
        values = [];
        failureCode = string.Empty;
        if (instance is null)
        {
            failureCode = "MissingInstance";
            return false;
        }

        className = instance.CimSystemProperties.ClassName ?? string.Empty;
        if (!SupportedClassNames.Contains(className))
        {
            failureCode = "WrongClass";
            return false;
        }

        CimProperty[] properties = instance.CimInstanceProperties.ToArray();
        CimProperty[] keyProperties = properties
            .Where(property => (property.Flags & CimFlags.Key) != 0)
            .ToArray();
        if (keyProperties.Length != KeyNames.Length)
        {
            failureCode = "KeyCount";
            return false;
        }

        var extracted = ImmutableArray.CreateBuilder<string>(KeyNames.Length);
        foreach (string name in KeyNames)
        {
            CimProperty[] matches = properties
                .Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length == 0)
            {
                failureCode = "MissingKey";
                return false;
            }

            if (matches.Length != 1)
            {
                failureCode = "DuplicateKey";
                return false;
            }

            CimProperty property = matches[0];
            if ((property.Flags & CimFlags.Key) == 0)
            {
                failureCode = "KeyFlag";
                return false;
            }

            if (property.CimType != CimType.String)
            {
                failureCode = "KeyType";
                return false;
            }

            if (property.Value is not string value)
            {
                failureCode = property.Value is null ? "NullKey" : "NonStringKey";
                return false;
            }

            extracted.Add(value);
        }

        if (keyProperties.Any(property => !KeyNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase)))
        {
            failureCode = "UnexpectedKey";
            return false;
        }

        ImmutableArray<string> keyValues = extracted.ToImmutable();
        if (keyValues.All(string.IsNullOrEmpty))
        {
            failureCode = "AllKeysEmpty";
            return false;
        }

        values = keyValues;
        return true;
    }

    internal static CimInstance CreateKeyOnlyInstance(CimInstance? source, string namespaceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceName);
        if (!TryExtract(source, out string className, out ImmutableArray<string> values, out string failureCode))
        {
            throw new InvalidOperationException($"The native firewall rule key is unsupported ({failureCode}).");
        }

        var keyOnly = new CimInstance(className, namespaceName);
        for (int index = 0; index < KeyNames.Length; index++)
        {
            keyOnly.CimInstanceProperties.Add(CimProperty.Create(
                KeyNames[index],
                values[index],
                CimType.String,
                CimFlags.Property | CimFlags.Key));
        }

        return keyOnly;
    }

    internal static string GetIdentity(CimInstance? instance)
    {
        if (!TryExtract(instance, out _, out ImmutableArray<string> values, out string failureCode))
        {
            return "unsupported-native-identity:" + failureCode;
        }

        return "key:" + string.Join('|', values.Select(EscapeKeyValue));
    }

    private static string EscapeKeyValue(string value) =>
        value.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("|", "%7C", StringComparison.Ordinal);
}
