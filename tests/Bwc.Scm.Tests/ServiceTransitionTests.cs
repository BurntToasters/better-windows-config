#if BWC_E2E
using Bwc.Scm;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

/// <summary>Section H of docs/failure-modes/scm-engine.md, on the virtual clock.</summary>
[TestClass]
public sealed class ServiceTransitionTests
{
    private const string Name = "Slow";
    private static readonly TimeSpan OperationLimit = TimeSpan.FromSeconds(125);

    [TestMethod]
    public void ServiceWithoutAWaitHint_ReachesEveryRequestedState()
    {
        using var scm = new VirtualScm(VirtualScm.Service(
            Name,
            behavior: new { startMs = 20_000, stopMs = 20_000, pauseMs = 20_000, waitHintMs = 0, fixedCheckpoint = true }));

        scm.Manager.Start(Name);
        Assert.AreEqual(ServiceState.Running, scm.State(Name));
        scm.Manager.Control(Name, ServiceControl.Pause);
        Assert.AreEqual(ServiceState.Paused, scm.State(Name));
        scm.Manager.Control(Name, ServiceControl.Continue);
        Assert.AreEqual(ServiceState.Running, scm.State(Name));
        scm.Manager.Control(Name, ServiceControl.Stop);
        Assert.AreEqual(ServiceState.Stopped, scm.State(Name));
        Assert.IsTrue(scm.Clock.Now >= TimeSpan.FromSeconds(80), $"The four operations took {scm.Clock.Now}.");
    }

    [TestMethod]
    public void Restart_OfAServiceWithoutAWaitHint_StartsItAgain()
    {
        using var scm = new VirtualScm(VirtualScm.Service(
            Name,
            "Running",
            new { startMs = 5_000, stopMs = 5_000, waitHintMs = 0, fixedCheckpoint = true }));

        scm.Manager.Control(Name, ServiceControl.Stop);
        scm.Manager.Start(Name);

        Assert.AreEqual(ServiceState.Running, scm.State(Name));
        CollectionAssert.IsSubsetOf(new[] { "ControlService", "StartService" }, scm.Operations(Name));
    }

    [TestMethod]
    [DataRow(0, true, DisplayName = "no hint, fixed checkpoint")]
    [DataRow(75, false, DisplayName = "short hint, moving checkpoint")]
    [DataRow(600_000, true, DisplayName = "hint longer than the limit")]
    public void HungService_FailsAtTheLimitWhateverItReports(int waitHintMs, bool fixedCheckpoint)
    {
        using var scm = new VirtualScm(VirtualScm.Service(
            Name,
            "Running",
            new { waitHintMs, fixedCheckpoint, hangOn = new[] { "Stop" } }));

        ScmException error = Assert.ThrowsExactly<ScmException>(
            () => scm.Manager.Control(Name, ServiceControl.Stop));

        Assert.AreEqual(1053, error.NativeErrorCode);
        Assert.AreEqual("ControlService", error.Operation);
        Assert.AreEqual(OperationLimit, scm.Clock.Now);
        Assert.AreEqual(ServiceState.StopPending, scm.State(Name));
    }

