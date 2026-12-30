namespace Bwc.TaskScheduler;

/// <summary>
/// The account and password for a task that runs without a logged-on user. It takes over the array and clears it when it is
/// disposed. The password is never part of a text (failure mode E6).
/// </summary>
public sealed class TaskCredential : IDisposable
{
    private readonly char[] _password;
    private bool _isDisposed;

    public TaskCredential(string account, char[] password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        ArgumentNullException.ThrowIfNull(password);
        Account = account;
        _password = password;
    }

    public string Account { get; }

    public ReadOnlySpan<char> Password
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return _password;
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        Array.Clear(_password);
    }

    public override string ToString() => nameof(TaskCredential);
}
