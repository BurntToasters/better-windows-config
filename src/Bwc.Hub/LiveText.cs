using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Hub;

/// <summary>
/// Tells a screen reader to read a text line that never has the focus. The line must be a live region
/// (AutomationProperties.LiveSetting). XAML does not raise the event when the text changes, so the code that sets the text
/// does.
/// </summary>
internal static class LiveText
{
    /// <summary>Sets the text and announces it, also when the line already had this text.</summary>
    public static void Set(TextBlock line, string text)
    {
        line.Text = text;
        Announce(line);
    }

    public static void Announce(TextBlock line) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(line)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
}
