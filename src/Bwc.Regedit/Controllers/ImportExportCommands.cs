using System.Globalization;
using System.Runtime.ExceptionServices;
using Bwc.Core;
using Bwc.Regedit.Dialogs;
using Bwc.Regedit.Registry;
using Bwc.UI.Dialogs;
using Bwc.Registry;

namespace Bwc.Regedit.Controllers;

/// <summary>Import and Export of .reg files.</summary>
internal sealed partial class ImportExportCommands
{
    /// <summary>
    /// The shortest time a progress dialog stays up. It keeps a fast import or export from flashing
    /// a window that the user cannot read or cancel.
    /// </summary>
    private static readonly TimeSpan ProgressMinimum = TimeSpan.FromMilliseconds(700);

    private const int ImportProgressEverySections = 20;

    private readonly RegeditContext _context;

    /// <summary>.reg files forwarded by a second launch while the window was busy. They run in arrival order.</summary>
    private readonly Queue<string> _pendingRegFiles = new();

    public ImportExportCommands(RegeditContext context)
    {
        _context = context;
        _context.BecameIdle += OnBecameIdle;
    }

    private string Get(string key) => _context.Messages.Get(key);

    public void Import() => _context.StartCommand(ImportAsync);

    public void Export() => _context.StartCommand(ExportAsync);

    /// <summary>
    /// Imports a .reg file named on the command line or sent by a second launch. Classic regedit asks
    /// first (RT_STRING 304), then reports the result (RT_STRING 228).
    /// </summary>
    public void ImportRegistryFile(string filePath)
    {
        if (_context.IsBusy)
        {
            // A dialog, a write, or a command is running. The file waits for an idle window and is never dropped.
            _pendingRegFiles.Enqueue(filePath);
            Log.Info("Registry Editor queued a .reg file from a second launch until the window is idle.");
            return;
        }

        _context.StartCommand(() => ImportPathAsync(filePath));
    }

    private void OnBecameIdle(object? sender, EventArgs e) => RunNextPendingRegFile();

    /// <summary>Starts the next queued .reg file, only when nothing is busy. The rest wait for the next idle.</summary>
    private void RunNextPendingRegFile()
    {
        if (_pendingRegFiles.Count == 0 || _context.IsBusy)
        {
            return;
        }

        string next = _pendingRegFiles.Dequeue();
        _context.StartCommand(() => ImportPathAsync(next));
    }

    private async Task ImportPathAsync(string filePath)
    {
        string caption = Get("MsgCaptionRegistryEditor");
        if (!File.Exists(filePath))
        {
            await _context.ShowMessageAsync(caption, string.Format(CultureInfo.CurrentCulture, Get("MsgImportFileMissing"), filePath));
            return;
        }

        var confirm = new ConfirmDialog(
            caption,
            string.Format(CultureInfo.CurrentCulture, Get("MsgImportConfirm"), filePath),
            Get("DialogYes"),
            Get("DialogNo"));
        if (!await _context.ShowDialogAsync(confirm))
        {
            return;
        }

        await ImportFileAsync(filePath);
    }

    /// <summary>
    /// File > Import. The file is chosen first. A .reg file asks dialog 115 for its computer when at least one computer
    /// is connected. A binary hive restores locally, because hive operations are refused on a remote store.
    /// </summary>
    private async Task ImportAsync()
    {
        ImportFileDialogResult? choice = RegeditFileDialogs.ShowImport(_context);
        if (choice is null)
        {
            return;
        }

        if (choice.Format == ImportFileFormat.Hive)
        {
            if (RegeditSelectionGuards.IsRemoteSelected(_context))
            {
                // A hive restore runs onto a local key. The remote store refuses hive operations (section 15.4).
                await _context.ShowMessageAsync(Get("DialogRemoteReadOnly"));
                return;
            }

            await RestoreHiveAsync(choice.FilePath);
            return;
        }

        RemoteRegistryConnection? target = null;
        if (_context.RemoteConnections.Count > 0)
        {
            (bool chosen, RemoteRegistryConnection? connection) = await ChooseImportTargetAsync();
            if (!chosen)
            {
                return;
            }

            target = connection;
        }

        await ImportFileAsync(choice.FilePath, target);
    }

