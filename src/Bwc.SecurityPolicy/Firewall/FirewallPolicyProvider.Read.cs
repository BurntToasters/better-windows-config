using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

public sealed partial class FirewallPolicyProvider
{
    private NativeReadState ReadState(NetSecuritySession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        session.ReadCancellation = cancellationToken;
        var observedAt = DateTimeOffset.UtcNow;
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        var nativeProfiles = new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase);
        var activeProfiles = new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase);
        var activeProfileErrors = new Dictionary<string, SecurityPolicyException>(StringComparer.OrdinalIgnoreCase);
        if (Family == SecurityPolicyFamily.Firewall)
        {
            ImmutableArray<CimInstance> localProfiles = ImmutableArray<CimInstance>.Empty;
            SecurityPolicyException? localProfileError = null;
            try
            {
                localProfiles = session.ReadProfiles();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                localProfileError = ToProviderException("ReadLocalFirewallProfiles", null, error);
            }

            ImmutableArray<CimInstance> effectiveProfiles = ImmutableArray<CimInstance>.Empty;
            try
            {
                effectiveProfiles = session.ReadActiveProfiles();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                var activeError = ToProviderException("ReadActiveFirewallProfiles", null, error);
                foreach (var profileName in ProfileNames)
                {
                    activeProfileErrors[profileName] = activeError;
                }
            }

            if (!effectiveProfiles.IsDefaultOrEmpty)
            {
                IndexActiveProfiles(effectiveProfiles, activeProfiles, activeProfileErrors);
            }
            else if (activeProfileErrors.Count == 0)
            {
                foreach (var profileName in ProfileNames)
                {
                    activeProfileErrors[profileName] = ProviderFailure(
                        "ReadActiveFirewallProfiles",
                        $"ActiveProfileMissing:{profileName}",
                        null);
                }
            }

            if (localProfileError is not null)
            {
                AppendFailedProfileEntries(entries, localProfileError, activeProfiles, activeProfileErrors);
            }
            else if (localProfiles.IsDefaultOrEmpty)
            {
                AppendFailedProfileEntries(
                    entries,
                    ProviderFailure("ReadLocalFirewallProfiles", "NoProfilesReturned", null),
                    activeProfiles,
                    activeProfileErrors);
            }
            else
            {
                AppendProfileEntries(localProfiles, entries, nativeProfiles, activeProfiles, activeProfileErrors);
            }
        }

        ImmutableArray<CimInstance> rules;
        try
        {
            rules = Family == SecurityPolicyFamily.Firewall
                ? session.ReadFirewallRules()
                : session.ReadConnectionSecurityRules();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            entries.Add(FailedOutcome(
                GetRuleEnumerationEntryId(),
                ToProviderException("ReadLocalPolicyRules", null, error)));
            rules = ImmutableArray<CimInstance>.Empty;
        }

        ImmutableArray<CimInstance> activeConnectionRules = ImmutableArray<CimInstance>.Empty;
        SecurityPolicyException? activeConnectionRuleError = null;
        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            try
            {
                activeConnectionRules = session.ReadActiveConnectionSecurityRules();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                activeConnectionRuleError = ToProviderException("ReadActiveConnectionSecurityRules", null, error);
            }

            entries.Add(CreateActiveConnectionSecurityEnumeration(activeConnectionRules, activeConnectionRuleError));
        }

        if (!entries.Any(entry => entry.EntryId == GetRuleEnumerationEntryId()))
        {
            AppendRuleEntries(session, rules, entries, cancellationToken, activeConnectionRules, activeConnectionRuleError);
        }

        var revision = CreateRevision(Family, entries, nativeProfiles);
        var snapshot = new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            observedAt,
            entries.ToImmutable());
        return new NativeReadState(snapshot, nativeProfiles, rules);
    }

    private void AppendRuleEntries(
        NetSecuritySession session,
        ImmutableArray<CimInstance> rules,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        CancellationToken cancellationToken,
        ImmutableArray<CimInstance> activeConnectionRules,
        SecurityPolicyException? activeConnectionRuleError)
    {
        var enumerationId = GetRuleEnumerationEntryId();
        entries.Add(ReadOutcome(
            enumerationId,
            SecurityPolicyValueKind.Integer,
            SecurityPolicyUnconstrainedValue.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyIntegerValue(rules.Length))));

        var identities = rules
            .Select(rule => (Rule: rule, Identity: GetNativeRuleIdentity(rule)))
            .ToImmutableArray();
        var duplicateIdentities = identities
            .GroupBy(pair => pair.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var pair in identities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = pair.Identity;
            var encoded = EncodeIdentity(identity);
            var prefix = $"{GetRulePrefix(Family)}.{encoded}";
            var identityEntryId = $"{prefix}.identity";
            var identityValue = new SecurityPolicyRuleReferenceValue(identity);
            if (duplicateIdentities.Contains(identity) || identity.StartsWith("unsupported-native-identity:", StringComparison.Ordinal))
            {
                var errorCode = duplicateIdentities.Contains(identity)
                    ? "DuplicateNativeIdentity"
                    : "StableNativeIdentityUnavailable";
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    identityEntryId,
                    SecurityPolicyEntryReadStatus.Unsupported,
                    CreateEntry(identityEntryId, SecurityPolicyValueKind.RuleReference, SecurityPolicyUnknownValueConstraint.Instance,
                        SecurityPolicyConfiguredValue.Configured(identityValue)),
                    ProviderFailure("ReadLocalPolicyRules", errorCode, null)));
            }
            else
            {
                entries.Add(ReadOutcome(
                    identityEntryId,
                    SecurityPolicyValueKind.RuleReference,
                    SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(identityValue)));
            }

            AddNativeRuleText(entries, $"{prefix}.display-name", pair.Rule, "DisplayName");
            // A firewall rule created with an empty Description reads back with a NULL one: the same native state.
            AddNativeRuleText(entries, $"{prefix}.description", pair.Rule, "Description",
                nullIsEmpty: Family == SecurityPolicyFamily.Firewall);

            if (Family == SecurityPolicyFamily.Firewall)
            {
                AddFirewallDirection(entries, $"{prefix}.direction", pair.Rule);
                AddFirewallRuleFields(pair.Rule, prefix, entries);
                AppendFirewallRuleFilters(session, pair.Rule, prefix, entries, cancellationToken);
            }
            else
            {
                AddConnectionSecurityField(entries, $"{prefix}.inbound-security", pair.Rule, "InboundSecurity");
                AddConnectionSecurityField(entries, $"{prefix}.outbound-security", pair.Rule, "OutboundSecurity");
                AddConnectionSecurityFields(pair.Rule, prefix, entries);
            }
        }

        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            ApplyActiveConnectionSecurityValues(rules, activeConnectionRules, activeConnectionRuleError, entries);
        }
    }

    private void AddFirewallRuleFields(
        CimInstance rule,
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries)
    {
        AddMappedEnum(entries, prefix + ".action", rule, "Action", "ReadLocalFirewallRules",
            (2, "allow"), (3, "allow-bypass"), (4, "block"));
        AddMappedEnum(entries, prefix + ".edge-traversal", rule, "EdgeTraversalPolicy", "ReadLocalFirewallRules",
            (0, "block"), (1, "allow"), (2, "defer-to-user"), (3, "defer-to-app"));
        AddNativeBoolean(entries, prefix + ".loose-source-mapping", rule, "LooseSourceMapping", "ReadLocalFirewallRules");
        AddNativeBoolean(entries, prefix + ".local-only-mapping", rule, "LocalOnlyMapping", "ReadLocalFirewallRules");
        AddNativeText(entries, prefix + ".rule-group", rule, "RuleGroup", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".platforms", rule, "Platforms");
        AddNativeText(entries, prefix + ".owner", rule, "Owner", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".package-family", rule, "PackageFamilyName", SecurityPolicyValueKind.String);
        AddNativeText(entries, prefix + ".policy-app-id", rule, "PolicyAppId", SecurityPolicyValueKind.String);
        AddNativeStringList(entries, prefix + ".remote-dynamic-keywords", rule, "RemoteDynamicKeywordAddresses");

        var enabledValue = GetCimValue(rule, "Enabled");
        if (enabledValue is null)
        {
            entries.Add(FailedOutcome(
                prefix + ".enabled",
                ProviderFailure("ReadLocalFirewallRules", "EnabledUnavailable", null)));
        }
        else
        {
            ushort raw = Convert.ToUInt16(enabledValue, CultureInfo.InvariantCulture);
            if (raw is not (1 or 2))
            {
                var entryId = prefix + ".enabled";
                entries.Add(new SecurityPolicyEntryReadOutcome(
                    entryId,
                    SecurityPolicyEntryReadStatus.Unsupported,
                    CreateEntry(entryId, SecurityPolicyValueKind.Boolean, SecurityPolicyUnknownValueConstraint.Instance,
                        SecurityPolicyConfiguredValue.Unknown),
                    ProviderFailure("ReadLocalFirewallRules", $"UnsupportedEnabled:{raw}", null)));
            }
            else
            {
                entries.Add(ReadOutcome(
                    prefix + ".enabled",
                    SecurityPolicyValueKind.Boolean,
                    SecurityPolicyUnconstrainedValue.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(raw == 1))));
            }
        }

        AddNativeProfileSelection(entries, prefix + ".profiles", rule, "Profiles");
    }

    private void AppendFirewallRuleFilters(
        NetSecuritySession session,
        CimInstance rule,
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        CancellationToken cancellationToken)
    {
        var cache = new Dictionary<string, FilterReadResult>(StringComparer.Ordinal);
        FilterReadResult Read(string associationClass, string resultClass)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = associationClass + "|" + resultClass;
            if (cache.TryGetValue(key, out FilterReadResult? cached))
            {
                return cached;
            }

            try
            {
                var result = new FilterReadResult(session.ReadAssociatedInstances(rule, associationClass, resultClass), null);
                cache.Add(key, result);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                var result = new FilterReadResult([], ToProviderException("ReadLocalFirewallRuleFilter", null, error));
                cache.Add(key, result);
                return result;
            }
        }

        var address = Read("MSFT_NetFirewallRuleFilterByAddress", "MSFT_NetAddressFilter");
        var application = Read("MSFT_NetFirewallRuleFilterByApplication", "MSFT_NetApplicationFilter");
        var service = Read("MSFT_NetFirewallRuleFilterByService", "MSFT_NetServiceFilter");
        var protocolPort = Read("MSFT_NetFirewallRuleFilterByProtocolPort", "MSFT_NetProtocolPortFilter");
        var @interface = Read("MSFT_NetFirewallRuleFilterByInterface", "MSFT_NetInterfaceFilter");
        var interfaceType = Read("MSFT_NetFirewallRuleFilterByInterfaceType", "MSFT_NetInterfaceTypeFilter");
        var security = Read("MSFT_NetFirewallRuleFilterBySecurity", "MSFT_NetNetworkLayerSecurityFilter");

        AddAssociatedFilterField(prefix, entries, address, "firewall.filter.address", "LocalAddress", "local-addresses", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, address, "firewall.filter.address", "RemoteAddress", "remote-addresses", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, application, "firewall.filter.application", "AppPath", "program", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, application, "firewall.filter.application", "Package", "package", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, service, "firewall.filter.service", "ServiceName", "service", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "Protocol", "protocol", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "LocalPort", "local-ports", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "RemotePort", "remote-ports", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, protocolPort, "firewall.filter.protocol-port", "IcmpType", "icmp-type", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, @interface, "firewall.filter.interface", "InterfaceAlias", "interfaces", SecurityPolicyValueKind.StringList);
        AddAssociatedFilterField(prefix, entries, interfaceType, "firewall.filter.interface-type", "InterfaceType", "interface-types", SecurityPolicyValueKind.Integer);
        if (security.Error is not null || security.Instances.Length != 1)
        {
            AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "Authentication", "authentication", SecurityPolicyValueKind.Enum);
            AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "Encryption", "encryption", SecurityPolicyValueKind.Enum);
        }
        else
        {
            CimInstance securityFilter = security.Instances[0];
            AddMappedEnum(entries, prefix + ".authentication", securityFilter, "Authentication", "ReadLocalFirewallRuleFilter",
                (0, "not-required"), (1, "required"), (2, "no-encap"));
            AddMappedEnum(entries, prefix + ".encryption", securityFilter, "Encryption", "ReadLocalFirewallRuleFilter",
                (0, "not-required"), (1, "required"), (2, "dynamic"));
        }
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "LocalUsers", "local-users", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "RemoteUsers", "remote-users", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "RemoteMachines", "remote-machines", SecurityPolicyValueKind.String);
        AddAssociatedFilterField(prefix, entries, security, "firewall.filter.security", "OverrideBlockRules", "override-block-rules", SecurityPolicyValueKind.Boolean);
    }

    private const string AnyFilterValue = "Any";

    private static readonly ImmutableHashSet<string> NullMeansAnyFilterProperties = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, "LocalAddress", "RemoteAddress", "LocalPort", "RemotePort", "ServiceName", "AppPath");

    private void AddAssociatedFilterField(
        string prefix,
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        FilterReadResult filters,
        string association,
        string propertyName,
        string token,
        SecurityPolicyValueKind kind)
    {
        var entryId = prefix + "." + token;
        if (filters.Error is not null)
        {
            entries.Add(FailedOutcome(entryId, WithEntryId(filters.Error, entryId)));
            return;
        }

        if (filters.Instances.Length != 1)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Failed,
                Error: WithEntryId(ProviderFailure("ReadLocalFirewallRuleFilter", $"{association}Count:{filters.Instances.Length}", null), entryId)));
            return;
        }

        CimInstance filter = filters.Instances[0];
        if (Family == SecurityPolicyFamily.Firewall && NullMeansAnyFilterProperties.Contains(propertyName) &&
            kind is SecurityPolicyValueKind.String or SecurityPolicyValueKind.StringList &&
            GetCimValue(filter, propertyName) is null &&
            filter.CimInstanceProperties.Any(property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)))
        {
            // The property exists and is NULL, which is how the native filter reports Any.
            // A missing property or a wrong type stays as before.
            entries.Add(kind == SecurityPolicyValueKind.String
                ? ReadOutcome(
                    entryId,
                    kind,
                    new SecurityPolicyStringConstraint(0, 32768),
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(AnyFilterValue)))
                : ReadOutcome(
                    entryId,
                    kind,
                    new SecurityPolicyStringListConstraint(0, 256),
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue([AnyFilterValue]))));
            return;
        }

        switch (kind)
        {
            case SecurityPolicyValueKind.String:
                AddNativeText(entries, entryId, filter, propertyName, kind);
                break;
            case SecurityPolicyValueKind.StringList:
                AddNativeStringList(entries, entryId, filter, propertyName);
                break;
            case SecurityPolicyValueKind.Boolean:
                AddNativeBoolean(entries, entryId, filter, propertyName, "ReadLocalFirewallRuleFilter");
                break;
            case SecurityPolicyValueKind.Integer:
                AddNativeInteger(entries, entryId, filter, propertyName, "ReadLocalFirewallRuleFilter");
                break;
            default:
                entries.Add(FailedOutcome(entryId, ProviderFailure("ReadLocalFirewallRuleFilter", "UnsupportedFilterValueKind", null)));
                break;
        }
    }

    private void AddMappedEnum(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation,
        params (ushort NativeValue, string ValueId)[] values)
    {
        var rawValue = GetCimValue(instance, propertyName);
        if (rawValue is null)
        {
            entries.Add(FailedOutcome(entryId, ProviderFailure(operation, $"{propertyName}Unavailable", null)));
            return;
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(rawValue, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, ToProviderException(operation, entryId, error)));
            return;
        }

        string? valueId = values.Where(pair => pair.NativeValue == raw).Select(pair => pair.ValueId).FirstOrDefault();
        if (valueId is null)
        {
            entries.Add(UnsupportedNativeEnum(entryId, SecurityPolicyValueKind.Enum, $"native-{raw}",
                ProviderFailure(operation, $"Unsupported{propertyName}:{raw}", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.Enum,
            new SecurityPolicyEnumConstraint(values.Select(pair => pair.ValueId).ToImmutableArray()),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(valueId))));
    }

    private void AddNativeBoolean(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(FailedOutcome(entryId, ProviderFailure(operation, $"{propertyName}Unavailable", null)));
            return;
        }

        try
        {
            entries.Add(ReadOutcome(
                entryId,
                SecurityPolicyValueKind.Boolean,
                SecurityPolicyUnconstrainedValue.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyBooleanValue(Convert.ToBoolean(value, CultureInfo.InvariantCulture)))));
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, ToProviderException(operation, entryId, error)));
        }
    }

    private void AddNativeInteger(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        string operation)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, SecurityPolicyValueKind.Integer, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        try
        {
            entries.Add(ReadOutcome(
                entryId,
                SecurityPolicyValueKind.Integer,
                SecurityPolicyUnknownValueConstraint.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyIntegerValue(Convert.ToInt64(value, CultureInfo.InvariantCulture)))));
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, ToProviderException(operation, entryId, error)));
        }
    }

    private void AddNativeText(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName,
        SecurityPolicyValueKind kind)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, kind, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        if (value is not string text)
        {
            entries.Add(FailedOutcome(entryId, ProviderFailure("ReadLocalPolicyRuleText", $"{propertyName}TypeMismatch", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            kind,
            new SecurityPolicyStringConstraint(0, 32768),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(text))));
    }

    private void AddNativeStringList(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unknown,
                CreateEntry(entryId, SecurityPolicyValueKind.StringList, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Unknown)));
            return;
        }

        if (value is not IEnumerable<string> values)
        {
            entries.Add(FailedOutcome(entryId, ProviderFailure("ReadLocalPolicyRuleList", $"{propertyName}TypeMismatch", null)));
            return;
        }

        string[] exact = values.ToArray();
        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.StringList,
            new SecurityPolicyStringListConstraint(0, 256),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue(exact))));
    }

    private void AddNativeProfileSelection(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance instance,
        string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        if (value is null)
        {
            entries.Add(FailedOutcome(entryId, ProviderFailure("ReadLocalPolicyRules", $"{propertyName}Unavailable", null)));
            return;
        }

        ushort raw;
        try
        {
            raw = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
        {
            entries.Add(FailedOutcome(entryId, ToProviderException("ReadLocalPolicyRules", entryId, error)));
            return;
        }

        if ((raw & ~0x7) != 0)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                CreateEntry(entryId, SecurityPolicyValueKind.StringList, SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue([$"native-{raw}"]))),
                ProviderFailure("ReadLocalPolicyRules", $"Unsupported{propertyName}:{raw}", null)));
            return;
        }

        ImmutableArray<string> profiles;
        if (raw == 0)
        {
            profiles = ["any"];
        }
        else
        {
            var builder = ImmutableArray.CreateBuilder<string>();
            if ((raw & 0x1) != 0) builder.Add("domain");
            if ((raw & 0x2) != 0) builder.Add("private");
            if ((raw & 0x4) != 0) builder.Add("public");
            profiles = builder.ToImmutable();
        }
        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.StringList,
            new SecurityPolicyStringListConstraint(1, 3),
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringListValue(profiles))));
    }

    private SecurityPolicyEntryReadOutcome UnsupportedNativeEnum(
        string entryId,
        SecurityPolicyValueKind kind,
        string valueId,
        SecurityPolicyException error) =>
        new(
            entryId,
            SecurityPolicyEntryReadStatus.Unsupported,
            CreateEntry(entryId, kind, SecurityPolicyUnknownValueConstraint.Instance,
                SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(valueId))),
            WithEntryId(error, entryId));

    private static SecurityPolicyException WithEntryId(SecurityPolicyException error, string entryId) =>
        string.Equals(error.EntryId, entryId, StringComparison.Ordinal)
            ? error
            : new SecurityPolicyException(error.Family, error.Operation, entryId, error.NativeErrorCode, error.Message, error.InnerException);

    private void AddFirewallDirection(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance rule)
    {
        var value = GetCimValue(rule, "Direction");
        if (value is null)
        {
            entries.Add(FailedOutcome(
                entryId,
                ProviderFailure("ReadLocalFirewallRules", "DirectionUnavailable", null)));
            return;
        }

        var raw = Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        var direction = raw switch
        {
            1 => "inbound",
            2 => "outbound",
            _ => null
        };
        if (direction is null)
        {
            entries.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                CreateEntry(
                    entryId,
                    SecurityPolicyValueKind.Enum,
                    SecurityPolicyUnknownValueConstraint.Instance,
                    SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue($"native-{raw}"))),
                ProviderFailure("ReadLocalFirewallRules", $"UnsupportedDirection:{raw}", null)));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.Enum,
            SecurityPolicyUnknownValueConstraint.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(direction))));
    }

    private void AddNativeRuleText(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder entries,
        string entryId,
        CimInstance rule,
        string propertyName,
        bool nullIsEmpty = false)
    {
        var value = GetString(rule, propertyName);
        if (value is null && nullIsEmpty && GetCimValue(rule, propertyName) is null &&
            rule.CimInstanceProperties.Any(property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)))
        {
            // The property exists and is NULL (unset); a property that is missing or not a string stays a failed entry.
            value = string.Empty;
        }

        if (value is null)
        {
            entries.Add(FailedOutcome(
                entryId,
                new SecurityPolicyException(
                    Family,
                    "ReadLocalPolicyRules",
                    entryId,
                    new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, $"{propertyName}Unavailable"),
                    "The local rule provider did not return the requested text property.")));
            return;
        }

        entries.Add(ReadOutcome(
            entryId,
            SecurityPolicyValueKind.String,
            SecurityPolicyUnknownValueConstraint.Instance,
            SecurityPolicyConfiguredValue.Configured(new SecurityPolicyStringValue(value))));
    }

    private string GetRuleEnumerationEntryId() => Family switch
    {
        SecurityPolicyFamily.Firewall => "firewall.rules.enumeration",
        SecurityPolicyFamily.ConnectionSecurity => "connection-security.rules.enumeration",
        _ => throw new ArgumentOutOfRangeException(nameof(Family), Family, "The family is not a rule family.")
    };

    private static string GetNativeRuleIdentity(CimInstance rule)
        => FirewallNativeRuleKeySchema.GetIdentity(rule);

    private static object? GetCimValue(CimInstance instance, string propertyName) =>
        instance.CimInstanceProperties.FirstOrDefault(
            property => string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string? GetString(CimInstance instance, string propertyName)
    {
        var value = GetCimValue(instance, propertyName);
        return value as string;
    }

    private static SecurityPolicyEntryReadOutcome ReadOutcome(
        string entryId,
        SecurityPolicyValueKind kind,
        SecurityPolicyValueConstraint constraint,
        SecurityPolicyConfiguredValue configured) =>
        new(
            entryId,
            SecurityPolicyEntryReadStatus.Read,
            CreateEntry(entryId, kind, constraint, configured));

    private static SecurityPolicyEntryReadOutcome FailedOutcome(
        string entryId,
        SecurityPolicyException error)
    {
        var entryError = string.Equals(error.EntryId, entryId, StringComparison.Ordinal)
            ? error
            : new SecurityPolicyException(
                error.Family,
                error.Operation,
                entryId,
                error.NativeErrorCode,
                error.Message,
                error.InnerException);
        return new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Failed, Error: entryError);
    }

    private static SecurityPolicyEntrySnapshot CreateEntry(
        string entryId,
        SecurityPolicyValueKind kind,
        SecurityPolicyValueConstraint constraint,
        SecurityPolicyConfiguredValue configured,
        SecurityPolicyEffectiveValue? effective = null) =>
        new(
            new SecurityPolicyEntryDefinition(entryId, kind, constraint),
            configured,
            effective ?? SecurityPolicyEffectiveValue.Unknown);

    private SecurityPolicyFamilySnapshot CreateFailedSnapshot(SecurityPolicyException error, DateTimeOffset observedAt)
    {
        var entries = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        if (Family == SecurityPolicyFamily.Firewall)
        {
            AppendFailedProfileEntries(
                entries,
                error,
                new Dictionary<string, CimInstance>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, SecurityPolicyException>(StringComparer.OrdinalIgnoreCase));
        }

        entries.Add(FailedOutcome(GetRuleEnumerationEntryId(), error));
        if (Family == SecurityPolicyFamily.ConnectionSecurity)
        {
            entries.Add(CreateActiveConnectionSecurityEnumeration([], error));
        }

        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            CreateRevision(Family, entries),
            observedAt,
            entries.ToImmutable());
    }
}
