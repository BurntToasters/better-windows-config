using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Bwc.Hub;

public partial class App : Application
{
    private const string ToolId = "hub";
    private const string ActivateMessage = "activate";

    private Window? _window;
    private SingleInstance? _instance;
    private bool _shutdown;
    private IDisposable? _crashReporting;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _crashReporting = ToolAppStartup.InstallCrashReporting(this, ToolId, "Hub");

        // Must run before the first window is created.
        AppIdentity.SetCurrentProcessAppUserModelId(AppIdentity.HubAppUserModelId);

        _instance = SingleInstance.Create(ToolId);
        if (!_instance.IsFirstInstance)
        {
            // The log is not opened here: a second instance must not write the running instance's daily file.
            // Its messages go to Trace until a log is initialized.
            Log.Info("Another Hub instance is running. Requesting activation.");
            ForegroundGrant.AllowRunningInstance("Hub instance");
            SendActivate();
            Shutdown();
            Exit();
            return;
        }

        ToolAppStartup.OpenLog(ToolId);
        Log.Info("Hub starting.");
        _instance.MessageReceived += OnMessageReceived;
        var window = new MainWindow();
        _window = window;
        _window.Closed += OnWindowClosed;
        _window.Activate();

        // The update helper relaunches the Hub with --update-result <code> when it did not install.
        if (ReadUpdateResult(Environment.GetCommandLineArgs()) is { } updateResult)
        {
            window.DispatcherQueue.TryEnqueue(() =>
            {
                window.ShowUpdateResultAsync(updateResult).Forget("Hub update result message");
            });
        }
    }

    private const string UpdateResultArgument = "--update-result";

    /// <summary>The failure code after --update-result, or null. Only a short run of letters and digits is accepted.</summary>
    private static string? ReadUpdateResult(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (string.Equals(args[i], UpdateResultArgument, StringComparison.Ordinal))
            {
                string code = args[i + 1];
                return code.Length is > 0 and <= 64 && code.All(char.IsAsciiLetterOrDigit) ? code : null;
            }
        }

        return null;
    }

    private void Shutdown()
    {
        if (_shutdown)
        {
            return;
        }

        _shutdown = true;
        _crashReporting?.Dispose();
        _crashReporting = null;

        if (_instance is not null)
        {
            _instance.MessageReceived -= OnMessageReceived;
            _instance.Dispose();
            _instance = null;
        }

        Log.Info("Hub stopped.");
        Log.Shutdown();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Shutdown();
    }

    private void SendActivate()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_instance is not null && _instance.SendMessage(ActivateMessage))
            {
                return;
            }

            Thread.Sleep(200);
        }

        Log.Warn("Another Hub instance is running but did not accept the activate message.");
    }

    private void OnMessageReceived(string message)
    {
        if (!string.Equals(message, ActivateMessage, StringComparison.Ordinal))
        {
            return;
        }

        Window? window = _window;
        if (window is null)
        {
            return;
        }

        window.DispatcherQueue.TryEnqueue(() =>
        {
            window.Activate();
            if (window.AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }
        });
    }
}
