using Bwc.E2E.Controls;
using Bwc.E2E.Hub;
using Bwc.E2E.Permissions;
using FlaUI.Core.AutomationElements;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool OpenUserRightsAssignment() =>
        SelectTreeItem("Local Policies") &&
        WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], TimeSpan.FromSeconds(5)) &&
        ActivateListRow("User Rights Assignment") &&
        WaitForPageTitle("User Rights Assignment", TimeSpan.FromSeconds(10)) &&
        ControlTestSupport.WaitUntil(() => ListRows().Count > 0, TimeSpan.FromSeconds(10));

    internal bool WaitForDialogItem(string automationId, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, TimeSpan.FromMilliseconds(150)) is not null, timeout);

    internal bool WaitForDialogItemGone(string automationId, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, TimeSpan.FromMilliseconds(150)) is null, timeout);

    internal bool WaitForUserRightsDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => UserRightsDialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal string UserRightsDialogStatus =>
        FindDialog("SecpolUserRightsStatus", TimeSpan.FromMilliseconds(250))?.Name ?? string.Empty;

    internal bool IsMainWindowEnabled =>
        Session.MainHwnd != 0 && PermissionsNative.IsWindowEnabled(Session.MainHwnd);

    internal bool IsUserRightsPropertiesWindowEnabled(nint window) =>
        window != 0 && PermissionsNative.IsWindow(window) && PermissionsNative.IsWindowEnabled(window);

    internal NativePropertiesChildDialogObservation WaitForNativeChildDialog(
        nint propertiesWindowHandle,
        TimeSpan timeout)
    {
        NativePropertiesChildDialogObservation latest = ObserveNativeChildDialog(propertiesWindowHandle);
        _ = ControlTestSupport.WaitUntil(() =>
        {
            latest = ObserveNativeChildDialog(propertiesWindowHandle);
            return latest.CandidateCount > 0;
        }, timeout);
        return latest;
    }

    internal NativePropertiesChildDialogObservation ObserveNativeChildDialog(nint propertiesWindowHandle)
    {
        nint properties = propertiesWindowHandle;
        (nint picker, int candidateCount) = FindNativeDialogForProperties(properties);
        nint owner = picker == 0 ? 0 : PermissionsNative.GetWindow(picker, PermissionsNative.GvOwner);
        bool sameProcess = false;
        if (picker != 0)
        {
            PermissionsNative.GetWindowThreadProcessId(picker, out uint processId);
            sameProcess = processId == (uint)Session.ProcessId;
        }

        bool chainContainsProperties = picker != 0 && properties != 0 && OwnerChainContains(picker, properties);
        bool propertiesEnabled = IsUserRightsPropertiesWindowEnabled(properties);
        bool mainEnabled = IsMainWindowEnabled;
        bool pickerVisible = picker != 0 && PermissionsNative.IsWindowVisible(picker);
        bool pickerEnabled = picker != 0 && PermissionsNative.IsWindowEnabled(picker);
        string title = picker == 0 ? string.Empty : PermissionsNative.TitleOf(picker);
        string className = picker == 0 ? string.Empty : PermissionsNative.ClassOf(picker);
        string diagnostic = $"sheet=0x{properties.ToInt64():X} enabled={propertiesEnabled}; " +
            $"picker=0x{picker.ToInt64():X} class='{className}' title='{title}' visible/enabled={pickerVisible}/{pickerEnabled} pidMatches={sameProcess}; " +
            $"directOwner=0x{owner.ToInt64():X} ownerChainContainsSheet={chainContainsProperties}; " +
            $"candidateDialogs={candidateCount}; mainEnabled={mainEnabled}.";
        return new NativePropertiesChildDialogObservation(
            properties,
            picker,
            owner,
            title,
            className,
            sameProcess,
            chainContainsProperties,
            propertiesEnabled,
            mainEnabled,
            pickerVisible,
            pickerEnabled,
            diagnostic,
            candidateCount);
    }

    internal bool SelectUserRightsPrincipal(string sid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        string automationId = "SecpolUserRightsPrincipal_" + sid.Replace('-', '_');
        var item = FindDialog(automationId, TimeSpan.FromSeconds(2));
        if (item is null)
        {
            return false;
        }

        try
        {
            if (item.Patterns.SelectionItem.IsSupported)
            {
                item.Patterns.SelectionItem.Pattern.Select();
            }
            else
            {
                item.Click();
            }

            return ControlTestSupport.WaitUntil(
                () => DialogControlEnabled("SecpolUserRightsRemove"),
                TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal nint CaptureDialogWindowContaining(string markerAutomationId, out string diagnostic)
    {
        SecpolDialogWindowObservation observation = InspectDialogWindowContaining(markerAutomationId);
        bool ownerChainReachesMain = observation.OwnerChain.Contains(Session.MainHwnd.ToInt64());
        bool valid = observation.Hwnd != 0 && observation.ProcessId == Session.ProcessId &&
            observation.Hwnd != Session.MainHwnd && observation.ClassName.Length > 0 &&
            observation.VisibleAndEnabled && ownerChainReachesMain && observation.Diagnostic.Length == 0;
        diagnostic = $"marker='{markerAutomationId}', HWND=0x{observation.Hwnd.ToInt64():X}, " +
            $"PID={observation.ProcessId}/{Session.ProcessId}, class='{observation.ClassName}', " +
            $"title='{observation.Title}', visible/enabled={observation.VisibleAndEnabled}, " +
            $"foreground={observation.Foreground}, owner chain reaches main={ownerChainReachesMain}; {observation.Diagnostic}";
        return valid ? observation.Hwnd : 0;
    }

    private (nint Window, int CandidateCount) FindNativeDialogForProperties(nint properties)
    {
        var candidates = new List<nint>();
        nint foreground = PermissionsNative.GetForegroundWindow();
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            if (PermissionsNative.ClassOf(window) != "#32770" || !PermissionsNative.IsWindowVisible(window))
            {
                return true;
            }

            PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
            bool ownerRelated = OwnerChainContains(window, properties) || OwnerChainContains(window, Session.MainHwnd);
            if (processId == (uint)Session.ProcessId || ownerRelated || window == foreground)
            {
                candidates.Add(window);
            }

            return true;
        }, 0);

        nint[] direct = candidates.Where(window => PermissionsNative.GetWindow(window, PermissionsNative.GvOwner) == properties)
            .ToArray();
        if (direct.Length == 1)
        {
            return (direct[0], candidates.Count);
        }

        if (candidates.Contains(foreground))
        {
            return (foreground, candidates.Count);
        }

        return candidates.Count > 0 ? (candidates[0], candidates.Count) : (0, 0);
    }

    internal bool CancelObservedNativeChildDialog(NativePropertiesChildDialogObservation observation, TimeSpan timeout)
    {
        nint window = observation.NativeDialogHandle;
        if (window == 0 || !PermissionsNative.IsWindow(window) ||
            PermissionsNative.ClassOf(window) != observation.NativeDialogClass ||
            !PermissionsNative.IsWindowVisible(window) || !PermissionsNative.IsWindowEnabled(window))
        {
            return false;
        }

        PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
        nint owner = PermissionsNative.GetWindow(window, PermissionsNative.GvOwner);
        if (processId != (uint)Session.ProcessId || owner != observation.DirectOwnerHandle ||
            !string.Equals(PermissionsNative.TitleOf(window), observation.NativeDialogTitle, StringComparison.Ordinal))
        {
            return false;
        }

        nint cancel = FindNativeDialogButton(window, "Cancel");
        if (cancel == 0 || !PermissionsNative.IsWindowVisible(cancel) || !PermissionsNative.IsWindowEnabled(cancel))
        {
            return false;
        }

        _ = PermissionsNative.SendMessage(cancel, BmClick, 0, 0);
        return ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(window), timeout);
    }

    internal sealed record NativePropertiesChildDialogObservation(
        nint PropertiesWindowHandle,
        nint NativeDialogHandle,
        nint DirectOwnerHandle,
        string NativeDialogTitle,
        string NativeDialogClass,
        bool NativeDialogProcessMatches,
        bool OwnerChainContainsProperties,
        bool PropertiesWindowEnabled,
        bool MainWindowEnabled,
        bool NativeDialogVisible,
        bool NativeDialogEnabled,
        string Diagnostic,
        int CandidateCount);
}
