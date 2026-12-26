using Bwc.Scm;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

/// <summary>
/// The shared contract surface is deliberately limited to the public manager and its fixture.
/// Real SCM fixtures can link this type without depending on the E2E fake implementation.
/// </summary>
public abstract class ScmContractTests
{
    protected abstract IScmContractFixture CreateFixture();

    [TestMethod]
    public void Reads_ReturnSnapshotsStatusConfigurationRecoveryAndDependents()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;

        IReadOnlyList<ServiceRecord> snapshot = manager.EnumerateServices();
        Assert.IsTrue(snapshot.Any(service => service.ServiceName == fixture.RunningServiceName));
        Assert.IsTrue(snapshot.Any(service => service.ServiceName == fixture.StoppedServiceName));
        Assert.IsTrue(snapshot.Any(service => service.ServiceName == fixture.ParentServiceName));
        Assert.IsTrue(snapshot.Any(service => service.ServiceName == fixture.DependentServiceName));

        ServiceStatusRecord status = manager.GetStatus(fixture.RunningServiceName);
        ServiceStatusRecord expectedStatus = fixture.ExpectedRunningStatus;
        Assert.AreEqual(expectedStatus.ServiceName, status.ServiceName);
        Assert.AreEqual(expectedStatus.State, status.State);
        Assert.AreEqual(expectedStatus.AcceptedControls, status.AcceptedControls);
        Assert.AreEqual(expectedStatus.CheckPoint, status.CheckPoint);
        Assert.AreEqual(expectedStatus.WaitHint, status.WaitHint);
        Assert.AreEqual(expectedStatus.Win32ExitCode, status.Win32ExitCode);
        Assert.AreEqual(expectedStatus.ServiceSpecificExitCode, status.ServiceSpecificExitCode);

        ServiceConfigurationRecord configuration = manager.GetConfiguration(fixture.RunningServiceName);
        AssertConfigurationMatches(fixture.ExpectedRunningConfiguration, configuration);

        ServiceRecoveryConfiguration recovery = manager.GetRecoveryConfiguration(fixture.RunningServiceName);
        AssertRecoveryMatches(fixture.ExpectedRunningRecovery, recovery);

        IReadOnlyList<ServiceRecord> dependents = manager.GetDependents(fixture.ParentServiceName);
        CollectionAssert.AreEqual(
            fixture.ExpectedParentDependents.ToArray(),
            dependents.Select(service => service.ServiceName).ToArray());

