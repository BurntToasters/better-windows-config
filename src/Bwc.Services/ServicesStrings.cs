namespace Bwc.Services;

/// <summary>Strings from Bwc.Services/Strings/en-US/Resources.resw.</summary>
public static class ServicesStrings
{
    public const string ResourceMap = "Bwc.Services/Resources";
    private const string ListResourceMap = "Bwc.Services/ServicesList";
    private const string CommandsResourceMap = "Bwc.Services/ServicesCommands";
    private const string ControlsResourceMap = "Bwc.Services/ServicesControls";

    public static string Get(string key) => Bwc.UI.ResourceStrings.Get(ResourceMap, key);

    public static string List(string key) => Bwc.UI.ResourceStrings.GetOrKey(ListResourceMap, key, "Services list", Bwc.Core.Log.Warn);

    public static string Commands(string key) => Bwc.UI.ResourceStrings.GetOrKey(CommandsResourceMap, key, "Services commands", Bwc.Core.Log.Warn);

    public static string Controls(string key) => Bwc.UI.ResourceStrings.GetOrKey(ControlsResourceMap, key, "Services controls", Bwc.Core.Log.Warn);
}
