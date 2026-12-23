using Bwc.E2E.ConsoleFrame;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Gpedit;

/// <summary>
/// Apply enablement when an option was touched and the state is moved away from Enabled (W23 in
/// docs/failure-modes/gpedit-dialog.md). The options are saved only with the Enabled state, so a touched option in
/// Not Configured is not a change, and Apply stays disabled there. Runs on the E2E flavor with the sandbox policy.
/// </summary>
[TestClass]
public sealed class GpeditOptionDirtyTests
{
    private const string Root = GpeditRun.RootName;
    private const string Computer = "Computer Configuration";
    private const string Admin = "Administrative Templates";
    private const string Oracle = "BWC Oracle";
    private const string ZetaCheck = "checkBoxZeta check";
    private const string PolicyRow = "Two checks defined in reverse name order setting";

    [TestMethod]
    [TestCategory("Gpedit")]
    [TestCategory("E2EOnly")]
    public void Gpedit_Dialog_TouchedOptionRevertedToNotConfiguredKeepsApplyDisabled()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        var checks = new GpeditChecks("dialog", "w23");
        using GpeditRun run = Start("gpedit-dialog-w23-touched-option", out _);
        run.GoTo(Root, Computer, Admin, Oracle, "Elements", "Booleans");

        using (GpeditDialog? dialog = GpeditDialog.Open(run, PolicyRow))
        {
            checks.Record("opens", dialog is not null, "the policy with two check boxes opens.");
            if (dialog is null)
            {
                checks.AssertAllPassed();
                return;
            }

            // The saved state is Not Configured, so each change below is measured against that baseline. Saving
            // Enabled first would make Not Configured a real change, which is not the case W23 describes.
            checks.Record("clean-at-open", !dialog.IsEnabled(GpeditDialog.Apply), "Apply is disabled at open.");
            checks.Record(
                "saved-not-configured",
                dialog.IsSelected(GpeditDialog.NotConfigured),
                "the saved state is Not Configured at open.");
            _ = dialog.Select(GpeditDialog.Enabled);
            bool enabledIsChange = ShellRun.WaitUntil(() => dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(3));
            checks.Record("enabled-is-change", enabledIsChange, "Apply is enabled once Enabled is chosen.");

            bool touched = dialog.Toggle(ZetaCheck);
            bool touchedEnablesApply = ShellRun.WaitUntil(() => dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(3));
            checks.Record(
                "option-touched-in-enabled",
                touched && touchedEnablesApply,
                $"toggling the option while Enabled enables Apply (toggled={touched}, Apply enabled={touchedEnablesApply}).");

            _ = dialog.Select(GpeditDialog.NotConfigured);
            bool revertedDisabled = ShellRun.WaitUntil(() => !dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(3));
            checks.Record(
                "not-configured-apply-disabled",
                revertedDisabled,
                $"after Not Configured with the option touched, Apply is disabled (Apply enabled={dialog.IsEnabled(GpeditDialog.Apply)}).");

            _ = dialog.Select(GpeditDialog.Enabled);
            bool enabledAgain = ShellRun.WaitUntil(() => dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(3));
            checks.Record(
                "enabled-again-apply-enabled",
                enabledAgain,
                $"choosing Enabled again makes the touched option a change again (Apply enabled={enabledAgain}).");

            _ = dialog.Toggle(ZetaCheck);
            _ = ShellRun.WaitUntil(() => !dialog.IsEnabled(GpeditDialog.Apply), TimeSpan.FromSeconds(3));
            _ = dialog.Invoke(GpeditDialog.Cancel);
            checks.Record("cancel-closes", dialog.WaitClosed(), "Cancel closes the dialog.");
        }

        checks.AssertAllPassed();
    }

    private static GpeditRun Start(string name, out GpeditSandbox sandbox)
    {
        sandbox = GpeditSandbox.Create(name);
        sandbox.DialogEnabled = true;
        sandbox.SeedStandard();
        return GpeditRun.Open(name, sandbox);
    }
}
