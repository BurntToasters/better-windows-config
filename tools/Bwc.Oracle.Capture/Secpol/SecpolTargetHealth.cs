// Target health failure cases considered before implementation:
// - A crashed console stays alive with visible windows while Windows collects it, so Process.HasExited is false; a bounded WM_NULL probe decides.
// - A WM_NULL probe without SMTO_ABORTIFHUNG blocks on a hung UI thread; every probe is bounded and aborts when Windows marks the target hung.
// - A busy console can miss one probe and answer the next; a target that answers again is not lost, and a deadline overrun while it answers stays a plain timeout.
// - A not-responding target gets a bounded wait for exit, then is reported as not-responding; the wait never extends the run past its bound.
// - A process handle cannot be opened by an unelevated reader of an elevated console; the exit code is then unknown with the Win32 reason, never a failure of the run.
// - Without a handle, exit is read from process existence and the window, and says so; an invalid window of a live process is not-responding, not exited.
// - An exit code is an NTSTATUS for a crash; report it as hex and report a still-active process as having none.
// - A dump name must not expand the user profile; record the literal %LOCALAPPDATA% form and null when no dump exists for that exact exe name and pid.
// - Assessing the loss must never throw or hide the original failure; an assessment error leaves the original error to propagate.
// - After a loss no further read may reach the target: the guard rethrows the loss before running any later read, so no misleading path failure follows.
// - A provider can swallow a COM failure and return an unknown value; the swallowed failure is reported so the target is still checked once.
// - The operation record must add no cross-process call and no allocation per read beyond a struct copy; it is thread-bound and a no-op when none is installed.
// - The ring is bounded; an in-progress operation and its last deadline-check label identify the exact call that was running.
// - A read family can be skipped by the operator; skipped families must be named in the artifact and never imply completeness.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Oracle.Capture.Secpol;

internal enum SecpolReadFamily
{
    Tree,
    ViewWalk,
    ListHeadersRows,
    CellValues,
    NativeListCount,
    ControlText,
    FrameCommands,
}

internal static class SecpolReadFamilies
{
    internal static string Name(SecpolReadFamily family) => family switch
    {
        SecpolReadFamily.Tree => "tree",
        SecpolReadFamily.ViewWalk => "view-walk",
        SecpolReadFamily.ListHeadersRows => "list-headers-rows",
        SecpolReadFamily.CellValues => "cell-values",
        SecpolReadFamily.NativeListCount => "native-list-count",
        SecpolReadFamily.ControlText => "control-text",
        _ => "frame-commands",
    };

    internal static bool TryParse(string name, out SecpolReadFamily family)
    {
        foreach (SecpolReadFamily candidate in Enum.GetValues<SecpolReadFamily>())
        {
            if (string.Equals(Name(candidate), name, StringComparison.Ordinal))
            {
                family = candidate;
                return true;
            }
        }
        family = default;
        return false;
    }

    internal static bool CanSkip(SecpolReadFamily family) => family is not (SecpolReadFamily.Tree or SecpolReadFamily.ViewWalk);
}

internal sealed class SecpolReadSkip
{
    internal const string Reason = "skipped by operator";
    internal static readonly SecpolReadSkip None = new([], []);

    private readonly HashSet<SecpolReadFamily> all;

    private SecpolReadSkip(IReadOnlyList<SecpolReadFamily> requested, IReadOnlyList<SecpolReadFamily> implied)
    {
        Requested = requested;
        Implied = implied;
        all = [.. requested, .. implied];
    }

    internal IReadOnlyList<SecpolReadFamily> Requested { get; }

    internal IReadOnlyList<SecpolReadFamily> Implied { get; }

    internal bool Any => all.Count > 0;

    internal bool Contains(SecpolReadFamily family) => all.Contains(family);

    internal JsonArray ToJson()
    {
        var result = new JsonArray();
        foreach (SecpolReadFamily family in Requested)
            result.Add(new JsonObject { ["family"] = SecpolReadFamilies.Name(family), ["reason"] = Reason, ["implied"] = false });
        foreach (SecpolReadFamily family in Implied)
            result.Add(new JsonObject
            {
                ["family"] = SecpolReadFamilies.Name(family),
                ["reason"] = Reason,
                ["implied"] = true,
                ["impliedBy"] = SecpolReadFamilies.Name(SecpolReadFamily.ListHeadersRows),
            });
        return result;
    }