    [TestMethod]
    public void HungStart_FailsAtTheLimitAndStaysVisible()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { waitHintMs = 75, hangOn = new[] { "Start" } }));

        ScmException error = Assert.ThrowsExactly<ScmException>(() => scm.Manager.Start(Name));

        Assert.AreEqual(1053, error.NativeErrorCode);
        Assert.AreEqual("StartService", error.Operation);
        Assert.AreEqual(OperationLimit, scm.Clock.Now);
        Assert.AreEqual(ServiceState.StartPending, scm.State(Name));
        CollectionAssert.Contains(scm.Operations(Name), "StartService");
    }

    [TestMethod]
    public void Cancellation_EndsTheWaitForAHungService()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { hangOn = new[] { "Start" } }));
        using var cancellation = new CancellationTokenSource();
        scm.Clock.CancelAt(TimeSpan.FromSeconds(10), cancellation);

        Assert.ThrowsExactly<OperationCanceledException>(
            () => scm.Manager.Start(Name, cancellationToken: cancellation.Token));

        Assert.IsTrue(scm.Clock.Now <= TimeSpan.FromSeconds(11), $"The wait ended at {scm.Clock.Now}.");
        Assert.AreEqual(ServiceState.StartPending, scm.State(Name));
    }

    [TestMethod]
    [DataRow("Running", ServiceControl.Stop, ServiceState.Stopped)]
    [DataRow("Running", ServiceControl.Pause, ServiceState.Paused)]
    [DataRow("Paused", ServiceControl.Continue, ServiceState.Running)]
    public void AcceptedControlThatIsNotVisibleYet_IsWaitedFor(string state, ServiceControl control, ServiceState expected)
    {
        using var scm = new VirtualScm(VirtualScm.Service(
            Name,
            state,
            new { stopMs = 1_000, pauseMs = 1_000, reportDelayMs = 3_000 }));

        scm.Manager.Control(Name, control);

        Assert.AreEqual(expected, scm.State(Name));
    }

    [TestMethod]
    public void Restart_WaitsForALateStopReport()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, "Running", new { stopMs = 1_000, reportDelayMs = 3_000 }));

        scm.Manager.Control(Name, ServiceControl.Stop);
        scm.Manager.Start(Name);

        Assert.AreEqual(ServiceState.Running, scm.State(Name));
    }

    [TestMethod]
    [DataRow("Running", ServiceControl.Stop)]
    [DataRow("Running", ServiceControl.Pause)]
    [DataRow("Paused", ServiceControl.Continue)]
    public void ServiceThatGoesBackToItsOldState_FailsWithoutWaitingForTheLimit(string state, ServiceControl control)
    {
        using var scm = new VirtualScm(VirtualScm.Service(
            Name,
            state,
            new { stopMs = 1_000, pauseMs = 1_000, refuses = new[] { control.ToString() } }));

        ScmException error = Assert.ThrowsExactly<ScmException>(() => scm.Manager.Control(Name, control));

        Assert.AreEqual(1061, error.NativeErrorCode);
        Assert.IsTrue(scm.Clock.Now <= TimeSpan.FromSeconds(3), $"The wait ended at {scm.Clock.Now}.");
        Assert.AreEqual(Enum.Parse<ServiceState>(state), scm.State(Name));
    }

    [TestMethod]
    public void ServiceThatEndsWithAWin32Code_ReportsIt()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { startMs = 3_000, startError = 2 }));

        ScmException error = Assert.ThrowsExactly<ScmException>(() => scm.Manager.Start(Name));

        Assert.AreEqual(2, error.NativeErrorCode);
        Assert.AreEqual(new ServiceExit(2, 0), error.Exit);
        Assert.IsFalse(error.Exit!.EndedNormally);
        Assert.IsNull(error.Exit.SpecificCode);
        Assert.IsTrue(scm.Clock.Now <= TimeSpan.FromSeconds(4), $"The wait ended at {scm.Clock.Now}.");
    }

    [TestMethod]
    public void ServiceThatEndsWithItsOwnCode_ReportsBothCodes()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { startMs = 3_000, startExitCode = 42 }));

        ScmException error = Assert.ThrowsExactly<ScmException>(() => scm.Manager.Start(Name));

        Assert.AreEqual(1066, error.NativeErrorCode);
        Assert.AreEqual(new ServiceExit(1066, 42), error.Exit);
        Assert.AreEqual(42, error.Exit!.SpecificCode);
        Assert.IsFalse(error.Exit.EndedNormally);
    }

    [TestMethod]
    public void ServiceThatHasNothingToDo_IsToldApartFromAFailure()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { startMs = 3_000, endsOnStart = true }));

        ScmException ended = Assert.ThrowsExactly<ScmException>(() => scm.Manager.Start(Name));
        Assert.AreEqual(1062, ended.NativeErrorCode);
        Assert.AreEqual("StartService", ended.Operation);
        Assert.IsTrue(ended.Exit!.EndedNormally);

        // The same code from the control itself is about a service that nobody started.
        ScmException notStarted = Assert.ThrowsExactly<ScmException>(
            () => scm.Manager.Control(Name, ServiceControl.Stop));
        Assert.AreEqual(1062, notStarted.NativeErrorCode);
        Assert.IsNull(notStarted.Exit);
    }

    [TestMethod]
    public void EnsureStopped_WaitsForAServiceThatIsAlreadyStopping()
    {
        using VirtualScm scm = ParentWithDependent("StopPending", new { changesItself = new { to = "Stopped", afterMs = 5_000 } });
        _ = scm.Manager.GetDependents("Parent");

        scm.Manager.EnsureStopped(Name);

        Assert.AreEqual(ServiceState.Stopped, scm.State(Name));
        CollectionAssert.DoesNotContain(scm.Operations(Name), "ControlService");
    }

    [TestMethod]
    public void EnsureStopped_AcceptsAServiceThatStoppedAfterThePlan()
    {
        using VirtualScm scm = ParentWithDependent("Running", new { changesItself = new { to = "Stopped", afterMs = 5_000 } });
        Assert.AreEqual(ServiceState.Running, scm.Manager.GetDependents("Parent").Single().State);
        scm.Clock.Delay(TimeSpan.FromSeconds(6), CancellationToken.None);

        scm.Manager.EnsureStopped(Name);

        Assert.AreEqual(ServiceState.Stopped, scm.State(Name));
        CollectionAssert.DoesNotContain(scm.Operations(Name), "ControlService");
    }

    [TestMethod]
    public void EnsureStopped_WaitsForAStopThatIsNotVisibleYet()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, "Running", new { stopMs = 1_000, reportDelayMs = 5_000 }));
        using var cancellation = new CancellationTokenSource();
        scm.Clock.CancelAt(TimeSpan.FromSeconds(1), cancellation);
        Assert.ThrowsExactly<OperationCanceledException>(
            () => scm.Manager.Control(Name, ServiceControl.Stop, cancellation.Token));
        Assert.AreEqual(ServiceState.Running, scm.State(Name));

        scm.Manager.EnsureStopped(Name);

        Assert.AreEqual(ServiceState.Stopped, scm.State(Name));
    }

    [TestMethod]
    public void EnsureStopped_StopsAServiceThatWasStillStarting()
    {
        using VirtualScm scm = ParentWithDependent(
            "StartPending",
            new { stopMs = 2_000, changesItself = new { to = "Running", afterMs = 5_000 } });
        _ = scm.Manager.GetDependents("Parent");

        scm.Manager.EnsureStopped(Name);

        Assert.AreEqual(ServiceState.Stopped, scm.State(Name));
        Assert.AreEqual(1, scm.Operations(Name).Count(operation => operation == "ControlService"));
    }

    [TestMethod]
    public void EnsureStopped_ReportsEveryRealFailure()
    {
        using VirtualScm parent = ParentWithDependent("Running", new { });
        Assert.AreEqual(1051, Assert.ThrowsExactly<ScmException>(() => parent.Manager.EnsureStopped("Parent")).NativeErrorCode);
        Assert.AreEqual(1060, Assert.ThrowsExactly<ScmException>(() => parent.Manager.EnsureStopped("Missing")).NativeErrorCode);

        using VirtualScm denied = new(VirtualScm.Service(Name, "Running", new { denied = true }));
        Assert.AreEqual(5, Assert.ThrowsExactly<ScmException>(() => denied.Manager.EnsureStopped(Name)).NativeErrorCode);

        using VirtualScm refuses = new(VirtualScm.Service(Name, "Running", new { stopMs = 1_000, refuses = new[] { "Stop" } }));
        Assert.AreEqual(1061, Assert.ThrowsExactly<ScmException>(() => refuses.Manager.EnsureStopped(Name)).NativeErrorCode);
        Assert.AreEqual(1, refuses.Operations(Name).Count(operation => operation == "ControlService"));

        using VirtualScm hung = new(VirtualScm.Service(Name, "StopPending"));
        ScmException timeout = Assert.ThrowsExactly<ScmException>(() => hung.Manager.EnsureStopped(Name));
        Assert.AreEqual(1053, timeout.NativeErrorCode);
        Assert.AreEqual(OperationLimit, hung.Clock.Now);
    }

    [TestMethod]
    public void WaitForStableStatus_ReturnsTheStateAfterThePendingOne()
    {
        using VirtualScm scm = ParentWithDependent("StartPending", new { changesItself = new { to = "Running", afterMs = 5_000 } });
        _ = scm.Manager.GetDependents("Parent");

        Assert.AreEqual(ServiceState.Running, scm.Manager.WaitForStableStatus("Parent").State);
        Assert.AreEqual(TimeSpan.Zero, scm.Clock.Now);
        Assert.AreEqual(ServiceState.Running, scm.Manager.WaitForStableStatus(Name).State);
        Assert.IsTrue(scm.Clock.Now >= TimeSpan.FromSeconds(5));
        Assert.IsTrue(scm.Operations(Name).All(operation => operation == "QueryServiceStatus"));
    }

    [TestMethod]
    public void WaitForStableStatus_HasALimitAndCanBeCancelled()
    {
        using VirtualScm hung = new(VirtualScm.Service(Name, "StartPending"));
        ScmException timeout = Assert.ThrowsExactly<ScmException>(() => hung.Manager.WaitForStableStatus(Name));
        Assert.AreEqual(1053, timeout.NativeErrorCode);
        Assert.AreEqual("QueryServiceStatus", timeout.Operation);
        Assert.AreEqual(OperationLimit, hung.Clock.Now);

        using VirtualScm cancelled = new(VirtualScm.Service(Name, "StartPending"));
        using var cancellation = new CancellationTokenSource();
        cancelled.Clock.CancelAt(TimeSpan.FromSeconds(10), cancellation);
        Assert.ThrowsExactly<OperationCanceledException>(
            () => cancelled.Manager.WaitForStableStatus(Name, cancellation.Token));
    }

    private static VirtualScm ParentWithDependent(string state, object behavior) => new(
        VirtualScm.Service("Parent", "Running"),
        VirtualScm.Service(Name, state, behavior, dependsOn: ["Parent"]));
}
#endif
