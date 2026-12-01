using Bwc.UI;

namespace Bwc.Services.Properties;

/// <summary>Strings from Strings/en-US/Properties.resw.</summary>
internal static class ServicePropertiesStrings
{
    private const string ResourceMap = "Bwc.Services/Properties";

    internal static string Get(string key) =>
        ResourceStrings.GetOrKey(ResourceMap, key, "Services Properties", Bwc.Core.Log.Warn);

    internal static string Format(string key, params object[] arguments) =>
        ResourceStrings.Format(Get(key), arguments);
}
