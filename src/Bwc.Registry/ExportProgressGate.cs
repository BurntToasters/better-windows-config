using System.Diagnostics;

namespace Bwc.Registry;

/// <summary>
/// Counts what one export writes and skips, and passes the progress to the caller. Starting, skip, and completion
/// events always go through. Key and value events are throttled to one report per <see cref="ThrottleInterval"/> for
/// each kind, so a large export does not flood the UI thread. The first event of each kind goes through at once.
/// Value events have their own interval, so a value report cannot use up the slot of the key report
/// that follows it. Completion carries the final running totals.
/// </summary>
internal sealed class ExportProgressGate
{
    internal static readonly TimeSpan ThrottleInterval = TimeSpan.FromMilliseconds(100);

    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorKeyDeleted = 1018;

    private readonly IProgress<ExportProgress>? _progress;
    private int _keysExported;
    private int _valuesExported;
    private int _keysSkipped;
    private long _lastKeyReport;
    private long _lastValueReport;

    internal ExportProgressGate(IProgress<ExportProgress>? progress)
    {
        _progress = progress;
    }

    internal RegistryExportSummary Summary => new(_keysExported, _valuesExported, _keysSkipped);

    /// <summary>True for a subkey that is skipped: access denied, or deleted by the time it was read.</summary>
    internal static bool IsSkippableKeyError(int win32Error) =>
        win32Error is ErrorAccessDenied or ErrorFileNotFound or ErrorKeyDeleted;

    internal void Starting(RegistryPath path) => Report(ExportPhase.Starting, path);

    internal void Completed(RegistryPath path) => Report(ExportPhase.Completed, path);

    internal void KeySkipped(RegistryPath path)
    {
        _keysSkipped++;
        Report(ExportPhase.KeySkipped, path);
    }

    internal void KeyExported(RegistryPath path)
    {
        _keysExported++;
        ReportThrottled(ref _lastKeyReport, ExportPhase.KeyExported, path);
    }

    internal void ValueExported(RegistryPath path, string valueName)
    {
        _valuesExported++;
        ReportThrottled(ref _lastValueReport, ExportPhase.ValueExported, path, valueName);
    }

    private void ReportThrottled(ref long last, ExportPhase phase, RegistryPath path, string? valueName = null)
    {
        if (_progress is null)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (last != 0 && Stopwatch.GetElapsedTime(last, now) < ThrottleInterval)
        {
            return;
        }

        last = now;
        Report(phase, path, valueName);
    }

    private void Report(ExportPhase phase, RegistryPath path, string? valueName = null) =>
        _progress?.Report(new ExportProgress(phase, path, valueName, _keysExported, _valuesExported, _keysSkipped));
}
