using Bwc.Core;
using Microsoft.UI.Xaml;

namespace Bwc.UI.Shell;

/// <summary>
/// The startup wiring that every tool head shares: the daily log, the UI diagnostics sink, the crash handler and the
/// unhandled-exception report. The head passes its tool id and the exception source name, which the report uses as
/// "&lt;source&gt;.UnhandledException". The head keeps its own AppUserModelID and window steps.
/// </summary>
public static class ToolAppStartup
{
    /// <summary>Opens the daily log for the tool and routes UI diagnostics warnings into it.</summary>
    public static void OpenLog(string toolId)
    {
        Log.Initialize(toolId);
        UiDiagnostics.Warn = Log.Warn;
    }

    /// <summary>Opens the log, then installs crash reporting. Returns the handle that removes the exception report.</summary>
    public static IDisposable Begin(Application app, string toolId, string exceptionSource)
    {
        OpenLog(toolId);
        return InstallCrashReporting(app, toolId, exceptionSource);
    }

    /// <summary>
    /// Installs the crash handler and reports unhandled exceptions from <paramref name="app"/>. The exception is not
    /// marked handled, so the process ends after the report. The returned handle removes the report.
    /// </summary>
    public static IDisposable InstallCrashReporting(Application app, string toolId, string exceptionSource)
    {
        CrashHandler.Install(toolId, showDialog: true);
        var handler = new Microsoft.UI.Xaml.UnhandledExceptionEventHandler(
            (sender, e) => ReportUnhandled(e, exceptionSource));
        app.UnhandledException += handler;
        return new Subscription(() => app.UnhandledException -= handler);
    }

    private static void ReportUnhandled(Microsoft.UI.Xaml.UnhandledExceptionEventArgs e, string exceptionSource)
    {
        CrashHandler.Report(e.Exception, exceptionSource + ".UnhandledException");

        // Intentionally not handled: a fatal error still terminates after it is reported.
    }

    private sealed class Subscription(Action remove) : IDisposable
    {
        private Action? _remove = remove;

        public void Dispose()
        {
            Action? remove = _remove;
            _remove = null;
            remove?.Invoke();
        }
    }
}
