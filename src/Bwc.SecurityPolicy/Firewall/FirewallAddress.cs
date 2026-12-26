using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>
/// One address condition of a firewall rule as a family with a first and a last address. A single address, a prefix, a
/// mask and a range are the same kind of thing for Windows, and Windows returns another form than it got.
/// </summary>
internal readonly record struct FirewallAddress(AddressFamily Family, UInt128 First, UInt128 Last)
{
    /// <summary>The words for remote addresses as Windows spells them. A 4 or 6 at the end means one family.</summary>
    internal static readonly ImmutableArray<string> Words =
    [
        .. new[]
        {
            "LocalSubnet", "DNS", "DHCP", "WINS", "DefaultGateway", "Internet", "Intranet", "IntranetRemoteAccess", "PlayToDevice",
            "CaptivePortal",
        }.SelectMany(word => new[] { word, word + "4", word + "6" }),
    ];

    internal static bool IsWord(string text) => Words.Contains(text, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads an address, a prefix, an IPv4 mask, or a range. <see cref="IPAddress.TryParse(string, out IPAddress)"/> alone
    /// is not enough: it takes <c>10</c>, <c>192.168.1</c> and octal parts and makes another address of them.
    /// </summary>
    internal static bool TryParse(string text, out FirewallAddress address)
    {
        address = default;
        string[] range = text.Split('-');
        if (range.Length == 2)
        {
            if (!TryParseSingle(range[0], out AddressFamily firstFamily, out UInt128 first) ||
                !TryParseSingle(range[1], out AddressFamily lastFamily, out UInt128 last) ||
                firstFamily != lastFamily || first > last)
            {
                return false;
            }

            address = new FirewallAddress(firstFamily, first, last);
            return true;
        }

        string[] subnet = text.Split('/');
        if (range.Length != 1 || subnet.Length > 2 || !TryParseSingle(subnet[0], out AddressFamily family, out UInt128 value))
        {
            return false;
        }

        UInt128 hostBits = 0;
        if (subnet.Length == 2 && !TryParseHostBits(subnet[1], family, out hostBits))
        {
            return false;
        }

        address = new FirewallAddress(family, value & ~hostBits, value | hostBits);
        return true;
    }

    /// <summary>The parts of a list member for a compare by meaning: a word without a family counts as both families.</summary>
    internal static IEnumerable<string> Members(string text)
    {
        if (TryParse(text, out FirewallAddress address))
        {
            return [$"{address.Family}:{address.First}-{address.Last}"];
        }

        return IsWord(text) && !text.EndsWith('4') && !text.EndsWith('6') ? [text + "4", text + "6"] : [text];
    }

    private static bool TryParseSingle(string text, out AddressFamily family, out UInt128 value)
    {
        family = AddressFamily.Unspecified;
        value = 0;
        if (text.Contains(':', StringComparison.Ordinal))
        {
            // A zone, brackets and a port are no part of an address in a rule.
            if (!text.All(ch => char.IsAsciiHexDigit(ch) || ch is ':' or '.') || !IPAddress.TryParse(text, out IPAddress? parsed) ||
                parsed.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            family = AddressFamily.InterNetworkV6;
            value = BinaryPrimitives.ReadUInt128BigEndian(parsed.GetAddressBytes());
            return true;
        }

        string[] parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        foreach (string part in parts)
        {
            if (part.Length > 1 && part[0] == '0' || !byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out byte number))
            {
                return false;
            }

            value = (value << 8) | number;
        }

        family = AddressFamily.InterNetwork;
        return true;
    }

    private static bool TryParseHostBits(string text, AddressFamily family, out UInt128 hostBits)
    {
        hostBits = 0;
        int length = family == AddressFamily.InterNetwork ? 32 : 128;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int prefix))
        {
            hostBits = prefix == 0 ? UInt128.MaxValue >> (128 - length) : (UInt128.One << (length - prefix)) - 1;
            return prefix <= length;
        }

        if (family != AddressFamily.InterNetwork || !TryParseSingle(text, out AddressFamily maskFamily, out UInt128 mask) ||
            maskFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        // The host part of a mask is a row of ones at the end, so adding one leaves a single bit.
        hostBits = ~mask & uint.MaxValue;
        return hostBits == 0 || BitOperations.IsPow2((ulong)hostBits + 1);
    }
}
