using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Bwc.Core;
using Bwc.Hub.Dialogs;
using Bwc.Hub.Updates;
using Bwc.UI.Dialogs;

namespace Bwc.Hub;

/// <summary>
/// Help > About, Help > Update Settings, and the update check and install. The check (manifest only)
/// runs on a worker through <see cref="UpdateService"/>. Download and Install runs the download step
/// with a progress window, then starts the install. Each interactive step shows a window with Cancel.
/// </summary>
public sealed partial class MainWindow
{
    private const string NoticesFileName = "THIRD-PARTY-NOTICES.txt";

    private string InstallDirectory => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    private async Task ShowAboutAsync()
    {
        if (IsClosed)
        {
            return;
        }

        string noticesPath = Path.Combine(AppContext.BaseDirectory, NoticesFileName);
        bool noticesPresent = File.Exists(noticesPath);
        string text = HubStrings.Format(
            "AboutText",
            HubStrings.Get("ProductName"),
            _version.Display,
            HubStrings.Get("ProductCopyright"),
            HubStrings.Get(noticesPresent ? "AboutNoticesPresent" : "AboutNoticesAbsent"));

        AboutDialog? dialog = null;
        _ = await ShowHubDialogAsync(() =>
        {
            dialog = new AboutDialog(text, noticesPresent);
            return dialog.ShowAsync(_hwnd);
        });
        if (!IsClosed && dialog?.NoticesRequested == true)
        {
            OpenFile(noticesPath);
        }
    }

    private async Task ShowUpdateSettingsAsync()
    {
        if (IsClosed)
        {
            return;
        }

        UpdateSettingsDialog? dialog = null;
        bool saved = await ShowHubDialogAsync(() =>
        {
            dialog = new UpdateSettingsDialog(UpdateSources.Channel(_settings), _settings.CheckForUpdatesOnStartup);
            return dialog.ShowAsync(_hwnd);
        });
        if (IsClosed || !saved || dialog is null)
        {
            return;
        }

        string? previousChannel = _settings.UpdateChannel;
        bool previousCheckForUpdatesOnStartup = _settings.CheckForUpdatesOnStartup;
        _settings.UpdateChannel = dialog.Channel;
        _settings.CheckForUpdatesOnStartup = dialog.CheckOnStartup;
        if (SaveSettings() is { } reason)
        {
            _settings.UpdateChannel = previousChannel;
            _settings.CheckForUpdatesOnStartup = previousCheckForUpdatesOnStartup;
            await ShowMessageAsync(
                HubStrings.Get("UpdateSettingsTitle"),
                HubStrings.Format("SettingsSaveFailed", reason),
                ClassicMessageIcon.Error);
            return;
        }

        SetStatus(HubStrings.Get("StatusReady"));
    }

    /// <summary>
    /// Runs one update check. The startup check (interactive false) is silent: it shows a window only when it
    /// offers an update. A menu check (interactive true) shows its progress and its result. A menu check that is
    /// clicked while a check runs waits for that check and shows its result, so no second check starts.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (IsClosed)
        {
            return;
        }

        if (_activeCheck is not null)
        {
            if (!interactive)
            {
                Log.Info("Startup update check skipped: a check is already running.");
                return;
            }

            // The running check leaves its result to this wait, so the user sees one result window.
            Task<UpdateCheckResult> running = _activeCheck;
            UpdateWork? runningWork = _activeCheckWork;
            if (runningWork is null)
            {
                return;
            }

            runningWork.Retain();
            _activeCheckHandedOver = true;
            try
            {
                UpdateCheckResult shared = await WaitWithProgressAsync(running, runningWork, UpdateSources.Channel(_settings));
                if (!IsClosed)
                {
                    await HandleCheckResultAsync(shared, interactive: true);
                }
            }
            finally
            {
                runningWork.Release();
            }

            return;
        }

        string channel = UpdateSources.Channel(_settings);
        string? manifestUrl = UpdateSources.ManifestUrl(_settings, channel);
        string currentVersion = _version.SemVer;