    internal static bool TryParse(string? list, out SecpolReadSkip skip, out string error)
    {
        skip = None;
        error = string.Empty;
        string skippable = string.Join(", ", Enum.GetValues<SecpolReadFamily>().Where(SecpolReadFamilies.CanSkip).Select(SecpolReadFamilies.Name));
        if (string.IsNullOrEmpty(list))
        {
            error = $"--skip needs at least one read family: {skippable}";
            return false;
        }

        var requested = new List<SecpolReadFamily>();
        foreach (string name in list.Split(','))
        {
            if (name.Length == 0)
            {
                error = $"--skip contains an empty family name; skippable families: {skippable}";
                return false;
            }
            if (!SecpolReadFamilies.TryParse(name, out SecpolReadFamily family))
            {
                error = $"--skip names the unknown family '{name}'; skippable families: {skippable}";
                return false;
            }
            if (!SecpolReadFamilies.CanSkip(family))
            {
                error = $"--skip cannot skip '{name}': the console tree and the visible view walk are what the inventory reads; skippable families: {skippable}";
                return false;
            }
            if (requested.Contains(family))
            {
                error = $"--skip names the family '{name}' more than once";
                return false;
            }
            requested.Add(family);
        }

        var implied = new List<SecpolReadFamily>();
        if (requested.Contains(SecpolReadFamily.ListHeadersRows))
        {
            foreach (SecpolReadFamily dependent in new[] { SecpolReadFamily.CellValues, SecpolReadFamily.NativeListCount })
                if (!requested.Contains(dependent)) implied.Add(dependent);
        }
        skip = new SecpolReadSkip(requested, implied);
        return true;
    }
}

internal readonly record struct SecpolOperation(
    SecpolReadFamily Family,
    string What,
    string? Detail,
    int Index,
    string? Node,
    long Ticks,
    string? LastCheck);

// Records which read is in progress and the last few before it, in memory only. Static helpers record into the log installed on
// their thread, so code that runs without one (the Properties flows) records nothing.
internal sealed class SecpolOperationLog
{
    internal const int RingSize = 16;

    [ThreadStatic]
    private static SecpolOperationLog? active;

    private readonly long origin = Stopwatch.GetTimestamp();
    private readonly SecpolOperation[] ring = new SecpolOperation[RingSize];
    private int ringCount;
    private int ringNext;
    private bool hasCurrent;
    private SecpolOperation current;
    private string? node;
    private SecpolReadFamily? familyOverride;
    private Exception? swallowed;

    internal IDisposable Install()
    {
        SecpolOperationLog? previous = active;
        active = this;
        return new Scope(previous);
    }

    internal static void Begin(SecpolReadFamily family, string what, string? detail = null, int index = -1) =>
        active?.Record(family, what, detail, index);

    internal static void Step(string label) => active?.RecordStep(label);

    // Reads made by shared helpers on behalf of one family (the selection checks around a command observation) belong to that family.
    internal static IDisposable Family(SecpolReadFamily family)
    {
        SecpolOperationLog? log = active;
        SecpolReadFamily? previous = log?.familyOverride;
        if (log is not null) log.familyOverride = family;
        return new FamilyScope(log, previous);
    }

    internal static void SetNode(string? label)
    {
        if (active is { } log) log.node = label;
    }

    internal static void ReportSwallowed(Exception error)
    {
        if (active is { } log) log.swallowed ??= error;
    }

    internal Exception? TakeSwallowed()
    {
        Exception? result = swallowed;
        swallowed = null;
        return result;
    }

    private void Record(SecpolReadFamily family, string what, string? detail, int index)
    {
        if (hasCurrent)
        {
            ring[ringNext] = current;
            ringNext = (ringNext + 1) % RingSize;
            if (ringCount < RingSize) ringCount++;
        }
        current = new SecpolOperation(familyOverride ?? family, what, detail, index, node, Stopwatch.GetTimestamp(), null);
        hasCurrent = true;
    }

    private void RecordStep(string label)
    {
        if (hasCurrent) current = current with { LastCheck = label };
    }

    internal SecpolOperationSnapshot Snapshot()
    {
        var recent = new JsonArray();
        int start = ringCount < RingSize ? 0 : ringNext;
        for (int i = 0; i < ringCount; i++) recent.Add(Describe(ring[(start + i) % RingSize]));
        return new SecpolOperationSnapshot(
            hasCurrent ? Describe(current) : null,
            hasCurrent ? SecpolReadFamilies.Name(current.Family) : null,
            hasCurrent ? current.Node : node,
            recent);
    }