    /// <summary>
    /// Dialog 115: the computer a .reg file is imported into. The local computer is first and selected. Returns
    /// chosen false when the user cancelled. The connection is null for the local computer.
    /// </summary>
    private async Task<(bool Chosen, RemoteRegistryConnection? Connection)> ChooseImportTargetAsync()
    {
        string localName = Environment.MachineName;
        var names = new List<string> { localName };
        names.AddRange(_context.RemoteConnections.Select(open => open.ComputerName));

        var dialog = new ImportComputerDialog(
            Get("MsgImportRegistryFileCaption"),
            Get("ImportComputerLabel"),
            names,
            Get("DialogOk"),
            Get("DialogCancel"));

        if (!await _context.ShowDialogAsync(dialog))
        {
            return (false, null);
        }

        string selected = dialog.SelectedName;
        if (string.Equals(selected, localName, StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        RemoteRegistryConnection? connection = _context.RemoteConnections.FirstOrDefault(candidate =>
            string.Equals(candidate.ComputerName, selected, StringComparison.OrdinalIgnoreCase));
        if (connection is null)
        {
            Log.Warn($"Registry Editor could not find the selected import target '{selected}'.");
            return (false, null);
        }

        return (true, connection);
    }

    /// <summary>
    /// File > Import with the Registry Hive Files filter: restores a binary hive onto the selected key
    /// (RegRestoreKey). Classic requires the privilege, so a process without elevation is refused with
    /// string 126 and nothing runs. The restore replaces every value and subkey of the key, so it asks
    /// first with strings 55 and 56.
    /// </summary>
    private async Task RestoreHiveAsync(string filePath)
    {
        if (!_context.TryGetSelectedKeyPath(out RegistryPath key))
        {
            await _context.ShowMessageAsync(
                Get("MsgCaptionRegistryEditor"),
                string.Format(CultureInfo.CurrentCulture, Get("MsgImportInvalidKey"), filePath));
            return;
        }

        if (!RegeditSelectionGuards.IsElevated())
        {
            Log.Info($"Registry Editor refused to restore '{filePath}' because the process is not elevated.");
            await _context.ShowMessageAsync(
                Get("MsgCaptionRegistryEditor"),
                string.Format(CultureInfo.CurrentCulture, Get("MsgImportPrivileges"), filePath));
            return;
        }

        var confirm = new ConfirmDialog(
            Get("MsgRestoreKeyCaption"),
            string.Format(CultureInfo.CurrentCulture, Get("MsgRestoreKeyConfirm"), key.ToDisplayString()),
            Get("DialogYes"),
            Get("DialogNo"));
        if (!await _context.ShowDialogAsync(confirm))
        {
            return;
        }

        try
        {
            await _context.RunRegistryWriteAsync(() => _context.Store.RestoreKey(key, filePath));
        }
        catch (RegistryOperationException ex)
        {
            LogFileOperationFailure("restore", filePath, ex);
            await ShowFileOperationErrorAsync(RegistryAction.ImportFile, filePath, ex);
            return;
        }

        Log.Info($"Registry Editor restored '{filePath}' onto '{key.ToDisplayString()}'.");
        await RefreshAfterImportAsync(key.ToDisplayString());
    }

    /// <summary>
    /// Applies a .reg file behind the classic Import progress window (DLG-019). That window has no
    /// Cancel button and no close box, so the import always runs to the end. The importer runs on the
    /// thread pool and reports sections to the window. A skipped line does not change the result. A
    /// refused file shows its own text, and a rejected write shows string 132. The import keeps going
    /// after a rejected write, as classic regedit does. A remote target writes through its connection. A missing file
    /// shows string 135, and a registry that cannot be read shows string 131, both with the computer name.
    /// </summary>
    private async Task ImportFileAsync(string filePath, RemoteRegistryConnection? target = null)
    {
        string caption = Get("MsgCaptionRegistryEditor");
        string? selectedPath = _context.Shell.TreeContent.SelectedNode?.RegistryPath;

        if (target is not null && !File.Exists(filePath))
        {
            Log.Warn($"Registry Editor could not import '{filePath}' into '{target.ComputerName}': the file does not exist.");
            await _context.ShowMessageAsync(
                caption,
                string.Format(CultureInfo.CurrentCulture, Get("MsgImportRemoteFileMissing"), filePath, target.ComputerName));
            return;
        }

        RegeditContext.Pane focusBefore = _context.FocusedPane();
        ImportProgressDialog? progress = OpenImportProgress(filePath);

        var progressSink = new ImportProgressSink(
            new Progress<ImportProgress>(update => progress?.SetProgress(update.CompletedSections, update.TotalSections)));

        // The import runs under the write gate: the owner is disabled and a close request is held until it ends.
        RegistryStore store = target is null ? RegeditWritePolicy.CreateStore() : _context.StoreFor(target);
        Task<RegFileImportResult> importTask = _context.RunRegistryWriteAsync(() =>
        {
            if (target is not null)
            {
                // Reading HKEY_USERS first makes a connection that cannot be read fail before any write (string 131).
                // GetKeyInfo queries the remote key. KeyExists on a root only pins the handle and makes no call.
                _ = store.Reader.GetKeyInfo(RegistryPath.Parse("HKEY_USERS"));
            }

            return RegFileImporter.ApplyFile(store, filePath, CancellationToken.None, progressSink);
        });

        RegFileImportResult? result = null;
        Exception? error = null;

        try
        {
            await Task.WhenAll(importTask, Task.Delay(ProgressMinimum));
            result = await importTask;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            CloseImportProgress(progress, focusBefore);
        }

        if (error is not null)
        {
            if (target is not null && IsRemoteAccessFailure(error))
            {
                Log.Warn($"Registry Editor could not import '{filePath}' into '{target.ComputerName}': {error.GetType().Name}: {error.Message}");
                await _context.ShowErrorAsync(new ClassicMessage(
                    caption,
                    string.Format(CultureInfo.CurrentCulture, Get("MsgImportRemoteAccess"), filePath, target.ComputerName)).ToErrorDialog());
                return;
            }

            if (IsFileOperationFailure(error))
            {
                LogFileOperationFailure("import", filePath, error);
                await ShowFileOperationErrorAsync(RegistryAction.ImportFile, filePath, error);
                return;
            }

            ExceptionDispatchInfo.Capture(error).Throw();
            return;
        }

        RegFileImportReport.LogOutcome(filePath, result!);
        await RefreshAfterImportAsync(selectedPath);

        // A remote import that succeeded names the computer (string 128). Every other outcome uses the local text.
        string message = target is not null && !RegFileImportReport.IsFailure(result!)
            ? string.Format(CultureInfo.CurrentCulture, Get("MsgImportRemoteSucceeded"), filePath, target.ComputerName)
            : string.Format(CultureInfo.CurrentCulture, Get(RegFileImportReport.MessageKey(result!, filePath)), filePath);

        // A refused file or a failed write keeps the error icon. A successful import shows the information icon.
        ClassicMessageIcon icon = RegFileImportReport.IsFailure(result!)
            ? ClassicMessageIcon.Error
            : ClassicMessageIcon.Information;
        _ = await _context.ShowDialogAsync(ErrorDialog.ForMessage(caption, message, icon));
    }

    /// <summary>
    /// True when a remote import could not reach the registry: a failed read of the connection
    /// (RegistryOperationException) or a disposed connection (ObjectDisposedException). Both come before any write.
    /// </summary>
    private static bool IsRemoteAccessFailure(Exception exception) =>
        exception is RegistryOperationException or ObjectDisposedException;

    /// <summary>
    /// Shows the DLG-019 window and marks a dialog open, as ShowDialogAsync does for a modal dialog. When the
    /// window cannot be shown, or another modal is open, the import runs without a window.
    /// </summary>
    private ImportProgressDialog? OpenImportProgress(string filePath)
    {
        if (_context.DialogOpen)
        {
            Log.Warn("Registry Editor ignored the import progress window because another modal is already open.");
            return null;
        }

        if (_context.WindowHwnd == 0)
        {
            Log.Warn("Registry Editor ignored the import progress window because the window handle is not attached.");
            return null;
        }

        ImportProgressDialog? progress = ImportProgressDialog.TryShow(
            _context.WindowHwnd,
            Get("MsgImportRegistryFileCaption"),
            Get("ImportProgressFileLabel"),
            Path.GetFileName(filePath));
        if (progress is not null)
        {
            _context.DialogOpen = true;
        }

        return progress;
    }

    /// <summary>
    /// Destroys the DLG-019 window after the import ends. The owner is enabled and activated first, then the
    /// dialog is marked closed and the pane that had focus gets it back, as ShowDialogAsync does.
    /// </summary>
    private void CloseImportProgress(ImportProgressDialog? progress, RegeditContext.Pane focusBefore)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Complete();
        }
        finally
        {
            _context.DialogOpen = false;
        }

        try
        {
            _context.RestorePaneFocus?.Invoke(focusBefore);
        }
        catch (Exception ex)
        {
            Log.Warn("Registry Editor could not restore focus after the import progress window: " + ex.Message);
        }
    }

