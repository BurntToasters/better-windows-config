using System.Text;
using Bwc.Gpo.AppLocker;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.Store;
using Bwc.Update;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Gpo.Tests;

/// <summary>
/// The system AppLocker path with the native cmdlets replaced by a fake that applies the staged XML to a memory copy.
/// The system policy is built over a sandbox folder, so no real GroupPolicy folder and no live cmdlet is touched.
/// </summary>
[TestClass]
public sealed class AppLockerPolicyStoreNativeTests
{
    private const string LiveXml = "<AppLockerPolicy Version=\"1\" />";

    private sealed class NoRefresh : IPolicyRefresher
    {
        public void Refresh(GpoSide side)
        {
        }
    }

    private sealed class FakeNative(string liveXml) : IAppLockerNativeLocal
    {
        private int _sets;
        private int _readsSinceSet;

        public string Live { get; private set; } = liveXml;

        /// <summary>Per SetLocal call number (1 based): fail before the staged XML is applied.</summary>
        public Dictionary<int, Exception> FailBeforeApply { get; } = [];

        /// <summary>Per SetLocal call number: the staged XML is applied, then the call fails (a setter error).</summary>
        public Dictionary<int, Exception> FailAfterApply { get; } = [];

        /// <summary>Per read number after the latest SetLocal call (1 based): the read fails.</summary>
        public Dictionary<int, Exception> FailReadAfterSet { get; } = [];

        /// <summary>Per read number after the latest SetLocal call (1 based): another writer replaces the live XML first.</summary>
        public Dictionary<int, string> ExternalEditOnRead { get; } = [];

        public string ReadLocal(CancellationToken cancellationToken)
        {
            if (_sets > 0)
            {
                int read = ++_readsSinceSet;
                if (ExternalEditOnRead.TryGetValue(read, out var external))
                {
                    Live = external;
                }

                if (FailReadAfterSet.TryGetValue(read, out var failure))
                {
                    throw failure;
                }
            }

            return Live;
        }

        public void SetLocal(string policyXmlPath, CancellationToken cancellationToken)
        {
            _sets++;
            _readsSinceSet = 0;
            if (FailBeforeApply.TryGetValue(_sets, out var before))
            {
                throw before;
            }

            Live = File.ReadAllText(policyXmlPath, Encoding.UTF8);
            if (FailAfterApply.TryGetValue(_sets, out var after))
            {
                throw after;
            }
        }
    }

    private static SystemGpoStorePolicy SystemPolicy(SandboxGpoFixture fx) =>
        new(fx.GpoRoot, Path.Combine(fx.RunRoot, "data"), ProtectedAcl.ForCurrentUser(), new NoRefresh());

    private static AppLockerPolicyChangeSet Change(AppLockerPolicyStore store) =>
        new(store.ReadLocal().Revision, [new AppLockerSetEnforcementChange(AppLockerCollectionType.Executable, AppLockerEnforcementMode.AuditOnly)]);

    private static AppLockerPolicyStoreException SetterError(string operation) =>
        new(operation, "NativeCallFailed", "The AppLocker cmdlet reported an error.");

    [TestMethod]
    public void SetterErrorAndRereadFailure_WithTheNewXmlLive_ReportsWrote()
    {
        using var fx = new SandboxGpoFixture();
        var native = new FakeNative(LiveXml);
        native.FailAfterApply[1] = SetterError("SetLocal");
        native.FailReadAfterSet[2] = new AppLockerPolicyStoreException("ReadLocal", "NativeReadFailed", "The reread failed.");
        var store = new AppLockerPolicyStore(SystemPolicy(fx), null, native);

        var result = store.Apply(Change(store));

        Assert.AreNotEqual(LiveXml, native.Live, "the fake applied the requested XML before it failed");
        Assert.AreEqual(AppLockerPolicyApplyStatus.PartialFailure, result.Status);
        Assert.IsTrue(result.Wrote, "the requested XML is live, so the write reached the local policy");
    }

    [TestMethod]
    public void SetterErrorAndRollbackCommandError_WithTheNewXmlLive_ReportsWrote()
    {
        using var fx = new SandboxGpoFixture();
        var native = new FakeNative(LiveXml);
        native.FailAfterApply[1] = SetterError("SetLocal");
        native.FailBeforeApply[2] = SetterError("SetLocal");
        var store = new AppLockerPolicyStore(SystemPolicy(fx), null, native);

        var result = store.Apply(Change(store));

        Assert.AreEqual(AppLockerPolicyApplyStatus.PartialFailure, result.Status);
        Assert.IsTrue(result.Wrote, "the rollback did not run, so the requested XML is still the live policy");
    }

    [TestMethod]
    public void SetterErrorAndRollbackRefusedAfterExternalEdit_WithTheNewXmlLive_ReportsWrote()
    {
        using var fx = new SandboxGpoFixture();
        const string externalXml = "<AppLockerPolicy Version=\"1\"><RuleCollection Type=\"Dll\" EnforcementMode=\"Enabled\" /></AppLockerPolicy>";
        var native = new FakeNative(LiveXml);
        native.FailAfterApply[1] = SetterError("SetLocal");
        native.ExternalEditOnRead[2] = externalXml;
        var store = new AppLockerPolicyStore(SystemPolicy(fx), null, native);

        var result = store.Apply(Change(store));

        Assert.AreEqual(externalXml, native.Live, "the other writer replaced the requested XML before the rollback was refused");
        Assert.AreEqual(AppLockerPolicyApplyStatus.PartialFailure, result.Status);
        Assert.IsTrue(result.Wrote, "the requested XML was live before the refused rollback, so the write reached the local policy");
    }

    [TestMethod]
    public void SetterErrorAndRollbackStoreError_WithTheNewXmlLive_ReportsWrote()
    {
        using var fx = new SandboxGpoFixture();
        var native = new FakeNative(LiveXml);
        native.FailAfterApply[1] = SetterError("SetLocal");
        native.FailBeforeApply[2] = new GpoStoreException(GpoStoreFailure.Io, "SetLocal", fx.GpoRoot, 5, "The rollback stage could not be used.");
        var store = new AppLockerPolicyStore(SystemPolicy(fx), null, native);

        var result = store.Apply(Change(store));

        Assert.AreEqual(AppLockerPolicyApplyStatus.PartialFailure, result.Status);
        Assert.IsTrue(result.Wrote, "the rollback did not run, so the requested XML is still the live policy");
    }
}