    private JsonObject Describe(SecpolOperation operation)
    {
        string label = operation.What;
        if (operation.Detail is not null) label += " (" + operation.Detail + ")";
        if (operation.Index >= 0) label += " " + operation.Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new JsonObject
        {
            ["label"] = label,
            ["family"] = SecpolReadFamilies.Name(operation.Family),
            ["node"] = operation.Node,
            ["offsetMilliseconds"] = Math.Round(Stopwatch.GetElapsedTime(origin, operation.Ticks).TotalMilliseconds, 1),
            ["lastCheck"] = operation.LastCheck,
        };
    }

    private sealed class Scope(SecpolOperationLog? previous) : IDisposable
    {
        public void Dispose() => active = previous;
    }

    private sealed class FamilyScope(SecpolOperationLog? log, SecpolReadFamily? previous) : IDisposable
    {
        public void Dispose()
        {
            if (log is not null) log.familyOverride = previous;
        }
    }
}

internal sealed record SecpolOperationSnapshot(JsonObject? InProgress, string? Family, string? Node, JsonArray Recent);

internal sealed record SecpolTargetReading(string Status, uint? ExitCode, string? ExitCodeUnknownReason, string Detail, double WaitedMilliseconds);

internal sealed class SecpolTargetLoss
{
    internal required string Status { get; init; }
    internal required uint? ExitCode { get; init; }
    internal required string? ExitCodeUnknownReason { get; init; }
    internal required string Detail { get; init; }
    internal required SecpolOperationSnapshot Operation { get; init; }
    internal required Exception TriggeringError { get; init; }
    internal required string? CrashDump { get; init; }
    internal required double WaitedMilliseconds { get; init; }
    internal required bool HandleHeld { get; init; }
    internal required string? HandleFailure { get; init; }

    internal string ExitCodeHex => ExitCode is { } code ? "0x" + code.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : "unknown";

    internal string Phrase => Status == "exited" ? "exited" : "stopped responding";

    internal string During => Operation.InProgress is { } operation
        ? $"{operation["family"]?.GetValue<string>()} read '{operation["label"]?.GetValue<string>()}'"
        + (Operation.Node is null ? string.Empty : $" at node '{Operation.Node}'")
        : "an unrecorded read";

    internal JsonObject ToJson() => new()
    {
        ["status"] = Status,
        ["exitCode"] = ExitCode is null ? null : ExitCodeHex,
        ["exitCodeUnknownReason"] = ExitCodeUnknownReason,
        ["detail"] = Detail,
        ["operationInProgress"] = Operation.InProgress?.DeepClone(),
        ["family"] = Operation.Family,
        ["node"] = Operation.Node,
        ["recentOperations"] = Operation.Recent.DeepClone(),
        ["triggeringError"] = new JsonObject
        {
            ["type"] = TriggeringError.GetType().Name,
            ["message"] = TriggeringError.Message.Length > 500 ? TriggeringError.Message[..500] : TriggeringError.Message,
        },
        ["crashDump"] = CrashDump,
        ["waitedMilliseconds"] = Math.Round(WaitedMilliseconds, 1),
        ["processHandleHeld"] = HandleHeld,
        ["processHandleFailure"] = HandleFailure,
    };
}

internal sealed class SecpolTargetLostException(SecpolTargetLoss loss, Exception? inner)
    : Exception($"the target process {loss.Phrase} during {loss.During}", inner)
{
    internal SecpolTargetLoss Loss { get; } = loss;
}

internal sealed class SecpolTargetHealth : IDisposable
{
    private const uint WmNull = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0;
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultExitWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromMilliseconds(250);

    private readonly int processId;
    private readonly IntPtr window;
    private readonly string imageName;
    private readonly TimeSpan exitWait;
    private readonly SafeProcessHandle? handle;
    private SecpolTargetReading? exited;

    internal SecpolTargetHealth(int processId, IntPtr window, string imageName, TimeSpan? exitWait = null)
    {
        this.processId = processId;
        this.window = window;
        this.imageName = imageName;
        this.exitWait = exitWait ?? DefaultExitWait;
        SafeProcessHandle opened = OpenProcess(ProcessQueryLimitedInformation | Synchronize, false, (uint)processId);
        if (opened.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            HandleFailure = $"OpenProcess failed with win32 error {error}: {new Win32Exception(error).Message}";
            opened.Dispose();
        }
        else
        {
            handle = opened;
        }
    }

    internal bool HandleHeld => handle is not null;