    private async Task RefreshAfterImportAsync(string? selectedPath)
    {
        await _context.RefreshTreeAsync(selectedPath, mutation: true);
        await _context.RefreshValuesAsync(selectRawName: null);
    }

    /// <summary>The connection of a selected connected-computer node, <c>\\COMPUTER</c>. Null for any other node.</summary>
    private RemoteRegistryConnection? ConnectionOfSelectedComputerNode()
    {
        string? displayPath = _context.Shell.TreeContent.SelectedNode?.RegistryPath;
        if (displayPath is not { Length: > 0 } || !displayPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        return _context.RemoteConnections.FirstOrDefault(connection =>
            string.Equals(
                RemoteRegistryTreeSource.DisplayPrefix(connection.ComputerName),
                displayPath,
                StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsFileOperationFailure(Exception exception) =>
        exception is RegFileParseException
            or RegistryOperationException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;

    private static void LogFileOperationFailure(string operation, string path, Exception exception) =>
        Log.Warn(
            $"Registry Editor {operation} of '{path}' failed: {exception.GetType().Name}: {exception.Message}");

    private static void CloseQuietly(ModalDialogWindow window)
    {
        try
        {
            window.Close();
        }
        catch (Exception)
        {
            // The dialog was already closed or never shown. There is nothing else to release.
        }
    }

    /// <summary>
    /// Shows the classic text for a failed import or export. The text names the file the user chose.
    /// The engine detail stays in the log.
    /// </summary>
    private Task ShowFileOperationErrorAsync(RegistryAction action, string filePath, Exception exception) =>
        _context.ShowErrorAsync(_context.Messages.ForFileError(action, exception, filePath).ToErrorDialog());

    /// <summary>
    /// Posts an import report to the UI only for the first section, the last section, and every few sections in
    /// between, so a large file does not flood the dispatcher.
    /// </summary>
    private sealed class ImportProgressSink : IProgress<ImportProgress>
    {
        private readonly IProgress<ImportProgress> _ui;

        internal ImportProgressSink(IProgress<ImportProgress> ui)
        {
            _ui = ui;
        }

        public void Report(ImportProgress value)
        {
            if (value.CompletedSections == 1 ||
                value.CompletedSections == value.TotalSections ||
                value.CompletedSections % ImportProgressEverySections == 0)
            {
                _ui.Report(value);
            }

#if BWC_E2E
            // E2E only: the pause runs on the worker thread after the section is counted.
            if (SlowImportPauseMs > 0)
            {
                Thread.Sleep(SlowImportPauseMs);
            }
#endif
        }
    }
}
