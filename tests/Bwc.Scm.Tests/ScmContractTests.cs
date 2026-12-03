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
        Assert.AreEqual(expected.Command, actual.Command);
        Assert.AreEqual(expected.RebootMessage, actual.RebootMessage);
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

    string MissingServiceName { get; }

    ServiceStatusRecord ExpectedRunningStatus { get; }

    ServiceConfigurationRecord ExpectedRunningConfiguration { get; }

    ServiceRecoveryConfiguration ExpectedRunningRecovery { get; }

    IReadOnlyList<string> ExpectedParentDependents { get; }
}
