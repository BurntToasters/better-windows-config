using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using FlaUI.Core.AutomationElements;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal SecpolDialogWindowObservation InspectDialogWindowContaining(string automationId)
    {
        var matches = new HashSet<IntPtr>();
        foreach (AutomationElement window in ProcessWindows.Of(_dialogAutomation, Session.ProcessId))
        {
            try
            {
                if (window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)) is null)
                {
                    continue;
                }

                IntPtr hwnd = new(window.Properties.NativeWindowHandle.ValueOrDefault);
                if (hwnd != IntPtr.Zero && hwnd != Session.MainHwnd &&
                    Win32.ProcessIdOf(hwnd) == unchecked((uint)Session.ProcessId) &&
                    Win32.IsVisible(hwnd) && Win32.IsWindowEnabled(hwnd) && OwnerChainReachesMain(hwnd))
                {
                    _ = matches.Add(hwnd);
                }
            }
            catch (Exception)
            {
                // A window that disappears during UIA inspection is not a stable owner handle.
            }
        }

        IntPtr[] candidates = matches.ToArray();
        IntPtr[] leaves = candidates.Where(candidate =>
            !candidates.Any(other => other != candidate && WizardOwnerChainContains(other, candidate))).ToArray();
        if (leaves.Length != 1)
        {
            return new(IntPtr.Zero, 0, string.Empty, string.Empty, false, false, [],
                $"Found {candidates.Length} process-owned windows containing '{automationId}' and {leaves.Length} deepest matches.");
        }

        IntPtr target = leaves[0];
        bool markerPresent = false;
        foreach (AutomationElement window in ProcessWindows.Of(_dialogAutomation, Session.ProcessId))
        {
            try
            {
                if (new IntPtr(window.Properties.NativeWindowHandle.ValueOrDefault) == target &&
                    window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)) is not null)
                {
                    markerPresent = true;
                    break;
                }
            }
            catch (Exception)
            {
                // A stale UIA root cannot confirm the wizard marker.
            }
        }

        IReadOnlyList<long> ownerChain = GetOwnerChain(target).Select(handle => handle.ToInt64()).ToArray();
        bool foreground = Win32.GetForegroundWindow() == target;
        return new(
            target,
            unchecked((int)Win32.ProcessIdOf(target)),
            Win32.ClassNameOf(target),
            Win32.TitleOf(target),
            Win32.IsVisible(target) && Win32.IsWindowEnabled(target),
            foreground,
            ownerChain,
            markerPresent ? string.Empty : $"The deepest wizard HWND did not retain marker '{automationId}'.");
    }

    private bool OwnerChainReachesMain(IntPtr hwnd) => GetOwnerChain(hwnd).Contains(Session.MainHwnd);

    private bool WizardOwnerChainContains(IntPtr hwnd, IntPtr expectedOwner) => GetOwnerChain(hwnd).Contains(expectedOwner);

    private IReadOnlyList<IntPtr> GetOwnerChain(IntPtr hwnd)
    {
        var chain = new List<IntPtr>();
        var visited = new HashSet<IntPtr>();
        IntPtr owner = Win32.GetWindow(hwnd, Win32.GvOwner);
        for (int depth = 0; owner != IntPtr.Zero && depth < 32 && visited.Add(owner); depth++)
        {
            chain.Add(owner);
            if (Win32.ProcessIdOf(owner) != unchecked((uint)Session.ProcessId))
            {
                break;
            }

            owner = Win32.GetWindow(owner, Win32.GvOwner);
        }

        return chain;
    }
}

internal sealed record SecpolDialogWindowObservation(
    IntPtr Hwnd,
    int ProcessId,
    string ClassName,
    string Title,
    bool VisibleAndEnabled,
    bool Foreground,
    IReadOnlyList<long> OwnerChain,
    string Diagnostic)
{
    internal bool IsVerifiedWizard => Hwnd != IntPtr.Zero && ProcessId > 0 && VisibleAndEnabled &&
        ClassName.Length > 0 && Foreground && OwnerChain.Count > 0 && Diagnostic.Length == 0 &&
        string.Equals(Title, "Add Recovery Agent Wizard", StringComparison.Ordinal);

    internal static SecpolDialogWindowObservation NotFound { get; } = new(
        IntPtr.Zero, 0, string.Empty, string.Empty, false, false, [], "No wizard owner was resolved.");
}
