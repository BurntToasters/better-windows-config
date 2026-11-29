using System.Reflection;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Bwc.Policy.Store;

namespace Bwc.Policy.Tests;

[TestClass]
public sealed class TemplateStoreRecoveryTests
{
    private static TemplateImport ImporterAfterWrite(TemplateSources sources, Action afterWrite)
    {
        ConstructorInfo? constructor = typeof(TemplateImport).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(TemplateSources), typeof(Action<TemplateImportStage>), typeof(Action)],
            modifiers: null);
        Assert.IsNotNull(constructor, "TemplateImport needs a deterministic post-write recovery seam for these file-backed tests.");
        return (TemplateImport)constructor.Invoke([sources, null, afterWrite]);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null
            && !Directory.Exists(Path.Combine(current.FullName, ".git"))
            && !File.Exists(Path.Combine(current.FullName, ".git")))
        {
            current = current.Parent;
        }

        Assert.IsNotNull(current, "Could not find the repository root for the repeatable recovery artifact.");
        return current.FullName;
    }

    [TestMethod]
    public void WriteTemplate_RestoresExistingOrphanAdmlWhenAdmxWriteFails()
    {
        using var box = new TemplateStoreSandbox();
        var writer = box.Writer();
        writer.WriteTemplate("Seed.admx", "seed"u8.ToArray(), "en-US", "seed-adml"u8.ToArray());
        var admlPath = Path.Combine(box.StoreFolder, "en-US", "Foo.adml");
        var original = Encoding.UTF8.GetBytes("old orphan bytes");
        File.WriteAllBytes(admlPath, original);
        Directory.CreateDirectory(Path.Combine(box.StoreFolder, "Foo.admx"));

        TemplateStoreException error = Assert.ThrowsExactly<TemplateStoreException>(
            () => writer.WriteTemplate("Foo.admx", "new admx"u8.ToArray(), "en-US", "new adml"u8.ToArray()));

        Assert.AreEqual(TemplateStoreFailure.Io, error.Reason);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(admlPath), "The failed ADMX write must restore the old ADML bytes.");
        Assert.AreEqual(0, Directory.EnumerateFiles(box.StoreFolder, "*.tmp", SearchOption.AllDirectories).Count());
    }

    [TestMethod]
    public void Import_CancellationAfterPairWriteRollsBackOnlyFilesWrittenByTheCall()
    {
        using var box = new TemplateStoreSandbox();
        var source = box.AddTemplate(box.Folder("src"), "Imp", "T.Imp");
        box.Writer().WriteTemplate("Neighbor.admx", "neighbor"u8.ToArray(), "de-DE", "neighbor-adml"u8.ToArray());
        var priorOtherLanguage = Path.Combine(box.StoreFolder, "de-DE", "Imp.adml");
        File.WriteAllBytes(priorOtherLanguage, "preexisting other-language orphan"u8.ToArray());
        using var cancellation = new CancellationTokenSource();
        TemplateImport importer = ImporterAfterWrite(box.Sources(), cancellation.Cancel);

        Assert.ThrowsExactly<OperationCanceledException>(() => importer.Import(source, cancellationToken: cancellation.Token));

        Assert.IsFalse(File.Exists(Path.Combine(box.StoreFolder, "Imp.admx")));
        Assert.IsFalse(File.Exists(Path.Combine(box.StoreFolder, "en-US", "Imp.adml")));
        CollectionAssert.AreEqual("preexisting other-language orphan"u8.ToArray(), File.ReadAllBytes(priorOtherLanguage));
        Assert.IsFalse(TemplateStoreSandbox.FilesBelow(box.StoreFolder).Any(path => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void Import_VerificationFailureRollsBackOnlyFilesWrittenByTheCall()
    {
        using var box = new TemplateStoreSandbox();
        var source = box.AddTemplate(box.Folder("src"), "Imp", "T.Imp");
        box.Writer().WriteTemplate("Neighbor.admx", "neighbor"u8.ToArray(), "de-DE", "neighbor-adml"u8.ToArray());
        var priorOtherLanguage = Path.Combine(box.StoreFolder, "de-DE", "Imp.adml");
        File.WriteAllBytes(priorOtherLanguage, "preexisting other-language orphan"u8.ToArray());
        var importedAdml = Path.Combine(box.StoreFolder, "en-US", "Imp.adml");
        TemplateImport importer = ImporterAfterWrite(box.Sources(), () => File.WriteAllText(importedAdml, "<broken"));

        TemplateImportResult result = importer.Import(source);

        Assert.IsFalse(result.Imported);
        Assert.AreEqual(TemplateImportProblemCode.VerifyFailed, result.Problems[0].Code);
        Assert.IsFalse(File.Exists(Path.Combine(box.StoreFolder, "Imp.admx")));
        Assert.IsFalse(File.Exists(importedAdml));
        CollectionAssert.AreEqual("preexisting other-language orphan"u8.ToArray(), File.ReadAllBytes(priorOtherLanguage));
    }

    [TestMethod]
    public void RemoveFile_ReportsDeletedPathsAndRetriesOnlyRemainingOwnedFiles()
    {
        using var box = new TemplateStoreSandbox();
        string sourceFolder = box.Folder("src");
        string source = box.AddTemplate(sourceFolder, "Imp", "T.Imp");
        string unrelated = box.AddTemplate(sourceFolder, "Other", "T.Other", culture: "de-DE");
        var importer = box.Importer();
        Assert.IsTrue(importer.Import(source).Imported);
        Assert.IsTrue(importer.Import(unrelated, "de-DE").Imported);
        var writer = box.Writer();
        writer.WriteTemplate("Imp.admx", "second language"u8.ToArray(), "de-DE", "second-language-adml"u8.ToArray());
        var admxPath = Path.Combine(box.StoreFolder, "Imp.admx");
        var lockedAdml = Path.Combine(box.StoreFolder, "en-US", "Imp.adml");
        TemplateRemoveResult partial;
        using (new FileStream(lockedAdml, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            partial = importer.RemoveFile("Imp.admx");
            Assert.IsTrue(partial.Removed, "The ADMX should already be removed when an ADML delete fails.");
            Assert.AreEqual(TemplateImportProblemCode.WriteFailed, partial.Problems.Single().Code);
            Assert.IsTrue(partial.RemovedPaths.Contains(admxPath), "Per-file feedback must include the deleted ADMX.");
        }

        Assert.IsFalse(File.Exists(admxPath));
        Assert.IsFalse(File.Exists(Path.Combine(box.StoreFolder, "de-DE", "Imp.adml")));
        Assert.IsTrue(File.Exists(Path.Combine(box.StoreFolder, "de-DE", "Other.adml")), "An unrelated language file must survive.");

        TemplateRemoveResult retry = importer.RemoveFile("Imp.admx");
        Assert.IsTrue(retry.Removed, string.Join(", ", retry.Problems.Select(problem => problem.Code)));
        CollectionAssert.AreEqual(new[] { lockedAdml }, retry.RemovedPaths.ToArray());
        Assert.IsFalse(File.Exists(lockedAdml));
        Assert.IsTrue(File.Exists(Path.Combine(box.StoreFolder, "Other.admx")));
        Assert.IsTrue(File.Exists(Path.Combine(box.StoreFolder, "de-DE", "Other.adml")));
    }

    [TestMethod]
    public void ConcurrentWriters_KeepEachTemplatePairConsistent()
    {
        using var box = new TemplateStoreSandbox();
        var writer = box.Writer();
        writer.WriteTemplate("Foo.admx", "initial admx"u8.ToArray(), "en-US", "initial adml"u8.ToArray());
        using var start = new ManualResetEventSlim(false);
        var failures = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var writes = Enumerable.Range(0, 8).Select(index => Task.Run(() =>
        {
            byte[] admx = Encoding.UTF8.GetBytes("pair-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            byte[] adml = Encoding.UTF8.GetBytes("pair-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.Wait();
            for (var iteration = 0; iteration < 12; iteration++)
            {
                try
                {
                    box.Writer().WriteTemplate("Foo.admx", admx, "en-US", adml);
                }
                catch (Exception e)
                {
                    failures.Add(e);
                }
            }
        })).ToArray();
        start.Set();
        Task.WaitAll(writes);

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Select(e => e.ToString())));
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(box.StoreFolder, "Foo.admx")), File.ReadAllBytes(Path.Combine(box.StoreFolder, "en-US", "Foo.adml")));
        Assert.AreEqual(2, TemplateStoreSandbox.FilesBelow(box.StoreFolder).Count);
    }

    [TestMethod]
    public void CrossProcessWriters_SerializePairUpdatesForTheSameStore()
    {
        using var box = new TemplateStoreSandbox();
        box.Writer().WriteTemplate("Shared.admx", "seed"u8.ToArray(), "en-US", "seed"u8.ToArray());
        string barrier = box.Folder("process-barrier");
        string workerAssembly = Path.Combine(AppContext.BaseDirectory, "TemplateStoreWorker", "Bwc.Policy.Store.Worker.dll");
        Assert.IsTrue(File.Exists(workerAssembly), $"The worker runtime output is missing beside the test assembly: {workerAssembly}");
        using Process first = StartWriter(workerAssembly, box, barrier, "first");
        using Process second = StartWriter(workerAssembly, box, barrier, "second");
        try
        {
            var ready = SpinWait.SpinUntil(
                () => File.Exists(Path.Combine(barrier, "first.ready")) && File.Exists(Path.Combine(barrier, "second.ready")),
                TimeSpan.FromSeconds(30));
            Assert.IsTrue(ready, "Both child processes must be ready before the store writes start.");
            File.WriteAllText(Path.Combine(barrier, "start"), "go");

            Task<string> firstOutput = first.StandardOutput.ReadToEndAsync();
            Task<string> firstError = first.StandardError.ReadToEndAsync();
            Task<string> secondOutput = second.StandardOutput.ReadToEndAsync();
            Task<string> secondError = second.StandardError.ReadToEndAsync();
            Assert.IsTrue(first.WaitForExit(60000), "First writer process timed out.");
            Assert.IsTrue(second.WaitForExit(60000), "Second writer process timed out.");
            Task.WaitAll(firstOutput, firstError, secondOutput, secondError);
            Assert.AreEqual(0, first.ExitCode, firstError.Result + firstOutput.Result);
            Assert.AreEqual(0, second.ExitCode, secondError.Result + secondOutput.Result);

            byte[] admx = File.ReadAllBytes(Path.Combine(box.StoreFolder, "Shared.admx"));
            byte[] adml = File.ReadAllBytes(Path.Combine(box.StoreFolder, "en-US", "Shared.adml"));
            CollectionAssert.AreEqual(admx, adml, "Concurrent processes must leave one complete pair, not a mixed ADMX/ADML.");
            Assert.AreEqual(2, TemplateStoreSandbox.FilesBelow(box.StoreFolder).Count);
        }
        finally
        {
            StopWriter(first);
            StopWriter(second);
        }
    }

    [TestMethod]
    public void WriteTemplate_RefusesOversizedSnapshotsForExistingAdmxAndAdml()
    {
        using var box = new TemplateStoreSandbox();
        var writer = box.Writer();
        writer.WriteTemplate("Seed.admx", "seed"u8.ToArray(), "en-US", "seed"u8.ToArray());
        string admxPath = Path.Combine(box.StoreFolder, "Large.admx");
        using (var admx = new FileStream(admxPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            admx.SetLength(Bwc.Policy.Admx.AdmxLimits.MaxFileBytes + 1);
        }

        TemplateStoreException admxError = Assert.ThrowsExactly<TemplateStoreException>(
            () => writer.WriteTemplate("Large.admx", "new admx"u8.ToArray(), "en-US", "new adml"u8.ToArray()));
        Assert.AreEqual(TemplateStoreFailure.Io, admxError.Reason);
        Assert.AreEqual(admxPath, admxError.Path);
        Assert.AreEqual(Bwc.Policy.Admx.AdmxLimits.MaxFileBytes + 1, new FileInfo(admxPath).Length);

        string admlPath = Path.Combine(box.StoreFolder, "en-US", "AdmlLarge.adml");
        using (var adml = new FileStream(admlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            adml.SetLength(Bwc.Policy.Admx.AdmxLimits.MaxFileBytes + 1);
        }

        TemplateStoreException admlError = Assert.ThrowsExactly<TemplateStoreException>(
            () => writer.WriteTemplate("AdmlLarge.admx", "new admx"u8.ToArray(), "en-US", "new adml"u8.ToArray()));
        Assert.AreEqual(TemplateStoreFailure.Io, admlError.Reason);
        Assert.AreEqual(admlPath, admlError.Path);
        Assert.AreEqual(Bwc.Policy.Admx.AdmxLimits.MaxFileBytes + 1, new FileInfo(admlPath).Length);
    }

    [TestMethod]
    public void RecoveryScenarios_WriteRepeatablePrivateStoreArtifact()
    {
        using var box = new TemplateStoreSandbox();
        var writer = box.Writer();
        writer.WriteTemplate("Seed.admx", "seed"u8.ToArray(), "en-US", "seed-adml"u8.ToArray());
        var oldAdml = Path.Combine(box.StoreFolder, "en-US", "Broken.adml");
        File.WriteAllBytes(oldAdml, "restore-me"u8.ToArray());
        Directory.CreateDirectory(Path.Combine(box.StoreFolder, "Broken.admx"));
        TemplateStoreFailure writeFailure;
        try
        {
            writer.WriteTemplate("Broken.admx", "new admx"u8.ToArray(), "en-US", "new adml"u8.ToArray());
            Assert.Fail("The test setup must force the ADMX write to fail.");
            return;
        }
        catch (TemplateStoreException e)
        {
            writeFailure = e.Reason;
        }

        bool oldAdmlRestored = File.ReadAllText(oldAdml) == "restore-me";
        Assert.IsTrue(oldAdmlRestored);

        string source = box.AddTemplate(box.Folder("src"), "Partial", "T.Partial");
        Assert.IsTrue(box.Importer().Import(source).Imported);
        var admxPath = Path.Combine(box.StoreFolder, "Partial.admx");
        var lockedAdml = Path.Combine(box.StoreFolder, "en-US", "Partial.adml");
        TemplateRemoveResult partial;
        using (new FileStream(lockedAdml, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            partial = box.Importer().RemoveFile("Partial.admx");
        }

        TemplateRemoveResult retry = box.Importer().RemoveFile("Partial.admx");
        Assert.IsTrue(retry.Removed);
        var artifact = new
        {
            version = "0.2.1",
            storeType = "real private temporary folder with ProtectedAcl.ForCurrentUser",
            failedAdmxWrite = new
            {
                problem = writeFailure.ToString(),
                preexistingAdmlRestored = oldAdmlRestored,
                admxTargetIsDirectory = Directory.Exists(Path.Combine(box.StoreFolder, "Broken.admx")),
            },
            partialRemove = new
            {
                removed = partial.Removed,
                problem = partial.Problems.Single().Code.ToString(),
                removedPaths = partial.RemovedPaths.Select(path => Path.GetRelativePath(box.StoreFolder, path)).Order(StringComparer.Ordinal).ToArray(),
                admxExistsAfterFirstAttempt = File.Exists(admxPath),
                retryRemoved = retry.Removed,
                retryRemovedPaths = retry.RemovedPaths.Select(path => Path.GetRelativePath(box.StoreFolder, path)).Order(StringComparer.Ordinal).ToArray(),
                admlExistsAfterRetry = File.Exists(lockedAdml),
            },
        };

        string repositoryRoot = FindRepositoryRoot();
        string artifactPath = Path.Combine(repositoryRoot, "artifacts", "template-store-recovery", "template-results.json");
        Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);
        File.WriteAllText(artifactPath, JsonSerializer.Serialize(artifact, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Assert.IsTrue(File.Exists(artifactPath));
    }

    private static Process StartWriter(string workerAssembly, TemplateStoreSandbox box, string barrier, string worker)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(workerAssembly)!,
        };
        start.ArgumentList.Add(workerAssembly);
        start.ArgumentList.Add(box.StoreFolder);
        start.ArgumentList.Add(box.SystemFolder);
        start.ArgumentList.Add(barrier);
        start.ArgumentList.Add(worker);
        start.ArgumentList.Add("30");
        return Process.Start(start) ?? throw new AssertFailedException("Could not start the template store worker process.");
    }

    private static void StopWriter(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }
}
