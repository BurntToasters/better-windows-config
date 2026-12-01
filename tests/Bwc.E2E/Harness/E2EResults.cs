using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bwc.E2E.Harness;

/// <summary>
/// Collects checks, notes, and known gaps from one test assembly and writes
/// artifacts/e2e/result-&lt;rid&gt;-&lt;flavor&gt;.json during cleanup.
/// A failed check captures only a live, verified window owned by its application session.
/// A check is a pass or fail claim. A note is information only. A known gap is a documented
/// difference from the classic Registry Editor oracle, tied to one parity work package. It never
/// counts as a pass and never fails the run.
/// </summary>
public static class E2EResults
{
    /// <summary>Work package ids a known gap may cite. The parity plan owns this list.</summary>
    public static readonly IReadOnlyList<string> KnownGapWorkPackages = ["E1", "E2", "RF1", "RF4", "RF8", "UF7"];

    private static readonly object Sync = new();
    private static readonly List<Check> Checks = [];
    private static readonly List<NoteEntry> Notes = [];
    private static readonly List<GapEntry> KnownGaps = [];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [ThreadStatic]
    private static AppSession? _currentSession;

    private static E2EConfig? _config;
    private static DateTime _startedUtc;

    public static AppSession? CurrentSession
    {
        get => _currentSession;
        set => _currentSession = value;
    }

    public static void Begin(E2EConfig config)
    {
        lock (Sync)
        {
            _config = config;
            _startedUtc = DateTime.UtcNow;
            Checks.Clear();
            Notes.Clear();
            KnownGaps.Clear();
        }
    }

