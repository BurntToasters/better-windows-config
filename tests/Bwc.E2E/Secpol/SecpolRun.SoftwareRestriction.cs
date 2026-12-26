using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool OpenSoftwareRestriction() =>
        SelectTreeItem("Security Settings") &&
        WaitForRows(["Account Policies", "Local Policies", "Windows Defender Firewall with Advanced Security", "Network List Manager Policies", "Public Key Policies", "Software Restriction Policies", "Application Control Policies", "IP Security Policies on Local Computer", "Advanced Audit Policy Configuration"], TimeSpan.FromSeconds(5)) &&
        ActivateListRow("Software Restriction Policies") &&
        WaitForPageTitle("Software Restriction Policies", TimeSpan.FromSeconds(10));

    // The expected effective name defaults to the fixture's Disallowed; a live run passes the name Windows reports.
    internal bool WaitForSoftwareRestrictionNoPolicySnapshot(TimeSpan timeout, string expectedEffectiveName = "Disallowed") =>
        ControlTestSupport.WaitUntil(() =>
        {
            IReadOnlyList<string> rows = ListRows();
            string configured = ListCellValue("Default security level", 1);
            string effective = ListCellValue("Default security level", 2);
            return rows.Contains("Default security level", StringComparer.Ordinal) &&
                rows.Contains("Transparent enforcement", StringComparer.Ordinal) &&
                PageStatus.Contains("No Software Restriction Policies Defined", StringComparison.OrdinalIgnoreCase) &&
                configured.Equals("No local GPO override", StringComparison.OrdinalIgnoreCase) &&
                effective.Contains(expectedEffectiveName, StringComparison.OrdinalIgnoreCase);
        }, timeout);

    internal bool ClickSoftwareRestrictionNewPathRule() => ClickSoftwareRestrictionCommand("SecpolSoftwareRestrictionNewPathRule");

    internal bool ClickSoftwareRestrictionCommand(string automationId)
    {
        AutomationElement? button = Session.Find("ConsoleToolbar_" + automationId);
        if (button?.IsEnabled != true || button.Patterns.Invoke.IsSupported != true)
        {
            return false;
        }

        button.Patterns.Invoke.Pattern.Invoke();
        return true;
    }

    /// <summary>Opens the sheet of a rule. The editor is a control that the sheet shows for that kind of rule.</summary>
    internal bool OpenSoftwareRestrictionRule(string name, string editor) =>
        SelectPolicyRow(name) && ClickProperties() && WaitForDialog(editor, TimeSpan.FromSeconds(8));

    internal bool ApplySoftwareRestrictionRule() =>
        ClickDialogButton("SecpolSoftwareRestrictionApply") &&
        WaitForSoftwareRestrictionDialogStatus("Applied and verified", TimeSpan.FromSeconds(8));

    internal bool CloseSoftwareRestrictionRule() =>
        ClickDialogButton("SecpolSoftwareRestrictionCancel") &&
        WaitForDialogGone("SecpolSoftwareRestrictionStatus", TimeSpan.FromSeconds(8));

    internal bool ClickSoftwareRestrictionCreate() => ClickSoftwareRestrictionCommand("SecpolSoftwareRestrictionCreate");

    internal bool SoftwareRestrictionCommandVisible(string automationId)
    {
        AutomationElement? button = Session.Find("ConsoleToolbar_" + automationId);
        return button is not null && !button.Properties.IsOffscreen.ValueOrDefault;
    }

    internal bool SoftwareRestrictionCommandEnabled(string automationId) =>
        Session.Find("ConsoleToolbar_" + automationId)?.IsEnabled == true;

    internal bool WaitForSoftwareRestrictionCommandState(
        string automationId,
        bool visible,
        bool enabled,
        TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() =>
        {
            AutomationElement? button = Session.Find("ConsoleToolbar_" + automationId);
            bool isVisible = button is not null && !button.Properties.IsOffscreen.ValueOrDefault;
            return isVisible == visible && (!visible || button?.IsEnabled == enabled);
        }, timeout);

    internal string SoftwareRestrictionDialogStatus
    {
        get
        {
            AutomationElement? element = FindDialog("SecpolSoftwareRestrictionStatus", TimeSpan.FromMilliseconds(150));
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

    internal bool WaitForSoftwareRestrictionDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => SoftwareRestrictionDialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);
}
