using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Hub;
using Bwc.E2E.Permissions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan LookTime = TimeSpan.FromMilliseconds(150);
    private readonly UIA3Automation _dialogAutomation = new();
    private const uint BmClick = 0x00F5;

    internal bool OpenFirewallOverview()
    {
        return OpenFirewallChildren()
            && ControlTestSupport.WaitUntil(() => ProfileRows().Count == 9, TimeSpan.FromSeconds(10));
    }

    internal bool OpenFirewallChildren()
    {
        const string firewallArea = "Windows Defender Firewall with Advanced Security";
        const string gpoNode = "Windows Defender Firewall with Advanced Security - Local Group Policy Object";
        return ActivateListRow(firewallArea)
            && WaitForRows([gpoNode], TimeSpan.FromSeconds(5))
            && ActivateListRow(gpoNode)
            && WaitForPageTitle(gpoNode, TimeSpan.FromSeconds(10))
            && WaitForRows(["Inbound Rules", "Outbound Rules", "Connection Security Rules"], TimeSpan.FromSeconds(10));
    }

    internal IReadOnlyList<string> ProfileRows()
    {
        AutomationElement? list = Session.Find(OverviewListId);
        return list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Select(NameOrEmpty)
            .Where(name => name.Length > 0)
            .ToArray() ?? [];
    }

    internal string ProfileCellValue(string rowName, int column) => CellValueFromList(OverviewListId, rowName, column);

    internal IReadOnlyList<string> RuleHeaders() => new[]
    {
        "ConsoleListHeader_rule",
        "ConsoleListHeader_identity",
        "ConsoleListHeader_enabled",
        "ConsoleListHeader_action",
        "ConsoleListHeader_inboundSecurity",
        "ConsoleListHeader_outboundSecurity",
        "ConsoleListHeader_configured",
        "ConsoleListHeader_effective",
        "ConsoleListHeader_status",
    }.Select(id => Session.Find(id)?.Name ?? string.Empty)
        .Where(name => name.Length > 0)
        .ToArray();

    internal bool SelectProfileRow(string name)
    {
        AutomationElement? list = Session.Find(OverviewListId);
        AutomationElement? row = list is null
            ? null
            : string.Equals(PageTitle, "Security Options", StringComparison.Ordinal)
                ? FindSecurityOptionRow(list, name)
                : list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                    .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        if (row?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        row.Patterns.SelectionItem.Pattern.Select();
        return ControlTestSupport.WaitUntil(() => PropertiesEnabled, TimeSpan.FromSeconds(3));
    }

    internal bool SelectRuleRowContaining(string text)
    {
        AutomationElement? list = Session.Find(ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => item.Name?.Contains(text, StringComparison.Ordinal) == true);
        if (row?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        row.Patterns.SelectionItem.Pattern.Select();
        return ControlTestSupport.WaitUntil(() => PropertiesEnabled, TimeSpan.FromSeconds(3));
    }

    internal bool ClickFirewallNewRule()
    {
        return ClickFirewallCommand("SecpolFirewallNewRule");
    }

    internal bool ClickFirewallEnableRule() => ClickFirewallCommand("SecpolFirewallEnableRule");

    internal bool ClickFirewallDisableRule() => ClickFirewallCommand("SecpolFirewallDisableRule");

    internal bool ClickFirewallDeleteRule() => ClickFirewallCommand("SecpolFirewallDeleteRule");

    internal bool FirewallCommandEnabled(string automationId) =>
        Session.Find("ConsoleToolbar_" + automationId)?.IsEnabled == true;

    private bool ClickFirewallCommand(string automationId)
    {
        string actualAutomationId = "ConsoleToolbar_" + automationId;
        if (!ControlTestSupport.WaitUntil(
                () => Session.Find(actualAutomationId)?.IsEnabled == true,
                TimeSpan.FromSeconds(3)))
        {
            return false;
        }

        AutomationElement? button = Session.Find(actualAutomationId);
        if (button?.IsEnabled != true || button.Patterns.Invoke.IsSupported != true)
        {
            return false;
        }

        button.Patterns.Invoke.Pattern.Invoke();
        return true;
    }

    internal bool WaitForRowsContaining(string text, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => ListRows().Any(row => row.Contains(text, StringComparison.Ordinal)),
            timeout);

    internal bool WaitForProfileRowsContaining(string text, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => ProfileRows().Any(row => row.Contains(text, StringComparison.Ordinal)),
            timeout);

    internal bool PropertiesEnabled => Session.Find("ConsoleToolbar_Properties")?.IsEnabled == true;

    /// <summary>True only when the Properties toolbar command exists and is disabled. A missing one is not disabled.</summary>
    internal bool PropertiesDisabled => Session.Find("ConsoleToolbar_Properties") is { IsEnabled: false };

    internal bool OpenPasswordPolicy()
    {
        bool accountOpened = ActivateListRow("Account Policies")
            && WaitForRows(["Password Policy", "Account Lockout Policy"], TimeSpan.FromSeconds(5));
        return accountOpened
            && ActivateListRow("Password Policy")
            && WaitForPageTitle("Password Policy", TimeSpan.FromSeconds(10));
    }

    internal bool OpenBasicAudit()
    {
        return SelectTreeItem("Local Policies")
            && WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], TimeSpan.FromSeconds(5))
            && ActivateListRow("Audit Policy")
            && WaitForPageTitle("Audit Policy", TimeSpan.FromSeconds(10));
    }

    internal bool OpenAdvancedAuditGroup(string group)
    {
        string[] categories =
        [
            "Account Logon", "Account Management", "Detailed Tracking", "DS Access", "Logon/Logoff",
            "Object Access", "Policy Change", "Privilege Use", "System", "Global Object Access Auditing",
        ];
        return SelectTreeItem("Security Settings")
            && WaitForRows([
                "Account Policies", "Local Policies", "Windows Defender Firewall with Advanced Security",
                "Network List Manager Policies", "Public Key Policies", "Software Restriction Policies",
                "Application Control Policies", "IP Security Policies on Local Computer", "Advanced Audit Policy Configuration",
            ], TimeSpan.FromSeconds(5))
            && ActivateListRow("Advanced Audit Policy Configuration")
            && WaitForRows(["System Audit Policies - Local Group Policy Object"], TimeSpan.FromSeconds(5))
            && ActivateListRow("System Audit Policies - Local Group Policy Object")
            && WaitForRows(categories, TimeSpan.FromSeconds(5))
            && categories.Contains(group, StringComparer.Ordinal)
            && ActivateListRow(group)
            && WaitForPageTitle(group, TimeSpan.FromSeconds(10));
    }

    internal bool OpenGlobalObjectAccessAudit()
    {
        const string globalGroup = "Global Object Access Auditing";
        return OpenAdvancedAuditGroup(globalGroup);
    }

    internal bool SelectPolicyRow(string name, bool requirePropertiesEnabled = true)
    {
        if (string.Equals(PageTitle, "Security Options", StringComparison.Ordinal) && !ScrollSecurityOptionsToRow(name))
        {
            return false;
        }

        AutomationElement? list = Session.Find(ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => NameMatches(item, name));
        if (row?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        row.Patterns.SelectionItem.Pattern.Select();
        return !requirePropertiesEnabled || ControlTestSupport.WaitUntil(
            () => Session.Find("ConsoleToolbar_Properties")?.IsEnabled == true,
            TimeSpan.FromSeconds(3));
    }

    /// <summary>Presses Refresh. False when the button refuses, for example while a dialog is open.</summary>
    internal bool TryClickToolbarRefresh()
    {
        try
        {
            if (Session.Find("ConsoleToolbar_Refresh") is not { IsEnabled: true } refresh)
            {
                return false;
            }

            refresh.Patterns.Invoke.Pattern.Invoke();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool ClickProperties() =>
        ControlTestSupport.InvokeWhenReady(() => Session.Find("ConsoleToolbar_Properties"));

    internal bool WaitForDialog(string automationId, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, TimeSpan.FromMilliseconds(150)) is not null, timeout);

    internal bool WaitForDialogGone(string automationId, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, TimeSpan.FromMilliseconds(150)) is null, timeout);

    internal bool WaitForDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => DialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal bool WaitForFirewallDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => FirewallDialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal bool WaitForOwnedNativeDialog(TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindOwnedNativeDialog() != 0, timeout);

    internal bool WaitForOwnedNativeDialogTitle(string title, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => PermissionsNative.TitleOf(FindOwnedNativeDialog()).Contains(title, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal bool WaitForOwnedAcluiDialogTitle(string title, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() => FindOwnedNativeDialogByTitle(title, exact: true) != 0, timeout);

    internal NativeDialogActivationResult ActivateOwnedAcluiAdvancedButton(
        string basicTitle,
        int controlId,
        string advancedTitle,
        TimeSpan timeout)
    {
        nint propertiesOwnerWindow = FindProcessWindow("File System Properties");
        bool propertiesOwnerFound = IsOwnedPropertiesWindow(propertiesOwnerWindow, "File System Properties");
        nint basicWindow = 0;
        bool basicWindowFound = propertiesOwnerFound && ControlTestSupport.WaitUntil(() =>
        {
            basicWindow = FindOwnedNativeDialogByTitle(basicTitle, exact: true);
            return basicWindow != 0 && OwnerChainContains(basicWindow, propertiesOwnerWindow);
        }, timeout);
        if (!basicWindowFound)
        {
            string problem = propertiesOwnerFound
                ? $"No visible, enabled ACLUI '{basicTitle}' owned by the captured Properties window was found."
                : "The exact File System Properties owner window was not found under the Secpol process.";
            return new(false, false, false, false, false, propertiesOwnerWindow, 0, 0,
                string.Empty, string.Empty, problem);
        }

        string observedBasicTitle = PermissionsNative.TitleOf(basicWindow);
        nint advancedButton = 0;
        bool advancedButtonReady = ControlTestSupport.WaitUntil(() =>
        {
            basicWindow = FindOwnedNativeDialogByTitle(basicTitle, exact: true);
            if (basicWindow == 0)
            {
                return false;
            }

            advancedButton = FindNativeDialogButton(basicWindow, controlId);
            return advancedButton != 0 &&
                PermissionsNative.IsWindowVisible(advancedButton) &&
                PermissionsNative.IsWindowEnabled(advancedButton);
        }, timeout);
        if (!advancedButtonReady)
        {
            return new(true, false, false, false, false, propertiesOwnerWindow, basicWindow, 0,
                observedBasicTitle, string.Empty,
                $"ACLUI '{basicTitle}' was found, but Advanced control {controlId} never became visible and enabled.");
        }

        bool foregroundActivated = PermissionsNative.GetForegroundWindow() == basicWindow;
        if (!foregroundActivated)
        {
            _ = SetForegroundWindow(basicWindow);
            foregroundActivated = ControlTestSupport.WaitUntil(() =>
                FindOwnedNativeDialogByTitle(basicTitle, exact: true) == basicWindow &&
                PermissionsNative.GetForegroundWindow() == basicWindow,
                TimeSpan.FromSeconds(3));
        }

        if (!foregroundActivated)
        {
            return new(true, true, false, false, false, propertiesOwnerWindow, basicWindow, 0,
                observedBasicTitle, string.Empty,
                "The validated ACLUI window could not be made the foreground modal; no button message was sent.");
        }

        bool exactTargetStillReady = FindOwnedNativeDialogByTitle(basicTitle, exact: true) == basicWindow &&
            IsOwnedNativeDialog(basicWindow) &&
            PermissionsNative.GetForegroundWindow() == basicWindow &&
            FindNativeDialogButton(basicWindow, controlId) == advancedButton &&
            PermissionsNative.IsWindowVisible(advancedButton) &&
            PermissionsNative.IsWindowEnabled(advancedButton);
        bool actionDispatched = exactTargetStillReady &&
            PermissionsNative.PostMessage(advancedButton, BmClick, 0, 0);

        nint advancedWindow = 0;
        bool advancedWindowReady = ControlTestSupport.WaitUntil(() =>
        {
            advancedWindow = FindOwnedNativeDialogByTitle(advancedTitle, exact: false);
            return advancedWindow != 0 && advancedWindow != basicWindow;
        }, timeout);
        bool expectedOwnerChain = advancedWindowReady &&
            IsOwnedNativeDialogWindow(advancedWindow, requireEnabled: true) &&
            OwnerChainContains(advancedWindow, basicWindow) &&
            OwnerChainContains(advancedWindow, propertiesOwnerWindow);
        advancedWindowReady &= expectedOwnerChain;
        string observedAdvancedTitle = advancedWindowReady ? PermissionsNative.TitleOf(advancedWindow) : string.Empty;
        string diagnostics = exactTargetStillReady
            ? $"Basic title='{observedBasicTitle}'; one targeted BM_CLICK posted={actionDispatched}; advanced title='{observedAdvancedTitle}'; owner chain verified={expectedOwnerChain}."
            : "ACLUI target or Advanced button changed before dispatch; no message was sent.";
        return new(
            true,
            true,
            foregroundActivated,
            actionDispatched,
            advancedWindowReady,
            propertiesOwnerWindow,
            basicWindow,
            advancedWindowReady ? advancedWindow : 0,
            observedBasicTitle,
            observedAdvancedTitle,
            diagnostics);
    }

    internal NativeDialogCleanupResult CloseOwnedAcluiDialogs(TimeSpan timeout)
    {
        var closedTitles = new List<string>();
        var diagnostics = new List<string>();
        for (int attempt = 0; attempt < 6; attempt++)
        {
            List<(nint Window, string Title)> candidates = FindOwnedAcluiDialogsForCleanup();
            if (candidates.Count == 0)
            {
                break;
            }

            nint foreground = PermissionsNative.GetForegroundWindow();
            (nint Window, string Title) target = candidates.SingleOrDefault(candidate => candidate.Window == foreground);
            if (target.Window == 0 && candidates.Count == 1)
            {
                target = candidates[0];
            }

            if (target.Window == 0)
            {
                diagnostics.Add($"Found {candidates.Count} owned ACLUI dialogs without one unambiguous foreground modal.");
                break;
            }

            if (foreground != target.Window)
            {
                _ = SetForegroundWindow(target.Window);
                bool activated = ControlTestSupport.WaitUntil(() =>
                    IsOwnedNativeDialog(target.Window) && PermissionsNative.GetForegroundWindow() == target.Window,
                    TimeSpan.FromSeconds(3));
                if (!activated)
                {
                    diagnostics.Add($"Could not activate owned dialog '{target.Title}' for targeted Cancel.");
                    break;
                }
            }

            nint cancelButton = FindNativeDialogButton(target.Window, "Cancel");
            if (cancelButton == 0 || !IsOwnedNativeDialog(target.Window) ||
                PermissionsNative.GetForegroundWindow() != target.Window)
            {
                diagnostics.Add($"Owned dialog '{target.Title}' has no ready Cancel button on its foreground modal.");
                break;
            }

            bool cancelDispatched = PermissionsNative.PostMessage(cancelButton, BmClick, 0, 0);
            bool closed = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(target.Window), timeout);
            diagnostics.Add($"Cancel for '{target.Title}' dispatched={cancelDispatched}; window closed={closed}.");
            if (!cancelDispatched || !closed)
            {
                break;
            }

            closedTitles.Add(target.Title);
        }

        List<(nint Window, string Title)> remaining = FindOwnedAcluiDialogsForCleanup();
        bool allOwnedDialogsClosed = remaining.Count == 0;
        bool ownerEnabled = IsProcessWindowEnabled("File System Properties");
        bool ownerResponded = ProcessWindowResponds("File System Properties", TimeSpan.FromSeconds(2));
        if (remaining.Count > 0)
        {
            diagnostics.Add("Remaining owned ACLUI dialogs: " + string.Join(", ", remaining.Select(item => item.Title)) + ".");
        }

        return new NativeDialogCleanupResult(
            allOwnedDialogsClosed,
            closedTitles.Count,
            closedTitles,
            ownerEnabled,
            ownerResponded,
            string.Join(" | ", diagnostics));
    }

    internal string NativeTabSelectionDiagnostics { get; private set; } = string.Empty;

    internal bool SelectOwnedNativeDialogTab(string name, NativeDialogActivationResult activation)
    {
        NativeTabSelectionDiagnostics = string.Empty;
        if (!string.Equals(name, "Auditing", StringComparison.OrdinalIgnoreCase))
        {
            NativeTabSelectionDiagnostics = $"Unsupported native tab request '{name}'.";
            return false;
        }

        nint window = activation.AdvancedWindowHandle;
        nint basicWindow = activation.BasicWindowHandle;
        nint propertiesWindow = activation.PropertiesOwnerHandle;
        if (!activation.AdvancedWindowReady || window == 0 || basicWindow == 0 || propertiesWindow == 0)
        {
            NativeTabSelectionDiagnostics = "The validated Advanced, Basic ACLUI, or Properties owner handle is unavailable.";
            return false;
        }

        try
        {
            bool pageReady = ControlTestSupport.WaitUntil(() =>
            {
                return IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
                    IsOwnedBasicAcluiWindow(basicWindow, activation.BasicWindowTitle, propertiesWindow) &&
                    IsOwnedPropertiesWindow(propertiesWindow, "File System Properties") &&
                    (IsAuditPageVisible(window, basicWindow, propertiesWindow) ||
                        IsPermissionsPageReadyToSwitch(window, basicWindow, propertiesWindow));
            }, TimeSpan.FromSeconds(8));
            if (!pageReady)
            {
                NativeTabSelectionDiagnostics = "The captured Advanced dialog did not settle on a valid owned permissions or auditing page.";
                return false;
            }

            if (IsAuditPageVisible(window, basicWindow, propertiesWindow))
            {
                NativeTabSelectionDiagnostics = "The captured Advanced dialog already shows the auditing list.";
                return true;
            }

            if (PermissionsNative.GetForegroundWindow() != window)
            {
                NativeTabSelectionDiagnostics = "The captured Advanced dialog is not the foreground modal.";
                return false;
            }

            bool selectedWithUia = ControlTestSupport.WaitUntil(() =>
            {
                return IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
                    PermissionsNative.GetForegroundWindow() == window &&
                    SelectOwnedNativeTab(window, name);
            }, TimeSpan.FromSeconds(3));
            if (selectedWithUia && ControlTestSupport.WaitUntil(
                () => IsAuditPageVisible(window, basicWindow, propertiesWindow),
                TimeSpan.FromSeconds(2)))
            {
                NativeTabSelectionDiagnostics = "UI Automation selected Auditing and the native audit list became visible and enabled.";
                return true;
            }

            bool guardedFallback = IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
                string.Equals(PermissionsNative.TitleOf(window), activation.AdvancedWindowTitle, StringComparison.Ordinal) &&
                IsOwnedBasicAcluiWindow(basicWindow, activation.BasicWindowTitle, propertiesWindow) &&
                IsOwnedPropertiesWindow(propertiesWindow, "File System Properties") &&
                PermissionsNative.IsWindowVisible(window) &&
                PermissionsNative.IsWindowEnabled(window) &&
                PermissionsNative.GetForegroundWindow() == window &&
                IsPermissionsPageReadyToSwitch(window, basicWindow, propertiesWindow);
            if (!guardedFallback)
            {
                NativeTabSelectionDiagnostics = selectedWithUia
                    ? "UI Automation did not change the page and the exact-window Ctrl+Tab guards no longer hold."
                    : "UI Automation could not select Auditing and the exact-window Ctrl+Tab guards do not hold.";
                return false;
            }

            bool exactTargetStillReady = IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
                string.Equals(PermissionsNative.TitleOf(window), activation.AdvancedWindowTitle, StringComparison.Ordinal) &&
                IsOwnedBasicAcluiWindow(basicWindow, activation.BasicWindowTitle, propertiesWindow) &&
                IsOwnedPropertiesWindow(propertiesWindow, "File System Properties") &&
                PermissionsNative.IsWindowVisible(window) &&
                PermissionsNative.IsWindowEnabled(window) &&
                PermissionsNative.GetForegroundWindow() == window &&
                IsPermissionsPageReadyToSwitch(window, basicWindow, propertiesWindow);
            if (!exactTargetStillReady)
            {
                NativeTabSelectionDiagnostics = "The captured Advanced HWND, title, owner chain, foreground, or permissions page changed immediately before Ctrl+Tab.";
                return false;
            }

            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.TAB);
            bool transitioned = ControlTestSupport.WaitUntil(() =>
            {
                return IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
                    IsAuditPageVisible(window, basicWindow, propertiesWindow);
            }, TimeSpan.FromSeconds(8));
            NativeTabSelectionDiagnostics =
                $"UIA selected={selectedWithUia}; one guarded Ctrl+Tab sent to foreground HWND {window}; audit-list transition={transitioned}.";
            return transitioned;
        }
        catch (Exception)
        {
            NativeTabSelectionDiagnostics = "Native auditing-tab selection failed while checking the captured ACLUI window.";
            return false;
        }
    }

    private bool IsAdvancedSecurityWindow(nint window)
        => IsAdvancedSecurityWindow(window, expectedBasicWindow: 0, expectedPropertiesWindow: 0);

    private bool IsAdvancedSecurityWindow(nint window, nint expectedBasicWindow, nint expectedPropertiesWindow)
    {
        if (!IsOwnedNativeDialogWindow(window, requireEnabled: true) ||
            !PermissionsNative.TitleOf(window).Contains("Advanced Security Settings", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return (expectedBasicWindow == 0 || OwnerChainContains(window, expectedBasicWindow)) &&
            (expectedPropertiesWindow == 0 || OwnerChainContains(window, expectedPropertiesWindow));
    }

    private bool IsAuditPageVisible(nint window, nint basicWindow, nint propertiesWindow) =>
        IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
        NativeListIsVisibleAndEnabled(window, 1) &&
        !NativeListIsVisibleAndEnabled(window, 0);

    private bool IsPermissionsPageReadyToSwitch(nint window, nint basicWindow, nint propertiesWindow) =>
        IsAdvancedSecurityWindow(window, basicWindow, propertiesWindow) &&
        !NativeListIsVisibleAndEnabled(window, 1) &&
        IsNativeDialogButtonVisibleAndEnabled(window, "Add") &&
        IsNativeDialogButtonVisibleAndEnabled(window, "Disable inheritance");

    private bool IsOwnedBasicAcluiWindow(nint window, string expectedTitle, nint propertiesWindow) =>
        IsOwnedNativeDialogWindow(window, requireEnabled: false) &&
        string.Equals(PermissionsNative.TitleOf(window), expectedTitle, StringComparison.OrdinalIgnoreCase) &&
        OwnerChainContains(window, propertiesWindow);

    private bool SelectOwnedNativeTab(nint window, string name)
    {
        try
        {
            AutomationElement root = _dialogAutomation.FromHandle(window);
            AutomationElement? tab = root.FindFirstDescendant(condition =>
                condition.ByControlType(ControlType.TabItem).And(condition.ByName(name)));
            if (tab?.Patterns.SelectionItem.IsSupported != true)
            {
                return false;
            }

            tab.Patterns.SelectionItem.Pattern.Select();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool NativeListIsVisibleAndEnabled(nint window, int listIndex)
    {
        nint list = FindOwnedNativeListView(window, listIndex);
        return list != 0 && PermissionsNative.IsWindowVisible(list) && PermissionsNative.IsWindowEnabled(list);
    }

    private static bool HasVisibleNativeChildText(nint window, string text)
    {
        if (window == 0 || !PermissionsNative.IsWindow(window))
        {
            return false;
        }

        bool found = false;
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.IsWindowVisible(child) &&
                PermissionsNative.TitleOf(child).Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    internal bool OwnedNativeDialogHasVisibleNativeChildText(string text) =>
        HasVisibleNativeChildText(FindOwnedNativeDialog(), text);

    private bool HasVisibleNativeText(nint window, string automationId, string expectedName)
    {
        if (window == 0 || !PermissionsNative.IsWindow(window))
        {
            return false;
        }

        try
        {
            AutomationElement root = _dialogAutomation.FromHandle(window);
            AutomationElement? element = root.FindFirstDescendant(condition =>
                condition.ByAutomationId(automationId).And(condition.ByControlType(ControlType.Text)));
            return element is not null &&
                string.Equals(element.Name, expectedName, StringComparison.Ordinal) &&
                element.IsEnabled &&
                !element.Properties.IsOffscreen.ValueOrDefault;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal string OwnedNativeDialogTitle => PermissionsNative.TitleOf(FindOwnedNativeDialog());

    internal bool HasProcessWindowTitle(string title) => FindProcessWindow(title) != 0;

    internal bool IsProcessWindowEnabled(string title)
    {
        nint window = FindProcessWindow(title);
        return window != 0 && PermissionsNative.IsWindowEnabled(window);
    }

    internal bool ProcessWindowResponds(string title, TimeSpan timeout)
    {
        nint window = FindProcessWindow(title);
        return window != 0 && PermissionsNative.SendMessageTimeout(
            window,
            PermissionsNative.WmNull,
            0,
            0,
            PermissionsNative.SmtoAbortIfHung,
            checked((uint)timeout.TotalMilliseconds),
            out _) != 0;
    }

    private nint FindProcessWindow(string title)
    {
        nint found = 0;
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
            if (processId == (uint)Session.ProcessId &&
                PermissionsNative.TitleOf(window).Contains(title, StringComparison.OrdinalIgnoreCase))
            {
                found = window;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    internal string OwnedNativeDialogSummary()
    {
        nint window = FindOwnedNativeDialog();
        if (window == 0)
        {
            return string.Empty;
        }

        var controls = new List<string> { $"{PermissionsNative.ClassOf(window)}:{PermissionsNative.TitleOf(window)}" };
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            string className = PermissionsNative.ClassOf(child);
            string details = className == "SysListView32"
                ? $" items={PermissionsNative.SendMessage(child, PermissionsNative.LvmGetItemCount, 0, 0).ToInt64()}"
                : string.Empty;
            controls.Add($"{className}#{PermissionsNative.GetDlgCtrlID(child)}:{PermissionsNative.TitleOf(child)}{details}");
            return true;
        }, 0);
        return string.Join(" | ", controls);
    }

    internal bool ClickOwnedNativeDialogButton(string name, TimeSpan timeout)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name);
        if (button == 0 || !PermissionsNative.PostMessage(button, BmClick, 0, 0))
        {
            return false;
        }

        return ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(window), timeout);
    }

    internal bool ClickOwnedNativeDialogButton(string name, int occurrence, TimeSpan timeout)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name, occurrence);
        return button != 0 && PermissionsNative.PostMessage(button, BmClick, 0, 0) &&
            ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(window), timeout);
    }

    internal bool PostClickOwnedNativeDialogButton(string name)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name);
        return button != 0 && PermissionsNative.PostMessage(button, BmClick, 0, 0);
    }

    internal bool PostClickOwnedNativeDialogButton(string name, int occurrence)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name, occurrence);
        return button != 0 && PermissionsNative.PostMessage(button, BmClick, 0, 0);
    }

    internal bool ClickOwnedNativeDialogButton(int controlId)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, controlId);
        if (button == 0)
        {
            return false;
        }

        return PermissionsNative.PostMessage(button, BmClick, 0, 0);
    }

    internal bool CancelOwnedNativeDialog(TimeSpan timeout)
    {
        nint window = FindOwnedNativeDialog();
        if (window == 0)
        {
            return false;
        }

        nint cancelButton = FindNativeDialogButton(window, "Cancel");
        if (cancelButton == 0)
        {
            return false;
        }

        _ = PermissionsNative.SendMessage(cancelButton, BmClick, 0, 0);
        return ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(window), timeout);
    }

    internal int OwnedNativeListItemCount(int listIndex)
    {
        nint list = FindOwnedNativeListView(listIndex);
        return list == 0
            ? -1
            : checked((int)PermissionsNative.SendMessage(list, PermissionsNative.LvmGetItemCount, 0, 0).ToInt64());
    }

    internal bool OwnedNativeListIsVisibleAndEnabled(int listIndex)
    {
        nint list = FindOwnedNativeListView(listIndex);
        return list != 0 && PermissionsNative.IsWindowVisible(list) && PermissionsNative.IsWindowEnabled(list);
    }

    internal bool SelectOwnedNativeAuditRowWithHome(int listIndex)
    {
        nint window = FindOwnedNativeDialog();
        nint list = FindOwnedNativeListView(window, listIndex);
        if (!IsAdvancedSecurityWindow(window) || PermissionsNative.GetForegroundWindow() != window ||
            list == 0 || !PermissionsNative.IsWindowVisible(list) || !PermissionsNative.IsWindowEnabled(list) ||
            PermissionsNative.SendMessage(list, PermissionsNative.LvmGetItemCount, 0, 0).ToInt64() <= 0)
        {
            return false;
        }

        _ = PermissionsNative.SendMessage(list, PermissionsNative.WmKeyDown, PermissionsNative.VirtualKeyHome, 0);
        _ = PermissionsNative.SendMessage(list, PermissionsNative.WmKeyUp, PermissionsNative.VirtualKeyHome, 0);
        return ControlTestSupport.WaitUntil(
            () => IsAdvancedSecurityWindow(window) &&
                PermissionsNative.SendMessage(list, PermissionsNative.LvmGetNextItem, -1, PermissionsNative.ListViewItemSelected).ToInt64() == 0 &&
                IsNativeDialogButtonVisibleAndEnabled(window, "Edit"),
            TimeSpan.FromSeconds(2));
    }

    internal bool OwnedNativeComboHasChoicesAndSelection(string[] expectedItems, string expectedSelection)
    {
        nint window = FindOwnedNativeDialog();
        if (window == 0 || !PermissionsNative.TitleOf(window).Contains("Auditing", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        nint combo = FindNativeComboBox(window, expectedItems);
        if (combo == 0 || !PermissionsNative.IsWindowVisible(combo) || !PermissionsNative.IsWindowEnabled(combo))
        {
            return false;
        }

        string[] items = GetNativeComboItems(combo);
        long selectedIndex = PermissionsNative.SendMessage(combo, PermissionsNative.ComboBoxGetCurrentSelection, 0, 0).ToInt64();
        return selectedIndex >= 0 && selectedIndex < items.Length &&
            string.Equals(items[(int)selectedIndex], expectedSelection, StringComparison.Ordinal) &&
            items.SequenceEqual(expectedItems, StringComparer.Ordinal);
    }

    internal bool SelectOwnedNativeComboItem(string[] expectedItems, string itemToSelect)
    {
        nint window = FindOwnedNativeDialog();
        if (window == 0 || !PermissionsNative.TitleOf(window).Contains("Auditing", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        nint combo = FindNativeComboBox(window, expectedItems);
        int targetIndex = Array.IndexOf(expectedItems, itemToSelect);
        if (combo == 0 || targetIndex < 0 || !PermissionsNative.IsWindowVisible(combo) || !PermissionsNative.IsWindowEnabled(combo))
        {
            return false;
        }

        _ = PermissionsNative.SendMessage(combo, PermissionsNative.WmKeyDown, PermissionsNative.VirtualKeyHome, 0);
        _ = PermissionsNative.SendMessage(combo, PermissionsNative.WmKeyUp, PermissionsNative.VirtualKeyHome, 0);
        for (int index = 0; index < targetIndex; index++)
        {
            _ = PermissionsNative.SendMessage(combo, PermissionsNative.WmKeyDown, (nint)0x28, 0);
            _ = PermissionsNative.SendMessage(combo, PermissionsNative.WmKeyUp, (nint)0x28, 0);
        }

        return ControlTestSupport.WaitUntil(() =>
        {
            if (!PermissionsNative.IsWindow(combo) || !PermissionsNative.IsWindowEnabled(combo))
            {
                return false;
            }

            string[] items = GetNativeComboItems(combo);
            long selectedIndex = PermissionsNative.SendMessage(combo, PermissionsNative.ComboBoxGetCurrentSelection, 0, 0).ToInt64();
            return items.SequenceEqual(expectedItems, StringComparer.Ordinal) && selectedIndex == targetIndex &&
                string.Equals(items[(int)selectedIndex], itemToSelect, StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(2));
    }

    private static nint FindNativeComboBox(nint window, IReadOnlyList<string> expectedItems)
    {
        nint found = 0;
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.ClassOf(child) == "ComboBox" &&
                GetNativeComboItems(child).SequenceEqual(expectedItems, StringComparer.Ordinal))
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private nint FindOwnedNativeDialogByTitle(string expectedTitle, bool exact)
    {
        var matches = new List<nint>();
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            if (!IsOwnedNativeDialog(window))
            {
                return true;
            }

            string title = PermissionsNative.TitleOf(window);
            bool matchesTitle = exact
                ? string.Equals(title, expectedTitle, StringComparison.OrdinalIgnoreCase)
                : title.Contains(expectedTitle, StringComparison.OrdinalIgnoreCase);
            if (matchesTitle)
            {
                matches.Add(window);
            }

            return true;
        }, 0);

        if (matches.Count == 1)
        {
            return matches[0];
        }

        nint foreground = PermissionsNative.GetForegroundWindow();
        nint[] foregroundMatches = matches.Where(window => window == foreground).ToArray();
        return foregroundMatches.Length == 1 ? foregroundMatches[0] : 0;
    }

    private bool IsOwnedNativeDialog(nint window)
        => IsOwnedNativeDialogWindow(window, requireEnabled: true);

    private bool IsOwnedNativeDialogWindow(nint window, bool requireEnabled)
    {
        if (window == 0 || !PermissionsNative.IsWindow(window) ||
            PermissionsNative.ClassOf(window) != "#32770" ||
            !PermissionsNative.IsWindowVisible(window) ||
            (requireEnabled && !PermissionsNative.IsWindowEnabled(window)))
        {
            return false;
        }

        PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
        return processId == (uint)Session.ProcessId && OwnerChainContains(window, Session.MainHwnd);
    }

    private bool IsOwnedPropertiesWindow(nint window, string expectedTitle)
    {
        if (window == 0 || !PermissionsNative.IsWindow(window) ||
            !PermissionsNative.IsWindowVisible(window) ||
            !string.Equals(PermissionsNative.TitleOf(window), expectedTitle, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
        return processId == (uint)Session.ProcessId && OwnerChainContains(window, Session.MainHwnd);
    }

    private static bool OwnerChainContains(nint window, nint expectedOwner)
    {
        if (window == 0 || expectedOwner == 0 || !PermissionsNative.IsWindow(window))
        {
            return false;
        }

        var visited = new HashSet<nint>();
        nint owner = PermissionsNative.GetWindow(window, PermissionsNative.GvOwner);
        for (int depth = 0; owner != 0 && depth < 32 && visited.Add(owner); depth++)
        {
            if (owner == expectedOwner)
            {
                return true;
            }

            owner = PermissionsNative.GetWindow(owner, PermissionsNative.GvOwner);
        }

        return false;
    }

    private List<(nint Window, string Title)> FindOwnedAcluiDialogsForCleanup()
    {
        var matches = new List<(nint Window, string Title)>();
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            if (!IsOwnedNativeDialog(window))
            {
                return true;
            }

            string title = PermissionsNative.TitleOf(window);
            if (IsAcluiDialogTitle(title))
            {
                matches.Add((window, title));
            }

            return true;
        }, 0);
        return matches;
    }

    private static bool IsAcluiDialogTitle(string title) =>
        title.Contains("Permissions for ", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Advanced Security Settings", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Auditing", StringComparison.OrdinalIgnoreCase);

    private static string[] GetNativeComboItems(nint combo)
    {
        long itemCount = PermissionsNative.SendMessage(combo, PermissionsNative.ComboBoxGetCount, 0, 0).ToInt64();
        if (itemCount is <= 0 or > 32)
        {
            return [];
        }

        var items = new string[(int)itemCount];
        for (int index = 0; index < items.Length; index++)
        {
            long textLength = PermissionsNative.SendMessage(
                combo,
                PermissionsNative.ComboBoxGetItemTextLength,
                index,
                0).ToInt64();
            if (textLength is < 0 or > 256)
            {
                return [];
            }

            var text = new StringBuilder(checked((int)textLength + 1));
            _ = PermissionsNative.SendMessageText(combo, PermissionsNative.ComboBoxGetItemText, index, text);
            items[index] = text.ToString();
        }

        return items;
    }

    private static bool IsNativeDialogButtonVisibleAndEnabled(nint window, string name)
    {
        nint button = FindNativeDialogButton(window, name);
        return button != 0 && PermissionsNative.IsWindowVisible(button) && PermissionsNative.IsWindowEnabled(button);
    }

    internal bool OwnedNativeDialogHasVisibleText(string automationId, string expectedName) =>
        HasVisibleNativeText(FindOwnedNativeDialog(), automationId, expectedName);

    internal bool ClickOwnedNativeListItem(int listIndex, int itemIndex)
    {
        nint list = FindOwnedNativeListView(listIndex);
        if (list == 0 || itemIndex < 0 || itemIndex >= OwnedNativeListItemCount(listIndex) ||
            !PermissionsNative.GetWindowRect(list, out PermissionsNative.NativeRect bounds))
        {
            return false;
        }

        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        int x = Math.Max(4, Math.Min(width - 4, 24));
        int y = Math.Max(4, Math.Min(height - 4, 12 + itemIndex * 20));
        nint coordinates = (nint)((y << 16) | (x & 0xFFFF));
        _ = PermissionsNative.SendMessage(list, 0x0201, 1, coordinates);
        _ = PermissionsNative.SendMessage(list, 0x0202, 0, coordinates);
        return true;
    }

    internal int OwnedNativeButtonCheckState(string name)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name);
        return button == 0
            ? -1
            : checked((int)PermissionsNative.SendMessage(button, PermissionsNative.BmGetCheck, 0, 0).ToInt64());
    }

    internal bool ToggleOwnedNativeDialogButton(string name)
    {
        nint window = FindOwnedNativeDialog();
        nint button = window == 0 ? 0 : FindNativeDialogButton(window, name);
        return button != 0 && PermissionsNative.SendMessage(button, BmClick, 0, 0) == 0;
    }

    private static nint FindNativeDialogButton(nint window, int controlId)
    {
        nint found = 0;
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.GetDlgCtrlID(child) == controlId &&
                PermissionsNative.ClassOf(child) == "Button" &&
                PermissionsNative.IsWindowVisible(child) &&
                PermissionsNative.IsWindowEnabled(child))
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private static nint FindNativeDialogButton(nint window, string buttonText)
    {
        nint found = 0;
        string expected = NormalizeWindowsCaption(buttonText);
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.ClassOf(child) == "Button" &&
                PermissionsNative.IsWindowVisible(child) &&
                PermissionsNative.IsWindowEnabled(child) &&
                string.Equals(NormalizeWindowsCaption(PermissionsNative.TitleOf(child)), expected, StringComparison.OrdinalIgnoreCase))
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private static nint FindNativeDialogButton(nint window, string buttonText, int occurrence)
    {
        nint found = 0;
        int matches = 0;
        string expected = NormalizeWindowsCaption(buttonText);
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.ClassOf(child) == "Button" &&
                string.Equals(NormalizeWindowsCaption(PermissionsNative.TitleOf(child)), expected, StringComparison.OrdinalIgnoreCase))
            {
                if (matches++ == occurrence)
                {
                    found = child;
                    return false;
                }
            }

            return true;
        }, 0);
        return found;
    }

    private static string NormalizeWindowsCaption(string value)
    {
        var normalized = new StringBuilder(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] != '&')
            {
                normalized.Append(value[index]);
            }
            else if (index + 1 < value.Length && value[index + 1] == '&')
            {
                normalized.Append('&');
                index++;
            }
        }

        return normalized.ToString();
    }

    private nint FindOwnedNativeListView(int listIndex)
    {
        nint window = FindOwnedNativeDialog();
        return FindOwnedNativeListView(window, listIndex);
    }

    private static nint FindOwnedNativeListView(nint window, int listIndex)
    {
        if (window == 0 || listIndex < 0 || !PermissionsNative.IsWindow(window))
        {
            return 0;
        }

        nint found = 0;
        int matches = 0;
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.ClassOf(child) == "SysListView32" && matches++ == listIndex)
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    private nint FindOwnedNativeDialog()
    {
        nint found = 0;
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
            nint owner = PermissionsNative.GetWindow(window, PermissionsNative.GvOwner);
            while (owner != 0 && owner != Session.MainHwnd)
            {
                owner = PermissionsNative.GetWindow(owner, PermissionsNative.GvOwner);
            }
            if (processId == (uint)Session.ProcessId &&
                PermissionsNative.ClassOf(window) == "#32770" &&
                PermissionsNative.IsWindowVisible(window) && PermissionsNative.IsWindowEnabled(window) &&
                owner == Session.MainHwnd)
            {
                found = window;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    #pragma warning disable SYSLIB1054 // This single targeted activation import is used only for the owned ACLUI modal.
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
    #pragma warning restore SYSLIB1054

    internal string DialogStatus
    {
        get
        {
            AutomationElement? element = FindDialog("SecpolPropertyStatus", TimeSpan.FromMilliseconds(250));
            try
            {
                return element?.Name ?? string.Empty;
            }
            catch (FlaUI.Core.Exceptions.PropertyNotSupportedException)
            {
                return string.Empty;
            }
        }
    }

    internal string FirewallDialogStatus
    {
        get
        {
            AutomationElement? element = FindDialog("SecpolFirewallRulePropertiesStatus", TimeSpan.FromMilliseconds(150))
                ?? FindDialog("SecpolFirewallRuleWizardStatus", TimeSpan.FromMilliseconds(150));
            try
            {
                return element?.Name ?? string.Empty;
            }
            catch (FlaUI.Core.Exceptions.PropertyNotSupportedException)
            {
                return string.Empty;
            }
        }
    }

    internal string DialogValue(string automationId)
    {
        AutomationElement? element = FindDialog(automationId, TimeSpan.FromMilliseconds(250));
        return element?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault
            ?? element?.Name
            ?? string.Empty;
    }

    internal string DialogSelectedItem(string automationId)
    {
        AutomationElement? element = FindDialog(automationId, TimeSpan.FromMilliseconds(250));
        try
        {
            return element?.AsComboBox().SelectedItem?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal bool SetDialogValue(string automationId, string value)
    {
        AutomationElement? element = FindDialog(automationId, DialogTimeout);
        if (element is null || !ControlTestSupport.WaitUntil(
                () => (element = FindDialog(automationId, LookTime)) is { } found && found.Patterns.Value.IsSupported &&
                    !found.Patterns.Value.Pattern.IsReadOnly.ValueOrDefault,
                ControlTestSupport.StateTimeout))
        {
            return false;
        }

        try
        {
            element!.AsTextBox().Text = value;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool SetDialogEnum(string automationId, string displayedValue)
    {
        AutomationElement? combo = FindDialog(automationId, DialogTimeout);
        if (combo is null)
        {
            return false;
        }

        try
        {
            if (combo.Patterns.ExpandCollapse.IsSupported)
            {
                combo.Patterns.ExpandCollapse.Pattern.Expand();
            }

            combo.AsComboBox().Select(displayedValue);
            return ControlTestSupport.WaitUntil(
                () => string.Equals(combo.AsComboBox().SelectedItem?.Name, displayedValue, StringComparison.Ordinal),
                ControlTestSupport.StateTimeout);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Selects an item of a list box in a dialog by its text.</summary>
    internal bool SelectDialogListItem(string automationId, string name)
    {
        AutomationElement? item = FindDialog(automationId, DialogTimeout)
            ?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(element => NameMatches(element, name));
        if (item?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        item.Patterns.SelectionItem.Pattern.Select();
        return true;
    }

    internal bool SetDialogToggle(string automationId, bool isChecked)
    {
        AutomationElement? element = FindDialog(automationId, DialogTimeout);
        if (element?.Patterns.Toggle.IsSupported != true)
        {
            return false;
        }

        ToggleState wanted = isChecked ? ToggleState.On : ToggleState.Off;
        if (element.Patterns.Toggle.Pattern.ToggleState.ValueOrDefault != wanted)
        {
            element.Patterns.Toggle.Pattern.Toggle();
        }

        return ControlTestSupport.WaitUntil(
            () => element.Patterns.Toggle.Pattern.ToggleState.ValueOrDefault == wanted,
            ControlTestSupport.StateTimeout);
    }

    internal bool ClickDialogButton(string automationId) =>
        FindDialog(automationId, DialogTimeout) is not null &&
        ControlTestSupport.InvokeWhenReady(() => FindDialog(automationId, LookTime));

    internal bool StartDialogButtonInvoke(string automationId)
    {
        if (!DialogButtonEnabled(automationId))
        {
            return false;
        }

        int processId = Session.ProcessId;
        var invocation = new Thread(() =>
        {
            int result = PermissionsNative.CoInitializeEx(0, PermissionsNative.CoinitApartmentThreaded);
            bool uninitialize = result >= 0;
            if (result < 0 && result != PermissionsNative.RpcEChangedMode)
            {
                return;
            }

            try
            {
                using var automation = new UIA3Automation();
                AutomationElement? button = HubUi.FindInProcess(automation, processId, automationId, DialogTimeout);
                if (button?.IsEnabled == true && button.Patterns.Invoke.IsSupported)
                {
                    button.Patterns.Invoke.Pattern.Invoke();
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                if (uninitialize)
                {
                    PermissionsNative.CoUninitialize();
                }
            }
        })
        {
            IsBackground = true,
            Name = "secpol-detached-aclui-invoke",
        };
        invocation.SetApartmentState(ApartmentState.STA);
        invocation.Start();
        return true;
    }

    internal bool DialogButtonEnabled(string automationId) => DialogControlEnabled(automationId);

    /// <summary>
    /// True when the control becomes enabled. A page that has just changed shows and enables its controls a moment later,
    /// so this and the next two wait a short time for the state they are named after.
    /// </summary>
    internal bool DialogControlEnabled(string automationId) =>
        FindDialog(automationId, DialogTimeout) is not null &&
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, LookTime) is { IsEnabled: true }, ControlTestSupport.StateTimeout);

    /// <summary>True only when the control exists and is disabled. A missing control is not disabled.</summary>
    internal bool DialogControlDisabled(string automationId) =>
        FindDialog(automationId, DialogTimeout) is not null &&
        ControlTestSupport.WaitUntil(() => FindDialog(automationId, LookTime) is { IsEnabled: false }, ControlTestSupport.StateTimeout);

    /// <summary>A control of a hidden page is not in the automation tree, so a missing control gets the same time.</summary>
    internal bool DialogControlVisible(string automationId) =>
        ControlTestSupport.WaitUntil(
            () => FindDialog(automationId, LookTime) is { } element && !element.Properties.IsOffscreen.ValueOrDefault,
            ControlTestSupport.StateTimeout);

    internal bool WaitForDialogControlVisibleAndEnabled(string automationId, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(() =>
        {
            AutomationElement? element = FindDialog(automationId, TimeSpan.FromMilliseconds(150));
            return element is { IsEnabled: true } && !element.Properties.IsOffscreen.ValueOrDefault;
        }, timeout);

    internal bool DialogToggleValue(string automationId) =>
        FindDialog(automationId, DialogTimeout)?.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == ToggleState.On;

    internal string CellValue(string rowName, int column)
        => ListCellValue(rowName, column);

    internal string ListCellValue(string rowName, int column)
    {
        if (string.Equals(PageTitle, "Security Options", StringComparison.Ordinal) && !ScrollSecurityOptionsToRow(rowName))
        {
            return string.Empty;
        }

        return CellValueFromList(ListId, rowName, column);
    }

    private string CellValueFromList(string listId, string rowName, int column)
    {
        AutomationElement? list = Session.Find(listId);
        if (list?.Patterns.Grid.IsSupported != true)
        {
            return string.Empty;
        }

        IReadOnlyList<string> names = listId == OverviewListId ? ProfileRows() : ListRows();
        int rowIndex = -1;
        for (int index = 0; index < names.Count; index++)
        {
            if (string.Equals(names[index], rowName, StringComparison.Ordinal))
            {
                rowIndex = index;
                break;
            }
        }

        if (rowIndex < 0)
        {
            return string.Empty;
        }

        AutomationElement? cell = list.Patterns.Grid.Pattern.GetItem(rowIndex, column);
        return cell?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? cell?.Name ?? string.Empty;
    }

    private AutomationElement? FindDialog(string automationId, TimeSpan timeout) =>
        HubUi.FindInProcess(_dialogAutomation, Session.ProcessId, automationId, timeout);

    /// <summary>
    /// The UI Automation name of an element, or the empty string when the element is absent or exposes no Name. An empty
    /// label or an unnamed item has no Name property, and the bare Name read throws for it, so a search reads it here
    /// and an unnamed element never equals a wanted caption.
    /// </summary>
    internal static bool NameMatches(AutomationElement element, string wanted) =>
        wanted.Length > 0 && string.Equals(NameOrEmpty(element), wanted, StringComparison.Ordinal);

    internal static string NameOrEmpty(AutomationElement? element) =>
        element is not null && element.Properties.Name.TryGetValue(out string? name) ? name ?? string.Empty : string.Empty;

    internal sealed record NativeDialogActivationResult(
        bool BasicWindowFound,
        bool AdvancedButtonReady,
        bool ForegroundActivated,
        bool ActionDispatched,
        bool AdvancedWindowReady,
        nint PropertiesOwnerHandle,
        nint BasicWindowHandle,
        nint AdvancedWindowHandle,
        string BasicWindowTitle,
        string AdvancedWindowTitle,
        string Diagnostics);

    internal sealed record NativeDialogCleanupResult(
        bool AllOwnedDialogsClosed,
        int ClosedDialogCount,
        IReadOnlyList<string> ClosedTitles,
        bool OwnerEnabled,
        bool OwnerResponded,
        string Diagnostics);
}
