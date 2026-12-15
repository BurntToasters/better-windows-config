using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Bwc.Core;
using Bwc.Regedit.Dialogs;
using Bwc.Regedit.Registry;
using Bwc.UI.Dialogs;
using Bwc.Registry;
using Microsoft.UI.Xaml;

namespace Bwc.Regedit.Controllers;

/// <summary>Import and Export of .reg files.</summary>
internal sealed class ImportExportCommands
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
            : string.Format(CultureInfo.CurrentCulture, Get(RegFileImportReport.MessageKey(result!)), filePath);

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

    private async Task ExportAsync()
    {
        bool hasSelectedKey = _context.TryGetSelectedLocation(out KeyLocation location);
        RegistryPath selectedPath = hasSelectedKey ? location.Path : null!;

        // A key or a computer node on a connected computer exports from that computer. Null for the local registry.
        RemoteRegistryConnection? remote = hasSelectedKey ? location.Connection : ConnectionOfSelectedComputerNode();
        RegistryStore store = hasSelectedKey ? location.Store : _context.StoreFor(remote);
        RegistryReader reader = store.Reader;
        bool computerSelected = _context.IsComputerSelected;
        if (!hasSelectedKey && !computerSelected && remote is null)
        {
            await _context.ShowMessageAsync(Get("DialogExportNoSelection"));
            return;
        }

        string defaultFileName = hasSelectedKey
            ? BuildDefaultExportFileName(selectedPath)
            : BuildDefaultExportFileName("Computer");
        ExportBranchRules branch = BranchRules(hasSelectedKey ? selectedPath : null, reader);
        ExportFileDialogResult? choice = RegeditFileDialogs.Run(
            _context,
            () => CommonFileDialogs.ShowExportSave(_context.WindowHwnd, defaultFileName, hasSelectedKey, branch));
        if (choice is null)
        {
            return;
        }

        // A hive file is one key saved with RegSaveKey, so the hive format needs a selected key, and
        // the whole registry from Computer is only available through the .reg and text writers.
        bool hive = choice.Format == ExportFileFormat.Hive;

        // The whole registry of a connected computer is HKEY_LOCAL_MACHINE and HKEY_USERS in one .reg document.
        RemoteRegistryConnection? wholeRemote =
            remote is not null && choice.Range == ExportFileRange.WholeRegistry ? remote : null;
        // Hive export is local only. A remote key or the whole computer refuses it before any write, with the classic
        // remote text. The whole computer also refuses text, as before.
        bool remoteKeyHive = remote is not null && hasSelectedKey && hive;
        if ((wholeRemote is not null && choice.Format is ExportFileFormat.Hive or ExportFileFormat.Text) || remoteKeyHive)
        {
            await _context.ShowMessageAsync(Get("DialogExportRemoteFormat"));
            return;
        }
        if ((choice.Range == ExportFileRange.SelectedBranch || hive) && !hasSelectedKey)
        {
            await _context.ShowMessageAsync(Get("DialogExportNoSelection"));
            return;
        }

        // Selected branch exports the key typed in the branch edit. OK already checked that it exists, so the
        // tree selection is not used. A hive export of All still saves the selected key.
        RegistryPath? startKey = null;
        if (choice.Range == ExportFileRange.SelectedBranch)
        {
            if (!TryParseBranch(choice.BranchText, out startKey))
            {
                await _context.ShowMessageAsync(Get("DialogExportBranchCaption"), Get("DialogAddressBarKeyNotFound"));
                return;
            }
        }
        else if (hive)
        {
            startKey = selectedPath;
        }

        RegistryExportScope scope = choice.Range == ExportFileRange.WholeRegistry
            ? RegistryExportScope.WholeRegistry
            : RegistryExportScope.Selection;

        using var cancellation = new CancellationTokenSource();
        var progress = new ClassicProgressDialog(
            Get("MsgCaptionRegistryEditor"),
            string.Format(CultureInfo.CurrentCulture, Get("ExportProgressTitle"), Path.GetFileName(choice.FilePath)),
            Get("DialogCancel"),
            cancellation.Cancel);
        progress.SetIndeterminate(Get("ExportProgressPreparing"));

        var progressSink = new ExportProgressSink(
            new Progress<ExportProgress>(update => progress.SetIndeterminate(DescribeExport(update))));

        Task<bool> dialogTask = _context.ShowDialogAsync(progress);
        Task exportTask = _context.RunRegistryAsync(
            () => ExportToFile(choice, startKey, scope, store, reader, wholeRemote, cancellation.Token, progressSink),
            cancellation.Token);

        Exception? error = null;
        bool completed = false;
        bool cancelled = false;

        try
        {
            await Task.WhenAll(exportTask, Task.Delay(ProgressMinimum));
            completed = true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            if (completed && !progress.Cancelled)
            {
                progress.CompleteFromHost();
            }
            else
            {
                cancellation.Cancel();
                CloseQuietly(progress);
            }
        }

        _ = await dialogTask;

        if (error is not null)
        {
            if (IsFileOperationFailure(error))
            {
                LogFileOperationFailure("export", choice.FilePath, error);
                await ShowFileOperationErrorAsync(RegistryAction.ExportFile, choice.FilePath, error);
                return;
            }

            ExceptionDispatchInfo.Capture(error).Throw();
            return;
        }

        if (!completed || cancelled)
        {
            Log.Info($"Registry Editor export of '{choice.FilePath}' was canceled. No file was written.");
            return;
        }

        // Classic regedit does not show a message after a successful export, and the oracle has no
        // export success string. The command ends silently.
        Log.Info($"Registry Editor export of '{choice.FilePath}' completed.");
    }

    /// <summary>The branch edit's rules: the selected key in classic form, the key check, and the missing-key box.</summary>
    private ExportBranchRules BranchRules(RegistryPath? selectedKey, RegistryReader reader) => new(
        selectedKey is null ? string.Empty : ClassicPath(selectedKey),
        text => BranchKeyExists(text, reader),
        Get("DialogExportBranchCaption"),
        Get("DialogAddressBarKeyNotFound"));

    /// <summary>A key in the classic form the branch edit shows: no Computer prefix.</summary>
    private static string ClassicPath(RegistryPath key)
    {
        string display = key.ToDisplayString();
        return display.StartsWith(ComputerPrefix, StringComparison.OrdinalIgnoreCase)
            ? display[ComputerPrefix.Length..]
            : display;
    }

    private const string ComputerPrefix = @"Computer\";

    /// <summary>
    /// Parses a typed branch path. The Computer prefix and trailing backslashes are removed. Whitespace inside the
    /// path, including at the end of a key component, is part of the registry key name and must be preserved.
    /// </summary>
    private static bool TryParseBranch(string text, out RegistryPath? key)
    {
        string candidate = text.TrimStart();
        if (candidate.StartsWith(ComputerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate[ComputerPrefix.Length..];
        }

        candidate = candidate.TrimEnd('\\');
        if (candidate.Length > 0 && RegistryPath.TryParse(candidate, out RegistryPath? parsed) && parsed is not null)
        {
            key = parsed;
            return true;
        }

        key = null;
        return false;
    }

    /// <summary>
    /// Whether a typed branch path names an existing key. Runs on the UI thread from the dialog's OK. A key that exists
    /// but cannot be read throws the classic "cannot be opened" box for that key, which the dialog shows and stays open.
    /// </summary>
    private bool BranchKeyExists(string text, RegistryReader reader)
    {
        if (!TryParseBranch(text, out RegistryPath? key) || key is null)
        {
            return false;
        }

        try
        {
            return reader.KeyExists(key);
        }
        catch (RegistryOperationException ex)
        {
            string display = key.ToDisplayString();
            Log.Warn($"Registry Editor could not check the export branch '{display}': Win32 {ex.Win32Error} ({ex.Message}).");
            ClassicMessage message = _context.Messages.ForUnreadableKey(display, ex.Win32Error);
            throw new ExportBranchUnreadableException(message.Caption, message.Text);
        }
    }

    /// <summary>
    /// Writes the export to a temporary file in the destination folder and moves it into place only
    /// after the writer finished. The temporary file is deleted on cancel or failure, so a canceled
    /// export writes nothing and never truncates an existing destination. A hive export has the same
    /// rule: RegSaveKey creates the temporary file, which is moved over the destination at the end.
    /// </summary>
    private void ExportToFile(
        ExportFileDialogResult choice,
        RegistryPath? startKey,
        RegistryExportScope scope,
        RegistryStore store,
        RegistryReader reader,
        RemoteRegistryConnection? wholeRemote,
        CancellationToken cancellationToken,
        IProgress<ExportProgress> progress)
    {
        string tempPath = choice.FilePath + ".bwc-" + Guid.NewGuid().ToString("N") + ".tmp";
        bool moved = false;

        try
        {
            if (choice.Format == ExportFileFormat.Hive)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report(new ExportProgress(ExportPhase.Starting, startKey!, null, 0, 0, 0));
                store.SaveKey(startKey!, tempPath);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, choice.FilePath, overwrite: true);
                moved = true;
                return;
            }

            if (wholeRemote is not null)
            {
                // HKEY_LOCAL_MACHINE and HKEY_USERS of the connected computer, merged into one document with one header.
                RegFileFormat remoteFormat = choice.Format == ExportFileFormat.RegistrationRegedit4
                    ? RegFileFormat.Regedit4
                    : RegFileFormat.V5;
                // Each key section streams to the temporary file as it is read, as the local whole-registry export does.
                var remoteService = new RegistryExportService(reader);
                IReadOnlyList<RegistryPath> remoteRoots =
                [
                    RegistryPath.Parse(RegistryRoot.LocalMachine.DisplayName()),
                    RegistryPath.Parse(RegistryRoot.Users.DisplayName()),
                ];

                using (var remoteStream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.SequentialScan))
                {
                    remoteService.WriteRegFileRoots(remoteRoots, remoteStream, remoteFormat, cancellationToken, progress);
                    remoteStream.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, choice.FilePath, overwrite: true);
                moved = true;
                return;
            }

            RegistryExportService service = CreateExportService(choice.Range, reader);
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.SequentialScan))
            {
                switch (choice.Format)
                {
                    case ExportFileFormat.RegistrationRegedit4:
                        service.WriteRegFile(startKey, stream, RegFileFormat.Regedit4, scope, cancellationToken, progress);
                        break;

                    case ExportFileFormat.Text:
                        service.ExportTextFile(startKey, stream, scope, cancellationToken, progress);
                        break;

                    default:
                        service.WriteRegFile(startKey, stream, RegFileFormat.V5, scope, cancellationToken, progress);
                        break;
                }

                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, choice.FilePath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                TryDelete(tempPath);
            }
        }
    }

    private RegistryExportService CreateExportService(ExportFileRange range, RegistryReader reader)
    {
#if BWC_E2E
        IRegistryExportSource? source = null;
        if (range == ExportFileRange.WholeRegistry &&
            TryGetSandboxRoot(out RegistryPath sandboxRoot))
        {
            // A GUI test must not read the machine's whole registry into an artifact. The classic
            // roots are still exported through RegFileExporter.ExportWholeRegistry, but HKCU is
            // mapped to the run sandbox and the other roots are empty. The ship build uses the live
            // reader.
            source = new SandboxWholeRegistrySource(reader, sandboxRoot);
        }

        int pauseMs = E2EPauseMs(SlowExportVariable);
        if (pauseMs > 0)
        {
            source = new PacedExportSource(source ?? new ReaderExportSource(reader), pauseMs);
        }

        if (source is not null)
        {
            return new RegistryExportService(source);
        }
#endif

        return new RegistryExportService(reader);
    }

