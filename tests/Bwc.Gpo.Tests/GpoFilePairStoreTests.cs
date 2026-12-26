using System.Text;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Gpo.Tests;

/// <summary>
/// The save order of the two stores that write one setting file plus the version file: write, reread, free the lock,
/// refresh (secpol-advanced-audit-store.md F12, F14, F15 and secpol-security-template.md F22 to F24). Both stores run the
/// same cases.
/// </summary>
public abstract class GpoFilePairStoreTests
{
    private static readonly byte[] OtherEditor = Encoding.ASCII.GetBytes("[General]\r\nVersion=77\r\n");

    protected sealed record Outcome(string Status, bool Wrote, bool Refreshed, Exception? Error);

    /// <summary>The setting file of the store.</summary>
    protected abstract string SettingPath(string gpoRoot);

    /// <summary>A store session. Each call reads the present state and saves the setting on (true) or off (false).</summary>
    protected abstract Func<bool, Outcome> NewSession(IGpoStorePolicy policy, GpoStoreOptions options);

    private static GpoStoreOptions Options(Action<GpoWriteEvent>? observer = null) =>
        new() { WriteObserver = observer, LockTimeout = TimeSpan.FromSeconds(5), WriteRetryCount = 2, WriteRetryDelay = TimeSpan.FromMilliseconds(10) };

    /// <summary>Fails the first save directly after the setting file has reached disk, so the store restores it.</summary>
    private Action<GpoWriteEvent> FailAfterTheSettingFile(SandboxGpoFixture fx)
    {
        var pending = true;
        return e =>
        {
            if (pending && e.Kind == GpoWriteKind.FileWritten && e.Path.Equals(SettingPath(fx.GpoRoot), StringComparison.OrdinalIgnoreCase))
            {
                pending = false;
                throw new IOException("The test stopped the save.");
            }
        };
    }

    [TestMethod]
    public void Save_WhenAnotherEditorSavesDirectlyAfterIt_IsApplied()
    {
        using var fx = new SandboxGpoFixture();
        fx.Refresher.OnRefresh = () => fx.PutRawFile(fx.GptPath, OtherEditor);

        var result = NewSession(fx.Policy, Options())(true);

        Assert.AreEqual("Applied", result.Status, result.Error?.Message);
        Assert.IsTrue(result.Wrote);
        Assert.IsTrue(result.Refreshed);
        CollectionAssert.AreEqual(OtherEditor, fx.Read(fx.GptPath), "the save of the other editor stays");
    }

    [TestMethod]
    public void Save_WhoseFilesAreReplacedBeforeTheReread_IsAPartialFailure()
    {
        using var fx = new SandboxGpoFixture();
        void ReplaceVersionFile(GpoWriteEvent e)
        {
            if (e.Kind == GpoWriteKind.FileWritten && e.Path.Equals(fx.GptPath, StringComparison.OrdinalIgnoreCase))
            {
                fx.PutRawFile(fx.GptPath, OtherEditor);
            }
        }

        var result = NewSession(fx.Policy, Options(ReplaceVersionFile))(true);

        Assert.AreEqual("PartialFailure", result.Status);
        Assert.IsTrue(result.Wrote);
        Assert.IsNotNull(result.Error);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "after a save")]
    [DataRow(true, DisplayName = "after a rollback")]
    public void Refresh_RunsWhenTheLockIsFree(bool rollBack)
    {
        using var fx = new SandboxGpoFixture();
        var free = new List<bool>();
        fx.Refresher.OnRefresh = () => free.Add(fx.LockIsFree());

        var result = NewSession(fx.Policy, Options(rollBack ? FailAfterTheSettingFile(fx) : null))(true);

        Assert.AreEqual(rollBack ? "RolledBack" : "Applied", result.Status, result.Error?.Message);
        CollectionAssert.AreEqual(new[] { true }, free);
    }

    [TestMethod]
    public void Rollback_WhoseRefreshFails_StaysRolledBack_AndTheNextSaveRefreshes()
    {
        using var fx = new SandboxGpoFixture();
        fx.Seed(fx.GptPath, OtherEditor);
        fx.Refresher.Failure = new InvalidOperationException("The refresh is not available.");
        var save = NewSession(fx.Policy, Options(FailAfterTheSettingFile(fx)));

        var failed = save(true);

        Assert.AreEqual("RolledBack", failed.Status);
        Assert.IsTrue(failed.Wrote, "a file was replaced and then restored");
        Assert.IsFalse(failed.Refreshed);
        Assert.HasCount(2, ((AggregateException)failed.Error!).InnerExceptions);
        Assert.IsNull(fx.Read(SettingPath(fx.GpoRoot)));
        CollectionAssert.AreEqual(OtherEditor, fx.Read(fx.GptPath));

        fx.Refresher.Failure = null;
        var next = save(false);

        Assert.AreEqual("NoOp", next.Status, "removing a setting that is not there changes nothing");
        Assert.IsTrue(next.Refreshed, "the refresh of the rollback is still due");
        Assert.HasCount(2, fx.Refresher.Calls);
    }
}

