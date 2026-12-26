using System.Globalization;
using System.Text.Json;

namespace Bwc.E2E.Harness;

/// <summary>
/// Judges how an application process ended, and keeps the evidence of each end. An exit code of 0xC0000000 or above
/// (read as unsigned) is a crash. A process that had already exited before the harness asked it to close is a problem
/// too, unless the test ended it on purpose. An expected end records nothing. A process that the harness had to kill,
/// because it did not close, is a failed check of its own. Each ended session writes one small JSON
/// file to artifacts/e2e/exits/&lt;runId&gt;, and a failed session also copies its product logs beside it.
/// </summary>
internal static class SessionExit
{
    /// <summary>The first NTSTATUS error code. An exit code at or above it is a crash, read as unsigned.</summary>
    internal const uint CrashThreshold = 0xC0000000;

    private const string CheckPrefix = "session.exit.";
    private const string CloseCheckPrefix = "session.close.";
    private const string EvidenceCheckId = "session.exit.evidence";

    internal enum Verdict
    {
        /// <summary>Nothing is recorded: a normal close, or an end the test expected.</summary>
        Silent,

        /// <summary>Information only: an unexpected but harmless end.</summary>
        Note,

        /// <summary>A failed check: a crash, or an early exit with a nonzero code.</summary>
        Fail,
    }

    /// <summary>
    /// What the harness observed about one ended session. <c>Expected</c> means that the app was to end by itself.
    /// <c>ExpectedKill</c> is the reason why the test wants a kill, and does not excuse anything else.
    /// </summary>
    internal sealed record EndedSession(
        string Exe,
        int Pid,
        uint? ExitCode,
        bool ExitedBeforeClose,
        bool Expected,
        double? SecondsAlive,
        string Test,
        string DataRoot,
        KilledAtClose? Killed = null,
        string? ExpectedKill = null);

    /// <summary>The check id for an application: <c>session.exit.</c> and the exe name without its extension.</summary>
    internal static string CheckId(string exeName) => CheckPrefix + Path.GetFileNameWithoutExtension(exeName);

    /// <summary>The check id for a kill at close: <c>session.close.</c> and the exe name without its extension.</summary>
    internal static string CloseCheckId(string exeName) => CloseCheckPrefix + Path.GetFileNameWithoutExtension(exeName);

    /// <summary>
    /// The decision for one ended session. An expected end is silent. A crash code fails. An early exit fails with any
    /// code but zero; zero is a note, so a test that ends the app through File > Exit still catches a crash. A normal
    /// close with exit code 0 is silent, and any other code during a close is a note.
    /// </summary>
    internal static Verdict Judge(uint exitCode, bool exitedBeforeClose, bool expected)
    {
        if (expected)
        {
            return Verdict.Silent;
        }

        if (exitCode >= CrashThreshold)
        {
            return Verdict.Fail;
        }

        if (exitedBeforeClose)
        {
            return exitCode == 0 ? Verdict.Note : Verdict.Fail;
        }

        return exitCode == 0 ? Verdict.Silent : Verdict.Note;
    }

    /// <summary>
    /// Records the verdict for one ended session and writes its evidence. A failure to write the evidence is a note
    /// and never fails the test that ended the session. <paramref name="record"/> takes the failed check, by default
    /// the results of this run.
    /// </summary>
    internal static void Finish(E2EConfig? config, EndedSession ended, Func<string, bool, string, bool>? record = null)
    {
        record ??= E2EResults.Record;
        if (ended.Killed is { } killed)
        {
            FinishKilled(config, ended, killed, record);
            return;
        }

        string checkId = CheckId(ended.Exe);
        if (ended.ExitCode is not uint exitCode)
        {
            E2EResults.Note(checkId, $"pid {ended.Pid}: the exit code could not be read, so the end was not judged.");
            WriteEvidence(config, ended, Verdict.Silent, checkId);
            return;
        }

        Verdict verdict = Judge(exitCode, ended.ExitedBeforeClose, ended.Expected);
        string evidence = WriteEvidence(config, ended, verdict, checkId);
        string reason = exitCode >= CrashThreshold
            ? "the exit code is a crash code"
            : ended.ExitedBeforeClose
                ? "it had exited before the harness asked it to close"
                : "the exit code is not zero";
        string text = $"{ended.Exe} (pid {ended.Pid}, test {ended.Test}) ended with exit code 0x{exitCode:X8} " +
            $"after {FormatSeconds(ended.SecondsAlive)} s; {reason}. Evidence: {evidence}";

        switch (verdict)
        {
            case Verdict.Fail:
                _ = record(checkId, false, text);
                break;
            case Verdict.Note:
                E2EResults.Note(checkId, text);
                break;
        }
    }

