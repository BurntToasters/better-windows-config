using Bwc.Registry;

namespace Bwc.Regedit.Dialogs;

/// <summary>
/// How far a permission change is. The worker thread reports each key, and the UI thread reads the last state when it
/// draws, so a fast change does not fill the message queue.
/// </summary>
internal sealed class SecurityProgress : IProgress<KeySecurityProgress>
{
    private volatile RegistryPath? _lastPath;
    private volatile int _keysChanged;

    public RegistryPath? LastPath => _lastPath;

    public int KeysChanged => _keysChanged;

    public void Report(KeySecurityProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);

        // The owner and the permissions of one key are two writes, one after the other.
        if (!value.Path.Equals(_lastPath))
        {
            _lastPath = value.Path;
            _keysChanged += 1;
        }

#if BWC_E2E
        Pace();
#endif
    }

#if BWC_E2E
    /// <summary>Sleeps after each key when the test asks for it, so that it has time to cancel.</summary>
    private static void Pace()
    {
        if (int.TryParse(
                Environment.GetEnvironmentVariable("BWC_E2E_SECURITY_KEY_DELAY_MS"),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out int milliseconds) && milliseconds is > 0 and <= 5000)
        {
            Thread.Sleep(milliseconds);
        }
    }
#endif
}