[TestClass]
public sealed class AdvancedAuditFilePairStoreTests : GpoFilePairStoreTests
{
    private static readonly AdvancedAuditSettingKey Key = AdvancedAuditSettingKey.SupportedSystemSettings[0];

    protected override string SettingPath(string gpoRoot) => GpoFileNames.AdvancedAuditPolicyPath(gpoRoot);

    protected override Func<bool, Outcome> NewSession(IGpoStorePolicy policy, GpoStoreOptions options)
    {
        var store = new AdvancedAuditPolicyStore(policy, options);
        return on =>
        {
            AdvancedAuditChange change = on
                ? new AdvancedAuditSetSystemChange(Key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Success))
                : new AdvancedAuditRemoveChange(Key);
            var result = store.Apply(new AdvancedAuditChangeSet(store.Read().Revision, [change]));
            return new Outcome(result.Status.ToString(), result.Wrote, result.Refreshed, result.Error);
        };
    }

    // F3b
    [TestMethod]
    public void NotConfigured_IsRefusedAndNoFileIsTouched()
    {
        using var fx = new SandboxGpoFixture();
        var store = new AdvancedAuditPolicyStore(fx.Policy);
        var change = new AdvancedAuditSetSystemChange(Key, new AdvancedAuditSystemValue(AdvancedAuditSystemSetting.Unchanged));

        var result = store.Apply(new AdvancedAuditChangeSet(store.Read().Revision, [change]));

        Assert.AreEqual(AdvancedAuditApplyStatus.ValidationRefused, result.Status);
        Assert.AreEqual(Key.EntryId, result.ValidationErrors.Single().EntryId);
        Assert.IsFalse(Directory.Exists(fx.GpoRoot));
        Assert.IsEmpty(fx.Refresher.Calls);
    }
}

[TestClass]
public sealed class SecurityTemplateFilePairStoreTests : GpoFilePairStoreTests
{
    private static readonly SecurityTemplateSettingKey Key = SecurityTemplateSettingKey.SystemAccess("MinimumPasswordLength");

    protected override string SettingPath(string gpoRoot) => GpoFileNames.SecurityTemplatePath(gpoRoot);

    protected override Func<bool, Outcome> NewSession(IGpoStorePolicy policy, GpoStoreOptions options)
    {
        var store = new SecurityTemplateStore(policy, options);
        return on =>
        {
            SecurityTemplateChange change = on
                ? new SecurityTemplateSetValueChange(Key, new SecurityTemplateIntegerValue(9))
                : new SecurityTemplateRemoveValueChange(Key);
            var result = store.Apply(new SecurityTemplateChangeSet(store.Read().Revision, [change]));
            return new Outcome(result.Status.ToString(), result.Wrote, result.Refreshed, result.Error);
        };
    }
}
