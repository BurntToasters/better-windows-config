using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;

namespace Bwc.UI.Dialogs;

/// <summary>The writer selected by the Export save dialog filter.</summary>
public enum ExportFileFormat
{
    /// <summary>Windows Registry Editor Version 5.00, UTF-16LE with a BOM.</summary>
    RegistrationV5,

    /// <summary>Registry text export, UTF-16LE with a BOM.</summary>
    Text,

    /// <summary>REGEDIT4, system ANSI code page.</summary>
    RegistrationRegedit4,

    /// <summary>A binary hive file written by RegSaveKey (the Registry Hive Files filter).</summary>
    Hive,
}

/// <summary>The reader the Import open dialog selected: a .reg script, or a binary hive file.</summary>
public enum ImportFileFormat
{
    /// <summary>Registration Files (*.reg) or All Files. The file is read as a registry script.</summary>
    Registration,

    /// <summary>Registry Hive Files (*.*). The file is restored onto the selected key.</summary>
    Hive,
}

/// <summary>The path and format approved in the Import open dialog.</summary>
public sealed record ImportFileDialogResult(string FilePath, ImportFileFormat Format);

/// <summary>How much of the registry an export covers.</summary>
public enum ExportFileRange
{
    /// <summary>Every root classic regedit shows under Computer.</summary>
    WholeRegistry,

    /// <summary>The key selected in the tree and its descendants.</summary>
    SelectedBranch,
}

/// <summary>
/// The path, writer, and range approved in the Export save dialog. <paramref name="BranchText"/> is the branch
/// path that OK approved (classic control 1282), empty unless <paramref name="Range"/> is SelectedBranch.
/// </summary>
public sealed record ExportFileDialogResult(
    string FilePath,
    ExportFileFormat Format,
    ExportFileRange Range,
    string BranchText = "");

/// <summary>The file type chosen in the Export List save dialog: encoding and separator of the exported text.</summary>
public enum ExportListFileFormat
{
    /// <summary>Text in the system ANSI code page, cells joined with a tab.</summary>
    AnsiTab,

    /// <summary>Text in the system ANSI code page, cells joined with a comma.</summary>
    AnsiComma,

    /// <summary>UTF-16LE text with a byte order mark, cells joined with a tab.</summary>
    UnicodeTab,

    /// <summary>UTF-16LE text with a byte order mark, cells joined with a comma.</summary>
    UnicodeComma,
}

/// <summary>The path and file type approved in the Export List save dialog.</summary>
public sealed record ExportListDialogResult(string FilePath, ExportListFileFormat Format);

/// <summary>
/// The rules the Export dialog applies to its branch path edit (classic control 1282, DLG-001, BEH-021).
/// </summary>
/// <param name="Prefill">The text the edit starts with, in the classic form (HKEY_CURRENT_USER\Software).</param>
/// <param name="BranchExists">Whether a typed branch path names an existing key. Called on the UI thread.</param>
/// <param name="MissingCaption">The caption of the box shown for a branch path that does not exist.</param>
/// <param name="MissingMessage">The box text for a branch path that does not exist (RT_STRING 148).</param>
public sealed record ExportBranchRules(
    string Prefill,
    Func<string, bool> BranchExists,
    string MissingCaption,
    string MissingMessage);

/// <summary>
/// Common item dialogs through COM IFileOpenDialog and IFileSaveDialog. The WinRT
/// FileOpenPicker and FileSavePicker are not used because they do not reliably accept a plain
/// owner HWND in an unpackaged process. The dialog disables the owner for its lifetime, so the
/// caller does not need its own modal gate.
/// </summary>
public static unsafe class CommonFileDialogs
{
    // HRESULT_FROM_WIN32(ERROR_CANCELLED). IFileDialog.Show reports cancel through this HRESULT.
    private const int HResultCancelled = unchecked((int)0x800704C7);

    // IDs for the IFileDialogCustomize controls. They are outside the range the shell uses.
    private const uint ExportRangeGroupId = 2000;
    internal const uint ExportRangeListId = 2001;
    private const uint ExportRangeAllId = 2002;
    internal const uint ExportRangeBranchId = 2003;
    private const uint ExportRangeBranchListId = 2004;
    private const uint ExportRangeBranchOnlyItemId = 2005;

    /// <summary>The branch path edit (classic control 1282). Classic keeps it enabled whatever range is chosen.</summary>
    internal const uint ExportRangeBranchEditId = 2006;

