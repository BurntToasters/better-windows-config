using Bwc.Core;
using Bwc.UI.Dialogs;

namespace Bwc.Services;

/// <summary>The texts of Connect to Another Computer.</summary>
internal static class ServicesConnectStrings
{
    private const string ResourceMap = ServicesStrings.ResourceMap;

    internal static string Get(string key) =>
        Bwc.UI.ResourceStrings.GetOrKey(ResourceMap, key, "Services connect", Log.Warn);

    internal static ComputerChooserTexts Chooser() => new(
        Get("ServicesConnectDialogTitle"),
        Get("ServicesConnectPrompt"),
        Get("ServicesConnectLocal"),
        Get("ServicesConnectAnother"),
        Get("ServicesConnectComputerLabel"),
        Get("ServicesConnectBrowse"),
        Get("ServicesConnectAccept"),
        Get("ServicesConnectCancel"),
        Get("ServicesConnectNameRequired"),
        Get("ServicesConnectNameInvalid"));
}
