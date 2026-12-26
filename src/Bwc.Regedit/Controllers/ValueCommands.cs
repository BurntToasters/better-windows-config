using System.Globalization;
using Bwc.Core;
using Bwc.Registry;
using Bwc.UI.Dialogs;
using WinRT.Interop;
using Bwc.UI.List;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Bwc.Regedit.Controllers;

/// <summary>Value commands: new, modify, rename, delete, the hex viewer and editor, and binary data.</summary>
internal sealed class ValueCommands
{
    private readonly RegeditContext _context;
    private int _modifyInFlight;

    public ValueCommands(RegeditContext context)
    {
        _context = context;
    }

    public enum NewValueKind
    {
        String,
        ExpandableString,
        Binary,
        Dword,
        Qword,
        MultiString,
    }

    private string Get(string key) => _context.Messages.Get(key);

    public void NewValue(NewValueKind kind) => _context.StartCommand(() => NewValueAsync(kind));

    public void DeleteValues() => _context.StartCommand(DeleteValuesAsync);

    /// <summary>Opens the editor for an Entered or double-clicked value. It is the same dispatch as Modify.</summary>
    public void ActivateValue(DetailsRow row) => _context.StartCommand(() => ModifyValueAsync(row));

    /// <summary>Applies an inline rename that the list committed for one of its rows.</summary>
    public void RenameFromList(DetailsRow row, string newName)
    {
        // The key is read here, before the command starts, so it is the key the edit began in. A row that is no
        // longer in the bound list was cancelled by a key change, and nothing is written.
        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store) ||
            _context.Shell.ListContent.DisplayIndexOf(row) < 0)
        {
            Log.Info("Registry Editor cancelled a rename whose value is no longer in the list.");
            return;
        }

        _context.StartCommand(async () =>
        {
            if (row.IsDefault || !_context.TryGetRawValueName(row, out string oldName))
            {
                await _context.ShowMessageAsync(Get("DialogDefaultValueLocked"));
                return;
            }

            if (IsNotAddressable(oldName))
            {
                await _context.ShowMessageAsync(Get("DialogInvalidValueName"));
                return;
            }

            await RenameValueCoreAsync(key, store, oldName, newName);
        });
    }

    /// <summary>
    /// True for a value name that no name-based call can address: one with an embedded NUL. The list still shows
    /// such a value, and every command on it is refused with the classic invalid-name text (list.md section 11).
    /// </summary>
    private static bool IsNotAddressable(string rawName) => rawName.Contains('\0');

    /// <summary>Opens the read-only binary viewer for the single selected value.</summary>
    public void DisplayBinaryData() => _context.StartCommand(ShowBinaryDataAsync);

    public void ModifyBinaryData() => _context.StartCommand(ModifyBinaryDataAsync);

    public void ModifySelectedValue() => _context.StartCommand(() => ModifyValueAsync(null));

    private async Task ShowBinaryDataAsync()
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored Display Binary Data because another modal is open or the window handle is not attached.");
            return;
        }

        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store))
        {
            await _context.ShowMessageAsync(Get("DialogNoSelection"));
            return;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (rows.Count != 1 || !_context.TryGetRawValueName(rows[0], out string rawName))
        {
            await _context.ShowMessageAsync(Get("DialogHexNoSelection"));
            return;
        }

        if (IsNotAddressable(rawName))
        {
            await _context.ShowMessageAsync(Get("DialogInvalidValueName"));
            return;
        }

        RegistryValueInfo? value;
        try
        {
            value = await _context.RunRegistryAsync(() => store.Reader.ReadValue(key, rawName));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.ReadValue, ValueLabel(rawName));
            return;
        }

        if (value is null)
        {
            await ShowValueReadErrorAsync(rawName, forEdit: false);
            return;
        }

        await ShowReadOnlyViewerAsync(rows[0].Name, key, value);
        _ = _context.Shell.ListContent.Focus(FocusState.Programmatic);
    }

    /// <summary>Shows the read-only binary viewer for a value. The bytes are not written back.</summary>
    private async Task ShowReadOnlyViewerAsync(string displayName, RegistryPath key, RegistryValueInfo value)
    {
        // The classic Binary Data dialog has an OK button, so the viewer keeps its default OK text.
        var dialog = new HexViewerDialog(Get("DialogHexTitle"));
        dialog.SetValue(
            displayName,
            key.ToDisplayString(),
            value.Data,
            RegistryValueTypeExtensions.ToDisplayName(value.Type));

        _ = await _context.ShowDialogAsync(dialog);
    }

    /// <summary>
    /// The resource list types hold hardware resource data. Modify and Modify Binary Data open them
    /// read-only.
    /// </summary>
    private static bool IsReadOnlyResourceType(uint type) =>
        type is (uint)RegistryValueType.ResourceList
            or (uint)RegistryValueType.FullResourceDescriptor
            or (uint)RegistryValueType.ResourceRequirementsList;

    /// <summary>Opens the Device Specific Data bytes (Data...) in the binary viewer, owned by the resource viewer.</summary>
    private async Task ShowDeviceDataAsync(nint owner, byte[] data)
    {
        var viewer = new HexViewerDialog(Get("DialogHexTitle"));
        viewer.SetValue(Get("DialogDeviceSpecificData"), string.Empty, data, null);
        _ = await viewer.ShowAsync(owner);
    }

    /// <summary>
    /// Shows the classic viewer for a resource value. Malformed data opens the viewer with the rows that parsed (classic
    /// crashes or opens nothing here), and the value error is then owned by that viewer. The viewer is read-only.
    /// </summary>
    private async Task ShowResourceViewerAsync(string rawName, RegistryValueInfo value)
    {
        ModalDialogWindow dialog = ResourceViewerFactory.Create(value.Type, value.Data, ShowDeviceDataAsync, out bool malformed);
        if (!malformed)
        {
            _ = await _context.ShowDialogAsync(dialog);
            return;
        }

        // The error waits for the viewer to become active, so no other app can take the foreground in between.
        ErrorDialog error = ValueReadError(rawName, forEdit: false);
        void OnFirstActivation(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                return;
            }

            dialog.Activated -= OnFirstActivation;
            _ = dialog.DispatcherQueue.TryEnqueue(() => error.ShowAsync(WindowNative.GetWindowHandle(dialog)).Forget("value error dialog"));
        }

        dialog.Activated += OnFirstActivation;
        _ = await _context.ShowDialogAsync(dialog);
    }

    /// <summary>
    /// Opens the hex editor for a value whose type has no typed editor, or for Modify Binary Data. The
    /// value is read on the thread pool and written back with its original type when the dialog accepts.
    /// </summary>
    private async Task EditValueHexAsync(DetailsRow activatedRow)
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored value editing because another modal is open or the window handle is not attached.");
            return;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (rows.Count != 1 || !ReferenceEquals(rows[0], activatedRow))
        {
            return;
        }

        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store) ||
            !_context.TryGetRawValueName(activatedRow, out string rawName))
        {
            return;
        }

        if (IsNotAddressable(rawName))
        {
            await _context.ShowMessageAsync(Get("DialogInvalidValueName"));
            return;
        }

        RegistryValueInfo? value;
        try
        {
            value = await _context.RunRegistryAsync(() => store.Reader.ReadValue(key, rawName));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.ReadValue, ValueLabel(rawName));
            return;
        }

        if (value is null)
        {
            await ShowValueReadErrorAsync(rawName, forEdit: true);
            return;
        }

        if (IsReadOnlyResourceType(value.Type))
        {
            // Hardware resource data opens its classic viewer read-only, so a typed edit cannot change device resources.
            await ShowResourceViewerAsync(rawName, value);
            _ = _context.Shell.ListContent.Focus(FocusState.Programmatic);
            return;
        }

        var dialog = new HexEditorDialog(Get("DialogHexEditTitle"));
        dialog.SetValue(activatedRow.Name, value.Data);

        bool accepted = await _context.ShowDialogAsync(dialog);
        _ = _context.Shell.ListContent.Focus(FocusState.Programmatic);
        if (!accepted)
        {
            return;
        }

        byte[] editedData = dialog.Data;
        if (editedData.AsSpan().SequenceEqual(value.Data))
        {
            return;
        }

        try
        {
            await _context.RunRegistryWriteAsync(
                () => store.SetValue(key, rawName, (RegistryValueType)value.Type, editedData));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(rawName));
            return;
        }

        await _context.RefreshWrittenValuesAsync(key, store, rawName);
    }

    private async Task ModifyBinaryDataAsync()
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored Modify Binary Data because another modal is open or the window handle is not attached.");
            return;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (rows.Count != 1)
        {
            await _context.ShowMessageAsync(Get("DialogHexNoSelection"));
            return;
        }

        // The menus enable this command for any single value. A typed value is intentionally editable
        // here and is written back with its type.
        await EditValueHexAsync(rows[0]);
    }

    /// <summary>
    /// The one dispatch for Modify, Enter, and double-click. REG_SZ and REG_EXPAND_SZ open Edit String,
    /// REG_DWORD opens Edit DWORD, REG_QWORD opens Edit QWORD, and REG_MULTI_SZ opens Edit Multi-String.
    /// Every other type opens Edit Binary, as classic regedit does. The activated row is given for Enter
    /// and double-click, and must be the only selected row. Modify passes null and uses the selection.
    /// </summary>
    private async Task ModifyValueAsync(DetailsRow? activated)
    {
        // A second Enter or double-click while the first one is still reading the value would open a
        // second editor, which the dialog gate then refuses. Only one dispatch runs at a time.
        if (Interlocked.CompareExchange(ref _modifyInFlight, 1, 0) != 0)
        {
            Log.Info("Registry Editor ignored a repeated Modify while a value editor was being opened.");
            return;
        }

        try
        {
            await ModifyValueCoreAsync(activated);
        }
        finally
        {
            Volatile.Write(ref _modifyInFlight, 0);
        }
    }

    private async Task ModifyValueCoreAsync(DetailsRow? activated)
    {
        if (_context.DialogOpen || _context.WindowHwnd == 0)
        {
            Log.Warn(
                "Registry Editor ignored Modify because another modal is open or the window handle is not attached.");
            return;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        if (activated is not null)
        {
            // A stale activation, for a row that is no longer the single selection, does nothing.
            if (rows.Count != 1 || !ReferenceEquals(rows[0], activated))
            {
                return;
            }
        }
        else if (rows.Count != 1)
        {
            await _context.ShowMessageAsync(Get("DialogNoSelection"));
            return;
        }

        DetailsRow row = rows[0];
        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store))
        {
            if (activated is null)
            {
                await _context.ShowMessageAsync(Get("DialogNoSelection"));
            }

            return;
        }

        if (row.IsSynthetic)
        {
            await EditSyntheticDefaultAsync(key, store);
            return;
        }

        if (!_context.TryGetRawValueName(row, out string rawName))
        {
            return;
        }

        if (IsNotAddressable(rawName))
        {
            await _context.ShowMessageAsync(Get("DialogInvalidValueName"));
            return;
        }

        RegistryValueInfo? value;
        try
        {
            value = await _context.RunRegistryAsync(() => store.Reader.ReadValue(key, rawName));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.ReadValue, ValueLabel(rawName));
            return;
        }

        if (value is null)
        {
            await ShowValueReadErrorAsync(rawName, forEdit: true);
            return;
        }

        bool saved;
        switch ((RegistryValueType)value.Type)
        {
            case RegistryValueType.String:
                saved = await EditStringValueAsync(key, store, rawName, value, expandable: false);
                break;
            case RegistryValueType.ExpandString:
                saved = await EditStringValueAsync(key, store, rawName, value, expandable: true);
                break;
            case RegistryValueType.Dword when !RegistryValueCodec.IsValidDword(value.Data):
            case RegistryValueType.Qword when !RegistryValueCodec.IsValidQword(value.Data):
                // A number with the wrong data length has no typed editor. Classic regedit opens the
                // binary editor, which keeps the bytes and the type.
                await EditValueHexAsync(row);
                return;
            case RegistryValueType.Dword:
                saved = await EditDwordValueAsync(key, store, rawName, value);
                break;
            case RegistryValueType.Qword:
                saved = await EditQwordValueAsync(key, store, rawName, value);
                break;
            case RegistryValueType.MultiString:
                saved = await EditMultiStringValueAsync(key, store, rawName, value);
                break;
            default:
                // Every other type has no typed editor. The hex editor keeps the bytes and the type.
                await EditValueHexAsync(row);
                return;
        }

        if (saved)
        {
            await _context.RefreshWrittenValuesAsync(key, store, rawName);
        }
    }

    /// <summary>
    /// Edit String for the synthetic (Default) row, which has no value behind it. Accepting the dialog
    /// writes the default value, as classic regedit does.
    /// </summary>
    private async Task EditSyntheticDefaultAsync(RegistryPath key, RegistryStore store)
    {
        var dialog = new StringValueDialog(
            Get("DialogEditStringTitle"),
            string.Empty,
            RegistryValueDisplay.FormatName(string.Empty));

        if (!await _context.ShowDialogAsync(dialog))
        {
            return;
        }

        string editedValue = dialog.Value;
        try
        {
            await _context.RunRegistryWriteAsync(() => store.SetString(key, string.Empty, editedValue));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(string.Empty));
            return;
        }

        await _context.RefreshWrittenValuesAsync(key, store, string.Empty);
    }

    // The four editors below return false, with no write, after OK without an edit: the editor can show less than the
    // stored data holds, and another program can have changed the value while the editor was open.

    private async Task<bool> EditStringValueAsync(
        RegistryPath key, RegistryStore store,
        string rawName,
        RegistryValueInfo value,
        bool expandable)
    {
        var dialog = new StringValueDialog(
            Get(expandable ? "DialogEditExpandableTitle" : "DialogEditStringTitle"),
            RegistryValueCodec.DecodeString(value.Data),
            RegistryValueDisplay.FormatName(rawName));

        if (!await _context.ShowDialogAsync(dialog) || !dialog.Changed)
        {
            return false;
        }

        string editedValue = dialog.Value;
        try
        {
            await _context.RunRegistryWriteAsync(() =>
            {
                if (expandable)
                {
                    store.SetExpandString(key, rawName, editedValue);
                }
                else
                {
                    store.SetString(key, rawName, editedValue);
                }
            });

            return true;
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(rawName));
            return false;
        }
    }

    private async Task<bool> EditDwordValueAsync(
        RegistryPath key, RegistryStore store,
        string rawName,
        RegistryValueInfo value)
    {
        if (!RegistryValueCodec.IsValidDword(value.Data))
        {
            return false;
        }

        uint storedValue = RegistryValueCodec.DecodeDword(value.Data);
        var dialog = new DwordValueDialog(
            Get("DialogEditDwordTitle"),
            storedValue.ToString(CultureInfo.InvariantCulture),
            RegistryValueDisplay.FormatName(rawName));
        if (!await _context.ShowDialogAsync(dialog) || dialog.Value == storedValue)
        {
            return false;
        }

        uint editedValue = dialog.Value;
        try
        {
            await _context.RunRegistryWriteAsync(() => store.SetDword(key, rawName, editedValue));
            return true;
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(rawName));
            return false;
        }
    }

    private async Task<bool> EditQwordValueAsync(
        RegistryPath key, RegistryStore store,
        string rawName,
        RegistryValueInfo value)
    {
        if (!RegistryValueCodec.IsValidQword(value.Data))
        {
            return false;
        }

        ulong storedValue = RegistryValueCodec.DecodeQword(value.Data);
        var dialog = new QwordValueDialog(
            Get("DialogEditQwordTitle"),
            storedValue.ToString(CultureInfo.InvariantCulture),
            RegistryValueDisplay.FormatName(rawName));
        if (!await _context.ShowDialogAsync(dialog) || dialog.Value == storedValue)
        {
            return false;
        }

        ulong editedValue = dialog.Value;
        try
        {
            await _context.RunRegistryWriteAsync(() => store.SetQword(key, rawName, editedValue));
            return true;
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(rawName));
            return false;
        }
    }

    private async Task<bool> EditMultiStringValueAsync(
        RegistryPath key, RegistryStore store,
        string rawName,
        RegistryValueInfo value)
    {
        string initialText = string.Join(
            Environment.NewLine,
            RegistryValueCodec.DecodeMultiString(value.Data).Strings);
        var dialog = new MultiStringValueDialog(Get("DialogEditMultiStringTitle"), initialText, ValueLabel(rawName));
        if (!await _context.ShowDialogAsync(dialog) || !dialog.Changed)
        {
            return false;
        }

        byte[] editedData = RegistryValueCodec.EncodeMultiString(dialog.Value, value.Data);
        try
        {
            // Encoding against the bytes that were read keeps an odd trailing byte. The UI result is captured before
            // the worker starts.
            await _context.RunRegistryWriteAsync(() => store.SetValue(
                    key, rawName, RegistryValueType.MultiString, editedData));
            return true;
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.EditValue, ValueLabel(rawName));
            return false;
        }
    }

    /// <summary>Shows the classic read error for a value whose data cannot be read.</summary>
    private Task ShowValueReadErrorAsync(string rawName, bool forEdit) =>
        _context.ShowErrorAsync(ValueReadError(rawName, forEdit));

    private ErrorDialog ValueReadError(string rawName, bool forEdit)
    {
        Log.Warn($"Registry Editor could not read the data of value '{ValueLabel(rawName)}'.");
        return _context.Messages.ForValueRead(ValueLabel(rawName), forEdit).ToErrorDialog();
    }

    /// <summary>The name a value message names: the display name, or the default value label.</summary>
    private static string ValueLabel(string rawName) =>
        rawName.Length == 0 ? MessageCatalog.DefaultValueLabel : RegistryValueDisplay.FormatName(rawName);

    /// <summary>
    /// Creates the value with the first unused classic name, its classic default data, and opens the
    /// same inline editor as F2 with the default name selected. Escape leaves the default name.
    /// </summary>
    private async Task NewValueAsync(NewValueKind kind)
    {
        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store))
        {
            await _context.ShowMessageAsync(Get("DialogNoSelection"));
            return;
        }

        string? valueName = null;
        try
        {
            // The unique-name reads can be remote too, so find and create off the UI thread as one gated operation.
            // The key and store captured above remain the target even if the command's caller changes later.
            valueName = await _context.RunRegistryWriteAsync(() =>
            {
                string? uniqueName = NextUniqueValueName(key, store);
                if (uniqueName is not null)
                {
                    WriteDefaultValue(key, store, uniqueName, kind);
                }

                return uniqueName;
            });
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.CreateValue, string.Empty);
            return;
        }

        if (valueName is null)
        {
            await _context.ShowMessageAsync(Get("MsgCaptionCreateValueError"), Get("MsgCreateValueNoUniqueName"));
            return;
        }

        await _context.RefreshWrittenValuesAsync(key, store, valueName);
        if (_context.IsListBoundTo(key, store))
        {
            BeginListRenameSoon(key, store);
        }
    }

    /// <summary>
    /// The classic default data of a new value: empty strings for the text types, zero-length binary,
    /// zero for the numbers, and the empty multi-string list (the double NUL terminator).
    /// </summary>
    private void WriteDefaultValue(RegistryPath key, RegistryStore store, string valueName, NewValueKind kind)
    {
        switch (kind)
        {
            case NewValueKind.String:
                store.SetString(key, valueName, string.Empty);
                break;
            case NewValueKind.ExpandableString:
                store.SetExpandString(key, valueName, string.Empty);
                break;
            case NewValueKind.Binary:
                store.SetBinary(key, valueName, ReadOnlySpan<byte>.Empty);
                break;
            case NewValueKind.Dword:
                store.SetDword(key, valueName, 0);
                break;
            case NewValueKind.Qword:
                store.SetQword(key, valueName, 0);
                break;
            case NewValueKind.MultiString:
                store.SetMultiString(key, valueName, Array.Empty<string>());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>
    /// Starts the inline editor on the next dispatcher turn, after the row selection that the refresh
    /// queued. A menu flyout that closes later would otherwise take the rename box focus away.
    /// </summary>
    private void BeginListRenameSoon(RegistryPath key, RegistryStore store)
    {
        void BeginRenameIfStillBound()
        {
            if (_context.IsListBoundTo(key, store))
            {
                _context.Shell.ListContent.BeginRenameSelected();
            }
        }

        if (!_context.Shell.DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                BeginRenameIfStillBound))
        {
            BeginRenameIfStillBound();
        }
    }

    private async Task DeleteValuesAsync()
    {
        if (!_context.TryGetListKey(out RegistryPath key, out RegistryStore store))
        {
            await _context.ShowMessageAsync(Get("DialogNoSelection"));
            return;
        }

        IReadOnlyList<DetailsRow> rows = _context.Shell.ListContent.SelectedRows;
        var rawNames = new List<string>(rows.Count);
        foreach (DetailsRow row in rows)
        {
            // The synthetic (Default) row has no value behind it, so it is never a raw name and never deletes the literal.
            if (_context.TryGetRawValueName(row, out string rawName))
            {
                rawNames.Add(rawName);
            }
        }

        bool syntheticSelected = rows.Any(row => row.IsSynthetic);
        if (rawNames.Count == 0 && !syntheticSelected)
        {
            await _context.ShowMessageAsync(Get("DialogNoSelection"));
            return;
        }

        // Several values use the plural text, one value the singular text. Both use the same caption.
        int valueCount = rawNames.Count + (syntheticSelected ? 1 : 0);
        var dialog = new ConfirmDialog(
            Get("MsgCaptionConfirmValueDelete"),
            Get(valueCount > 1 ? "MsgDeleteValuesConfirm" : "MsgDeleteValueConfirm"),
            Get("DialogYes"),
            Get("DialogNo"));

        if (!await _context.ShowDialogAsync(dialog))
        {
            return;
        }

        // Every value is attempted. A failure does not stop the rest, and the first failure is shown once,
        // after the work, with the classic text. The list is refreshed in every case.
        // A value whose name has an embedded NUL is refused without a call, and the other values are still deleted.
        RegistryOperationException? first = null;
        string? firstName = null;
        bool refusedName = false;
        await _context.RunRegistryWriteAsync(() =>
        {
            foreach (string rawName in rawNames)
            {
                if (IsNotAddressable(rawName))
                {
                    Log.Warn($"Registry Editor refused to delete a value whose name contains NUL ({rawName.Length} characters).");
                    refusedName = true;
                    continue;
                }

                try
                {
                    store.DeleteValue(key, rawName);
                }
                catch (RegistryOperationException ex)
                {
                    Log.Warn($"Registry Editor could not delete value '{ValueLabel(rawName)}': Win32 {ex.Win32Error} ({ex.Message}).");
                    first ??= ex;
                    firstName ??= ValueLabel(rawName);
                }
                catch (ArgumentException ex)
                {
                    Log.Warn($"Registry Editor refused to delete value '{ValueLabel(rawName)}': {ex.Message}");
                    refusedName = true;
                }
            }
        });

        if (first is not null)
        {
            await _context.ShowRegistryErrorAsync(first, RegistryAction.DeleteValues, firstName);
        }
        else if (refusedName)
        {
            await _context.ShowMessageAsync(Get("DialogInvalidValueName"));
        }
        else if (syntheticSelected)
        {
            // Classic regedit refuses the (Default) row that has no value, after the confirmation, with this text.
            await _context.ShowErrorAsync(
                new ClassicMessage(Get("MsgCaptionDeleteValuesError"), Get("MsgDeleteValuesFailed")).ToErrorDialog());
        }

        await _context.RefreshWrittenValuesAsync(key, store, selectRawName: null);
    }

    private async Task RenameValueCoreAsync(RegistryPath key, RegistryStore store, string oldName, string newName)
    {
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return;
        }

        string? error = await ValidateRenameValueAsync(key, store, oldName, newName);
        if (error is not null)
        {
            await _context.ShowMessageAsync(Get("MsgCaptionRenameValueError"), error);
            return;
        }

        try
        {
            // The rename is a registry write, so it runs off the UI thread. A remote key makes a network call.
            await _context.RunRegistryWriteAsync(() => store.RenameValue(key, oldName, newName));
        }
        catch (RegistryOperationException ex)
        {
            await _context.ShowRegistryErrorAsync(ex, RegistryAction.RenameValue, ValueLabel(oldName));
            return;
        }

        // A rename that focus loss committed leaves focus where the user sent it.
        await _context.RefreshWrittenValuesAsync(key, store, newName, takeFocus: false);
    }

    /// <summary>
    /// The text for a rename that cannot proceed. The classic rename texts name the old value, so the
    /// subject is the current name. Null when the new name is acceptable.
    /// </summary>
    private async Task<string?> ValidateRenameValueAsync(RegistryPath key, RegistryStore store, string oldName, string newName)
    {
        string subject = ValueLabel(oldName);
        if (newName.Length == 0)
        {
            return string.Format(CultureInfo.CurrentCulture, Get("MsgRenameValueEmpty"), subject);
        }

        string? invalid = ValidateValueName(newName);
        if (invalid is not null)
        {
            return invalid;
        }

        if (RegistryNameComparer.Instance.Equals(oldName, newName))
        {
            return null;
        }

        try
        {
            // The probe is a registry read, so it runs off the UI thread. A remote key makes a network call.
            bool exists = await _context.RunRegistryAsync(() => store.Reader.ValueExists(key, newName));
            return exists ? string.Format(CultureInfo.CurrentCulture, Get("MsgRenameValueExists"), subject) : null;
        }
        catch (RegistryOperationException ex)
        {
            return ValidationFailure(ex, RegistryAction.RenameValue, subject);
        }
    }

    /// <summary>Checks the value name limits. Empty names are checked by the callers.</summary>
    private string? ValidateValueName(string name)
    {
        if (name.Length > RegeditContext.MaxValueNameLength || name.Contains('\0'))
        {
            return Get("DialogInvalidValueName");
        }

        return null;
    }

    /// <summary>Logs a failed check and returns the classic text for it, for a prompt to show.</summary>
    private string ValidationFailure(RegistryOperationException ex, RegistryAction action, string subject)
    {
        Log.Warn($"Registry Editor could not check a value name: {ex.Operation} for {ex.Path.ToDisplayString()}, Win32 {ex.Win32Error}: {ex.Message}");
        return _context.Messages.ForRegistryError(action, ex, subject).Text;
    }

    /// <summary>The first unused classic name, or null when the key has all of them.</summary>
    private static string? NextUniqueValueName(RegistryPath key, RegistryStore store)
    {
        for (var index = 1; index <= MessageCatalog.MaxNewNameIndex; index += 1)
        {
            string candidate = MessageCatalog.NewValueNamePrefix + index.ToString(CultureInfo.InvariantCulture);
            if (!store.Reader.ValueExists(key, candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