    // CDCONTROLSTATEF bits. A control is enabled and visible when both are set.
    internal const uint ControlEnabled = 0x00000001;
    internal const uint ControlVisible = 0x00000002;

    /// <summary>The Import filters in the order of oracle string 302. Index 1 is the default.</summary>
    private static (string Name, string Spec)[] ImportFilters() =>
    [
        (BwcStrings.Get("FileDialogRegistrationFiles"), "*.reg"),
        (BwcStrings.Get("FileDialogRegistryHiveFiles"), "*.*"),
        (BwcStrings.Get("FileDialogAllFiles"), "*.*"),
    ];

    /// <summary>The Export filters in the order of oracle string 305. Index 1 is the default.</summary>
    private static (string Name, string Spec)[] ExportFilters() =>
    [
        (BwcStrings.Get("FileDialogRegistrationFiles"), "*.reg"),
        (BwcStrings.Get("FileDialogRegistryHiveFilesExport"), "*."),
        (BwcStrings.Get("FileDialogTextFiles"), "*.txt"),
        (BwcStrings.Get("FileDialogWin9xFiles"), "*.reg"),
        (BwcStrings.Get("FileDialogAllFiles"), "*.*"),
    ];

    /// <summary>The Export List filters, in order: ANSI tab, ANSI comma, Unicode tab, Unicode comma.</summary>
    private static (string Name, string Spec)[] ExportListFilters() =>
    [
        (BwcStrings.Get("FileDialogExportListAnsiTab"), "*.txt"),
        (BwcStrings.Get("FileDialogExportListAnsiComma"), "*.csv"),
        (BwcStrings.Get("FileDialogExportListUnicodeTab"), "*.txt"),
        (BwcStrings.Get("FileDialogExportListUnicodeComma"), "*.csv"),
    ];

    /// <summary>The Load Hive filter: one entry, All Files (oracle string 180).</summary>
    private static (string Name, string Spec)[] LoadHiveFilters() =>
    [
        (BwcStrings.Get("FileDialogAllFiles"), "*.*"),
    ];

    /// <summary>
    /// Shows the Import open dialog owned by <paramref name="ownerHwnd"/>. The filters are the classic
    /// Registration Files, Registry Hive Files, and All Files. Returns null when the user cancelled.
    /// </summary>
    public static ImportFileDialogResult? ShowImportOpen(nint ownerHwnd)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialog();
        string? path = ShowCore(
            dialog,
            ownerHwnd,
            defaultFileName: null,
            save: false,
            ImportFilters(),
            defaultExtension: null,
            title: BwcStrings.Get("FileDialogImportTitle"));
        if (path is null)
        {
            return null;
        }

