#if BWC_E2E
using System.Text.Json;
using Bwc.Scm;
using Bwc.Scm.Fake;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

/// <summary>Sections G and I of docs/failure-modes/scm-engine.md: the fake must act like Windows.</summary>
[TestClass]
[DoNotParallelize]
public sealed class FakeScmBehaviorTests
{
    private const string Name = "Service";

    [TestMethod]
    [DataRow("Stopped", ServiceControl.Stop, 1062)]
    [DataRow("Stopped", ServiceControl.Pause, 1062)]
    [DataRow("StopPending", ServiceControl.Stop, 1061)]
    [DataRow("StopPending", ServiceControl.Continue, 1061)]
    [DataRow("StartPending", ServiceControl.Stop, 1052)]
    [DataRow("StartPending", ServiceControl.Pause, 1061)]
    public void Control_InAStateThatCannotTakeIt_GivesTheCodeOfWindows(string state, ServiceControl control, int expected)
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, state));

        Assert.AreEqual(ServiceAcceptedControls.None, scm.Manager.GetStatus(Name).AcceptedControls);
        Assert.AreEqual(expected, ErrorOf(() => scm.Manager.Control(Name, control)));
    }

    [TestMethod]
    public void Start_StartsStoppedPrerequisitesFirst()
    {
        using var scm = new VirtualScm(
            VirtualScm.Service("Base"),
            VirtualScm.Service("Middle", dependsOn: ["Base"]),
            VirtualScm.Service(Name, dependsOn: ["Middle", "+LoadOrderGroup"]));

        scm.Manager.Start(Name);

        Assert.AreEqual(ServiceState.Running, scm.State("Base"));
        Assert.AreEqual(ServiceState.Running, scm.State("Middle"));
        Assert.AreEqual(ServiceState.Running, scm.State(Name));
    }

    [TestMethod]
    public void Start_WithAPrerequisiteThatCannotStart_Fails()
    {
        using var scm = new VirtualScm(
            VirtualScm.Service("Disabled", startMode: "Disabled"),
            VirtualScm.Service("Failing", behavior: new { startError = 5 }),
            VirtualScm.Service("NeedsDisabled", dependsOn: ["Disabled"]),
            VirtualScm.Service("NeedsFailing", dependsOn: ["Failing"]),
            VirtualScm.Service("NeedsMissing", dependsOn: ["NotThere"]));

        Assert.AreEqual(1068, ErrorOf(() => scm.Manager.Start("NeedsDisabled")));
        Assert.AreEqual(1068, ErrorOf(() => scm.Manager.Start("NeedsFailing")));
        Assert.AreEqual(1075, ErrorOf(() => scm.Manager.Start("NeedsMissing")));
        Assert.AreEqual(ServiceState.Stopped, scm.State("NeedsDisabled"));
    }

    [TestMethod]
    public void AccountChange_IsStoredAndRefusedLikeWindows()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { unknownAccounts = new[] { @".\nobody" } }));

        Assert.AreEqual(1057, ErrorOf(() => ChangeAccount(@".\nobody")));
        Assert.AreEqual("LocalSystem", scm.Manager.GetConfiguration(Name).Account);

        ChangeAccount(Environment.MachineName + @"\Guest");
        Assert.AreEqual(@".\Guest", scm.Manager.GetConfiguration(Name).Account);

        void ChangeAccount(string account) => scm.Manager.ChangeConfiguration(
            Name,
            new ServiceConfigurationChange(Account: ServiceAccountChange.WithoutPasswordChange(account)));
    }

    [TestMethod]
    public void PartialUpdate_KeepsWhatTheFirstNativeCallWrote()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, behavior: new { partialUpdateError = 5 }));

        ScmException configuration = Assert.ThrowsExactly<ScmException>(() => scm.Manager.ChangeConfiguration(
            Name,
            new ServiceConfigurationChange(ServiceStartMode.Automatic, DelayedStart: true)));
        Assert.AreEqual("ChangeConfigurationPartial", configuration.Operation);
        Assert.AreEqual(5, configuration.NativeErrorCode);
        Assert.AreEqual(ServiceStartMode.Automatic, scm.Manager.GetConfiguration(Name).StartMode);
        Assert.IsFalse(scm.Manager.GetConfiguration(Name).DelayedStart);

        ScmException recovery = Assert.ThrowsExactly<ScmException>(() => scm.Manager.ChangeRecoveryConfiguration(
            Name,
            new ServiceRecoveryConfiguration([], TimeSpan.Zero, "command.exe", null, RunActionsOnNonCrashFailures: true)));
        Assert.AreEqual("ChangeRecoveryConfigurationPartial", recovery.Operation);
        Assert.AreEqual("command.exe", scm.Manager.GetRecoveryConfiguration(Name).Command);
        Assert.IsFalse(scm.Manager.GetRecoveryConfiguration(Name).RunActionsOnNonCrashFailures);
    }

    [TestMethod]
    public void MissingRightToChange_IsKnownBeforeTheWriteAndStopsOnlyChanges()
    {
        using var scm = new VirtualScm(
            VirtualScm.Service(Name, behavior: new { changeDenied = true }),
            VirtualScm.Service("Open"));

        Assert.IsFalse(scm.Manager.CanChangeConfiguration(Name));
        Assert.IsTrue(scm.Manager.CanChangeConfiguration("Open"));
        Assert.AreEqual(1060, ErrorOf(() => scm.Manager.CanChangeConfiguration("Missing")));
        Assert.AreEqual(5, ErrorOf(() => scm.Manager.ChangeConfiguration(
            Name,
            new ServiceConfigurationChange(ServiceStartMode.Disabled))));
        Assert.AreEqual(5, ErrorOf(() => scm.Manager.ChangeRecoveryConfiguration(
            Name,
            new ServiceRecoveryConfiguration([], TimeSpan.Zero, null, null, false))));
        scm.Manager.Start(Name);
        Assert.AreEqual(ServiceState.Running, scm.State(Name));
    }

    [TestMethod]
    public void SeededLogonRightGrant_KeepsTheNameAndComputerRulesOfTheSandbox()
    {
        const string runId = "20260101T000000Z-0123ABCD";
        const string allowed = "BwcE2E-" + runId + "-1";
        const string notSeeded = "BwcE2E-" + runId + "-2";
        const string otherRun = "BwcE2E-20260101T000000Z-FFFFFFFF-1";
        object services = new object[]
        {
            VirtualScm.Service(allowed, behavior: new { grantLogonRight = true }),
            VirtualScm.Service(notSeeded),
            VirtualScm.Service(otherRun, behavior: new { grantLogonRight = true }),
        };
        using FakeScmContractFixture fixture = FakeScmContractFixture.CreateWithRawSeed(JsonSerializer.Serialize(new
        {
            services,
            remoteComputers = new Dictionary<string, object> { [VirtualScm.RemoteComputer] = new { services } },
        }));
        var policy = new SandboxScmWritePolicy(runId);
        IServiceManager manager = fixture.CreateManager(null, policy);

        manager.GrantLogonRight(allowed, @".\user");
        Assert.AreEqual(5, ErrorOf(() => manager.GrantLogonRight(notSeeded, @".\user")));
        Assert.AreEqual(5, ErrorOf(() => manager.GrantLogonRight(otherRun, @".\user")));
        Assert.AreEqual(5, ErrorOf(() => fixture.CreateManager(VirtualScm.RemoteComputer, policy).GrantLogonRight(allowed, @".\user")));
        Assert.AreEqual(5, ErrorOf(() => fixture.CreateManager(null, new DenyAllScmWritePolicy()).GrantLogonRight(allowed, @".\user")));
        Assert.AreEqual(5, ErrorOf(() => ServiceManager.OpenLocalNativeForE2E(runId).GrantLogonRight(allowed, @".\user")));
        string[] journal = File.ReadAllLines(fixture.JournalPath);
        Assert.AreEqual(1, journal.Count(line => line.Contains("GrantLogonRight", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void SlowRemoteComputer_DelaysOnlyItsServiceList()
    {
        using VirtualScm scm = VirtualScm.OpenRemote();

        Assert.AreEqual(0, scm.Manager.EnumerateServices().Count);

        Assert.AreEqual(TimeSpan.FromSeconds(30), scm.Clock.Now);
    }

    [TestMethod]
    [DataRow("""{"waitHintMs":-1}""")]
    [DataRow("""{"reportDelayMs":"5"}""")]
    [DataRow("""{"fixedCheckpoint":1}""")]
    [DataRow("""{"hangOn":["Sleep"]}""")]
    [DataRow("""{"refuses":["Start"]}""")]
    [DataRow("""{"changesItself":{"afterMs":1}}""")]
    [DataRow("""{"changesItself":{"to":"Asleep"}}""")]
    [DataRow("""{"unknownAccounts":"one"}""")]
    [DataRow("""{"grantLogonRight":"yes"}""")]
    public void WrongOptionValue_MakesTheSeedInvalid(string behavior)
    {
        string service = VirtualScm.Service(Name).ToJsonString().Replace(
            "\"behavior\":{}",
            "\"behavior\":" + behavior,
            StringComparison.Ordinal);
        Assert.IsTrue(service.Contains(behavior, StringComparison.Ordinal));

        Assert.ThrowsExactly<InvalidDataException>(() => FakeScmSeed.Parse($$"""{"services":[{{service}}]}"""));
    }

    [TestMethod]
    public void SameStartMode_KeepsTheIgnoredDelayedFlag()
    {
        using var scm = new VirtualScm(VirtualScm.Service(Name, delayed: true));

        Change(new ServiceConfigurationChange(ServiceStartMode.Manual));
        Assert.IsTrue(scm.Manager.GetConfiguration(Name).DelayedStart);

        Change(new ServiceConfigurationChange(ServiceStartMode.Automatic));
        Assert.IsTrue(scm.Manager.GetConfiguration(Name).DelayedStart);

        Change(new ServiceConfigurationChange(ServiceStartMode.Disabled));
        Assert.IsFalse(scm.Manager.GetConfiguration(Name).DelayedStart);

        Assert.ThrowsExactly<ArgumentException>(
            () => Change(new ServiceConfigurationChange(ServiceStartMode.Manual, DelayedStart: true)));
        Assert.AreEqual(ServiceStartMode.Disabled, scm.Manager.GetConfiguration(Name).StartMode);

        void Change(ServiceConfigurationChange change) => scm.Manager.ChangeConfiguration(Name, change);
    }

    private static int ErrorOf(Action action) => Assert.ThrowsExactly<ScmException>(action).NativeErrorCode;
}
#endif
