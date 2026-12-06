using System.Globalization;
using Bwc.Core;
using Bwc.UI;

namespace Bwc.Secpol;

internal static class AppLockerStrings
{
    public static string Get(string key) =>
        ResourceStrings.GetOrKey("Bwc.Secpol/Resources", "AppLocker/" + key, "Security Policy", Log.Warn);

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
}