    internal string? HandleFailure { get; }

    public void Dispose() => handle?.Dispose();

    internal SecpolTargetReading Classify()
    {
        var clock = Stopwatch.StartNew();
        if (exited is not null) return exited;
        if (TryReadExit(0, out SecpolTargetReading? gone)) return Finish(gone, clock);
        if (Probe(DefaultProbeTimeout)) return new("responding", null, null, "the target window answered WM_NULL", clock.Elapsed.TotalMilliseconds);

        while (clock.Elapsed < exitWait)
        {
            if (TryReadExit((int)RecheckInterval.TotalMilliseconds, out gone)) return Finish(gone, clock);
            if (Probe(RecheckInterval)) return new("responding", null, null, "the target window answered WM_NULL again after a missed probe", clock.Elapsed.TotalMilliseconds);
        }
        return new("not-responding", null, "the process is still running", $"the target window did not answer WM_NULL (SMTO_ABORTIFHUNG) and the process did not exit within {exitWait.TotalSeconds:0.#} seconds", clock.Elapsed.TotalMilliseconds);
    }

    internal string? FindCrashDump()
    {
        try
        {
            string file = $"{imageName}.{processId}.dmp";
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps", file);
            return File.Exists(path) ? "%LOCALAPPDATA%\\CrashDumps\\" + file : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private SecpolTargetReading Finish(SecpolTargetReading reading, Stopwatch clock)
    {
        exited = reading with { WaitedMilliseconds = clock.Elapsed.TotalMilliseconds };
        return exited;
    }

    private bool Probe(TimeSpan timeout) =>
        Win32.SendMessageTimeoutW(window, WmNull, IntPtr.Zero, IntPtr.Zero, Msg.SMTO_ABORTIFHUNG, (uint)timeout.TotalMilliseconds, out _);

    private bool TryReadExit(int waitMilliseconds, out SecpolTargetReading reading)
    {
        reading = null!;
        if (handle is not null)
        {
            if (WaitForSingleObject(handle, (uint)waitMilliseconds) != WaitObject0) return false;
            if (GetExitCodeProcess(handle, out uint code))
            {
                reading = new("exited", code, null, "the process handle is signaled", 0);
                return true;
            }
            int error = Marshal.GetLastWin32Error();
            reading = new("exited", null, $"GetExitCodeProcess failed with win32 error {error}", "the process handle is signaled", 0);
            return true;
        }

        if (waitMilliseconds > 0) Thread.Sleep(waitMilliseconds);
        if (ProcessExists()) return false;
        reading = new("exited", null, HandleFailure + "; the process no longer exists", "the process no longer exists and no handle was held", 0);
        return true;
    }

    private bool ProcessExists()
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out uint exitCode);
}

// Runs reads against a held target: a failed read is followed by one health check, and a lost target stops every later read.
internal sealed class SecpolTargetGuard(SecpolTargetHealth health, SecpolOperationLog log)
{
    internal SecpolTargetLoss? Loss { get; private set; }

    internal SecpolTargetHealth Health { get; } = health;

    internal T Run<T>(Func<T> read)
    {
        if (Loss is not null) throw new SecpolTargetLostException(Loss, null);
        T result;
        try
        {
            result = read();
        }
        catch (Exception error) when (error is not SecpolTargetLostException)
        {
            if (Assess(error) is { } lost) throw new SecpolTargetLostException(lost, error);
            throw;
        }

        if (log.TakeSwallowed() is { } swallowed && Assess(swallowed) is { } swallowedLoss)
            throw new SecpolTargetLostException(swallowedLoss, swallowed);
        return result;
    }

    // Returns the loss when the target is gone or stays unresponsive; null when it answers.
    internal SecpolTargetLoss? Assess(Exception cause)
    {
        if (Loss is not null) return Loss;
        try
        {
            SecpolOperationSnapshot snapshot = log.Snapshot();
            SecpolTargetReading reading = Health.Classify();
            if (reading.Status == "responding") return null;
            Loss = new SecpolTargetLoss
            {
                Status = reading.Status,
                ExitCode = reading.ExitCode,
                ExitCodeUnknownReason = reading.ExitCodeUnknownReason,
                Detail = reading.Detail,
                Operation = snapshot,
                TriggeringError = cause,
                CrashDump = Health.FindCrashDump(),
                WaitedMilliseconds = reading.WaitedMilliseconds,
                HandleHeld = Health.HandleHeld,
                HandleFailure = Health.HandleFailure,
            };
            return Loss;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