        dialog.GetFileTypeIndex(out uint filterIndex);
        return new ImportFileDialogResult(
            path,
            filterIndex == 2 ? ImportFileFormat.Hive : ImportFileFormat.Registration);
    }

    /// <summary>
    /// Shows a common item open dialog owned by <paramref name="ownerHwnd"/> with a title and a list of filters (a name and a
    /// pattern each; the first is the default). The file must exist and the dialog does not change the working directory.
    /// Returns the chosen path, or null when the user cancelled.
    /// </summary>
    public static string? ShowOpen(nint ownerHwnd, string title, IReadOnlyList<(string Name, string Spec)> filters)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(filters);

        var dialog = (IFileOpenDialog)new FileOpenDialog();
        return ShowCore(
            dialog,
            ownerHwnd,
            defaultFileName: null,
            save: false,
            [.. filters],
            defaultExtension: null,
            title: title,
            extraOptions: FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR);
    }

    /// <summary>
    /// Shows a common item save dialog owned by <paramref name="ownerHwnd"/> with a title and a list of filters (a name and a
    /// pattern each; the first is the default). It asks before it returns a file that exists. Returns the chosen path, or
    /// null when the user cancelled. Nothing is written.
    /// </summary>
    public static string? ShowSave(
        nint ownerHwnd,
        string title,
        IReadOnlyList<(string Name, string Spec)> filters,
        string? defaultFileName,
        string defaultExtension)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(filters);

        var dialog = (IFileSaveDialog)new FileSaveDialog();
        return ShowCore(
            dialog,
            ownerHwnd,
            defaultFileName,
            save: true,
            [.. filters],
            defaultExtension,
            title: title,
            extraOptions: FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR);
    }

    /// <summary>
    /// Shows the Export List save dialog owned by <paramref name="ownerHwnd"/>: four file types, plain text with tabs (the
    /// default), plain text with commas, Unicode text with tabs and Unicode text with commas. Returns the chosen path and
    /// type, or null when the user cancelled. Nothing is written.
    /// </summary>
    public static ExportListDialogResult? ShowExportListSave(nint ownerHwnd, string? defaultFileName = null)
    {
        var dialog = (IFileSaveDialog)new FileSaveDialog();
        string? path = ShowCore(
            dialog,
            ownerHwnd,
            defaultFileName,
            save: true,
            ExportListFilters(),
            defaultExtension: "txt",
            title: BwcStrings.Get("FileDialogExportListTitle"));
        if (path is null)
        {
            return null;
        }

        dialog.GetFileTypeIndex(out uint filterIndex);
        ExportListFileFormat format = filterIndex switch
        {
            2 => ExportListFileFormat.AnsiComma,
            3 => ExportListFileFormat.UnicodeTab,
            4 => ExportListFileFormat.UnicodeComma,
            _ => ExportListFileFormat.AnsiTab,
        };
        return new ExportListDialogResult(path, format);
    }

    /// <summary>
    /// Shows the Load Hive open dialog with the single All Files filter (oracle string 180), so a hive
    /// file without an extension, such as NTUSER.DAT, can be chosen. Returns null when cancelled.
    /// </summary>
    public static string? ShowLoadHiveOpen(nint ownerHwnd)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialog();
        return ShowCore(dialog, ownerHwnd, defaultFileName: null, save: false, LoadHiveFilters(), defaultExtension: null);
    }

    /// <summary>
    /// Shows the Export save dialog with the classic "Export range" group, its branch path edit, and the
    /// three export filters. The range group defaults to Selected branch. When the tree selection is Computer,
    /// <paramref name="hasSelectedKey"/> is false: All is selected and Selected branch is disabled. OK with
    /// Selected branch and a branch path that does not exist keeps the dialog open
    /// (see <see cref="ExportRangeEvents"/>).
    /// The caller receives the approved path, writer, range, and branch text, or null when the user cancelled.
    /// </summary>
    public static ExportFileDialogResult? ShowExportSave(
        nint ownerHwnd,
        string? defaultFileName,
        bool hasSelectedKey,
        ExportBranchRules branch)
    {
        ArgumentNullException.ThrowIfNull(branch);

        var dialog = (IFileSaveDialog)new FileSaveDialog();
        AddExportRange(dialog, hasSelectedKey, branch.Prefill);

        var events = new ExportRangeEvents((IFileDialogCustomize)dialog, branch, hasSelectedKey, dialog);
        var advise = (IFileDialogAdvise)dialog;
        Check(advise.Advise(events, out uint cookie));
        events.StartAnnotation();
        string? path;
        try
        {
            path = ShowCore(
                dialog,
                ownerHwnd,
                defaultFileName,
                save: true,
                ExportFilters(),
                defaultExtension: BwcStrings.Get("FileDialogDefaultExtension"),
                title: BwcStrings.Get("FileDialogExportTitle"));
        }
        finally
        {
            events.ReleaseAnnotation();
            _ = advise.Unadvise(cookie);
        }

        if (path is null)
        {
            return null;
        }

        ExportFileFormat format = ReadFormat(dialog);
        ExportFileRange range = ReadRange(dialog, hasSelectedKey);
        return new ExportFileDialogResult(path, format, range, events.ApprovedBranch);
    }

    private static string? ShowCore(
        IFileDialog dialog,
        nint ownerHwnd,
        string? defaultFileName,
        bool save,
        (string Name, string Spec)[] filters,
        string? defaultExtension,
        string? title = null,
        FILEOPENDIALOGOPTIONS extraOptions = 0)
    {
        if (!string.IsNullOrEmpty(title))
        {
            fixed (char* dialogTitle = title)
            {
                dialog.SetTitle(dialogTitle);
            }
        }

        using var filterSpecs = new FilterSpecifications(filters);
        filterSpecs.Apply(dialog);
        dialog.SetFileTypeIndex(1);

        FILEOPENDIALOGOPTIONS options =
            FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM |
            FILEOPENDIALOGOPTIONS.FOS_PATHMUSTEXIST |
            (save
                ? FILEOPENDIALOGOPTIONS.FOS_OVERWRITEPROMPT
                : FILEOPENDIALOGOPTIONS.FOS_FILEMUSTEXIST) |
            extraOptions;
        dialog.SetOptions(options);

        if (!string.IsNullOrWhiteSpace(defaultFileName))
        {
            fixed (char* fileName = defaultFileName)
            {
                dialog.SetFileName(fileName);
            }
        }

        if (save && defaultExtension is not null)
        {
            fixed (char* extension = defaultExtension)
            {
                dialog.SetDefaultExtension(extension);
            }
        }

        try
        {
            dialog.Show(new HWND(ownerHwnd));
        }
        catch (COMException ex) when (ex.HResult == HResultCancelled)
        {
            return null;
        }

        dialog.GetResult(out IShellItem item);
        item.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out PWSTR pathPointer);
        try
        {
            return pathPointer.ToString();
        }
        finally
        {
            PInvoke.CoTaskMemFree(pathPointer.Value);
        }
    }

    /// <summary>
    /// Adds the classic Export range panel through IFileDialogCustomize. The dialog stays the
    /// system dialog; the controls are the ones the shell hosts for custom file dialog clients.
    /// </summary>
    private static void AddExportRange(IFileDialog dialog, bool hasSelectedKey, string prefill)
    {
        var customize = (IFileDialogCustomize)dialog;
        Check(customize.StartVisualGroup(ExportRangeGroupId, BwcStrings.Get("FileDialogExportRangeGroup")));

        if (hasSelectedKey)
        {
            // One option group with both choices. Selected branch is the classic default.
            Check(customize.AddRadioButtonList(ExportRangeListId));
            Check(customize.AddControlItem(ExportRangeListId, ExportRangeAllId, BwcStrings.Get("FileDialogExportRangeAll")));
            Check(customize.AddControlItem(
                ExportRangeListId,
                ExportRangeBranchId,
                BwcStrings.Get("FileDialogExportRangeSelectedBranch")));
            Check(customize.SetControlState(ExportRangeListId, ControlEnabled | ControlVisible));
            Check(customize.SetControlItemState(
                ExportRangeListId,
                ExportRangeBranchId,
                ControlEnabled | ControlVisible));
            Check(customize.SetSelectedControlItem(ExportRangeListId, ExportRangeBranchId));
        }
        else
        {
            // Computer has no branch. Two single-item groups let SetControlState disable only the
            // branch control while All stays selected and enabled. A single option group cannot
            // disable one item and keep the other interactive in the shell.
            Check(customize.AddRadioButtonList(ExportRangeListId));
            Check(customize.AddControlItem(ExportRangeListId, ExportRangeAllId, BwcStrings.Get("FileDialogExportRangeAll")));
            Check(customize.SetControlState(ExportRangeListId, ControlEnabled | ControlVisible));
            Check(customize.SetSelectedControlItem(ExportRangeListId, ExportRangeAllId));

            Check(customize.AddRadioButtonList(ExportRangeBranchListId));
            Check(customize.AddControlItem(
                ExportRangeBranchListId,
                ExportRangeBranchOnlyItemId,
                BwcStrings.Get("FileDialogExportRangeSelectedBranch")));
            Check(customize.SetControlState(ExportRangeBranchListId, ControlVisible));
        }

        // Classic control 1282, the branch path. It starts with the classic form of the tree selection, is enabled
        // only with Selected branch, and is empty at Computer (DLG-001, DLG-002).
        Check(customize.AddEditBox(ExportRangeBranchEditId, hasSelectedKey ? prefill : string.Empty));
        Check(customize.SetControlState(
            ExportRangeBranchEditId,
            ControlVisible | (hasSelectedKey ? ControlEnabled : 0u)));

        Check(customize.EndVisualGroup());
    }

    private static ExportFileFormat ReadFormat(IFileDialog dialog)
    {
        dialog.GetFileTypeIndex(out uint filterIndex);
        // Filter order follows oracle string 305: 1 Registration, 2 Hive, 3 Text, 4 Win9x/NT4, 5 All Files.
        // All Files writes the v5 registration format, the default writer.
        return filterIndex switch
        {
            2 => ExportFileFormat.Hive,
            3 => ExportFileFormat.Text,
            4 => ExportFileFormat.RegistrationRegedit4,
            _ => ExportFileFormat.RegistrationV5,
        };
    }

    private static ExportFileRange ReadRange(IFileDialog dialog, bool hasSelectedKey)
    {
        if (!hasSelectedKey)
        {
            return ExportFileRange.WholeRegistry;
        }

        var customize = (IFileDialogCustomize)dialog;
        Check(customize.GetSelectedControlItem(ExportRangeListId, out uint selected));
        return selected == ExportRangeAllId
            ? ExportFileRange.WholeRegistry
            : ExportFileRange.SelectedBranch;
    }

    private static void Check(int hresult)
    {
        if (hresult < 0)
        {
            Marshal.ThrowExceptionForHR(hresult);
        }
    }

    /// <summary>
    /// Owns the unmanaged filter name and pattern strings until the dialog has returned. The
    /// strings are passed as COMDLG_FILTERSPEC pairs, not the Win32 Name|Pattern form.
    /// </summary>
    private sealed class FilterSpecifications : IDisposable
    {
        private readonly nint[] _names;
        private readonly nint[] _specs;
        private readonly COMDLG_FILTERSPEC[] _specsArray;

        internal FilterSpecifications((string Name, string Spec)[] filters)
        {
            _names = new nint[filters.Length];
            _specs = new nint[filters.Length];
            _specsArray = new COMDLG_FILTERSPEC[filters.Length];

            for (var index = 0; index < filters.Length; index++)
            {
                _names[index] = Marshal.StringToCoTaskMemUni(filters[index].Name);
                _specs[index] = Marshal.StringToCoTaskMemUni(filters[index].Spec);
                _specsArray[index] = new COMDLG_FILTERSPEC
                {
                    pszName = new PCWSTR((char*)_names[index]),
                    pszSpec = new PCWSTR((char*)_specs[index]),
                };
            }
        }

        internal void Apply(IFileDialog dialog)
        {
            fixed (COMDLG_FILTERSPEC* specs = _specsArray)
            {
                dialog.SetFileTypes((uint)_specsArray.Length, specs);
            }
        }

        public void Dispose()
        {
            for (var index = 0; index < _names.Length; index++)
            {
                Marshal.FreeCoTaskMem(_names[index]);
                Marshal.FreeCoTaskMem(_specs[index]);
            }
        }
    }

    /// <summary>
    /// IFileDialogCustomize from shobjidl_core.h. CsWin32 does not generate this interface for the
    /// file dialog surface, so the vtable is declared here in the header order. Every method keeps
    /// its HRESULT so a denied customization is reported instead of throwing from a wrapper.
    /// </summary>
    [ComImport]
    [Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileDialogCustomize
    {
        [PreserveSig]
        int EnableOpenDropDown(uint id);

        [PreserveSig]
        int AddMenu(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int AddPushButton(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int AddComboBox(uint id);

        [PreserveSig]
        int AddRadioButtonList(uint id);

        [PreserveSig]
        int AddCheckButton(
            uint id,
            [MarshalAs(UnmanagedType.LPWStr)] string label,
            [MarshalAs(UnmanagedType.Bool)] bool isChecked);

        [PreserveSig]
        int AddEditBox(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        [PreserveSig]
        int AddSeparator(uint id);

        [PreserveSig]
        int AddText(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        [PreserveSig]
        int SetControlLabel(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int GetControlState(uint id, out uint state);

        [PreserveSig]
        int SetControlState(uint id, uint state);

        [PreserveSig]
        int GetEditBoxText(uint id, out nint text);

        [PreserveSig]
        int SetEditBoxText(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);

        [PreserveSig]
        int GetCheckButtonState(uint id, [MarshalAs(UnmanagedType.Bool)] out bool isChecked);

        [PreserveSig]
        int SetCheckButtonState(uint id, [MarshalAs(UnmanagedType.Bool)] bool isChecked);

        [PreserveSig]
        int AddControlItem(
            uint id,
            uint itemId,
            [MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int RemoveControlItem(uint id, uint itemId);

        [PreserveSig]
        int RemoveAllControlItems(uint id);

        [PreserveSig]
        int GetControlItemState(uint id, uint itemId, out uint state);

        [PreserveSig]
        int SetControlItemState(uint id, uint itemId, uint state);

        [PreserveSig]
        int GetSelectedControlItem(uint id, out uint itemId);

        [PreserveSig]
        int SetSelectedControlItem(uint id, uint itemId);

        [PreserveSig]
        int StartVisualGroup(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);

        [PreserveSig]
        int EndVisualGroup();

        [PreserveSig]
        int MakeProminent(uint id);
    }
}
