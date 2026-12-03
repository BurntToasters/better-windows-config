using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace Bwc.E2E.Dialogs;

[TestClass]
public sealed class ClassicControlKindsTests
{
    private const string SeededPassword = "e2e-password";
    private const char PasswordMask = '\u25CF';

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("E2EOnly")]
    public void ClassicControlKinds_MaskPasswordAndExposeTreeProgressAndIcon()
    {
        int start = E2EResults.CheckCount;
        using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("kinds");

        AutomationElement? password = host.Driver.WaitForElement("KindsPassword", TimeSpan.FromSeconds(3));
        bool passwordIsMasked = password?.FrameworkAutomationElement.IsPassword == true;
        (bool passwordValueIsHidden, string passwordValueState) = password is null
            ? (false, "password control missing")
            : InspectPasswordValue(password);
        E2EResults.Record(
            "classic-dialog.kinds.password-secret",
            passwordIsMasked && passwordValueIsHidden,
            $"IsPassword={passwordIsMasked}; UIA Value state={passwordValueState}.");

        AutomationElement? tree = host.Driver.WaitForElement("KindsTree", TimeSpan.FromSeconds(3));
        AutomationElement? treeItem = tree?.FindFirstDescendant(cf => cf.ByControlType(ControlType.TreeItem));
        E2EResults.Record(
            "classic-dialog.kinds.tree-peer",
            tree?.ControlType == ControlType.Tree && treeItem?.Name == "Computer",
            $"tree type={tree?.ControlType}, first item='{treeItem?.Name}'.");

        AutomationElement? progress = host.Driver.WaitForElement("KindsProgress", TimeSpan.FromSeconds(3));
        bool progressExposesValue = progress is not null &&
            progress.Patterns.RangeValue.IsSupported &&
            Math.Abs(progress.Patterns.RangeValue.Pattern.Value.Value - 37.5) < 0.01;
        E2EResults.Record(
            "classic-dialog.kinds.progress-peer",
            progress?.ControlType == ControlType.ProgressBar && progress.Name == "Transfer progress" && progressExposesValue,
            $"progress type={progress?.ControlType}, name='{progress?.Name}', RangeValue={progressExposesValue}.");

        AutomationElement? icon = host.Driver.WaitForElement("KindsIcon", TimeSpan.FromSeconds(3));
        E2EResults.Record(
            "classic-dialog.kinds.icon-peer",
            icon?.ControlType == ControlType.Image && icon.Name == "Warning",
            $"icon type={icon?.ControlType}, name='{icon?.Name}'.");

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        E2EResults.Record("classic-dialog.kinds.closed", host.Driver.WaitForNoDialog(), "Escape closed the control host.");
        JsonElement report = host.Report();
        E2EResults.Record(
            "classic-dialog.kinds.report",
            report.GetProperty("state").GetString() == "closed" &&
                report.GetProperty("passwordPresent").GetBoolean() &&
                report.GetProperty("treeRoot").GetString() == "Computer" &&
                Math.Abs(report.GetProperty("progressValue").GetDouble() - 37.5) < 0.01 &&
                report.GetProperty("iconVisible").GetBoolean(),
            $"report={report.GetRawText().Replace(Environment.NewLine, " ")}");

        ClassicDialogHostTestSupport.Finish(start, "classic control kinds");
    }

    private static (bool IsSafe, string State) InspectPasswordValue(AutomationElement password)
    {
        if (!password.Patterns.Value.IsSupported)
        {
            return (true, "Value pattern not supported");
        }

        try
        {
            string value = password.Patterns.Value.Pattern.Value.Value ?? string.Empty;
            if (value.Length == 0)
            {
                return (true, "Value empty");
            }

            if (string.Equals(value, SeededPassword, StringComparison.Ordinal))
            {
                return (false, $"plaintext seeded password returned ({value.Length} characters)");
            }

            if (value.Length == SeededPassword.Length && value.All(character => character == PasswordMask))
            {
                return (true, $"masked with U+{(int)PasswordMask:X4} repeated {value.Length} times");
            }

            return (false, $"unexpected nonempty Value ({value.Length} characters; seeded password match=false)");
        }
        catch (Exception ex)
        {
            return (false, $"Value pattern read failed ({ex.GetType().Name})");
        }
    }
}
