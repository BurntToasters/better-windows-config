using System.Globalization;
using Bwc.Core;
using Bwc.Registry;
using Bwc.UI.Dialogs;

namespace Bwc.Regedit.Dialogs;

/// <summary>
/// The window for a permission change that takes long: the key that was changed last, the number of keys, and Cancel.
/// It is a native dialog, because it opens inside a call of the system's security editor and belongs to its window.
/// </summary>
internal sealed class SecurityProgressDialog : IDisposable
{
    // WS_POPUP | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CAPTION | DS_MODALFRAME | DS_SETFONT | DS_CENTER. No close box, as the
    // Import progress window: Cancel is the way out.
    private const uint DialogStyle = 0x94C008C0;
    private const uint StaticStyle = 0x50000080; // WS_CHILD | WS_VISIBLE | SS_NOPREFIX
    private const uint PathStyle = StaticStyle | 0x00008000; // SS_PATHELLIPSIS
    private const uint DefaultButtonStyle = 0x50010001; // WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON

    private const int CancelId = 2;
    private const int PathId = 100;
    private const int CountId = 101;
    private const int LabelId = 0xFFFF; // IDC_STATIC

    private const int DialogWidthDlu = 260;
    private const int DialogHeightDlu = 74;
    private const int Margin = 7;
    private const int ContentWidth = DialogWidthDlu - (2 * Margin);
    private const int LineHeight = 8;
    private const int ButtonWidth = 50;
    private const int ButtonHeight = 14;
    private const ushort FontPointSize = 8;

    private readonly NativeProgressDialog _window;
    private int _shownCount = -1;

    private SecurityProgressDialog(NativeProgressDialog window)
    {
        _window = window;
    }

    /// <summary>The window, or 0 after it closed.</summary>
    public nint Handle => _window.Handle;

    /// <summary>
    /// Shows the window over <paramref name="ownerHwnd"/>, which is disabled while it is open. Returns null when it cannot
    /// be created; the change then runs without it.
    /// </summary>
    public static SecurityProgressDialog? TryShow(nint ownerHwnd, string keyName, Action onCancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyName);
        ArgumentNullException.ThrowIfNull(onCancel);

        var template = new Win32DialogTemplate(
            RegeditStrings.Get("MsgCaptionRegistryEditor"),
            DialogStyle,
            exStyle: 0,
            x: 0,
            y: 0,
            DialogWidthDlu,
            DialogHeightDlu,
            ClassicDialogMetrics.TemplateFontFace,
            FontPointSize,
            [
                new Win32DialogItem(
                    LabelId, "Static", StaticStyle, RegeditStrings.Get("SecurityApplyProgress"),
                    Margin, Margin, ContentWidth, LineHeight),
                new Win32DialogItem(PathId, "Static", PathStyle, keyName, Margin, 19, ContentWidth, LineHeight),
                new Win32DialogItem(CountId, "Static", StaticStyle, CountText(0), Margin, 34, ContentWidth, LineHeight),
                new Win32DialogItem(
                    CancelId, "Button", DefaultButtonStyle, RegeditStrings.Get("DialogCancel"),
                    DialogWidthDlu - Margin - ButtonWidth, DialogHeightDlu - Margin - ButtonHeight, ButtonWidth, ButtonHeight),
            ]);

        try
        {
            return new SecurityProgressDialog(NativeProgressDialog.Show(ownerHwnd, template, progressBarId: 0, onCancel));
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not show the progress of the permission change: " + ex.Message);
            return null;
        }
    }

    /// <summary>Shows the key that was changed last and the number of changed keys.</summary>
    public void Update(RegistryPath? lastPath, int keysChanged)
    {
        if (keysChanged == _shownCount || lastPath is null)
        {
            return;
        }

        _shownCount = keysChanged;
        _window.SetText(PathId, lastPath.ToDisplayString());
        _window.SetText(CountId, CountText(keysChanged));
    }

    public void Dispose() => _window.Dispose();

    private static string CountText(int keysChanged) => string.Format(
        CultureInfo.CurrentCulture,
        RegeditStrings.Get("SecurityApplyCount"),
        keysChanged);
}
