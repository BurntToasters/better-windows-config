using Bwc.Core;
using Bwc.UI;

namespace Bwc.Secpol;

internal static class SecurityOptionsStrings
{
    private const string ResourceMap = "Bwc.Secpol/Resources";

    public static string Get(string key) =>
        ResourceStrings.GetOrKey(ResourceMap, "SecurityOptions/" + key, "Security Options", Log.Warn)
            .TrimEnd('\r', '\n');
}
