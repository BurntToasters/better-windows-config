#if BWC_E2E
using System.Collections.Concurrent;
using System.Text.Json;
using Bwc.Scm;
using Bwc.Scm.Operations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FakeScmContractTests : ScmContractTests
{
    protected override IScmContractFixture CreateFixture() => FakeScmContractFixture.Create();

    [TestMethod]
    public void Restart_SendsStopThenStart_AndStopsAfterAStopFailure()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();

        ServiceOperationRunner.Restart(fixture.Manager, fixture.RunningServiceName);

        Assert.AreEqual(ServiceState.Running, fixture.Manager.GetStatus(fixture.RunningServiceName).State);
        string[] operations = ReadJournal(fixture.JournalPath)
            .Select(entry => entry.GetProperty("operation").GetString())
            .Where(value => value is "ControlService" or "StartService")
            .ToArray()!;
        CollectionAssert.AreEqual(new[] { "ControlService", "StartService" }, operations);

        using FakeScmContractFixture failed = FakeScmContractFixture.Create();
        ScmException error = Assert.ThrowsExactly<ScmException>(
            () => ServiceOperationRunner.Restart(failed.Manager, failed.ParentServiceName));
        Assert.AreEqual(1051, error.NativeErrorCode);
        Assert.IsFalse(ReadJournal(failed.JournalPath).Any(entry =>
            entry.GetProperty("operation").GetString() == "StartService"));
    }

    [TestMethod]
    public void PendingOperation_TimesOutWithoutClaimingItWasRecalled()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();

        ScmException error = Assert.ThrowsExactly<ScmException>(() => fixture.Manager.Start(fixture.HungServiceName));

        Assert.AreEqual(1053, error.NativeErrorCode);
        Assert.AreEqual(ServiceState.StartPending, fixture.Manager.GetStatus(fixture.HungServiceName).State);
        Assert.IsTrue(ReadJournal(fixture.JournalPath).Any(entry =>
            entry.GetProperty("operation").GetString() == "StartService"));
    }

    [TestMethod]
    public void CancellationAfterAcceptedControl_StopsPollingAndLeavesPendingStateVisible()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        Assert.ThrowsExactly<OperationCanceledException>(
            () => fixture.Manager.Start(fixture.SlowServiceName, cancellationToken: cancellation.Token));

        Assert.AreEqual(ServiceState.StartPending, fixture.Manager.GetStatus(fixture.SlowServiceName).State);
        Assert.IsTrue(ReadJournal(fixture.JournalPath).Any(entry =>
            entry.GetProperty("operation").GetString() == "StartService"));
    }

    [TestMethod]
    public void InvalidSeed_OpensEmptyFakeAndForcesDenyAll()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.CreateWithRawSeed("{ invalid json");

        Assert.AreEqual(0, fixture.Manager.EnumerateServices().Count);
        ScmException denied = Assert.ThrowsExactly<ScmException>(
            () => fixture.Manager.Start(fixture.RunningServiceName));
        Assert.AreEqual(5, denied.NativeErrorCode);
        Assert.AreEqual("StartService", denied.Operation);
        Assert.AreEqual(0, File.ReadAllLines(fixture.JournalPath).Length);

        using FakeScmContractFixture wrongKind = FakeScmContractFixture.CreateWithWrongNumericKind();
        Assert.AreEqual(0, wrongKind.Manager.EnumerateServices().Count);
        ScmException wrongKindDenied = Assert.ThrowsExactly<ScmException>(
            () => wrongKind.Manager.Start(wrongKind.RunningServiceName));
        Assert.AreEqual(5, wrongKindDenied.NativeErrorCode);
        Assert.AreEqual(0, File.ReadAllLines(wrongKind.JournalPath).Length);
    }

    [TestMethod]
    public void JournalFailure_PreventsMutationDispatch()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.CreateWithJournalDirectory();

        Assert.ThrowsExactly<UnauthorizedAccessException>(
            () => fixture.Manager.Start(fixture.StoppedServiceName));
        Assert.IsTrue(Directory.Exists(fixture.JournalPath));
    }

    [TestMethod]
    public void Sandbox_UsesWholeRunAndLocalTargetBoundaries()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        SandboxScmWritePolicy policy = new(fixture.RunId);

        foreach (string target in new[] { ".", "localhost", "127.0.0.1", "::1", Environment.MachineName })
        {
            IServiceManager local = fixture.CreateManager(target, policy);
            local.Start(fixture.StoppedServiceName);
            local.Control(fixture.StoppedServiceName, ServiceControl.Stop);
        }

        int journalCount = File.ReadAllLines(fixture.JournalPath).Length;
        Assert.IsTrue(journalCount >= 10);

        foreach (string invalidName in new[]
        {
            fixture.OtherRunServiceName,
            fixture.RunningServiceName + "-suffix",
            fixture.RunningServiceName + "\n",
            fixture.RunningServiceName[..^1] + "١",
        })
        {
            ScmException denied = Assert.ThrowsExactly<ScmException>(
                () => fixture.Manager.Start(invalidName));
            Assert.AreEqual(5, denied.NativeErrorCode);
        }

        IServiceManager remote = fixture.CreateManager(fixture.RemoteComputerName, policy);
        ScmException remoteDenied = Assert.ThrowsExactly<ScmException>(
            () => remote.Start(fixture.RemoteServiceName));
        Assert.AreEqual(5, remoteDenied.NativeErrorCode);
        Assert.AreEqual(journalCount, File.ReadAllLines(fixture.JournalPath).Length);

        ScmException grantDenied = Assert.ThrowsExactly<ScmException>(
            () => fixture.Manager.GrantLogonRight(fixture.StoppedServiceName, "BWC_TEST_ACCOUNT"));
        Assert.AreEqual(5, grantDenied.NativeErrorCode);
        Assert.AreEqual("GrantLogonRight", grantDenied.Operation);
        Assert.AreEqual(journalCount, File.ReadAllLines(fixture.JournalPath).Length);
    }

    [TestMethod]
    public void AccountChange_PreservesDesktopBitAndNeverWritesPasswordToJournalOrProjection()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        const string sentinel = "scm-test-sentinel-not-a-credential";
        ServiceAccountChange account = new(
            "NT AUTHORITY\\LocalService",
            sentinel.AsMemory(),
            InteractWithDesktop: true);

        fixture.Manager.ChangeConfiguration(
            fixture.StoppedServiceName,
            new ServiceConfigurationChange(Account: account));

        ServiceConfigurationRecord projection = fixture.Manager.GetConfiguration(fixture.StoppedServiceName);
        Assert.AreEqual("NT AUTHORITY\\LocalService", projection.Account);
        Assert.IsTrue(projection.InteractWithDesktop);
        Assert.IsFalse(account.ToString().Contains(sentinel, StringComparison.Ordinal));
        Assert.IsFalse(projection.ToString().Contains(sentinel, StringComparison.Ordinal));
        Assert.IsFalse(File.ReadAllText(fixture.JournalPath).Contains(sentinel, StringComparison.Ordinal));
    }

    [TestMethod]
    public void FakeProjection_PreservesNativeOnlyOwnRestartRecoveryAction()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.CreateWithOwnRestartAction();

        ServiceRecoveryConfiguration recovery = fixture.Manager.GetRecoveryConfiguration(fixture.RunningServiceName);

        Assert.AreEqual(ServiceRecoveryActionKind.OwnRestart, recovery.Actions[0].Kind);
    }

    [TestMethod]
    public void Manager_RejectsInvalidNamesBeforeJournalOrBackendDispatch()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        int journalCount = File.ReadAllLines(fixture.JournalPath).Length;

        Assert.ThrowsExactly<ArgumentException>(() => fixture.Manager.GetStatus("  "));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Manager.GetStatus("bad\\name"));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.CreateManager("  ", new DenyAllScmWritePolicy()));
        Assert.AreEqual(journalCount, File.ReadAllLines(fixture.JournalPath).Length);
    }

    [TestMethod]
    public void ConcurrentStarts_OnlyOneControlPassesTheStoppedStateCheck()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        int successes = 0;
        var failures = new ConcurrentBag<ScmException>();
        Task[] starts = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            try
            {
                fixture.Manager.Start(fixture.StoppedServiceName);
                Interlocked.Increment(ref successes);
            }
            catch (ScmException error)
            {
                failures.Add(error);
            }
        })).ToArray();

        Task.WaitAll(starts);

        Assert.AreEqual(1, successes);
        Assert.AreEqual(1, failures.Count);
        Assert.AreEqual(1056, failures.Single().NativeErrorCode);
        Assert.AreEqual(ServiceState.Running, fixture.Manager.GetStatus(fixture.StoppedServiceName).State);
    }

    [TestMethod]
    public void GetDependents_ReturnsIndirectDependentsOnceAndDependentsBeforeTheirDependencies()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();

        string[] names = fixture.Manager.GetDependents(fixture.ChainRootServiceName)
            .Select(service => service.ServiceName)
            .ToArray();

        CollectionAssert.AreEquivalent(
            new[] { fixture.ChainMiddleServiceName, fixture.ChainLeafServiceName, fixture.DiamondServiceName },
            names);
        for (int index = 0; index < names.Length; index++)
        {
            foreach (string dependency in fixture.Manager.GetConfiguration(names[index]).Dependencies)
            {
                int dependencyIndex = Array.FindIndex(names, name => name.Equals(dependency, StringComparison.OrdinalIgnoreCase));
                if (dependencyIndex >= 0)
                {
                    Assert.IsTrue(
                        index < dependencyIndex,
                        $"'{names[index]}' depends on '{dependency}' and must be listed before it.");
                }
            }
        }
    }

    [TestMethod]
    public void GetDependents_OnADependencyCycleTerminatesWithoutTheQueriedService()
    {
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();

        string[] names = fixture.Manager.GetDependents(fixture.CycleAServiceName)
            .Select(service => service.ServiceName)
            .ToArray();

        CollectionAssert.AreEqual(new[] { fixture.CycleBServiceName }, names);
    }

    [TestMethod]
    public void AccountChangeWithoutPassword_KeepsDesktopBitWhenOmitted_FakeOnly()
    {
        // The owned real service cannot change its account safely in this fixture, so this case runs
        // only on the fake. The fake stores no password, so this asserts only that the no-password form
        // applies the account and leaves the desktop bit and the start mode alone.
        using FakeScmContractFixture fixture = FakeScmContractFixture.Create();
        ServiceConfigurationRecord original = fixture.Manager.GetConfiguration(fixture.RunningServiceName);
        try
        {
            fixture.Manager.ChangeConfiguration(
                fixture.RunningServiceName,
                new ServiceConfigurationChange(Account: ServiceAccountChange.WithoutPasswordChange(
                    "NT AUTHORITY\\LocalService")));

            ServiceConfigurationRecord changed = fixture.Manager.GetConfiguration(fixture.RunningServiceName);
            Assert.AreEqual("NT AUTHORITY\\LocalService", changed.Account);
            Assert.AreEqual(original.InteractWithDesktop, changed.InteractWithDesktop);
            Assert.AreEqual(original.StartMode, changed.StartMode);
            Assert.AreEqual(original.DelayedStart, changed.DelayedStart);
        }
        finally
        {
            fixture.Manager.ChangeConfiguration(
                fixture.RunningServiceName,
                new ServiceConfigurationChange(Account: ServiceAccountChange.WithoutPasswordChange(
                    original.Account,
                    original.InteractWithDesktop)));
        }

        ServiceConfigurationRecord restored = fixture.Manager.GetConfiguration(fixture.RunningServiceName);
        Assert.AreEqual(original.Account, restored.Account);
        Assert.AreEqual(original.InteractWithDesktop, restored.InteractWithDesktop);
    }

    private static JsonElement[] ReadJournal(string path)
    {
        var entries = new List<JsonElement>();
        foreach (string line in File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            using JsonDocument document = JsonDocument.Parse(line);
            entries.Add(document.RootElement.Clone());
        }
        return entries.ToArray();
    }
}
#endif
