using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool SendEscapeToOwnedPropertiesDialog(out string details)
    {
        IntPtr target = Win32.GetForegroundWindow();
        uint expectedPid = unchecked((uint)Session.ProcessId);
        uint targetPid = Win32.ProcessIdOf(target);
        bool validHwnd = target != IntPtr.Zero && Win32.IsWindow(target) && Win32.IsVisible(target) && Win32.IsWindowEnabled(target);
        bool ownedByMain = validHwnd && target != Session.MainHwnd && Win32.HasOwner(target, Session.MainHwnd);
        bool foreground = validHwnd && Win32.GetForegroundWindow() == target;
        bool processMatches = validHwnd && targetPid == expectedPid;
        bool ownerDisabled = !Win32.IsWindowEnabled(Session.MainHwnd);
        string title = Win32.TitleOf(target);
        AutomationElement? foregroundWindow = null;
        try
        {
            if (validHwnd)
            {
                foregroundWindow = _dialogAutomation.FromHandle(target);
            }
        }
        catch (Exception)
        {
            // A foreground HWND without its own readable UIA root is not a verified modal.
        }

        AutomationElement? configured = null;
        AutomationElement? effective = null;
        AutomationElement? editor = null;
        AutomationElement? cancel = null;
        bool applyPresent = false;
        try
        {
            if (foregroundWindow is not null)
            {
                configured = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPropertyConfiguredValue"));
                effective = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPropertyEffectiveValue"));
                editor = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPropertyIntegerValue"));
                cancel = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPropertiesCancel"));
                applyPresent = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPropertiesApply")) is { IsEnabled: false };
            }
        }
        catch (Exception)
        {
            // A stale UIA tree is never sufficient evidence that Escape can be sent.
        }

        bool exactSheet = string.Equals(title, "Enforce password history Properties", StringComparison.Ordinal) &&
            configured is not null && effective is not null && editor is not null && cancel is not null && applyPresent;
        bool guardPassed = validHwnd && ownedByMain && foreground && processMatches && ownerDisabled && exactSheet;
        details = $"target HWND=0x{target.ToInt64():X}, title='{title}', visible/enabled={validHwnd}, foreground={foreground}, " +
            $"target PID={targetPid}/{expectedPid}, direct owner is Secpol main HWND={ownedByMain}, main disabled modally={ownerDisabled}, " +
            $"configured/effective/editor/Cancel/disabled-Apply markers={configured is not null}/{effective is not null}/{editor is not null}/{cancel is not null}/{applyPresent}. " +
            (guardPassed ? "Sending real Escape to the verified foreground modal." : "Escape was not sent.");
        if (!guardPassed || Win32.GetForegroundWindow() != target)
        {
            details += " Foreground changed before input; no key was sent.";
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        return true;
    }

    internal string DialogAccessibleName(string automationId)
    {
        AutomationElement? element = FindDialog(automationId, TimeSpan.FromMilliseconds(250));
        try
        {
            return element?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal bool IsPolicyRowSelected(string name)
    {
        AutomationElement? list = Session.Find(ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        return row?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
    }

}
