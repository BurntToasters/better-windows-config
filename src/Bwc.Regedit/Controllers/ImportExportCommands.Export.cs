using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Bwc.Core;
#if BWC_E2E
using Bwc.Regedit.CommandLine;
#endif
using Bwc.Regedit.Dialogs;
using Bwc.Regedit.Registry;
using Bwc.Registry;
using Bwc.UI.Dialogs;

namespace Bwc.Regedit.Controllers;

/// <summary>The export half: the dialog, the branch box, the file, and the report.</summary>
internal sealed partial class ImportExportCommands
{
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
        Task<RegistryExportSummary?> exportTask = _context.RunRegistryAsync(
            () => ExportToFile(choice, startKey, scope, store, reader, wholeRemote is not null, cancellation.Token, progressSink),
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

        // Classic has no message after a complete export, so the command ends silently.
        int skipped = (await exportTask)?.KeysSkipped ?? 0;
        if (skipped == 0)
        {
            Log.Info($"Registry Editor export of '{choice.FilePath}' completed.");
            return;
        }

        Log.Warn($"Registry Editor export of '{choice.FilePath}' is not complete: {skipped} key(s) could not be read.");
        _ = await _context.ShowDialogAsync(ErrorDialog.ForMessage(
            Get("MsgCaptionRegistryEditor"),
            string.Format(CultureInfo.CurrentCulture, Get("MsgExportKeysSkipped"), choice.FilePath, skipped),
            ClassicMessageIcon.Warning));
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
    /// Writes the export through a temporary file, so a canceled or failed export changes nothing. Returns the counts of
    /// the walk, or null for a hive file, which RegSaveKey writes as a whole or not at all.
    /// </summary>
    private RegistryExportSummary? ExportToFile(
        ExportFileDialogResult choice,
        RegistryPath? startKey,
        RegistryExportScope scope,
        RegistryStore store,
        RegistryReader reader,
        bool wholeRemote,
        CancellationToken cancellationToken,
        IProgress<ExportProgress> progress)
    {
        if (choice.Format == ExportFileFormat.Hive)
        {
            progress.Report(new ExportProgress(ExportPhase.Starting, startKey!, null, 0, 0, 0));
            ExportFile.Replace(choice.FilePath, temporary => store.SaveKey(startKey!, temporary), cancellationToken);
            return null;
        }

        RegFileFormat format = choice.Format == ExportFileFormat.RegistrationRegedit4 ? RegFileFormat.Regedit4 : RegFileFormat.V5;
        return ExportFile.Write(
            choice.FilePath,
            stream =>
            {
                if (wholeRemote)
                {
                    // HKEY_LOCAL_MACHINE and HKEY_USERS of the connected computer, in one document with one header.
                    return new RegistryExportService(reader).WriteRegFileRoots(
                        [
                            RegistryPath.Parse(RegistryRoot.LocalMachine.DisplayName()),
                            RegistryPath.Parse(RegistryRoot.Users.DisplayName()),
                        ],
                        stream,
                        format,
                        cancellationToken,
                        progress);
                }

                RegistryExportService service = CreateExportService(choice.Range, reader);
                return choice.Format == ExportFileFormat.Text
                    ? service.ExportTextFile(startKey, stream, scope, cancellationToken, progress)
                    : service.WriteRegFile(startKey, stream, format, scope, cancellationToken, progress);
            },
            cancellationToken);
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
            source = new SandboxExportSource(reader, sandboxRoot);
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
