using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Dialogs;

/// <summary>Starts the E2E-only classic-dialog host and reads its close or constructor-failure report.</summary>
internal sealed class ClassicDialogHostTestSupport : IDisposable
{
    private static readonly TimeSpan ReportTimeout = TimeSpan.FromSeconds(15);
    private readonly string _reportPath;

    private ClassicDialogHostTestSupport(
        AppSession session,
        EditingDriver driver,
        UIA3Automation automation,
        string reportPath,
        AutomationElement? dialog)
    {
        Session = session;
        Driver = driver;
        Automation = automation;
        _reportPath = reportPath;
        Dialog = dialog;
    }

    internal AppSession Session { get; }

    internal EditingDriver Driver { get; }

    internal UIA3Automation Automation { get; }

    internal AutomationElement? Dialog { get; }

    /// <summary>The window handle of the host dialog.</summary>
    internal IntPtr Hwnd => Dialog is null ? IntPtr.Zero : ClassicDialogTests.DialogHandle(Dialog);

    internal AutomationElement? FindElement(string automationId) =>
        Driver.WaitForElement(automationId, TimeSpan.FromMilliseconds(150));

    internal static ClassicDialogHostTestSupport Start(string scenario, bool expectDialog = true, string? textScale = null)
    {
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireE2EOnlyFlavor(config);
        config.EnsureExecutablesExist();

        string scope = "classic-dialog-property-sheet";
        string reportPath = Path.Combine(config.DataRootFor(scope), $"{scenario}-{Guid.NewGuid():N}.json");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_DIALOG_HOST"] = scenario,
            ["BWC_E2E_DIALOG_HOST_REPORT"] = reportPath,
        };
        foreach (KeyValuePair<string, string> pair in config.DataRootEnvironment(scope))
        {
            environment[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, string> pair in config.TempEnvironment(scope))
        {
            environment[pair.Key] = pair.Value;
        }

        if (textScale is not null)
        {
            environment["BWC_E2E_TEXT_SCALE"] = textScale;
        }

        var session = new AppSession(config, config.GpeditExePath, environment: environment);
        var driver = new EditingDriver(session);
        var automation = new UIA3Automation();
        AutomationElement? dialog = null;
        if (expectDialog)
        {
            dialog = driver.WaitForElement("DialogRoot", TimeSpan.FromSeconds(20));
            bool shown = dialog is not null;
            E2EResults.Record($"classic-dialog.{scenario}.shown", shown, $"host dialog '{scenario}' present={shown}.");
            if (!shown)
            {
                string detail = File.Exists(reportPath) ? File.ReadAllText(reportPath) : "no report";
                automation.Dispose();
                driver.Dispose();
                session.Dispose();
                Assert.Fail($"The host dialog '{scenario}' did not open: {detail}");
            }
        }

        return new ClassicDialogHostTestSupport(session, driver, automation, reportPath, dialog);
    }

    internal JsonElement Report()
    {
        DateTime deadline = DateTime.UtcNow + ReportTimeout;
        string last = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(_reportPath))
            {
                try
                {
                    last = File.ReadAllText(_reportPath);
                    using JsonDocument document = JsonDocument.Parse(last);
                    return document.RootElement.Clone();
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    // The host is still writing the report.
                }
            }

            Thread.Sleep(100);
        }

        E2EResults.Record("classic-dialog.report", false, $"No readable report at '{_reportPath}' within {ReportTimeout.TotalSeconds:0} s. Last text: '{last}'.");
        throw new AssertFailedException($"No readable report at '{_reportPath}'.");
    }

    internal static void Finish(int start, string what)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"Checks of {what} failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    public void Dispose()
    {
        Automation.Dispose();
        Driver.Dispose();
        Session.Dispose();
    }
}
