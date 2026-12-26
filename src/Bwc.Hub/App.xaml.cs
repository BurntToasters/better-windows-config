using Bwc.Core;
using Bwc.UI.Shell;
using Microsoft.UI.Xaml;

namespace Bwc.Hub;

public partial class App : Application
{
    private const string ToolId = "hub";
    private const string ActivateMessage = "activate";
    private const string UpdateResultMessagePrefix = "update-result:";
    private const string UpdateResultArgument = "--update-result";

    private MainWindow? _window;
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

        // The update helper relaunches the Hub with --update-result <code> when it did not install.
        string? updateResult = ReadUpdateResult(Environment.GetCommandLineArgs());
        _instance = SingleInstance.Create(ToolId);
        if (!_instance.IsFirstInstance)
        {
            // The log is not opened here: a second instance must not write the running instance's daily file.
            // Its messages go to Trace until a log is initialized.
            Log.Info("Another Hub instance is running. Requesting activation.");
            ForegroundGrant.AllowRunningInstance("Hub instance");
            SendToRunningInstance(updateResult is null ? ActivateMessage : UpdateResultMessagePrefix + updateResult);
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

        if (updateResult is not null)
        {
            _ = window.DispatcherQueue.TryEnqueue(() => ShowUpdateResult(window, updateResult));
        }
    }

    private static void ShowUpdateResult(MainWindow window, string code) =>
        window.ShowUpdateResultAsync(code).Forget("Hub update result message");

    /// <summary>The failure code after --update-result, or null when there is none or it is not a plain name.</summary>
    private static string? ReadUpdateResult(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (string.Equals(args[i], UpdateResultArgument, StringComparison.Ordinal))
            {
                return IsUpdateResultCode(args[i + 1]) ? args[i + 1] : null;
            }
        }

        return null;
    }

    /// <summary>A code can come from another program, so only a short run of letters and digits is accepted.</summary>
    private static bool IsUpdateResultCode(string code) =>
        code.Length is > 0 and <= 64 && code.All(char.IsAsciiLetterOrDigit);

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

    private void SendToRunningInstance(string message)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_instance is not null && _instance.SendMessage(message))
            {
                return;
            }

            Thread.Sleep(200);
        }

        Log.Warn("Another Hub instance is running but did not accept the message.");
    }

    /// <summary>
    /// Brings the window to the front. A second Hub that the update helper started also hands over why the update did not
    /// install, because the user sees only this window.
    /// </summary>
    private void OnMessageReceived(string message)
    {
        string? updateResult = null;
        if (message.StartsWith(UpdateResultMessagePrefix, StringComparison.Ordinal))
        {
            updateResult = message[UpdateResultMessagePrefix.Length..];
            if (!IsUpdateResultCode(updateResult))
            {
                return;
            }
        }
        else if (!string.Equals(message, ActivateMessage, StringComparison.Ordinal))
        {
            return;
        }

        MainWindow? window = _window;
        if (window is null)
        {
            return;
        }

        _ = window.DispatcherQueue.TryEnqueue(() =>
        {
            WindowActivation.BringToFront(window);
            if (updateResult is not null)
            {
                ShowUpdateResult(window, updateResult);
            }
        });
    }
}