        // Enumeration is a snapshot: subsequent controls must not mutate the returned record.
        manager.Start(fixture.StoppedServiceName);
        Assert.AreEqual(ServiceState.Stopped, snapshot.Single(service => service.ServiceName == fixture.StoppedServiceName).State);
    }

    [TestMethod]
    public void StartPauseContinueStop_ReachTheirRequestedStates()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;

        manager.Start(fixture.StoppedServiceName);
        Assert.AreEqual(ServiceState.Running, manager.GetStatus(fixture.StoppedServiceName).State);

        manager.Control(fixture.StoppedServiceName, ServiceControl.Pause);
        Assert.AreEqual(ServiceState.Paused, manager.GetStatus(fixture.StoppedServiceName).State);

        manager.Control(fixture.StoppedServiceName, ServiceControl.Continue);
        Assert.AreEqual(ServiceState.Running, manager.GetStatus(fixture.StoppedServiceName).State);

        manager.Control(fixture.StoppedServiceName, ServiceControl.Stop);
        Assert.AreEqual(ServiceState.Stopped, manager.GetStatus(fixture.StoppedServiceName).State);
    }

    [TestMethod]
    public void ServiceWithoutAWaitHint_ReachesEveryRequestedState()
    {
        using IScmContractFixture fixture = CreateFixture();
        RunEveryTransition(fixture.Manager, fixture.NoHintServiceName);
    }

    [TestMethod]
    public void ServiceThatReportsItsPendingStateLate_ReachesEveryRequestedState()
    {
        using IScmContractFixture fixture = CreateFixture();
        RunEveryTransition(fixture.Manager, fixture.LateReportServiceName);
    }

    [TestMethod]
    public void EnsureStopped_StopsARunningServiceAndAcceptsAStoppedOne()
    {
        using IScmContractFixture fixture = CreateFixture();

        fixture.Manager.EnsureStopped(fixture.RunningNoPauseServiceName);
        Assert.AreEqual(ServiceState.Stopped, fixture.Manager.WaitForStableStatus(fixture.RunningNoPauseServiceName).State);

        fixture.Manager.EnsureStopped(fixture.RunningNoPauseServiceName);
        Assert.AreEqual(ServiceState.Stopped, fixture.Manager.GetStatus(fixture.RunningNoPauseServiceName).State);
    }

    [TestMethod]
    public void StandardServiceFailures_PreserveTheirWin32Codes()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;

        AssertErrorCode(1056, () => manager.Start(fixture.RunningServiceName));
        AssertErrorCode(1058, () => manager.Start(fixture.DisabledServiceName));
        AssertErrorCode(1062, () => manager.Control(fixture.StoppedServiceName, ServiceControl.Stop));
        AssertErrorCode(1052, () => manager.Control(fixture.RunningNoPauseServiceName, ServiceControl.Pause));
        AssertErrorCode(1051, () => manager.Control(fixture.ParentServiceName, ServiceControl.Stop));
        AssertErrorCode(1060, () => manager.GetStatus(fixture.MissingServiceName));
    }

    [TestMethod]
    public void PreCancelledMutation_DoesNotDispatchOrChangeState()
    {
        using IScmContractFixture fixture = CreateFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsExactly<OperationCanceledException>(
            () => fixture.Manager.Start(fixture.StoppedServiceName, cancellationToken: cancellation.Token));
        Assert.AreEqual(ServiceState.Stopped, fixture.Manager.GetStatus(fixture.StoppedServiceName).State);
    }

    [TestMethod]
    public void StartModeAndDelayedAutomaticStart_RoundTripAndRestore()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;
        ServiceConfigurationRecord original = manager.GetConfiguration(fixture.StoppedServiceName);
        try
        {
            manager.ChangeConfiguration(
                fixture.StoppedServiceName,
                new ServiceConfigurationChange(StartMode: ServiceStartMode.Disabled));
            ServiceConfigurationRecord disabled = manager.GetConfiguration(fixture.StoppedServiceName);
            Assert.AreEqual(ServiceStartMode.Disabled, disabled.StartMode);
            Assert.IsFalse(disabled.DelayedStart);

            manager.ChangeConfiguration(
                fixture.StoppedServiceName,
                new ServiceConfigurationChange(StartMode: ServiceStartMode.Automatic, DelayedStart: true));
            ServiceConfigurationRecord delayed = manager.GetConfiguration(fixture.StoppedServiceName);
            Assert.AreEqual(ServiceStartMode.Automatic, delayed.StartMode);
            Assert.IsTrue(delayed.DelayedStart);
        }
        finally
        {
            manager.ChangeConfiguration(
                fixture.StoppedServiceName,
                new ServiceConfigurationChange(StartMode: original.StartMode, DelayedStart: original.DelayedStart));
        }

        ServiceConfigurationRecord restored = manager.GetConfiguration(fixture.StoppedServiceName);
        Assert.AreEqual(original.StartMode, restored.StartMode);
        Assert.AreEqual(original.DelayedStart, restored.DelayedStart);
    }

    [TestMethod]
    public void StartModeChange_LeavesDescriptionDisplayNameAndDependenciesUnchanged()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;
        ServiceConfigurationRecord original = manager.GetConfiguration(fixture.RunningServiceName);
        try
        {
            manager.ChangeConfiguration(
                fixture.RunningServiceName,
                new ServiceConfigurationChange(StartMode: ServiceStartMode.Disabled));

            ServiceConfigurationRecord changed = manager.GetConfiguration(fixture.RunningServiceName);
            Assert.AreEqual(original.Description, changed.Description);
            Assert.AreEqual(original.DisplayName, changed.DisplayName);
            Assert.AreEqual(original.BinaryPath, changed.BinaryPath);
            Assert.AreEqual(original.Account, changed.Account);
            Assert.AreEqual(original.InteractWithDesktop, changed.InteractWithDesktop);
            CollectionAssert.AreEqual(original.Dependencies.ToArray(), changed.Dependencies.ToArray());
        }
        finally
        {
            manager.ChangeConfiguration(
                fixture.RunningServiceName,
                new ServiceConfigurationChange(StartMode: original.StartMode, DelayedStart: original.DelayedStart));
        }

        Assert.AreEqual(original.StartMode, manager.GetConfiguration(fixture.RunningServiceName).StartMode);
    }

    [TestMethod]
    public void RecoveryActionsDelaysAndResetPeriod_RoundTripAndRestore()
    {
        using IScmContractFixture fixture = CreateFixture();
        IServiceManager manager = fixture.Manager;
        ServiceRecoveryConfiguration original = manager.GetRecoveryConfiguration(fixture.StoppedServiceName);
        // Command, reboot message, and the non-crash flag are carried through unchanged so that the
        // full-replacement semantics of the native write and the fake agree.
        var change = new ServiceRecoveryConfiguration(
            [
                new ServiceRecoveryAction(ServiceRecoveryActionKind.RestartService, TimeSpan.FromSeconds(1)),
                new ServiceRecoveryAction(ServiceRecoveryActionKind.RestartService, TimeSpan.FromSeconds(5)),
                new ServiceRecoveryAction(ServiceRecoveryActionKind.None, TimeSpan.Zero),
            ],
            TimeSpan.FromMinutes(30),
            original.Command,
            original.RebootMessage,
            original.RunActionsOnNonCrashFailures);
        try
        {
            manager.ChangeRecoveryConfiguration(fixture.StoppedServiceName, change);

            AssertRecoveryMatches(change, manager.GetRecoveryConfiguration(fixture.StoppedServiceName));
        }
        finally
        {
            manager.ChangeRecoveryConfiguration(fixture.StoppedServiceName, original);
        }

        AssertRecoveryMatches(original, manager.GetRecoveryConfiguration(fixture.StoppedServiceName));
    }

    private static void RunEveryTransition(IServiceManager manager, string serviceName)
    {
        manager.Start(serviceName);
        Assert.AreEqual(ServiceState.Running, manager.GetStatus(serviceName).State);
        manager.Control(serviceName, ServiceControl.Pause);
        Assert.AreEqual(ServiceState.Paused, manager.GetStatus(serviceName).State);
        manager.Control(serviceName, ServiceControl.Continue);
        Assert.AreEqual(ServiceState.Running, manager.GetStatus(serviceName).State);
        manager.Control(serviceName, ServiceControl.Stop);
        Assert.AreEqual(ServiceState.Stopped, manager.GetStatus(serviceName).State);
        manager.Start(serviceName);
        Assert.AreEqual(ServiceState.Running, manager.GetStatus(serviceName).State);
        manager.Control(serviceName, ServiceControl.Stop);
        Assert.AreEqual(ServiceState.Stopped, manager.GetStatus(serviceName).State);
    }

    private static void AssertErrorCode(int expectedCode, Action action)
    {
        ScmException error = Assert.ThrowsExactly<ScmException>(action);
        Assert.AreEqual(expectedCode, error.NativeErrorCode);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error.Operation));
    }

    private static void AssertConfigurationMatches(
        ServiceConfigurationRecord expected,
        ServiceConfigurationRecord actual)
    {
        Assert.AreEqual(expected.ServiceName, actual.ServiceName);
        Assert.AreEqual(expected.DisplayName, actual.DisplayName);
        Assert.AreEqual(expected.BinaryPath, actual.BinaryPath);
        Assert.AreEqual(expected.Account, actual.Account);
        CollectionAssert.AreEqual(expected.Dependencies.ToArray(), actual.Dependencies.ToArray());
        Assert.AreEqual(expected.Description, actual.Description);
        Assert.AreEqual(expected.StartMode, actual.StartMode);
        Assert.AreEqual(expected.DelayedStart, actual.DelayedStart);
        Assert.AreEqual(expected.InteractWithDesktop, actual.InteractWithDesktop);
        Assert.AreEqual(expected.Triggers.Count, actual.Triggers.Count);
        for (int triggerIndex = 0; triggerIndex < expected.Triggers.Count; triggerIndex++)
        {
            ServiceTriggerInformation expectedTrigger = expected.Triggers[triggerIndex];
            ServiceTriggerInformation actualTrigger = actual.Triggers[triggerIndex];
            Assert.AreEqual(expectedTrigger.Type, actualTrigger.Type);
            Assert.AreEqual(expectedTrigger.Action, actualTrigger.Action);
            Assert.AreEqual(expectedTrigger.Data.Count, actualTrigger.Data.Count);
            for (int dataIndex = 0; dataIndex < expectedTrigger.Data.Count; dataIndex++)
            {
                Assert.AreEqual(expectedTrigger.Data[dataIndex].DataType, actualTrigger.Data[dataIndex].DataType);
                CollectionAssert.AreEqual(
                    expectedTrigger.Data[dataIndex].Data.ToArray(),
                    actualTrigger.Data[dataIndex].Data.ToArray());
            }
        }
    }

    private static void AssertRecoveryMatches(
        ServiceRecoveryConfiguration expected,
        ServiceRecoveryConfiguration actual)
    {
        Assert.AreEqual(expected.Actions.Count, actual.Actions.Count);
        for (int index = 0; index < expected.Actions.Count; index++)
        {
            Assert.AreEqual(expected.Actions[index].Kind, actual.Actions[index].Kind);
            Assert.AreEqual(expected.Actions[index].Delay, actual.Actions[index].Delay);
        }
        Assert.AreEqual(expected.ResetPeriod, actual.ResetPeriod);
        // An unset command or reboot message may read back as null from one backend and as empty from another.
        Assert.AreEqual(expected.Command ?? string.Empty, actual.Command ?? string.Empty);
        Assert.AreEqual(expected.RebootMessage ?? string.Empty, actual.RebootMessage ?? string.Empty);
        Assert.AreEqual(expected.RunActionsOnNonCrashFailures, actual.RunActionsOnNonCrashFailures);
    }
}

/// <summary>
/// Test fixture contract shared with the elevated real-SCM suite. The service names identify
/// owned services prepared by that fixture; no fake-specific type is exposed here.
/// </summary>
public interface IScmContractFixture : IDisposable
{
    IServiceManager Manager { get; }

    string ComputerName { get; }

    string RunId { get; }

    string RunningServiceName { get; }

    string StoppedServiceName { get; }

    string DisabledServiceName { get; }

    string RunningNoPauseServiceName { get; }

    string ParentServiceName { get; }

    string DependentServiceName { get; }

    /// <summary>A stopped service that takes longer than a second, gives no wait hint and never moves its checkpoint.</summary>
    string NoHintServiceName { get; }

    /// <summary>A stopped service that reports its pending state some time after its control handler returned.</summary>
    string LateReportServiceName { get; }

    string MissingServiceName { get; }

    ServiceStatusRecord ExpectedRunningStatus { get; }

    ServiceConfigurationRecord ExpectedRunningConfiguration { get; }

    ServiceRecoveryConfiguration ExpectedRunningRecovery { get; }

    IReadOnlyList<string> ExpectedParentDependents { get; }
}
