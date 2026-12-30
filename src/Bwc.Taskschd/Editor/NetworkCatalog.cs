using Microsoft.Win32;

namespace Bwc.Taskschd.Editor;

/// <summary>A network that this computer knows. The id is the one that a task stores.</summary>
internal sealed record KnownNetwork(string Name, string Id)
{
    public override string ToString() => Name;
}

/// <summary>Reads the networks that were connected once, for the condition "following network connection".</summary>
internal static class NetworkCatalog
{
    private const string Profiles = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Profiles";

    internal static IReadOnlyList<KnownNetwork> Read()
    {
        try
        {
            using RegistryKey? profiles = Registry.LocalMachine.OpenSubKey(Profiles);
            return profiles is null ? [] : [.. profiles.GetSubKeyNames().Select(id => Read(profiles, id)).OfType<KnownNetwork>().OrderBy(network => network.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Bwc.Core.Log.Warn("The known networks could not be read: " + error.GetType().Name);
            return [];
        }
    }

    private static KnownNetwork? Read(RegistryKey profiles, string id)
    {
        using RegistryKey? profile = profiles.OpenSubKey(id);
        return profile?.GetValue("ProfileName") is string { Length: > 0 } name && Guid.TryParse(id, out _) ? new KnownNetwork(name, id) : null;
    }
}
