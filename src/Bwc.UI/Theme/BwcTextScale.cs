#if BWC_E2E
using System.Globalization;
#endif
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Windows.UI.ViewManagement;

namespace Bwc.UI.Theme;

/// <summary>
/// The text scale factor that the fixed layout metrics multiply by. It is the Windows text size
/// (<see cref="UISettings.TextScaleFactor"/>), clamped to 1.0 to 2.25. XAML text already grows with the
/// setting, so only row heights, header and tab heights, and dialog base units use this factor. Font sizes
/// handed to XAML are not scaled here.
/// </summary>
/// <remarks>
/// In E2E builds only, <c>BWC_E2E_TEXT_SCALE</c> replaces the system value at launch. A value that is not a number
/// in the range is ignored. The override never changes the Windows setting. The system value is read on the UI
/// thread, and <see cref="Changed"/> is raised on the UI thread. Changes that arrive on another thread are
/// queued, as <see cref="BwcTheme"/> does.
/// </remarks>
public static class BwcTextScale
{
    /// <summary>The smallest factor, the Windows default text size.</summary>
    public const double MinFactor = 1.0;

    /// <summary>The largest factor the Windows text size slider reaches.</summary>
    public const double MaxFactor = 2.25;

    private static double _factor = MinFactor;
    private static bool _initialized;
    private static DispatcherQueue? _queue;
    private static UISettings? _uiSettings;
#if BWC_E2E
    /// <summary>E2E only: the launch override from BWC_E2E_TEXT_SCALE, or null when absent or invalid.</summary>
    private static double? _e2eFactor;
#endif

    /// <summary>The factor in effect, 1.0 to 2.25. Reading it initializes the factor on the calling thread.</summary>
    public static double Factor
    {
        get
        {
            EnsureInitialized();
            return _factor;
        }
    }

    /// <summary>Raised on the UI thread after the factor changes.</summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// Reads the system value once and subscribes to its changes. Safe to call repeatedly. The subscription is
    /// attempted once, and a refused subscription keeps the value read at startup.
    /// </summary>
    internal static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _queue = DispatcherQueue.GetForCurrentThread();

        try
        {
            _uiSettings = new UISettings();
            _uiSettings.TextScaleFactorChanged += (_, _) => OnSystemChanged();
        }
        catch (COMException)
        {
            // Keep the default. The factor stays at 1.0 until the system value can be read.
        }

#if BWC_E2E
        // E2E-only override, read at launch and never in a ship build.
        _e2eFactor = ParseE2EFactor(Environment.GetEnvironmentVariable("BWC_E2E_TEXT_SCALE"));
#endif

        _factor = EffectiveFactor();
    }

    private static void OnSystemChanged()
    {
        if (_queue is null || _queue.HasThreadAccess)
        {
            RefreshIfChanged();
            return;
        }

        _ = _queue.TryEnqueue(RefreshIfChanged);
    }

    private static void RefreshIfChanged()
    {
        double next = EffectiveFactor();
        if (next == _factor)
        {
            return;
        }

        _factor = next;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The E2E launch override when set, otherwise the system value clamped to the range.</summary>
    private static double EffectiveFactor()
    {
#if BWC_E2E
        if (_e2eFactor is { } forced)
        {
            return forced;
        }
#endif
        return SystemFactor();
    }

    private static double SystemFactor()
    {
        if (_uiSettings is null)
        {
            return MinFactor;
        }

        try
        {
            double value = _uiSettings.TextScaleFactor;
            return double.IsNaN(value) ? MinFactor : Math.Clamp(value, MinFactor, MaxFactor);
        }
        catch (COMException)
        {
            return MinFactor;
        }
    }

#if BWC_E2E
    /// <summary>Parses the override. Only a finite number from 1.0 to 2.25 is kept; anything else is ignored.</summary>
    internal static double? ParseE2EFactor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            return null;
        }

        return double.IsNaN(parsed) || parsed < MinFactor || parsed > MaxFactor ? null : parsed;
    }
#endif
}
