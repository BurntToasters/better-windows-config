using Bwc.Core;
using Bwc.UI;
using System.Globalization;

namespace Bwc.Secpol;

internal static class SecpolStrings
{
    private const string ResourceMap = "Bwc.Secpol/Resources";

    public static string Get(string key) =>
        ResourceStrings.GetOrKey(ResourceMap, ResourcePath(key), "Security Policy", Log.Warn);

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    private static string ResourcePath(string key)
    {
        const string advancedAuditPrefix = "AdvancedAudit.";
        return key.StartsWith(advancedAuditPrefix, StringComparison.Ordinal)
            ? "AdvancedAudit/" + key[advancedAuditPrefix.Length..]
            : key;
    }
}
