using System.Drawing;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool PublicKeyAutoEnrollmentColumnsAlign(out string details)
    {
        const string listId = "SecpolPublicKeyAutoEnrollmentValues";
        const string configuredHeaderId = "SecpolPublicKeyAutoEnrollmentConfiguredHeader";
        const string effectiveHeaderId = "SecpolPublicKeyAutoEnrollmentEffectiveHeader";
        string[] suffixes =
        [
            "policy-state",
            "my-store-management",
            "template-check",
            "expiry-percentage",
            "store-names",
            "balloon-notifications",
        ];

        AutomationElement? list = FindDialog(listId, TimeSpan.FromSeconds(2));
        AutomationElement? configuredHeader = FindDialog(configuredHeaderId, TimeSpan.FromSeconds(2));
        AutomationElement? effectiveHeader = FindDialog(effectiveHeaderId, TimeSpan.FromSeconds(2));
        if (list is null || configuredHeader is null || effectiveHeader is null)
        {
            details = $"List/configured/effective headers found={list is not null}/{configuredHeader is not null}/{effectiveHeader is not null}.";
            return false;
        }

        try
        {
            Rectangle viewport = list.BoundingRectangle;
            Rectangle configuredHeaderBounds = configuredHeader.BoundingRectangle;
            Rectangle effectiveHeaderBounds = effectiveHeader.BoundingRectangle;
            uint dpi = ControlTestSupport.WindowDpi(Session);
            double tolerance = Math.Max(4.0, Math.Ceiling(5.0 * Math.Max(dpi, 96) / 96.0));
            var rowDetails = new List<string>(suffixes.Length);
            bool headersSpanViewport = SpansViewportHorizontally(viewport, configuredHeaderBounds, tolerance) &&
                SpansViewportHorizontally(viewport, effectiveHeaderBounds, tolerance);
            bool allRowsValid = true;

            foreach (string suffix in suffixes)
            {
                string rowId = "SecpolPublicKeyAutoEnrollmentField_" + suffix;
                AutomationElement? row = FindDialog(rowId, TimeSpan.FromSeconds(2));
                if (row?.Patterns.ScrollItem.IsSupported == true)
                {
                    row.Patterns.ScrollItem.Pattern.ScrollIntoView();
                }

                bool visible = ControlTestSupport.WaitUntil(
                    () => FindDialog(rowId, TimeSpan.FromMilliseconds(100)) is { IsOffscreen: false },
                    TimeSpan.FromSeconds(2));
                row = FindDialog(rowId, TimeSpan.FromSeconds(1));
                AutomationElement? caption = FindDialog("SecpolPublicKeyAutoEnrollmentCaption_" + suffix, TimeSpan.FromSeconds(1));
                AutomationElement? configured = FindDialog("SecpolPublicKeyAutoEnrollmentConfigured_" + suffix, TimeSpan.FromSeconds(1));
                AutomationElement? effective = FindDialog("SecpolPublicKeyAutoEnrollmentEffective_" + suffix, TimeSpan.FromSeconds(1));
                if (row is null || caption is null || configured is null || effective is null)
                {
                    allRowsValid = false;
                    rowDetails.Add($"{suffix}: controls present={row is not null}/{caption is not null}/{configured is not null}/{effective is not null}; visible={visible}");
                    continue;
                }

                Rectangle rowBounds = row.BoundingRectangle;
                Rectangle captionBounds = caption.BoundingRectangle;
                Rectangle configuredBounds = configured.BoundingRectangle;
                Rectangle effectiveBounds = effective.BoundingRectangle;
                double configuredDelta = configuredBounds.Left - configuredHeaderBounds.Left;
                double effectiveDelta = effectiveBounds.Left - effectiveHeaderBounds.Left;
                bool aligned = Math.Abs(configuredDelta) <= tolerance && Math.Abs(effectiveDelta) <= tolerance;
                bool contained = visible && IsWithin(viewport, rowBounds, tolerance) &&
                    IsWithin(rowBounds, captionBounds, tolerance) &&
                    IsWithin(rowBounds, configuredBounds, tolerance) &&
                    IsWithin(rowBounds, effectiveBounds, tolerance);
                bool noOverlap = configuredBounds.Right <= effectiveBounds.Left || effectiveBounds.Right <= configuredBounds.Left;
                bool captionAboveValues = captionBounds.Bottom <= Math.Min(configuredBounds.Top, effectiveBounds.Top) + tolerance;
                bool rowValid = aligned && contained && noOverlap && captionAboveValues;
                allRowsValid &= rowValid;
                rowDetails.Add(
                    $"{suffix}: aligned={aligned} dx={configuredDelta:0.#}/{effectiveDelta:0.#}; contained={contained}; values separate={noOverlap}; caption above values={captionAboveValues}; row={rowBounds}; caption={captionBounds}; configured={configuredBounds}; effective={effectiveBounds}");
            }

            details = $"DPI={dpi}; padding tolerance={tolerance:0.#}; header/list bounds={configuredHeaderBounds}/{effectiveHeaderBounds}/{viewport}; headers span list={headersSpanViewport}; all six rows valid={allRowsValid}. {string.Join("; ", rowDetails)}";
            return headersSpanViewport && allRowsValid && rowDetails.Count == suffixes.Length;
        }
        catch (Exception error)
        {
            details = $"Auto-enrollment geometry could not be read: {error.GetType().Name}: {error.Message}";
            return false;
        }
    }

    internal bool NavigatePublicKeyAutoEnrollmentToLastField()
    {
        AutomationElement? list = FindDialog("SecpolPublicKeyAutoEnrollmentValues", TimeSpan.FromSeconds(2));
        if (list is null)
        {
            return false;
        }

        try
        {
            list.Focus();
            Keyboard.Type(VirtualKeyShort.END);
            return ControlTestSupport.WaitUntil(
                () => list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                    .LastOrDefault()?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true,
                TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool SendEscapeToOwnedPublicKeyAutoEnrollmentDialog(out string details)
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
            // An unreadable or stale foreground window is never an Escape target.
        }

        AutomationElement? values = null;
        AutomationElement? configured = null;
        AutomationElement? effective = null;
        AutomationElement? cancel = null;
        try
        {
            if (foregroundWindow is not null)
            {
                values = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPublicKeyAutoEnrollmentValues"));
                configured = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPublicKeyAutoEnrollmentConfiguredHeader"));
                effective = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPublicKeyAutoEnrollmentEffectiveHeader"));
                cancel = foregroundWindow.FindFirstDescendant(cf => cf.ByAutomationId("SecpolPublicKeyAutoEnrollmentCancel"));
            }
        }
        catch (Exception)
        {
            // A partial UIA tree is not sufficient evidence to send keyboard input.
        }

        bool exactSheet = string.Equals(title, "Enrollment Policy Configuration", StringComparison.Ordinal) &&
            values is not null && configured is not null && effective is not null && cancel is not null;
        bool guardPassed = validHwnd && ownedByMain && foreground && processMatches && ownerDisabled && exactSheet;
        details = $"target HWND=0x{target.ToInt64():X}, title='{title}', visible/enabled={validHwnd}, foreground={foreground}, " +
            $"target PID={targetPid}/{expectedPid}, direct owner is Secpol main HWND={ownedByMain}, main disabled modally={ownerDisabled}, " +
            $"auto-enrollment values/configured/effective/Cancel markers={values is not null}/{configured is not null}/{effective is not null}/{cancel is not null}. " +
            (guardPassed ? "Sending real Escape to the verified foreground modal." : "Escape was not sent.");
        if (!guardPassed || Win32.GetForegroundWindow() != target)
        {
            details += " Foreground changed before input; no key was sent.";
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        return true;
    }

    internal bool OpenPublicKeyPolicies() =>
        SelectTreeItem("Security Settings") &&
        WaitForRows(
        [
            "Account Policies",
            "Local Policies",
            "Windows Defender Firewall with Advanced Security",
            "Network List Manager Policies",
            "Public Key Policies",
            "Software Restriction Policies",
            "Application Control Policies",
            "IP Security Policies on Local Computer",
            "Advanced Audit Policy Configuration",
        ], TimeSpan.FromSeconds(5)) &&
        ActivateListRow("Public Key Policies") &&
        WaitForPageTitle("Public Key Policies", TimeSpan.FromSeconds(10));

    private static bool IsWithin(Rectangle outer, Rectangle inner, double tolerance) =>
        outer.Width > 0 && outer.Height > 0 && inner.Width > 0 && inner.Height > 0 &&
        inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance &&
        inner.Right <= outer.Right + tolerance && inner.Bottom <= outer.Bottom + tolerance;

    private static bool SpansViewportHorizontally(Rectangle viewport, Rectangle header, double tolerance) =>
        viewport.Width > 0 && header.Width > 0 &&
        header.Left >= viewport.Left - tolerance && header.Right <= viewport.Right + tolerance;

    /// <summary>Presses Enter in the dialog that holds the element, and not when another window has the focus.</summary>
    internal bool PressEnterInDialog(string elementInDialog)
    {
        IntPtr dialog = InspectDialogWindowContaining(elementInDialog).Hwnd;
        if (!ForegroundGuard.Ensure(dialog, "secpol.enter-key.foreground"))
        {
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ENTER);
        return true;
    }

    internal bool FocusFirstListItem(string listId)
    {
        AutomationElement? item = FindDialog(listId, TimeSpan.FromSeconds(2))?
            .FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem));
        item?.Focus();
        return item is not null && ControlTestSupport.WaitUntil(() => item.Properties.HasKeyboardFocus.ValueOrDefault, TimeSpan.FromSeconds(2));
    }

    internal bool WaitForPublicKeyDialogStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => PublicKeyDialogStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal string PublicKeyDialogStatus =>
        NameOrEmpty(FindDialog("SecpolPublicKeyRecoveryStatus", TimeSpan.FromMilliseconds(250)));

    internal bool WaitForPublicKeyWizardStatus(string expectedText, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => PublicKeyWizardStatus.Contains(expectedText, StringComparison.OrdinalIgnoreCase),
            timeout);

    internal string PublicKeyWizardStatus =>
        NameOrEmpty(FindDialog("SecpolPublicKeyWizardStatus", TimeSpan.FromMilliseconds(250)));

    internal string PublicKeyWizardDirectoryScopeReason =>
        NameOrEmpty(FindDialog("SecpolPublicKeyWizardDirectoryUnavailable", TimeSpan.FromMilliseconds(250)));

    internal bool SelectPublicKeyRecoveryAgent(string thumbprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprint);
        var item = FindDialog("SecpolPublicKeyRecoveryAgent_" + thumbprint, TimeSpan.FromSeconds(2));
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
                () => DialogControlEnabled("SecpolPublicKeyRemoveRecoveryAgent"),
                TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