    // The exit code of a kill says nothing about the app, so only the kill is judged.
    private static void FinishKilled(E2EConfig? config, EndedSession ended, KilledAtClose killed, Func<string, bool, string, bool> record)
    {
        string checkId = CloseCheckId(ended.Exe);
        Verdict verdict = ended.ExpectedKill is null ? Verdict.Fail : Verdict.Note;
        string evidence = WriteEvidence(config, ended, verdict, checkId);
        string windows = killed.Windows.Count == 0 ? "none" : string.Join(", ", killed.Windows);
        string text = $"{ended.Exe} (pid {ended.Pid}, test {ended.Test}) did not close within " +
            $"{FormatSeconds(killed.WaitedSeconds)} s and was killed. {killed.Cause} Open windows: {windows}. " +
            $"Picture: {killed.Picture}. Evidence: {evidence}";
        if (ended.ExpectedKill is { } reason)
        {
            E2EResults.Note(checkId, $"Expected: {reason}. {text}");
            return;
        }

        _ = record(checkId, false, text);
    }

    /// <summary>
    /// Writes the JSON file of one ended session, and on a failure the product logs of its data root. The folder is
    /// created only here, on the first write. Returns the file path, or the reason it could not be written.
    /// </summary>
    private static string WriteEvidence(E2EConfig? config, EndedSession ended, Verdict verdict, string checkId)
    {
        if (config is null)
        {
            E2EResults.Note(EvidenceCheckId, $"No run configuration: evidence for {checkId} pid {ended.Pid} was not written.");
            return "(not written)";
        }

        try
        {
            string folder = Path.Combine(config.ArtifactsDir, "exits", config.RunId);
            Directory.CreateDirectory(folder);
            string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            string stem = $"{Path.GetFileNameWithoutExtension(ended.Exe)}-{ended.Pid}-{stamp}";
            string path = Path.Combine(folder, stem + ".json");
            var payload = new
            {
                exe = ended.Exe,
                pid = ended.Pid,
                exitCode = ended.ExitCode is uint code ? $"0x{code:X8}" : null,
                secondsAlive = ended.SecondsAlive,
                expected = ended.Expected,
                exitedBeforeClose = ended.ExitedBeforeClose,
                killed = ended.Killed is not { } killed ? null : new
                {
                    expected = ended.ExpectedKill,
                    waitedSeconds = killed.WaitedSeconds,
                    cause = killed.Cause,
                    windows = killed.Windows,
                    picture = killed.Picture,
                },
                verdict = verdict.ToString(),
                test = ended.Test,
                runId = config.RunId,
                dataRoot = ended.DataRoot,
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            if (verdict == Verdict.Fail)
            {
                CopyProductLogs(ended.DataRoot, folder, stem);
            }

            return path;
        }
        catch (Exception ex)
        {
            E2EResults.Note(EvidenceCheckId, $"Evidence for {checkId} pid {ended.Pid} was not written: {ex.GetType().Name}: {ex.Message}");
            return "(not written)";
        }
    }

    /// <summary>Copies every text file of a logs folder under the data root. The copy names keep the relative path.</summary>
    private static void CopyProductLogs(string dataRoot, string folder, string stem)
    {
        if (!Directory.Exists(dataRoot))
        {
            return;
        }

        foreach (string logs in Directory.EnumerateDirectories(dataRoot, "logs", SearchOption.AllDirectories))
        {
            foreach (string file in Directory.EnumerateFiles(logs, "*.txt"))
            {
                string relative = Path.GetRelativePath(dataRoot, file).Replace(Path.DirectorySeparatorChar, '.');
                try
                {
                    File.Copy(file, Path.Combine(folder, $"{stem}.{relative}"), overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    E2EResults.Note(EvidenceCheckId, $"Log '{file}' was not copied: {ex.GetType().Name}.");
                }
            }
        }
    }

    private static string FormatSeconds(double? seconds) =>
        seconds is { } value ? value.ToString("0.0", CultureInfo.InvariantCulture) : "(unknown)";
}