        var updateWork = new UpdateWork();
        _activeCheckWork = updateWork;
        _activeCheck = null;
        _activeCheckHandedOver = false;
        try
        {
            Task<UpdateCheckResult> work = _updates.CheckAsync(manifestUrl, channel, currentVersion, updateWork.Token);
            _activeCheck = work;

            UpdateCheckResult result;
            bool handedOver;
            try
            {
                result = interactive && !string.IsNullOrWhiteSpace(manifestUrl)
                    ? await WaitWithProgressAsync(work, updateWork, channel)
                    : await work;
            }
            catch (OperationCanceledException)
            {
                result = new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty);
            }
            finally
            {
                handedOver = _activeCheckHandedOver;
                if (ReferenceEquals(_activeCheckWork, updateWork))
                {
                    _activeCheck = null;
                    _activeCheckWork = null;
                    _activeCheckHandedOver = false;
                }
            }

            if (!handedOver && !IsClosed)
            {
                // A check that finished just as Cancel was pressed still counts as canceled.
                if (updateWork.IsCancellationRequested)
                {
                    result = new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty);
                }

                await HandleCheckResultAsync(result, interactive);
            }
        }
        finally
        {
            if (ReferenceEquals(_activeCheckWork, updateWork))
            {
                _activeCheck = null;
                _activeCheckWork = null;
                _activeCheckHandedOver = false;
            }

            updateWork.Release();
        }
    }

    /// <summary>
    /// Shows the progress window while the check runs. The window closes when the check finishes.
    /// If the user presses Cancel first, the check is canceled and the helper process is stopped.
    /// </summary>
    private async Task<UpdateCheckResult> WaitWithProgressAsync(Task<UpdateCheckResult> work, UpdateWork updateWork, string channel)
    {
        using ModalReservation? reservation = await ReserveModalAsync();
        if (reservation is null)
        {
            updateWork.Cancel();
            try
            {
                _ = await work;
            }
            catch (OperationCanceledException)
            {
                // Closing the Hub cancels this helper; keep the source alive until it has stopped.
            }

            return new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty);
        }

        var progress = new UpdateProgressDialog(HubStrings.Format("UpdateChecking", channel));
        _activeUpdateProgressDialog = progress;
        try
        {
            Task<bool> closed = progress.ShowAsync(_hwnd);
            if (!IsClosed)
            {
                SetStatus(HubStrings.Format("UpdateChecking", channel));
            }

            work.ContinueWith(
                _ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!IsClosed)
                    {
                        progress.FinishFromWorker();
                    }
                }),
                TaskScheduler.Default).Forget("Hub update progress close");

            _ = await closed;
            if (!progress.Finished)
            {
                // The status shows "canceled" now. The helper is stopped below, which can take seconds, and its late
                // result is then ignored (CheckForUpdatesAsync maps a canceled check to Canceled).
                updateWork.Cancel();
                if (!IsClosed)
                {
                    SetStatus(HubStrings.Get("UpdateCanceled"));
                }
            }

            try
            {
                return await work;
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty);
            }
        }
        finally
        {
            if (ReferenceEquals(_activeUpdateProgressDialog, progress))
            {
                _activeUpdateProgressDialog = null;
            }
        }
    }

    /// <summary>
    /// Maps one check result to the window or the status line. A silent check (startup) changes neither for
    /// up to date, not configured, canceled, or a failure: those go to the log only.
    /// </summary>
    private async Task HandleCheckResultAsync(UpdateCheckResult result, bool interactive)
    {
        if (IsClosed)
        {
            return;
        }

        Log.Info("Update check finished: " + result.Kind + ".");
        if (result.Code is not null)
        {
            Log.Info("Update check code: " + result.Code + ".");
        }

        switch (result.Kind)
        {
            case UpdateOutcomeKind.Canceled:
                // The status line has said so since Cancel was pressed.
                return;

            case UpdateOutcomeKind.NotConfigured:
                if (interactive)
                {
                    SetStatus(HubStrings.Get("UpdateStatusNotConfigured"));
                    await ShowMessageAsync(HubStrings.Get("UpdateCheckTitle"), result.Message, ClassicMessageIcon.Information);
                }

                return;

            case UpdateOutcomeKind.UpToDate:
                if (interactive)
                {
                    SetStatus(HubStrings.Get("UpdateStatusUpToDate"));
                    await ShowMessageAsync(HubStrings.Get("UpdateCheckTitle"), result.Message, ClassicMessageIcon.Information);
                }

                return;

            case UpdateOutcomeKind.Failed:
                if (interactive)
                {
                    SetStatus(HubStrings.Get("UpdateStatusFailed"));
                    await ShowMessageAsync(HubStrings.Get("UpdateFailedTitle"), result.Message, ClassicMessageIcon.Error);
                }

                return;

            case UpdateOutcomeKind.Available:
                string version = result.Version ?? string.Empty;
                SetStatus(HubStrings.Format("UpdateStatusAvailable", version));
                bool install = await ShowHubDialogAsync(
                    () => new UpdateAvailableDialog(_version.SemVer, version, result.NotesUrl).ShowAsync(_hwnd));
                if (install && !IsClosed)
                {
                    await InstallAsync(version);
                }

                return;
        }
    }

    /// <summary>
    /// Refuses while a tool runs from the install folder (the installer would refuse too, after the Hub
    /// had already closed). Otherwise downloads the installer with progress, then starts the install and
    /// closes the Hub so the installer can replace files.
    /// </summary>
    private async Task InstallAsync(string offeredVersion)
    {
        if (IsClosed)
        {
            return;
        }

        string installDir = InstallDirectory;
        if (BlockedText(UpdateService.ToolsRunningFrom(installDir)) is { } blocked)
        {
            await ShowMessageAsync(HubStrings.Get("UpdateCheckTitle"), blocked, ClassicMessageIcon.Warning);
            return;
        }

        string channel = UpdateSources.Channel(_settings);
        string? manifestUrl = UpdateSources.ManifestUrl(_settings, channel);
        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            await ShowMessageAsync(HubStrings.Get("UpdateCheckTitle"), HubStrings.Get("UpdateNotConfigured"), ClassicMessageIcon.Information);
            return;
        }

        StagedUpdate? staged = await DownloadWithProgressAsync(manifestUrl, channel, _version.SemVer);
        if (IsClosed || staged is null)
        {
            return;
        }

        if (!string.Equals(staged.Version, offeredVersion, StringComparison.Ordinal))
        {
            await ShowMessageAsync(
                HubStrings.Get("UpdateCheckTitle"),
                HubStrings.Get("UpdateVersionChanged"),
                ClassicMessageIcon.Warning);
            return;
        }

        try
        {
            UpdateService.StartInstall(staged, _version.SemVer, installDir, Environment.ProcessId);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Exception("Update install could not start.", ex);
            await ShowMessageAsync(
                HubStrings.Get("UpdateFailedTitle"),
                HubStrings.Format("UpdateInstallStartFailed", ex.Message),
                ClassicMessageIcon.Error);
            return;
        }

        UpdateNotice.ShowUpdating();
        Log.Info("Hub closing so the update can install.");
        RequestClose();
    }

    /// <summary>Why the running tools block the install, or null when none runs.</summary>
    private static string? BlockedText(RunningTools running)
    {
        var texts = new List<string>();
        if (running.Here.Count > 0)
        {
            texts.Add(HubStrings.Format("UpdateInstallBlocked", string.Join(", ", running.Here)));
        }

        if (running.OnlyElsewhere.Count > 0)
        {
            texts.Add(HubStrings.Format("UpdateInstallBlockedOtherSession", string.Join(", ", running.OnlyElsewhere)));
        }

        return texts.Count == 0 ? null : string.Join("\n\n", texts);
    }

    /// <summary>
    /// Runs the download step behind a progress window with Cancel. The status line shows the percentage.
    /// Returns the staged installer, or null when the user canceled or the download failed (the reason is shown).
    /// </summary>
    private async Task<StagedUpdate?> DownloadWithProgressAsync(string manifestUrl, string channel, string currentVersion)
    {
        if (IsClosed)
        {
            return null;
        }

        var updateWork = new UpdateWork();
        _activeDownloadWork = updateWork;
        (UpdateCheckResult Result, StagedUpdate? Staged) outcome;
        try
        {
            using ModalReservation? reservation = await ReserveModalAsync();
            if (reservation is null)
            {
                return null;
            }

            var dialog = new UpdateProgressDialog(HubStrings.Get("UpdateDownloading"));
            _activeUpdateProgressDialog = dialog;
            Task<bool> closed = dialog.ShowAsync(_hwnd);
            if (!IsClosed)
            {
                SetStatus(HubStrings.Get("UpdateDownloading"));
            }

            // Progress<T> reports on the UI thread, so the window text and the status line change together.
            var progress = new Progress<DownloadProgressReport>(report =>
            {
                if (IsClosed || report.Total <= 0 || updateWork.IsCancellationRequested)
                {
                    return;
                }

                int percent = (int)Math.Min(100, report.Received * 100 / report.Total);
                string text = HubStrings.Format("UpdateDownloadProgress", percent.ToString(CultureInfo.InvariantCulture));
                dialog.SetProgress(text, percent);

                // The progress window announces it, so the status line stays silent.
                StatusText.Text = text;
            });

            Task<(UpdateCheckResult Result, StagedUpdate? Staged)> work =
                _updates.DownloadAsync(manifestUrl, channel, currentVersion, progress, updateWork.Token);
            work.ContinueWith(
                _ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!IsClosed)
                    {
                        dialog.FinishFromWorker();
                    }
                }),
                TaskScheduler.Default).Forget("Hub update dialog close");

            _ = await closed;
            if (!dialog.Finished)
            {
                updateWork.Cancel();
                if (!IsClosed)
                {
                    SetStatus(HubStrings.Get("UpdateDownloadCanceled"));
                }
            }

            try
            {
                outcome = await work;
            }
            catch (OperationCanceledException)
            {
                outcome = (new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty), null);
            }

            // A download that finished just as Cancel was pressed still counts as canceled, so nothing is installed.
            if (updateWork.IsCancellationRequested)
            {
                outcome = (new UpdateCheckResult(UpdateOutcomeKind.Canceled, string.Empty), null);
            }
        }
        finally
        {
            _activeUpdateProgressDialog = null;

            if (ReferenceEquals(_activeDownloadWork, updateWork))
            {
                _activeDownloadWork = null;
            }

            updateWork.Release();
        }

        if (IsClosed)
        {
            return null;
        }

        switch (outcome.Result.Kind)
        {
            case UpdateOutcomeKind.Available when outcome.Staged is not null:
                return outcome.Staged;

            case UpdateOutcomeKind.Canceled:
                // The status line has said so since Cancel was pressed.
                return null;

            default:
                Log.Info("Update download finished without an installer: " + outcome.Result.Kind + ".");
                if (outcome.Result.Code is not null)
                {
                    Log.Info("Update download code: " + outcome.Result.Code + ".");
                }

                SetStatus(HubStrings.Get("UpdateStatusDownloadFailed"));
                await ShowMessageAsync(HubStrings.Get("UpdateDownloadFailedTitle"), outcome.Result.Message, ClassicMessageIcon.Error);
                return null;
        }
    }

    /// <summary>
    /// Shows why the helper did not install, when it started a Hub with <c>--update-result</c>. The code is
    /// the helper's failure name. It goes to the log only. Every text says the current version is still in place.
    /// </summary>
    internal async Task ShowUpdateResultAsync(string code)
    {
        if (IsClosed)
        {
            return;
        }

        Log.Info("An update did not install. Code " + code + ".");
        string version = _version.SemVer;
        string text = code switch
        {
            "ProcessesStillRunning" => HubStrings.Format("UpdateResultRunning", version),
            "RunningElevated" => HubStrings.Format("UpdateResultElevated", version),
            "ElevationDeclined" => HubStrings.Format("UpdateResultElevationDeclined", version),
            "NotElevated" => HubStrings.Format("UpdateResultNotElevated", version),
            "RunningInOtherSession" => HubStrings.Format("UpdateResultOtherSession", version),
            "DeElevationFailed" => HubStrings.Format("UpdateResultDeElevation", version),
            "InstallerFailed" => HubStrings.Format("UpdateResultInstallerFailed", version),
            "Unexpected" => HubStrings.Format("UpdateResultUnexpected", version),
            _ => HubStrings.Format("UpdateResultNotInstalled", version),
        };

        using ModalReservation? reservation = await ReserveModalAsync();
        if (reservation is null)
        {
            return;
        }

        SetStatus(HubStrings.Get("UpdateStatusNotInstalled"));
        var box = new ClassicMessageBox(
            HubStrings.Get("UpdateNotInstalledTitle"),
            text,
            ClassicMessageIcon.Warning,
            ClassicMessageButtons.Ok,
            primaryText: HubStrings.Get("AboutOkButton"));
        _ = await box.ShowAsync(_hwnd);
    }

    private async Task ShowMessageAsync(string caption, string text, ClassicMessageIcon icon)
    {
        if (IsClosed)
        {
            return;
        }

        _ = await ShowHubDialogAsync(() => new ClassicMessageBox(
            caption,
            text,
            icon,
            ClassicMessageButtons.Ok,
            primaryText: HubStrings.Get("AboutOkButton")).ShowAsync(_hwnd));
    }

    private static void OpenFile(string path)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Exception("The file could not be opened: " + path, ex);
        }
    }
}
