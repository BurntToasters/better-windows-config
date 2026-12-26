using Bwc.Core;

namespace Bwc.Regedit.Controllers;

/// <summary>The write gate: a registry write runs on the thread pool while the owner window takes no input.</summary>
internal sealed partial class RegeditContext
{
    /// <summary>Number of registry writes running. Nested writes count, so the gate holds until the last one ends.</summary>
    private int _writeDepth;

    /// <summary>
    /// True while a registry write runs on the thread pool. Every command dispatch checks it, and the
    /// owner window is disabled for the same time, so no input reaches the view during the write.
    /// </summary>
    public bool WriteInProgress => _writeDepth > 0;

    /// <summary>
    /// Runs one registry write on the thread pool with the write gate held. The owner window is disabled
    /// until the write finishes, and every command that checks the gate is refused.
    /// </summary>
    public async Task RunRegistryWriteAsync(Action operation)
    {
        await RunRegistryWriteAsync(() =>
        {
            operation();
            return 0;
        });
    }

    public async Task<T> RunRegistryWriteAsync<T>(Func<T> operation)
    {
        bool wasOpen = DialogOpen;
        BeginWrite();
        try
        {
            DialogOpen = true;
#if BWC_E2E
            await WaitForInjectedDelayAsync("BWC_E2E_DELAY_REGISTRY_WRITE_MS");
#endif
            return await RunRegistryAsync(operation);
        }
        finally
        {
            EndWrite();
            DialogOpen = wasOpen;
            NotifyIfIdle();
        }
    }

#if BWC_E2E
    /// <summary>E2E only: waits as many milliseconds as the environment variable says, so a test can act meanwhile.</summary>
    internal static Task WaitForInjectedDelayAsync(string variable) =>
        int.TryParse(
            Environment.GetEnvironmentVariable(variable),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out int delayMilliseconds) && delayMilliseconds is > 0 and <= 60000
            ? Task.Delay(delayMilliseconds)
            : Task.CompletedTask;
#endif

    private void BeginWrite()
    {
        _writeDepth += 1;
        if (_writeDepth == 1)
        {
            SetOwnerEnabled(false);
        }
    }

    private void EndWrite()
    {
        _writeDepth -= 1;
        if (_writeDepth == 0)
        {
            SetOwnerEnabled(true);
        }
    }

    /// <summary>
    /// Enables or disables the owner window. A disabled window takes no mouse or keyboard input, which
    /// is what keeps a long write from racing a command. Failures are logged; the write gate still holds.
    /// </summary>
    private void SetOwnerEnabled(bool enabled)
    {
        if (WindowHwnd == 0)
        {
            return;
        }

        try
        {
            _ = EnableWindow(WindowHwnd, enabled ? 1 : 0);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not change the owner window enabled state: " + ex.Message);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial int EnableWindow(nint hWnd, int bEnable);
}