    public static bool Record(string id, bool pass, string notes)
    {
        var finalNotes = notes;
        if (!pass)
        {
            AppSession? session = CurrentSession;
            try
            {
                if (!TryGetCaptureTarget(session, out _, out string unavailableReason))
                {
                    finalNotes = Append(notes, $"screenshot unavailable: {unavailableReason}");
                }
                else
                {
                    var screenshot = CaptureScreenshot(id, session!);
                    finalNotes = Append(notes, $"screenshot: {screenshot}");
                }
            }
            catch (Exception ex)
            {
                finalNotes = Append(notes, $"screenshot failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        lock (Sync)
        {
            Checks.Add(new Check(id, pass, finalNotes));
        }

        return pass;
    }

    /// <summary>
    /// Records information that is not a pass or fail claim, such as a value that was read for the
    /// record, a manual step that was not run, or a bookkeeping step that succeeded.
    /// </summary>
    public static void Note(string id, string text)
    {
        lock (Sync)
        {
            Notes.Add(new NoteEntry(id, text ?? string.Empty));
        }
    }

    /// <summary>
    /// Records a difference from the oracle that is known and bounded. The entry does not count as a
    /// pass and does not fail the run. <paramref name="workPackage"/> must be one of
    /// <see cref="KnownGapWorkPackages"/>.
    /// </summary>
    public static void KnownGap(string id, string workPackage, string expectedOracleBehavior, string observed)
    {
        if (!KnownGapWorkPackages.Contains(workPackage, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Known gap '{id}' cites work package '{workPackage}'. Use one of: {string.Join(", ", KnownGapWorkPackages)}.",
                nameof(workPackage));
        }

        lock (Sync)
        {
            KnownGaps.Add(new GapEntry(id, workPackage, expectedOracleBehavior ?? string.Empty, observed ?? string.Empty));
        }
    }

    /// <summary>
    /// Records a pass when the observed behavior matches the oracle, and a known gap otherwise.
    /// Use this where a known difference is expected, so a fixed product turns the entry into a pass.
    /// </summary>
    public static bool RecordOrKnownGap(
        string id,
        bool matchesOracle,
        string workPackage,
        string expectedOracleBehavior,
        string observed)
    {
        if (matchesOracle)
        {
            return Record(id, true, observed);
        }

        KnownGap(id, workPackage, expectedOracleBehavior, observed);
        return false;
    }

    /// <summary>
    /// Captures a verified, settled screen copy of a live window owned by <paramref name="session"/>.
    /// Throws before sampling the screen or creating a file when the session has no live owned target.
    /// </summary>
    public static string CaptureScreenshot(string id, AppSession session)
    {
        if (!TryGetCaptureTarget(session, out IntPtr target, out string unavailableReason))
        {
            throw new InvalidOperationException(unavailableReason);
        }

        var config = _config ?? throw new InvalidOperationException("E2EResults.Begin was not called.");
        Directory.CreateDirectory(config.ScreenshotsDir);

        var safeId = Sanitize(id);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        var path = Path.Combine(config.ScreenshotsDir, $"{safeId}-{stamp}.png");

        return WindowCapture.Save(target, path);
    }

    /// <summary>
    /// Resolves an app-owned capture target without sampling the screen. The foreground window is used only when it
    /// is owned by the session's verified main window; otherwise the main window is used.
    /// </summary>
    private static bool TryGetCaptureTarget(AppSession? session, out IntPtr target, out string unavailableReason)
    {
        target = IntPtr.Zero;
        if (session is null)
        {
            unavailableReason = "No current AppSession is available.";
            return false;
        }

        IntPtr main = session.MainHwnd;
        if (!IsLiveWindowOfProcess(main, session.ProcessId))
        {
            unavailableReason = "The AppSession main window is not live or no longer belongs to its process.";
            return false;
        }

        IntPtr foreground = Win32.GetForegroundWindow();
        if (IsOwnedWindowOfSession(foreground, main, session.ProcessId))
        {
            target = foreground;
            unavailableReason = string.Empty;
            return true;
        }

        target = main;
        unavailableReason = string.Empty;
        return true;
    }

    private static bool IsOwnedWindowOfSession(IntPtr hwnd, IntPtr main, int processId)
    {
        if (!IsLiveWindowOfProcess(hwnd, processId))
        {
            return false;
        }

        if (hwnd == main)
        {
            return true;
        }

        var visited = new HashSet<IntPtr>();
        IntPtr owner = Win32.GetWindow(hwnd, Win32.GvOwner);
        for (int depth = 0; owner != IntPtr.Zero && depth < 32 && visited.Add(owner); depth++)
        {
            if (owner == main)
            {
                return true;
            }

            if (!IsLiveWindowOfProcess(owner, processId))
            {
                return false;
            }

            owner = Win32.GetWindow(owner, Win32.GvOwner);
        }

        return false;
    }

    private static bool IsLiveWindowOfProcess(IntPtr hwnd, int processId) =>
        hwnd != IntPtr.Zero && processId > 0 && Win32.IsWindow(hwnd) && Win32.ProcessIdOf(hwnd) == (uint)processId;

    public static bool AllPassed()
    {
        lock (Sync)
        {
            return Checks.Count > 0 && Checks.All(c => c.Pass);
        }
    }

    public static IReadOnlyList<string> FailedChecks()
    {
        lock (Sync)
        {
            return Checks
                .Where(c => !c.Pass)
                .Select(c => $"{c.Id}: {c.Notes}")
                .ToArray();
        }
    }

    /// <summary>Number of checks recorded so far. Tests use this to scope a failure assertion to their own checks.</summary>
    public static int CheckCount
    {
        get
        {
            lock (Sync)
            {
                return Checks.Count;
            }
        }
    }

    /// <summary>Failed checks recorded after <paramref name="startIndex"/>.</summary>
    public static IReadOnlyList<string> FailedChecksSince(int startIndex)
    {
        lock (Sync)
        {
            if (startIndex < 0 || startIndex > Checks.Count)
            {
                startIndex = 0;
            }

            return Checks
                .Skip(startIndex)
                .Where(c => !c.Pass)
                .Select(c => $"{c.Id}: {c.Notes}")
                .ToArray();
        }
    }

    /// <summary>
    /// Writes the artifact. Safe to call once from assembly cleanup, including after test failures.
    /// </summary>
    public static void Finish()
    {
        E2EConfig config;
        Check[] snapshot;
        NoteEntry[] notes;
        GapEntry[] gaps;
        DateTime startedUtc;

        // Before the snapshot, so a recorder problem is one of the notes below.
        foreach (string problem in E2ETimings.Current.Problems())
        {
            Note("timings.problem", problem);
        }

        lock (Sync)
        {
            config = _config ?? throw new InvalidOperationException("E2EResults.Begin was not called.");
            snapshot = Checks.ToArray();
            notes = Notes.ToArray();
            gaps = KnownGaps.ToArray();
            startedUtc = _startedUtc;
        }

        var durationMs = (long)(DateTime.UtcNow - startedUtc).TotalMilliseconds;
        var payload = new
        {
            schema = 2,
            pass = snapshot.Length > 0 && snapshot.All(c => c.Pass),
            scope = config.IsFullRun ? "full" : "filtered",
            runId = config.RunId,
            rid = config.Rid,
            appRid = config.Rid,
            flavor = config.Flavor,
            publishDir = config.PublishDir,
            startedUtc = startedUtc.ToString("O", CultureInfo.InvariantCulture),
            durationMs,
            osDescription = RuntimeInformation.OSDescription,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            checks = snapshot.Select(c => new { id = c.Id, pass = c.Pass, notes = c.Notes }).ToArray(),
            notes = notes.Select(n => new { id = n.Id, text = n.Text }).ToArray(),
            knownGaps = gaps.Select(g => new
            {
                id = g.Id,
                workPackage = g.WorkPackage,
                expectedOracleBehavior = g.ExpectedOracleBehavior,
                observed = g.Observed,
            }).ToArray(),
        };

        Directory.CreateDirectory(config.ArtifactsDir);
        var json = ToResultJson(payload, E2ETimings.Current) + Environment.NewLine;
        foreach (string name in ResultFileNames(config))
        {
            File.WriteAllText(Path.Combine(config.ArtifactsDir, name), json);
        }
    }

    /// <summary>
    /// Serializes the result payload and adds the top-level <c>timings</c> object after its other fields. A recorder
    /// that cannot produce the object leaves it out and the rest of the artifact is unchanged.
    /// </summary>
    internal static string ToResultJson(object payload, E2ETimings timings)
    {
        JsonNode? timingsNode = timings.ToJson();
        if (timingsNode is null)
        {
            return JsonSerializer.Serialize(payload, JsonOptions);
        }

        JsonObject root = JsonSerializer.SerializeToNode(payload, JsonOptions)!.AsObject();
        root["timings"] = timingsNode;
        return root.ToJsonString(JsonOptions);
    }

    /// <summary>
    /// File names of the result artifact for one rid, flavor and run. The first name is the one scripts/test-e2e.js
    /// and scripts/test-all.js read, and every run overwrites it. The run-id copy keeps this run's evidence. The
    /// full-run copy is written only when the run has no user filter.
    /// </summary>
    public static IReadOnlyList<string> ResultFileNames(E2EConfig config)
    {
        string stem = $"result-{config.Rid}-{config.Flavor}";
        var names = new List<string> { $"{stem}.json", $"{stem}-{config.RunId}.json" };
        if (config.IsFullRun)
        {
            names.Add($"{stem}-full.json");
        }

        return names;
    }

    private static string Sanitize(string id)
    {
        var chars = id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray();
        var safe = new string(chars).Trim('-');
        return safe.Length == 0 ? "check" : safe;
    }

    private static string Append(string notes, string addition) =>
        string.IsNullOrWhiteSpace(notes) ? addition : $"{notes} {addition}";

    private sealed record Check(string Id, bool Pass, string Notes);

    private sealed record NoteEntry(string Id, string Text);

    private sealed record GapEntry(string Id, string WorkPackage, string ExpectedOracleBehavior, string Observed);
}
