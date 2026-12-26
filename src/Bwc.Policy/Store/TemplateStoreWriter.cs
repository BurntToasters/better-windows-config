using Bwc.Gpo.Store;
using Bwc.Policy.Admx;
using Bwc.Update;

namespace Bwc.Policy.Store;

/// <summary>
/// The only code that writes into the BWC import store (scripts/check-policy-writer.js). It never names the system
/// folder as a target: the system folder is passed only so a store root that is, contains or lies inside it is refused.
/// Folders are created with the protected ACL, every file is written to a temp file in its own folder and moved into
/// place, and a name is one safe segment that is re-checked here whatever the caller did. The store sits in the BWC data
/// root (its parent folder), which a standard user could pre-create: the data root, the store and the language folder are
/// created and checked together by <see cref="ProtectedDataRoot"/>, and a folder that fails is refused and named. The
/// cases are in docs/failure-modes/template-store.md, sections A, D, E, F and H.
/// </summary>
public sealed class TemplateStoreWriter
{
    private readonly ProtectedAcl acl;
    private readonly string systemFolder;
    private readonly string dataRoot;

    /// <summary>Creates a writer. Nothing is touched until a method is called.</summary>
    /// <param name="storeRoot">The import store folder (an absolute local path).</param>
    /// <param name="systemFolder">The system template folder. Only used to refuse a store root that overlaps it.</param>
    /// <param name="acl">The folder rules: ship rules in the ship build, current user rules in tests and E2E.</param>
    /// <exception cref="TemplateStoreException">The root is not usable (<see cref="TemplateStoreFailure.StoreRootForbidden"/>
    /// or <see cref="TemplateStoreFailure.StoreRootNotLocal"/>).</exception>
    public TemplateStoreWriter(string storeRoot, string systemFolder, ProtectedAcl acl)
    {
        ArgumentNullException.ThrowIfNull(acl);
        this.acl = acl;
        var root = TemplateStoreChecks.Normalize(storeRoot)
            ?? throw TemplateStoreException.Refused(TemplateStoreFailure.StoreRootForbidden, "Open", storeRoot ?? string.Empty, "the store folder is not an absolute path");
        var system = TemplateStoreChecks.Normalize(systemFolder)
            ?? throw TemplateStoreException.Refused(TemplateStoreFailure.StoreRootForbidden, "Open", systemFolder ?? string.Empty, "the system folder is not an absolute path");
        if (TemplateStoreChecks.IsNotLocal(root))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.StoreRootNotLocal, "Open", root, "the store folder is on a network path");
        }

        if (Path.GetPathRoot(root)?.Length == root.Length)
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.StoreRootForbidden, "Open", root, "the store folder is a drive root");
        }

        if (TemplateStoreChecks.IsSame(root, system) || TemplateStoreChecks.IsUnder(system, root) || TemplateStoreChecks.IsUnder(root, system))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.StoreRootForbidden, "Open", root, "the store folder overlaps the system folder");
        }

        StoreRoot = root;
        dataRoot = TemplateStoreChecks.DataRootOf(root)!;
        this.systemFolder = system;
    }

    /// <summary>The full path of the store folder.</summary>
    public string StoreRoot { get; }

    /// <summary>Creates the store folder with the protected ACL when it is missing, then checks it.</summary>
    /// <remarks>
    /// An import creates the store with its first write. The tests use this call to start with an empty store.
    /// </remarks>
    /// <exception cref="TemplateStoreException">The store cannot be created or is not acceptable.</exception>
    public void EnsureStore()
    {
        ProtectedFolderProblem? existingProblem = ProtectedDataRoot.Verify(dataRoot, StoreRoot, acl);
        if (existingProblem is not null && existingProblem.Status != ProtectedFolderStatus.Missing)
        {
            throw Refusal(existingProblem);
        }

        using (TemplateStoreSynchronization.Acquire(StoreRoot, acl))
        {
            EnsureFolder(StoreRoot);
        }
    }

    /// <summary>
    /// Writes a template: the ADML into its language folder first, then the ADMX. If the ADMX write fails, the ADML
    /// returns to its previous bytes or is removed when this call created it.
    /// </summary>
    /// <param name="admxFileName">The ADMX file name (a safe segment ending in <c>.admx</c>).</param>
    /// <param name="admx">The ADMX bytes.</param>
    /// <param name="culture">The language folder name for the ADML (a safe segment).</param>
    /// <param name="adml">The ADML bytes.</param>
    /// <remarks>
    /// An import uses <see cref="WriteTemplateForImport"/>, which does the same and returns what is needed to undo it. The
    /// tests use this call for one language.
    /// </remarks>
    /// <exception cref="TemplateStoreException">A write or rollback failure; recovery errors identify their path.</exception>
    public void WriteTemplate(string admxFileName, byte[] admx, string culture, byte[] adml)
    {
        using (TemplateStoreSynchronization.Acquire(StoreRoot, acl))
        {
            _ = WriteTemplateCore(admxFileName, admx, [new TemplateLanguageFile(culture, adml)]);
        }
    }

    internal TemplateStoreWriteReceipt WriteTemplateForImport(string admxFileName, byte[] admx, IReadOnlyList<TemplateLanguageFile> languages)
    {
        using (TemplateStoreSynchronization.Acquire(StoreRoot, acl))
        {
            return WriteTemplateCore(admxFileName, admx, languages);
        }
    }

    internal void RollbackTemplate(TemplateStoreWriteReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        using (TemplateStoreSynchronization.Acquire(StoreRoot, acl))
        {
            var failures = new List<TemplateStoreException>();
            RestoreFile(receipt.Admx, failures);
            RestoreFiles(receipt.Admls, failures);
            if (failures.Count > 0)
            {
                throw failures[0].WithRecoveryFailures(failures.Skip(1));
            }
        }
    }

    private TemplateStoreWriteReceipt WriteTemplateCore(string admxFileName, byte[] admx, IReadOnlyList<TemplateLanguageFile> languages)
    {
        ArgumentNullException.ThrowIfNull(admx);
        RequireAdmxName(admxFileName);
        foreach (var language in languages)
        {
            ArgumentNullException.ThrowIfNull(language.Bytes);
            RequireSegment(language.Culture, "culture");
        }

        EnsureFolder(StoreRoot);
        var admxPath = Path.Combine(StoreRoot, admxFileName);
        var before = new TemplateStoreFileState(admxPath, ReadExistingFile(admxPath));
        var admls = new List<TemplateStoreFileState>();
        try
        {
            foreach (var language in languages)
            {
                var folder = Path.Combine(StoreRoot, language.Culture);
                EnsureFolder(folder);
                var name = TemplateFileNames.AdmlNameOf(admxFileName);
                var path = Path.Combine(folder, name);
                var previous = ReadExistingFile(path);
                WriteFile(folder, name, language.Bytes);
                admls.Add(new TemplateStoreFileState(path, previous));
            }

            WriteFile(StoreRoot, admxFileName, admx);
        }
        catch (TemplateStoreException failure)
        {
            var rollbackFailures = new List<TemplateStoreException>();
            if (before.Previous is not null && !File.Exists(admxPath))
            {
                RestoreFile(before, rollbackFailures);
            }

            RestoreFiles(admls, rollbackFailures);
            throw rollbackFailures.Count == 0
                ? failure
                : failure.WithRecoveryFailures(rollbackFailures);
        }

        return new TemplateStoreWriteReceipt(before, admls);
    }

    private byte[]? ReadExistingFile(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        RequireDirectChild(path);
        if (TemplateStoreChecks.IsReparsePoint(path))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.ReparsePoint, "Read", path, "the target is a reparse point");
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > AdmxLimits.MaxFileBytes)
            {
                throw TemplateStoreException.Refused(
                    TemplateStoreFailure.Io,
                    "Read",
                    path,
                    "the existing template file exceeds the ADMX/ADML size limit");
            }

            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (TemplateStoreException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TemplateStoreException.FromIo("Read", path, e);
        }
    }

    private void RestoreFiles(IReadOnlyList<TemplateStoreFileState> files, List<TemplateStoreException> failures)
    {
        foreach (var file in files)
        {
            RestoreFile(file, failures);
        }
    }

    private void RestoreFile(TemplateStoreFileState file, List<TemplateStoreException> failures)
    {
        var (path, previous) = file;
        try
        {
            RequireDirectChild(path);
            var folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder))
            {
                CheckFolder(folder);
            }
            else if (previous is not null)
            {
                EnsureFolder(folder);
            }

            if (previous is null)
            {
                DeleteIfPresent(path, []);
            }
            else
            {
                WriteFile(folder, Path.GetFileName(path), previous);
            }
        }
        catch (TemplateStoreException e)
        {
            failures.Add(e);
        }
    }

    /// <summary>
    /// Removes a template: the ADMX first, so the template leaves the set, then its ADML from every language folder
    /// directly under the store. A language folder that is a reparse point is skipped.
    /// </summary>
    /// <param name="admxFileName">The ADMX file name.</param>
    /// <returns>The paths that were deleted.</returns>
    /// <exception cref="TemplateStoreException">A delete failed. The ADMX is gone if only an ADML delete failed.</exception>
    public IReadOnlyList<string> RemoveTemplate(string admxFileName)
    {
        using (TemplateStoreSynchronization.Acquire(StoreRoot, acl))
        {
            return RemoveTemplateCore(admxFileName);
        }
    }

    private IReadOnlyList<string> RemoveTemplateCore(string admxFileName)
    {
        RequireAdmxName(admxFileName);
        var removed = new List<string>();
        var problem = ProtectedDataRoot.Verify(dataRoot, StoreRoot, acl);
        if (problem?.Status == ProtectedFolderStatus.Missing)
        {
            return removed;
        }

        if (problem is not null)
        {
            throw Refusal(problem);
        }

        DeleteIfPresent(Path.Combine(StoreRoot, admxFileName), removed);
        TemplateStoreException? failure = null;
        List<string> languageFolders;
        try
        {
            languageFolders = EnumerateLanguageFolders();
        }
        catch (TemplateStoreException e)
        {
            throw e.WithPartialPaths(removed);
        }

        foreach (var folder in languageFolders)
        {
            try
            {
                CheckFolder(folder);
                DeleteIfPresent(Path.Combine(folder, TemplateFileNames.AdmlNameOf(admxFileName)), removed);
            }
            catch (TemplateStoreException e)
            {
                failure ??= e;
            }
        }

        return failure is null ? removed : throw failure.WithPartialPaths(removed);
    }

    private List<string> EnumerateLanguageFolders()
    {
        var folders = new List<string>();
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(StoreRoot))
            {
                if (!TemplateStoreChecks.IsReparsePoint(folder))
                {
                    folders.Add(folder);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TemplateStoreException.FromIo("Enumerate", StoreRoot, e);
        }

        return folders;
    }

    private void DeleteIfPresent(string path, List<string> removed)
    {
        RequireDirectChild(path);
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            if (TemplateStoreChecks.IsReparsePoint(path))
            {
                throw TemplateStoreException.Refused(TemplateStoreFailure.ReparsePoint, "Delete", path, "the file is a reparse point");
            }

            File.Delete(path);
            removed.Add(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TemplateStoreException.FromIo("Delete", path, e);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    private void EnsureFolder(string folder)
    {
        ProtectedFolderProblem? problem;
        try
        {
            problem = ProtectedDataRoot.Ensure(dataRoot, folder, acl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw TemplateStoreException.FromIo("Create", folder, e);
        }

        if (problem is not null)
        {
            throw Refusal(problem);
        }
    }

    private void CheckFolder(string folder)
    {
        var problem = ProtectedDataRoot.Verify(dataRoot, folder, acl);
        if (problem is not null)
        {
            throw Refusal(problem);
        }
    }

    private static TemplateStoreException Refusal(ProtectedFolderProblem problem)
    {
        if (problem.Error is not null)
        {
            return TemplateStoreException.FromIo("Create", problem.Folder, problem.Error);
        }

        if (problem.Status == ProtectedFolderStatus.OwnerRejected)
        {
            // The same reason and Win32 code that creating a folder with an owner the token cannot hold reports (A9, 1307).
            return new TemplateStoreException(
                TemplateStoreFailure.OwnerNotAllowed, "Check", problem.Folder, 1307, $"Check of '{problem.Folder}' refused: {problem.Describe()}.");
        }

        var reason = problem.Status switch
        {
            ProtectedFolderStatus.NotADirectory => TemplateStoreFailure.NotADirectory,
            ProtectedFolderStatus.ReparsePoint => TemplateStoreFailure.ReparsePoint,
            ProtectedFolderStatus.AclRejected => TemplateStoreFailure.StoreAclRejected,
            _ => TemplateStoreFailure.Io,
        };
        return TemplateStoreException.Refused(reason, "Check", problem.Folder, problem.Describe());
    }

    private void WriteFile(string folder, string name, byte[] data)
    {
        var target = Path.Combine(folder, name);
        RequireDirectChild(target);
        CheckFolder(folder);
        if (Directory.Exists(target))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.Io, "Write", target, "the target is a folder");
        }

        var exists = File.Exists(target);
        if (exists && TemplateStoreChecks.IsReparsePoint(target))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.ReparsePoint, "Write", target, "the target is a reparse point");
        }

        var temp = Path.Combine(folder, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var operation = "Write";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            operation = exists ? "Replace" : "Move";
            if (exists)
            {
                File.Replace(temp, target, null, ignoreMetadataErrors: false);
            }
            else
            {
                File.Move(temp, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw TemplateStoreException.FromIo(operation, target, e);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void RequireAdmxName(string name)
    {
        if (!TemplateFileNames.IsSafeAdmxFileName(name))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.UnsafeName, "Name", name ?? string.Empty, "the file name is not one safe .admx name");
        }
    }

    private static void RequireSegment(string name, string what)
    {
        if (!TemplateFileNames.IsSafeSegment(name))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.UnsafeName, "Name", name ?? string.Empty, "the " + what + " name is not one safe segment");
        }
    }

    private void RequireDirectChild(string path)
    {
        var full = TemplateStoreChecks.Normalize(path);
        var parent = full is null ? null : Path.GetDirectoryName(full);
        var grand = parent is null ? null : Path.GetDirectoryName(parent);
        var ok = parent is not null
            && (TemplateStoreChecks.IsSame(parent, StoreRoot) || (grand is not null && TemplateStoreChecks.IsSame(grand, StoreRoot)));
        if (!ok || TemplateStoreChecks.IsSame(StoreRoot, systemFolder) || TemplateStoreChecks.IsUnder(systemFolder, full!))
        {
            throw TemplateStoreException.Refused(TemplateStoreFailure.UnsafeName, "Name", path, "the path is not directly in the store or one of its language folders");
        }
    }
}
