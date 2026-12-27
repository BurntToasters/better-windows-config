namespace Bwc.Taskschd;

/// <summary>
/// The one read that a part of the window waits for. A new read cancels the one before it, so an answer whose token is
/// cancelled is old and is dropped (failure mode A2). All members are used on the UI thread.
/// </summary>
internal sealed class LoadSlot
{
    private CancellationTokenSource? _current;

    internal bool IsLoading => _current is not null;

    /// <summary>Starts a read and gives its token.</summary>
    internal CancellationToken Begin()
    {
        Cancel();
        _current = new CancellationTokenSource();
        return _current.Token;
    }

    /// <summary>Ends the read of this token, if it is still the current one.</summary>
    internal void End(CancellationToken token)
    {
        if (_current is { } current && current.Token == token)
        {
            _current = null;
            current.Dispose();
        }
    }

    internal void Cancel()
    {
        CancellationTokenSource? current = _current;
        _current = null;
        current?.Cancel();
        current?.Dispose();
    }
}
