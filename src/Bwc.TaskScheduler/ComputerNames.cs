using System.Net;
using System.Net.NetworkInformation;

namespace Bwc.TaskScheduler;

/// <summary>
/// Finds out whether a name means this computer. With normal rights Windows refuses a connection to this computer by any
/// name, so every such name becomes a connection without one.
/// </summary>
internal static class ComputerNames
{
    private const int MaxLength = 255;

    /// <summary>The name for the connection, or null for this computer.</summary>
    internal static string? Normalize(string? name)
    {
        string host = (name ?? string.Empty).Trim();
        host = host.StartsWith(@"\\", StringComparison.Ordinal) ? host[2..] : host;
        if (host.Length == 0)
        {
            return null;
        }

        if (host.Length > MaxLength || !host.All(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_' or ':' or '[' or ']' or '%'))
        {
            throw new ArgumentException("The computer name is not valid.", nameof(name));
        }

        return IsThisComputer(host) ? null : host;
    }

    private static bool IsThisComputer(string host)
    {
        if (host is "." || Same(host, "localhost") || Same(host, Environment.MachineName))
        {
            return true;
        }

        if (IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address))
        {
            return IPAddress.IsLoopback(address) || OwnAddresses().Contains(address);
        }

        try
        {
            IPGlobalProperties own = IPGlobalProperties.GetIPGlobalProperties();
            return Same(host, own.HostName) || (own.DomainName.Length > 0 && Same(host, own.HostName + "." + own.DomainName));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private static HashSet<IPAddress> OwnAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(card => card.GetIPProperties().UnicastAddresses)
                .Select(unicast => unicast.Address)];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
