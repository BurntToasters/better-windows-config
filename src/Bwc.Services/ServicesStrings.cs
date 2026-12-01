namespace Bwc.Services;

/// <summary>Strings from Bwc.Services/Strings/en-US/Resources.resw.</summary>
public static class ServicesStrings
{
    public const string ResourceMap = "Bwc.Services/Resources";

    public static string Get(string key) => Bwc.UI.ResourceStrings.Get(ResourceMap, key);
}
