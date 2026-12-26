using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool OpenAppLockerCollection(string collection)
    {
        string[] collections = ["Executable Rules", "Windows Installer Rules", "Script Rules", "Packaged app Rules"];
        return collections.Contains(collection, StringComparer.Ordinal) &&
            SelectTreeItem("Application Control Policies") &&
            WaitForRows(["AppLocker"], TimeSpan.FromSeconds(5)) &&
            ActivateListRow("AppLocker") &&
            WaitForRows(collections, TimeSpan.FromSeconds(5)) &&
            ActivateListRow(collection) &&
            WaitForPageTitle(collection, TimeSpan.FromSeconds(10)) &&
            WaitForRowsContaining("Enforcement mode", TimeSpan.FromSeconds(8));
    }

    internal bool ClickAppLockerNewRule()
    {
        AutomationElement? button = Session.Find("ConsoleToolbar_SecpolAppLockerNewRule");
        if (button?.IsEnabled != true || button.Patterns.Invoke.IsSupported != true)
        {
            return false;
        }

        button.Patterns.Invoke.Pattern.Invoke();
        return true;
    }

    internal bool WaitForAppLockerText(string automationId, string expected, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => string.Equals(DialogValue(automationId), expected, StringComparison.Ordinal),
            timeout);

    internal bool WaitForAppLockerDialogValueContaining(string automationId, string expected, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => DialogValue(automationId).Contains(expected, StringComparison.Ordinal),
            timeout);

    internal bool WaitForAppLockerDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => AppLockerDialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    /// <summary>Opens the sheet of a rule on the page that is open.</summary>
    internal bool OpenAppLockerRule(string name) =>
        SelectPolicyRow(name) && ClickProperties() && WaitForDialog("SecpolAppLockerRuleProperties", TimeSpan.FromSeconds(8));

    /// <summary>Fills a new path rule. The sheet must be open.</summary>
    internal bool FillAppLockerPathRule(string name, string path) =>
        SetDialogValue("SecpolAppLockerRuleName", name) &&
        SetDialogValue("SecpolAppLockerRuleSid", "S-1-1-0") &&
        SetDialogEnum("SecpolAppLockerRuleConditionKind", "Path") &&
        SetDialogValue("SecpolAppLockerRuleConditionValue", path);

    internal bool CloseAppLockerRule() =>
        ClickDialogButton("SecpolAppLockerCancel") && WaitForDialogGone("SecpolAppLockerRuleProperties", TimeSpan.FromSeconds(8));

    internal string AppLockerDialogStatus
    {
        get
        {
            AutomationElement? element = FindDialog("SecpolAppLockerStatus", TimeSpan.FromMilliseconds(150));
            try
            {
                return element?.Name ?? string.Empty;
            }
            catch (PropertyNotSupportedException)
            {
                return string.Empty;
            }
        }
    }
}