#if BWC_E2E
    /// <summary>
    /// E2E only: the pause in milliseconds per exported key, from BWC_E2E_SLOW_EXPORT_MS. A seeded test
    /// branch finishes in a few seconds, which is too quick for a test to read the progress window and
    /// click Cancel. The value is clamped to 0 through 1000. The ship build never reads this variable.
    /// </summary>
    private const string SlowExportVariable = "BWC_E2E_SLOW_EXPORT_MS";

    /// <summary>
    /// E2E only: the pause in milliseconds per import section, from BWC_E2E_SLOW_IMPORT_MS. The same
    /// rule as the export pause applies: a short file must stay on screen long enough to read.
    /// </summary>
    private const string SlowImportVariable = "BWC_E2E_SLOW_IMPORT_MS";

    private static readonly int SlowImportPauseMs = E2EPauseMs(SlowImportVariable);

    private static int E2EPauseMs(string variable)
    {
        string? configured = Environment.GetEnvironmentVariable(variable);
        return int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
            ? Math.Clamp(ms, 0, 1000)
            : 0;
    }

    /// <summary>E2E only: reads the live registry through the reader and pauses before each key.</summary>
    private sealed class ReaderExportSource : IRegistryExportSource
    {
        private readonly RegistryReader _reader;

        internal ReaderExportSource(RegistryReader reader)
        {
            _reader = reader;
        }

        public RegistryKeyInfo GetKeyInfo(RegistryPath path, CancellationToken cancellationToken = default) =>
            _reader.GetKeyInfo(path, cancellationToken);

        public IReadOnlyList<RegistryValueInfo> EnumerateValues(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            _reader.EnumerateValues(path, cancellationToken);

        public IReadOnlyList<string> EnumerateSubKeyNames(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            _reader.EnumerateSubKeyNames(path, cancellationToken);
    }

    /// <summary>
    /// E2E only: wraps another source and pauses once per key, at its value read. The pause ends early on
    /// cancel, and the export then stops with OperationCanceledException as in the ship build.
    /// </summary>
    private sealed class PacedExportSource : IRegistryExportSource
    {
        private readonly IRegistryExportSource _inner;
        private readonly int _pauseMs;

        internal PacedExportSource(IRegistryExportSource inner, int pauseMs)
        {
            _inner = inner;
            _pauseMs = pauseMs;
        }

        public RegistryKeyInfo GetKeyInfo(RegistryPath path, CancellationToken cancellationToken = default) =>
            _inner.GetKeyInfo(path, cancellationToken);

        public IReadOnlyList<RegistryValueInfo> EnumerateValues(
            RegistryPath path,
            CancellationToken cancellationToken = default)
        {
            // Every writer reads each key's values once, so the pause lands once per key in each format.
            _ = cancellationToken.WaitHandle.WaitOne(_pauseMs);
            cancellationToken.ThrowIfCancellationRequested();
            return _inner.EnumerateValues(path, cancellationToken);
        }

        public IReadOnlyList<string> EnumerateSubKeyNames(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            _inner.EnumerateSubKeyNames(path, cancellationToken);
    }
#endif

#if BWC_E2E
    private static bool TryGetSandboxRoot(out RegistryPath sandboxRoot)
    {
        sandboxRoot = null!;
        string? configured = Environment.GetEnvironmentVariable("BWC_E2E_SANDBOX_ROOT");
        if (string.IsNullOrWhiteSpace(configured) ||
            !RegistryPath.TryParse(configured.Trim(), out RegistryPath? parsed) ||
            parsed is null)
        {
            return false;
        }

        sandboxRoot = parsed;
        return true;
    }

    /// <summary>
    /// E2E-only whole-registry source: the five classic roots are present, HKCU and everything below
    /// it map to the run sandbox, and the other roots contribute no keys. Exported paths keep the
    /// classic root names, so the document still proves the root order.
    /// </summary>
    private sealed class SandboxWholeRegistrySource : IRegistryExportSource
    {
        private readonly RegistryReader _reader;
        private readonly RegistryPath _sandboxRoot;

        internal SandboxWholeRegistrySource(RegistryReader reader, RegistryPath sandboxRoot)
        {
            _reader = reader;
            _sandboxRoot = sandboxRoot;
        }

        public RegistryKeyInfo GetKeyInfo(RegistryPath path, CancellationToken cancellationToken = default)
        {
            if (TryMap(path, out RegistryPath mapped))
            {
                return _reader.GetKeyInfo(mapped, cancellationToken);
            }

            return new RegistryKeyInfo(
                path.Root.DisplayName(),
                path,
                subKeyCount: 0,
                valueCount: 0,
                DateTime.UnixEpoch,
                maxSubKeyNameLength: 0,
                maxValueNameLength: 0,
                maxValueDataLength: 0,
                className: string.Empty);
        }

        public IReadOnlyList<RegistryValueInfo> EnumerateValues(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            TryMap(path, out RegistryPath mapped)
                ? _reader.EnumerateValues(mapped, cancellationToken)
                : Array.Empty<RegistryValueInfo>();

        public IReadOnlyList<string> EnumerateSubKeyNames(
            RegistryPath path,
            CancellationToken cancellationToken = default) =>
            TryMap(path, out RegistryPath mapped)
                ? _reader.EnumerateSubKeyNames(mapped, cancellationToken)
                : Array.Empty<string>();

        private bool TryMap(RegistryPath path, out RegistryPath mapped)
        {
            if (path.Root != RegistryRoot.CurrentUser)
            {
                mapped = null!;
                return false;
            }

            mapped = _sandboxRoot;
            foreach (string component in path.Components)
            {
                mapped = mapped.Append(component);
            }

            return true;
        }
    }
#endif

    private string DescribeExport(ExportProgress update) =>
        update.Phase switch
        {
            ExportPhase.Starting => Get("ExportProgressPreparing"),
            ExportPhase.KeySkipped =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    Get("ExportProgressSkipped"),
                    update.KeysExported,
                    update.ValuesExported),
            _ =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    Get("ExportProgressCounts"),
                    update.KeysExported,
                    update.ValuesExported),
        };

    private string BuildDefaultExportFileName(RegistryPath path) =>
        BuildDefaultExportFileName(
            path.Components.Count == 0 ? path.Root.DisplayName() : path.Components[^1]);

    private string BuildDefaultExportFileName(string source)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(source.Length);
        foreach (char character in source)
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
        }

        string name = builder.ToString().Trim().TrimEnd('.');
        return (name.Length == 0 ? Get("ExportFallbackName") : name) + ".reg";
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

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Registry Editor could not delete the partial export '{path}': {ex.Message}");
        }
    }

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
    /// Counts every import report on the worker thread, but posts to the UI only for the first
    /// section, the last section, and every few sections in between. The counts remain exact for the
    /// cancel log even when the UI skipped a report.
    /// </summary>
    private sealed class ImportProgressSink : IProgress<ImportProgress>
    {
        private readonly IProgress<ImportProgress> _ui;

        internal ImportProgressSink(IProgress<ImportProgress> ui)
        {
            _ui = ui;
        }

        public int CompletedSections { get; private set; }

        public int TotalSections { get; private set; }

        public void Report(ImportProgress value)
        {
            CompletedSections = value.CompletedSections;
            TotalSections = value.TotalSections;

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

    /// <summary>
    /// Forwards the export progress stream to the window. Every event is forwarded, so the window shows
    /// the first key at once. The engine throttles key progress (100 ms), so the sink does not count;
    /// per-value events are dropped because the key report already carries the running value count.
    /// </summary>
    private sealed class ExportProgressSink : IProgress<ExportProgress>
    {
        private readonly IProgress<ExportProgress> _ui;

        internal ExportProgressSink(IProgress<ExportProgress> ui)
        {
            _ui = ui;
        }

        public void Report(ExportProgress value)
        {
            if (value.Phase is ExportPhase.Starting or ExportPhase.Completed or ExportPhase.KeySkipped or ExportPhase.KeyExported)
            {
                _ui.Report(value);
            }
        }
    }
}
