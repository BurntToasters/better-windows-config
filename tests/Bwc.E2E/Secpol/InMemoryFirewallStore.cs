#if !BWC_E2E
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy.Firewall;
using Microsoft.Management.Infrastructure;

namespace Bwc.E2E.Secpol;

/// <summary>
/// A local firewall policy store in memory for the engine tests. It answers in the form of Windows and not in the form
/// that was written: a subnet comes back with a mask, a range of one address as one address, an IPv6 address in short
/// form, protocol 6 as TCP, and Any as a NULL property. The forms were observed on real rules and on the Windows firewall
/// API. Nothing outside the process is read or written.
/// </summary>
internal sealed class InMemoryFirewallStore : IPolicyRefresher
{
    internal sealed class Rule
    {
        internal required string Name { get; init; }

        internal string DisplayName { get; set; } = string.Empty;

        internal string Description { get; set; } = string.Empty;

        internal ushort Direction { get; set; } = 1;

        internal ushort Action { get; set; } = 4;

        internal ushort Profiles { get; set; }

        internal bool Enabled { get; set; }

        /// <summary>The filter options as they were sent.</summary>
        internal Dictionary<string, object> Filters { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Every native write and every refresh in order. Reads are not listed.</summary>
    internal List<string> Log { get; } = [];

    internal List<Rule> Rules { get; } = [];

    internal List<Rule> ConnectionRules { get; } = [];

    /// <summary>Enabled, inbound and outbound action of each profile, configured and effective.</summary>
    internal Dictionary<string, ushort[]> Profiles { get; } = NewProfiles(2, 0, 0);

    internal Dictionary<string, ushort[]> ActiveProfiles { get; } = NewProfiles(1, 4, 2);

    internal bool ActiveReadFails { get; set; }

    internal bool CloseFails { get; set; }

    internal int RefreshError { get; set; }

    internal int OpenSessions { get; private set; }

    /// <summary>Throws before the write with this number, counted from 1.</summary>
    internal int FailWriteNumber { get; set; }

    internal Exception WriteError { get; set; } = new InvalidOperationException("The test store refused this write.");

    /// <summary>Replaces the returned value of a filter property, for a store that does not keep what was written.</summary>
    internal Dictionary<string, string[]> ReturnedInstead { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs after each write, for a change or a cancel in the middle of an apply.</summary>
    internal Action? AfterWrite { get; set; }

    /// <summary>Runs before each read of a rule filter, with the rule and the filter class.</summary>
    internal Action<Rule, string>? BeforeFilterRead { get; set; }

    internal int Writes => Log.Count(entry => entry != RefreshEntry);

    internal int Refreshes => Log.Count(entry => entry == RefreshEntry);

    internal const string RefreshEntry = "refresh:Machine";

    /// <summary>The identity that the engine builds from the four native keys.</summary>
    internal static string IdentityOf(Rule rule) => $"key:|||{rule.Name}";

    internal FirewallPolicyProvider Provider(Bwc.SecurityPolicy.SecurityPolicyFamily family) => new(family, Open, this);

    public void Refresh(GpoSide side)
    {
        Log.Add("refresh:" + side);
        if (RefreshError != 0)
        {
            throw new GpoStoreException(
                GpoStoreFailure.RefreshFailed, "Refresh", side.ToString(), RefreshError, $"Refreshing failed (Win32 {RefreshError}).");
        }
    }

    internal NetSecuritySession Open()
    {
        OpenSessions++;
        return new Session(this);
    }

    private static Dictionary<string, ushort[]> NewProfiles(ushort enabled, ushort inbound, ushort outbound) =>
        new[] { "Domain", "Private", "Public" }.ToDictionary(name => name, _ => new[] { enabled, inbound, outbound }, StringComparer.Ordinal);

    private void BeforeWrite()
    {
        if (FailWriteNumber != 0 && Writes + 1 == FailWriteNumber)
        {
            throw WriteError;
        }
    }

    private void Wrote(string entry)
    {
        Log.Add(entry);
        AfterWrite?.Invoke();
    }

    private sealed class Session(InMemoryFirewallStore store) : NetSecuritySession
    {
        internal override ImmutableArray<CimInstance> ReadProfiles() => Profiles(store.Profiles);

        internal override ImmutableArray<CimInstance> ReadActiveProfiles() =>
            store.ActiveReadFails ? throw new UnauthorizedAccessException("The active store is denied.") : Profiles(store.ActiveProfiles);

        internal override ImmutableArray<CimInstance> ReadFirewallRules() => [.. store.Rules.Select(FirewallRule)];

        internal override ImmutableArray<CimInstance> ReadConnectionSecurityRules() => [.. store.ConnectionRules.Select(ConnectionRule)];

        internal override ImmutableArray<CimInstance> ReadActiveConnectionSecurityRules() =>
            store.ActiveReadFails ? throw new UnauthorizedAccessException("The active store is denied.") : [];

        internal override ImmutableArray<CimInstance> ReadAssociatedInstances(CimInstance source, string associationClass, string resultClass)
        {
            Rule rule = Find(store.Rules, source);
            store.BeforeFilterRead?.Invoke(rule, resultClass);
            CimInstance filter = new(resultClass);
            switch (resultClass)
            {
                case "MSFT_NetAddressFilter":
                    AddList(filter, "LocalAddress", rule, "LocalAddress", AddressOfWindows);
                    AddList(filter, "RemoteAddress", rule, "RemoteAddress", AddressOfWindows);
                    break;
                case "MSFT_NetApplicationFilter":
                    AddText(filter, "AppPath", rule, "Program");
                    AddText(filter, "Package", rule, "Package");
                    break;
                case "MSFT_NetServiceFilter":
                    AddText(filter, "ServiceName", rule, "Service");
                    break;
                case "MSFT_NetProtocolPortFilter":
                    Add(filter, "Protocol", ProtocolOfWindows((string)rule.Filters.GetValueOrDefault("Protocol", "Any")), CimType.String);
                    AddList(filter, "LocalPort", rule, "LocalPort", PortOfWindows);
                    AddList(filter, "RemotePort", rule, "RemotePort", PortOfWindows);
                    Add(filter, "IcmpType", null, CimType.StringArray);
                    break;
                case "MSFT_NetInterfaceFilter":
                    AddList(filter, "InterfaceAlias", rule, "InterfaceAlias", text => text);
                    break;
                case "MSFT_NetInterfaceTypeFilter":
                    Add(filter, "InterfaceType", 0u, CimType.UInt32);
                    break;
                case "MSFT_NetNetworkLayerSecurityFilter":
                    Add(filter, "Authentication", (ushort)0, CimType.UInt16);
                    Add(filter, "Encryption", (ushort)0, CimType.UInt16);
                    Add(filter, "OverrideBlockRules", false, CimType.Boolean);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(resultClass), resultClass, "The engine reads no other filter.");
            }

            return [filter];
        }

        internal override void ModifyFirewallProfile(CimInstance profile, IReadOnlyCollection<ProfilePropertyChange> changes)
        {
            store.BeforeWrite();
            string name = (string)profile.CimInstanceProperties["Name"].Value;
            foreach (ProfilePropertyChange change in changes)
            {
                int index = Array.IndexOf(["Enabled", "DefaultInboundAction", "DefaultOutboundAction"], change.PropertyName);
                store.Profiles[name][index] = Convert.ToUInt16(change.Value, CultureInfo.InvariantCulture);
            }

            store.Wrote("profile:" + name);
        }

        internal override void ModifyFirewallRule(
            CimInstance rule,
            IReadOnlyCollection<FirewallNativeValue> ruleChanges,
            IReadOnlyCollection<FirewallNativeValue> filterChanges)
        {
            store.BeforeWrite();
            Rule target = Find(store.Rules, rule);
            Change(target, ruleChanges, filterChanges);
            store.Wrote("modify:" + target.Name);
        }

        internal override void ModifyConnectionSecurityRuleDescription(CimInstance rule, string description)
        {
            store.BeforeWrite();
            Rule target = Find(store.ConnectionRules, rule);
            target.Description = description;
            store.Wrote("description:" + target.Name);
        }

        internal override CimInstance CreateFirewallRule(
            string nativeName,
            IReadOnlyCollection<FirewallNativeValue> ruleValues,
            IReadOnlyCollection<FirewallNativeValue> filterValues)
        {
            store.BeforeWrite();
            Rule created = new() { Name = nativeName };
            Change(created, ruleValues, filterValues);
            store.Rules.Add(created);
            store.Wrote("create");
            return FirewallRule(created);
        }

        internal override void DeleteRule(CimInstance rule)
        {
            store.BeforeWrite();
            Rule target = Find(store.Rules, rule);
            store.Rules.Remove(target);
            store.Wrote("delete:" + target.Name);
        }

        internal override uint? InvokeRuleMethod(CimInstance rule, string methodName)
        {
            store.BeforeWrite();
            Find(store.Rules, rule).Enabled = methodName == "Enable";
            store.Wrote(methodName.ToLowerInvariant());
            return null;
        }

        protected override void CloseNative()
        {
            store.OpenSessions--;
            if (store.CloseFails)
            {
                throw new InvalidOperationException("The test store could not close its session.");
            }
        }

        private static void Change(Rule rule, IReadOnlyCollection<FirewallNativeValue> values, IReadOnlyCollection<FirewallNativeValue> filters)
        {
            foreach (FirewallNativeValue value in values)
            {
                switch (value.Name)
                {
                    case "ElementName": rule.DisplayName = (string)value.Value; break;
                    case "Description": rule.Description = (string)value.Value; break;
                    case "Direction": rule.Direction = (ushort)value.Value; break;
                    case "Action": rule.Action = (ushort)value.Value; break;
                    case "Profiles": rule.Profiles = (ushort)value.Value; break;
                    default: throw new ArgumentOutOfRangeException(nameof(values), value.Name, "The tests change no other rule property.");
                }
            }

            foreach (FirewallNativeValue filter in filters)
            {
                rule.Filters[filter.Name] = filter.Value;
            }
        }

        private static Rule Find(List<Rule> rules, CimInstance instance) =>
            rules.Single(rule => rule.Name == (string)instance.CimInstanceProperties["PolicyRuleName"].Value);

        private static ImmutableArray<CimInstance> Profiles(Dictionary<string, ushort[]> profiles) =>
        [
            .. profiles.Select(pair =>
            {
                CimInstance instance = new("MSFT_NetFirewallProfile");
                Add(instance, "InstanceID", "profile|" + pair.Key, CimType.String);
                Add(instance, "Name", pair.Key, CimType.String);
                Add(instance, "Enabled", pair.Value[0], CimType.UInt16);
                Add(instance, "DefaultInboundAction", pair.Value[1], CimType.UInt16);
                Add(instance, "DefaultOutboundAction", pair.Value[2], CimType.UInt16);
                return instance;
            }),
        ];

        private static CimInstance RuleInstance(string className, Rule rule)
        {
            CimInstance instance = new(className);
            foreach (string key in new[] { "SystemName", "SystemCreationClassName", "CreationClassName", "PolicyRuleName" })
            {
                instance.CimInstanceProperties.Add(CimProperty.Create(
                    key, key == "PolicyRuleName" ? rule.Name : string.Empty, CimType.String, CimFlags.Property | CimFlags.Key));
            }

            Add(instance, "DisplayName", rule.DisplayName, CimType.String);
            Add(instance, "Description", rule.Description.Length == 0 && className == "MSFT_NetFirewallRule" ? null : rule.Description, CimType.String);
            Add(instance, "Profiles", rule.Profiles, CimType.UInt16);
            return instance;
        }

        private static CimInstance FirewallRule(Rule rule)
        {
            CimInstance instance = RuleInstance("MSFT_NetFirewallRule", rule);
            Add(instance, "Direction", rule.Direction, CimType.UInt16);
            Add(instance, "Action", rule.Action, CimType.UInt16);
            Add(instance, "Enabled", (ushort)(rule.Enabled ? 1 : 2), CimType.UInt16);
            Add(instance, "EdgeTraversalPolicy", (ushort)0, CimType.UInt16);
            Add(instance, "LooseSourceMapping", false, CimType.Boolean);
            Add(instance, "LocalOnlyMapping", false, CimType.Boolean);
            return instance;
        }

        private static CimInstance ConnectionRule(Rule rule)
        {
            CimInstance instance = RuleInstance("MSFT_NetConSecRule", rule);
            Add(instance, "InboundSecurity", (ushort)1, CimType.UInt16);
            Add(instance, "OutboundSecurity", (ushort)1, CimType.UInt16);
            Add(instance, "Mode", (ushort)3, CimType.UInt16);
            return instance;
        }

        private static void Add(CimInstance instance, string name, object? value, CimType type) =>
            instance.CimInstanceProperties.Add(CimProperty.Create(name, value, type, CimFlags.Property));

        private static void AddText(CimInstance filter, string property, Rule rule, string option) =>
            Add(filter, property, rule.Filters.GetValueOrDefault(option) is string text && text != "Any" ? text : null, CimType.String);

        private void AddList(CimInstance filter, string property, Rule rule, string option, Func<string, string> returned)
        {
            string[]? values = store.ReturnedInstead.GetValueOrDefault(property) ?? rule.Filters.GetValueOrDefault(option) as string[];
            Add(filter, property, values is null || values is ["Any"] ? null : values.Select(returned).Reverse().ToArray(), CimType.StringArray);
        }

        private static string ProtocolOfWindows(string sent) => sent switch
        {
            "1" => "ICMPv4",
            "6" => "TCP",
            "17" => "UDP",
            "58" => "ICMPv6",
            _ => sent,
        };

        private static string PortOfWindows(string sent) => sent.Split('-') is [var first, var last] && first == last ? first : sent;

        private static string AddressOfWindows(string sent)
        {
            if (sent.Split('-') is [var first, var last])
            {
                return first == last ? IPAddress.Parse(first).ToString() : $"{IPAddress.Parse(first)}-{IPAddress.Parse(last)}";
            }

            string[] parts = sent.Split('/');
            if (!IPAddress.TryParse(parts[0], out IPAddress? address))
            {
                return sent;
            }

            if (parts.Length == 1 || address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return parts.Length == 1 ? address.ToString() : $"{address}/{parts[1]}";
            }

            uint mask = parts[1].Contains('.', StringComparison.Ordinal)
                ? Number(IPAddress.Parse(parts[1]))
                : uint.MaxValue << (32 - int.Parse(parts[1], CultureInfo.InvariantCulture));
            return mask == uint.MaxValue ? address.ToString() : $"{Address(Number(address) & mask)}/{Address(mask)}";
        }

        private static uint Number(IPAddress address) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());

        private static IPAddress Address(uint number)
        {
            byte[] bytes = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, number);
            return new IPAddress(bytes);
        }
    }
}
#endif
