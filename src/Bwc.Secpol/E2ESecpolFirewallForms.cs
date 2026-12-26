#if BWC_E2E
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;

namespace Bwc.Secpol;

/// <summary>
/// Gives a value of a firewall rule the form in which Windows returns it. The E2E fixture stores this form, so that a page
/// which compares its text with the returned text is seen in the tests. The forms were observed on real rules.
/// </summary>
internal static class E2ESecpolFirewallForms
{
    private static readonly string[] ProtocolWords = ["Any", "TCP", "UDP", "ICMPv4", "ICMPv6"];
    private static readonly string[] PortWords = ["Any", "RPC", "RPCEPMap", "IPHTTPSIn", "IPHTTPSOut", "Teredo", "PlayToDiscovery"];
    private static readonly string[] AddressWords =
    [
        "Any",
        .. new[]
        {
            "LocalSubnet", "DNS", "DHCP", "WINS", "DefaultGateway", "Internet", "Intranet", "IntranetRemoteAccess", "PlayToDevice",
            "CaptivePortal",
        }.SelectMany(word => new[] { word, word + "4", word + "6" }),
    ];

    internal static SecurityPolicyValue AsReturned(string field, SecurityPolicyValue value) => (field, value) switch
    {
        ("protocol", SecurityPolicyStringValue text) => new SecurityPolicyStringValue(Protocol(text.Value)),
        ("program", SecurityPolicyStringValue text) => new SecurityPolicyStringValue(Spelled(["Any", "System"], text.Value)),
        ("service", SecurityPolicyStringValue text) => new SecurityPolicyStringValue(Spelled(["Any"], text.Value)),
        ("profiles", SecurityPolicyStringListValue list) => new SecurityPolicyStringListValue(Profiles(list)),
        ("local-ports" or "remote-ports", SecurityPolicyStringListValue list) =>
            new SecurityPolicyStringListValue(list.Values.Select(Port)),
        ("local-addresses" or "remote-addresses", SecurityPolicyStringListValue list) =>
            new SecurityPolicyStringListValue(list.Values.Select(Address)),
        _ => value,
    };

    internal static FirewallRuleDraft AsReturned(FirewallRuleDraft draft) => new(
        draft.DisplayName,
        draft.Description,
        draft.Direction,
        draft.Action,
        Text("protocol", draft.Protocol),
        List("local-ports", draft.LocalPorts),
        List("remote-ports", draft.RemotePorts),
        List("local-addresses", draft.LocalAddresses),
        List("remote-addresses", draft.RemoteAddresses),
        Text("program", draft.Program),
        Text("service", draft.Service),
        List("profiles", draft.Profiles));

    private static string Text(string field, string value) =>
        ((SecurityPolicyStringValue)AsReturned(field, new SecurityPolicyStringValue(value))).Value;

    private static IEnumerable<string> List(string field, IEnumerable<string> values) =>
        ((SecurityPolicyStringListValue)AsReturned(field, new SecurityPolicyStringListValue(values))).Values;

    private static string Spelled(IEnumerable<string> words, string text) =>
        words.FirstOrDefault(word => string.Equals(word, text, StringComparison.OrdinalIgnoreCase)) ?? text;

    private static string Protocol(string text) => text switch
    {
        "1" => "ICMPv4",
        "6" => "TCP",
        "17" => "UDP",
        "58" => "ICMPv6",
        _ => Spelled(ProtocolWords, text),
    };

    /// <summary>The three profiles together are the native value 0, which is read as any.</summary>
    private static IEnumerable<string> Profiles(SecurityPolicyStringListValue list)
    {
        string[] tokens = [.. list.Values.Select(value => value.ToLowerInvariant()).Distinct(StringComparer.Ordinal)];
        return tokens.Length == 3 ? ["any"] : tokens;
    }

    private static string Port(string text)
    {
        ushort[] numbers = [.. text.Split('-').Select(part =>
            ushort.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out ushort number) ? number : (ushort)0)];
        bool isNumber = text.Length > 0 && text.All(ch => char.IsAsciiDigit(ch) || ch == '-');
        return !isNumber
            ? Spelled(PortWords, text)
            : numbers[0] == numbers[^1]
                ? numbers[0].ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{numbers[0]}-{numbers[^1]}");
    }

    private static string Address(string text)
    {
        string[] range = text.Split('-');
        if (range.Length == 2 && IPAddress.TryParse(range[0], out IPAddress? first) && IPAddress.TryParse(range[1], out IPAddress? last))
        {
            return first.Equals(last) ? first.ToString() : $"{first}-{last}";
        }

        string[] subnet = text.Split('/');
        if (!IPAddress.TryParse(subnet[0], out IPAddress? address))
        {
            return Spelled(AddressWords, text);
        }

        if (subnet.Length == 1)
        {
            return address.ToString();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return $"{address}/{subnet[1]}";
        }

        uint mask = int.TryParse(subnet[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix)
            ? prefix == 0 ? 0 : uint.MaxValue << (32 - prefix)
            : Number(IPAddress.Parse(subnet[1]));
        return mask == uint.MaxValue ? address.ToString() : $"{FromNumber(Number(address) & mask)}/{FromNumber(mask)}";
    }

    private static uint Number(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());

    private static IPAddress FromNumber(uint number)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, number);
        return new IPAddress(bytes);
    }
}
#endif
