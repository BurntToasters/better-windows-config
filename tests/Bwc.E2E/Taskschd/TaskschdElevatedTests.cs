using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Bwc.TaskScheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Taskschd;

/// <summary>
/// The switch of the history log, which only administrators can change (docs/failure-modes/taskschd-elevated.md).
/// </summary>
[TestClass]
public sealed class TaskschdElevatedTests
{
    internal const string NotElevated = "Not elevated: this test runs only through the elevated runner.";
    private const string LogKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\WINEVT\Channels\Microsoft-Windows-TaskScheduler/Operational";

    [TestMethod]
    [TestCategory("Taskschd")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void TaskschdElevated_HistoryIsTurnedOnAndOffAndSetBack()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        if (!MachineNative.IsCurrentProcessElevated())
        {
            Assert.Inconclusive(NotElevated);
        }

        int checkStart = E2EResults.CheckCount;
        var manager = new TaskManager(null, new HistoryOnly());
        bool before = StateInWindows();
        try
        {
            foreach (bool isEnabled in new[] { !before, before })
            {
                manager.SetHistoryEnabled(isEnabled);
                E2EResults.Record(
                    "taskschd.elevated.history-" + (isEnabled ? "on" : "off"),
                    manager.IsHistoryEnabled() == isEnabled && StateInWindows() == isEnabled,
                    $"Wanted {isEnabled}, engine {manager.IsHistoryEnabled()}, Windows {StateInWindows()}.");
            }
        }
        finally
        {
            if (StateInWindows() != before)
            {
                manager.SetHistoryEnabled(before);
            }
        }

        E2EResults.Record("taskschd.elevated.history-restored", StateInWindows() == before, $"The log is as before: {before}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    private static bool StateInWindows() => Registry.GetValue(LogKey, "Enabled", null) is int value && value != 0;

    private sealed class HistoryOnly : ITaskWritePolicy
    {
        public void DemandAllowed(TaskWriteRequest request)
        {
            if (request.Operation != TaskWriteOperation.SetHistory || request.ComputerName is not null)
            {
                throw new InvalidOperationException("This test changes only the history log of this computer.");
            }
        }
    }
}
