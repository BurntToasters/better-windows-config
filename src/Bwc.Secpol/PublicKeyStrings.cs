using System.Globalization;
using Bwc.Core;
using Bwc.UI;

namespace Bwc.Secpol;

internal static class PublicKeyStrings
{
    private const string ResourceMap = "Bwc.Secpol/Resources";

    public static string Get(string key) =>
        ResourceStrings.GetOrKey(ResourceMap, "PublicKey/" + key, "Public Key Policies", Log.Warn);

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
}
