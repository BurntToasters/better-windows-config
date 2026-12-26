using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Gpedit.Matrix;

// Puts the machine into a known start state before a case: GroupPolicy holds exactly the case's start files, the MMC state is gone and the
// four BWC-Oracle keys do not exist. Only paths the session already backed up are touched, and a reparse point is never followed.
internal static class CaseReset
{
    internal static void Reset(GpeditPaths paths, StartState start, CancellationToken token)
    {
        if (paths.Sandbox)
        {
            throw new InvalidOperationException("the matrix never runs against the sandbox paths");
        }

        Apply(paths, start, token);
    }

    // The reset itself. The self test calls it with the sandbox paths. It never overlaps a restore, and a cancelled session stops
    // between two steps, so the control handler does not wait for the whole reset.
    internal static void Apply(GpeditPaths paths, StartState start, CancellationToken token) =>
        GpeditRestorer.ChangeLive(paths, token, () => ApplyLocked(paths, start, token));

    private static void ApplyLocked(GpeditPaths paths, StartState start, CancellationToken token)
    {
        string root = paths.GroupPolicyDir;
        if (!string.Equals(Path.GetFileName(root), "GroupPolicy", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"refused: {root} is not a GroupPolicy folder");
        }

        if (Directory.Exists(root))
        {
            var info = new DirectoryInfo(root);
            FileOps.RefuseReparse(info);
            foreach (FileSystemInfo child in info.EnumerateFileSystemInfos().ToList())
            {
                token.ThrowIfCancellationRequested();
                if (child is DirectoryInfo sub)
                {
                    FileOps.DeleteTree(sub.FullName);
                }
                else
                {
                    FileOps.DeleteFile(child.FullName);
                }
            }
        }
        else
        {
            Directory.CreateDirectory(root);
        }

        foreach (StartFile file in start.Files)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.GetFullPath(Path.Combine(root, file.Name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"refused: start file {file.Name} leaves the GroupPolicy folder");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            FileOps.Retry(() => File.WriteAllBytes(target, file.Bytes));
        }

        token.ThrowIfCancellationRequested();
        if (Directory.Exists(paths.MmcStatePath))
        {
            FileOps.DeleteTree(paths.MmcStatePath);
        }
        else
        {
            FileOps.DeleteFile(paths.MmcStatePath);
        }

        foreach (RegistryTarget target in paths.RegistryTargets)
        {
            GpeditRegistry.Delete(target);
        }

        Verify(paths, start);
    }

    // The folder holds the start files byte for byte and nothing else; the state and the keys are gone.
    internal static void Verify(GpeditPaths paths, StartState start)
    {
        var expected = start.Files.ToDictionary(f => f.Name, f => f.Bytes, StringComparer.OrdinalIgnoreCase);
        var actual = new List<string>();
        if (Directory.Exists(paths.GroupPolicyDir))
        {
            actual.AddRange(Directory.EnumerateFiles(paths.GroupPolicyDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(paths.GroupPolicyDir, f)));
        }

        foreach (string name in actual)
        {
            if (!expected.TryGetValue(name, out byte[]? bytes))
            {
                throw new InvalidOperationException($"reset failed: {name} is still in the GroupPolicy folder");
            }

            if (!File.ReadAllBytes(Path.Combine(paths.GroupPolicyDir, name)).AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidOperationException($"reset failed: {name} does not hold the start bytes");
            }
        }

        foreach (string name in expected.Keys.Where(n => !actual.Contains(n, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"reset failed: start file {name} is missing");
        }

        if (Directory.Exists(paths.MmcStatePath) || File.Exists(paths.MmcStatePath))
        {
            throw new InvalidOperationException("reset failed: the MMC state is still there");
        }

        foreach (RegistryTarget target in paths.RegistryTargets.Where(GpeditRegistry.Exists))
        {
            throw new InvalidOperationException($"reset failed: {target.Display} still exists");
        }
    }
}

// Closes the mmc.exe processes that this session started, so a case that died half way cannot leave a console
// behind for the next one. Only the processes in the session manifest are candidates, and each must still match
// its record by pid, name and start time.
internal static class StrayMmc
{
    // Whether a live process may be closed: the recorded mmc.exe itself, with the same pid and start time (not a reused pid).
    internal static bool MayClose(StartedProcess recorded, string liveName, long liveStartUtcTicks) =>
        IsMmc(recorded) && StartedProcessCloser.IsSame(recorded, liveName, liveStartUtcTicks);

    private static bool IsMmc(StartedProcess recorded) => string.Equals(recorded.Name, "mmc", StringComparison.OrdinalIgnoreCase);

    // Returns how many processes were closed. An entry with no usable id refuses the whole close before any process is looked up.
    internal static int Close(GpeditContext ctx)
    {
        List<StartedProcess> recorded = ctx.StartedProcesses.ToList();
        if (recorded.Any(entry => !StartedProcessCloser.IsUsable(entry)))
        {
            throw new InvalidOperationException("refused: the session manifest holds an mmc.exe with no usable pid or start time, so no process was closed.");
        }

        int closed = 0;
        foreach (StartedProcess entry in recorded.Where(IsMmc))
        {
            try
            {
                if (StartedProcessCloser.Close(entry, TimeSpan.FromSeconds(3), _ => { }) == CloseOutcome.Closed)
                {
                    closed++;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // The process ended by itself or cannot be inspected; the next case's start check will say if one is left.
            }
        }

        return closed;
    }
}
