using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Bwc.Policy.Store;
using Bwc.Update;

namespace Bwc.Policy.Tests;

[TestClass]
public sealed class TemplateStoreSynchronizationTests
{
    [TestMethod]
    public void PassiveReads_WithShipAclAndMissingStoreWorkForAStandardToken()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Assert.Inconclusive("The test process is elevated; run this regression under a standard token.");
        }

        using var box = new TemplateStoreSandbox();
        _ = box.AddTemplate(box.SystemFolder, "System", "T.System");
        string dataRoot = Path.Combine(box.Root, "missing-data");
        var sources = new TemplateSources(
            box.SystemFolder,
            Path.Combine(dataRoot, "store"),
            ProtectedAcl.Ship());

        var inspected = sources.InspectStore();
        TemplateSourcesResult loaded = sources.Load();
        string source = box.AddTemplate(box.Folder("source"), "Candidate", "T.Candidate");
        TemplateImportCheck check = new TemplateImport(sources).Check(source);

        Assert.AreEqual(TemplateStoreStatus.Missing, inspected.Status, inspected.Detail);
        Assert.AreEqual(TemplateStoreStatus.Missing, loaded.Store, loaded.StoreDetail);
        Assert.IsNotNull(loaded.Set.FindFile("T.System"), "The passive load should still read the system folder.");
        Assert.IsTrue(check.CanImport, string.Join(Environment.NewLine, check.Problems));
        Assert.IsFalse(Directory.Exists(dataRoot), "Passive reads must not create the data root.");
    }

    [TestMethod]
    public void WriterContention_ReturnsTypedTimeoutInsteadOfWaitingForever()
    {
        using var box = new TemplateStoreSandbox();
        box.Writer().EnsureStore();
        Mutex held = AcquireKernelMutex(box.StoreFolder, box.Acl);
        Task<Exception?> write = Task.Run(() =>
        {
            try
            {
                box.Writer().WriteTemplate("Wait.admx", "admx"u8.ToArray(), "en-US", "adml"u8.ToArray());
                return null;
            }
            catch (Exception error)
            {
                return error;
            }
        });

        bool finishedWhileContended;
        try
        {
            finishedWhileContended = write.Wait(TimeSpan.FromSeconds(12));
        }
        finally
        {
            held.ReleaseMutex();
            held.Dispose();
        }

        Exception? result = write.GetAwaiter().GetResult();
        Assert.IsTrue(finishedWhileContended, "A writer must stop waiting within the documented lock bound.");
        Assert.IsInstanceOfType<TemplateStoreException>(result);
        Assert.AreEqual("LockTimeout", ((TemplateStoreException)result!).Reason.ToString());
        Assert.IsFalse(File.Exists(Path.Combine(box.StoreFolder, "Wait.admx")), "A timed-out writer must not mutate the store.");
    }

    [TestMethod]
    public void ImportContention_HonorsCancellationWithTypedFailure()
    {
        using var box = new TemplateStoreSandbox();
        string source = box.AddTemplate(box.Folder("source"), "Candidate", "T.Candidate");
        Mutex held = AcquireKernelMutex(box.StoreFolder, box.Acl);
        using var cancellation = new CancellationTokenSource();
        Task<(TemplateImportResult? Result, Exception? Error)> import = Task.Run<(TemplateImportResult? Result, Exception? Error)>(() =>
        {
            try
            {
                return (box.Importer().Import(source, cancellationToken: cancellation.Token), null);
            }
            catch (Exception error)
            {
                return (null, error);
            }
        });

        bool finishedWhileContended;
        try
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(200));
            finishedWhileContended = import.Wait(TimeSpan.FromSeconds(3));
        }
        finally
        {
            held.ReleaseMutex();
            held.Dispose();
        }

        var outcome = import.GetAwaiter().GetResult();
        Assert.IsTrue(finishedWhileContended, "Import should observe cancellation while waiting for the store lock.");
        Assert.IsNull(outcome.Error, outcome.Error?.ToString());
        Assert.IsNotNull(outcome.Result);
        TemplateImportProblem problem = outcome.Result.Problems.Single();
        Assert.AreEqual(TemplateImportProblemCode.WriteFailed, problem.Code);
        Assert.AreEqual("LockCancelled", problem.StoreFailure?.ToString());
        Assert.IsFalse(Directory.Exists(box.StoreFolder), "A cancelled wait must not create or change the store.");
    }

    private static Mutex AcquireKernelMutex(string storeFolder, ProtectedAcl acl)
    {
        string store = Path.GetFullPath(storeFolder);
        int rootLength = Path.GetPathRoot(store)?.Length ?? 0;
        while (store.Length > rootLength && (store[^1] == Path.DirectorySeparatorChar || store[^1] == Path.AltDirectorySeparatorChar))
        {
            store = store[..^1];
        }

        string name = @"Global\BwcTemplateStore_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(store.ToUpperInvariant())));
        var security = new MutexSecurity();
        security.SetOwner(acl.Owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier sid in acl.FullControl)
        {
            security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
        }

        Mutex mutex = MutexAcl.Create(initiallyOwned: false, name, out _, security);
        if (!mutex.WaitOne(0))
        {
            mutex.Dispose();
            throw new AssertFailedException("The test could not acquire the named store mutex.");
        }

        return mutex;
    }
}
