using Microsoft.UI.Dispatching;

namespace Bwc.UI.Shell;

/// <summary>
/// Runs an action on the UI thread once, a short delay after the last <see cref="Schedule"/> call. A burst of changes
/// therefore runs the action once. The timer is created on the first schedule, so an unused instance costs nothing.
/// </summary>
public sealed class DebouncedAction : IDisposable
{
    /// <summary>How long a setting must stay unchanged before it is saved.</summary>
    public static readonly TimeSpan SettingsSaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly Action _action;
    private readonly TimeSpan _delay;
    private readonly DispatcherQueue _queue;
    private DispatcherQueueTimer? _timer;
    private bool _disposed;

    /// <summary>Creates the debouncer for the UI thread that calls it, with the settings save delay.</summary>
    public DebouncedAction(Action action)
        : this(action, SettingsSaveDelay)
    {
    }

    /// <summary>Creates the debouncer for the UI thread that calls it, with the given delay.</summary>
    public DebouncedAction(Action action, TimeSpan delay)
    {
        _action = action;
        _delay = delay;
        _queue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("DebouncedAction must be created on a thread with a DispatcherQueue.");
    }

    /// <summary>Restarts the delay. The action runs once the delay passes with no further call.</summary>
    public void Schedule()
    {
        if (_disposed)
        {
            return;
        }

        _timer ??= CreateTimer();
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Drops the pending run, if any. The action does not run.</summary>
    public void Cancel() => _timer?.Stop();

    /// <summary>Drops the pending run and runs the action now, whether or not a run was pending.</summary>
    public void Flush()
    {
        Cancel();
        _action();
    }

    /// <summary>Drops the pending run and detaches the timer. Later schedules are ignored.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_timer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnTick;
            _timer = null;
        }
    }

    private DispatcherQueueTimer CreateTimer()
    {
        DispatcherQueueTimer timer = _queue.CreateTimer();
        timer.Interval = _delay;
        timer.IsRepeating = false;
        timer.Tick += OnTick;
        return timer;
    }

    private void OnTick(DispatcherQueueTimer sender, object args) => _action();
}
