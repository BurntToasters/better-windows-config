using Bwc.Core;

namespace Bwc.UI.Dialogs;

/// <summary>The texts of the window that <see cref="CancellableRead"/> shows.</summary>
public sealed record CancellableReadTexts(string Title, string Heading, string Cancel, string Status);

/// <summary>Runs a long read, such as the first one of another computer, behind a window with Cancel.</summary>
public static class CancellableRead
{
    /// <summary>
    /// Reads on a worker thread. Returns null after Cancel. The caller owns the source, so it can also cancel when its
    /// window closes.
    /// </summary>
    public static async Task<T?> RunAsync<T>(nint owner, CancellableReadTexts texts, CancellationTokenSource cancellation, Func<CancellationToken, T> read)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(cancellation);
        CancellationToken token = cancellation.Token;
        var progress = new ClassicProgressDialog(texts.Title, texts.Heading, texts.Cancel, cancellation.Cancel);
        Task<bool> closed = progress.ShowAsync(owner);
        progress.SetIndeterminate(texts.Status);
        Task<T> reading = Task.Run(() => read(token));
        try
        {
            return await reading.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A call to a computer that does not answer cannot be ended. Its late answer is dropped.
            reading.Forget("Read after Cancel");
            return null;
        }
        finally
        {
            progress.CompleteFromHost();
            try
            {
                _ = await closed;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Warn("A progress window closed unexpectedly: " + exception.Message);
            }
        }
    }
}
