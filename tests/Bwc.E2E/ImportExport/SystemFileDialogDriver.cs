using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace Bwc.E2E.ImportExport;

/// <summary>
/// Drives a COM common item dialog with real mouse and keyboard input. UIA is used to find controls
/// and to read their state after the input, never to invoke a command. The one exception is collapsing an open
/// file name list through ExpandCollapse before the accept click. The dialog is confirmed
/// foreground before every click or keystroke.
/// </summary>
internal sealed class SystemFileDialogDriver : IDisposable
{
    private const string CommonDialogClass = "#32770";
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(8);
    private const int FileTypeComboId = 1136;
    private const int FileNameComboId = 1148;
    private const uint CbGetCount = 0x0146;
    private const uint CbGetCurSel = 0x0147;
    private const uint CbGetText = 0x0148;
    private const uint CbGetTextLength = 0x0149;
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint ComboMessageTimeoutMs = 250;
    private const int MaximumFileTypeItems = 16;
    private const int MaximumFileTypeTextLength = 512;
    private const int MaximumFileNameTextLength = 1024;
    private const int MaximumNativeDialogChildren = 256;
    private const int MaximumVisibleCommonDialogs = 32;
    private const int MaximumSnapshotTextLength = 512;

    private readonly AppSession _session;
    private readonly UIA3Automation _automation;

    internal SystemFileDialogDriver(AppSession session)
    {
        _session = session;
        _automation = new UIA3Automation();
    }

    internal IntPtr WaitForDialog(
        TimeSpan timeout,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0)
    {
        IntPtr found = IntPtr.Zero;
        _ = ControlTestSupport.WaitUntil(
            () => (found = FindDialog()) != IntPtr.Zero,
            timeout,
            callerFile: callerFile,
            callerLine: callerLine);
        if (found != IntPtr.Zero)
        {
            // The dialog is checked as it appeared, before any input activates it.
            OwnedWindowChecks.Record(found);
        }

        return found;
    }

    /// <summary>Waits for one visible native Open dialog directly owned by the supplied wizard HWND.</summary>
    internal IntPtr WaitForOwnedOpenDialog(IntPtr expectedOwner, TimeSpan timeout)
    {
        IntPtr found = IntPtr.Zero;
        _ = ControlTestSupport.WaitUntil(
            () => (found = FindOwnedOpenDialog(expectedOwner)) != IntPtr.Zero,
            timeout);
        if (found != IntPtr.Zero)
        {
            OwnedWindowChecks.Record(found);
        }

        return found;
    }

    /// <summary>Returns visible file-dialog candidates for failure evidence; callers do not use these for input.</summary>
    internal IReadOnlyList<IntPtr> FindVisibleOpenDialogCandidates() => EnumerateVisibleCommonDialogs();

    /// <summary>Reads the captured single-file certificate filter through its native ComboBox messages.</summary>
    internal CertificateFilterObservation ReadCertificateFilter(IntPtr dialog, IntPtr expectedOwner, bool requireOwner = true)
    {
        string validationError = ValidateCommonDialog(dialog, expectedOwner, requireOwner);
        if (validationError.Length > 0)
        {
            return new(false, false, null, null, string.Empty, validationError);
        }

        IntPtr combo = GetDlgItem(dialog, FileTypeComboId);
        if (!IsNativeDialogChild(combo, dialog, "ComboBox"))
        {
            return new(true, false, null, null, string.Empty, $"Native file-type control {FileTypeComboId} was not a visible, enabled ComboBox child.");
        }

        if (!SendWindowMessage(combo, CbGetCount, IntPtr.Zero, IntPtr.Zero, out IntPtr countResult))
        {
            return new(true, true, null, null, string.Empty, "CB_GETCOUNT timed out or failed.");
        }

        long countLong = countResult.ToInt64();
        if (countLong < 0 || countLong > MaximumFileTypeItems)
        {
            return new(true, true, null, null, string.Empty, $"CB_GETCOUNT returned out-of-range count {countLong}.");
        }

        int count = (int)countLong;
        if (!SendWindowMessage(combo, CbGetCurSel, IntPtr.Zero, IntPtr.Zero, out IntPtr selectionResult))
        {
            return new(true, true, count, null, string.Empty, "CB_GETCURSEL timed out or failed.");
        }

        long selectedLong = selectionResult.ToInt64();
        if (selectedLong < 0 || selectedLong >= count)
        {
            return new(true, true, count, (int)selectedLong, string.Empty, $"CB_GETCURSEL returned out-of-range index {selectedLong}.");
        }

        if (!SendWindowMessage(combo, CbGetTextLength, new IntPtr(selectedLong), IntPtr.Zero, out IntPtr lengthResult))
        {
            return new(true, true, count, (int)selectedLong, string.Empty, "CB_GETLBTEXTLEN timed out or failed.");
        }

        long lengthLong = lengthResult.ToInt64();
        if (lengthLong < 0 || lengthLong > MaximumFileTypeTextLength)
        {
            return new(true, true, count, (int)selectedLong, string.Empty, $"CB_GETLBTEXTLEN returned out-of-range length {lengthLong}.");
        }

        int length = (int)lengthLong;
        IntPtr buffer = Marshal.AllocHGlobal(checked((length + 1) * sizeof(char)));
        try
        {
            Marshal.WriteInt16(buffer, 0);
            if (!SendWindowMessage(combo, CbGetText, new IntPtr(selectedLong), buffer, out IntPtr copiedResult))
            {
                return new(true, true, count, (int)selectedLong, string.Empty, "CB_GETLBTEXT timed out or failed.");
            }

            long copiedLong = copiedResult.ToInt64();
            if (copiedLong < 0 || copiedLong > length || copiedLong > MaximumFileTypeTextLength)
            {
                return new(true, true, count, (int)selectedLong, string.Empty, $"CB_GETLBTEXT returned out-of-range length {copiedLong}.");
            }

            string text = Marshal.PtrToStringUni(buffer, (int)copiedLong) ?? string.Empty;
            return new(true, true, count, (int)selectedLong, text, string.Empty);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Captures bounded native dialog and child-control metadata without entering UIA.</summary>
    internal FileDialogInspection InspectDialog(IntPtr dialog, CertificateFilterObservation filter)
    {
        IReadOnlyList<IntPtr> childHandles = EnumerateNativeDialogChildren(dialog, out bool controlsComplete);
        NativeControlObservation[] controls = childHandles
            .Select(hwnd => NativeControlObservation(dialog, hwnd))
            .ToArray();
        NativeControlObservation filterCombo = controls.FirstOrDefault(control => control.ControlId == FileTypeComboId)
            ?? EmptyNativeControl(FileTypeComboId);
        NativeControlObservation fileNameCombo = controls.FirstOrDefault(control => control.ControlId == FileNameComboId)
            ?? EmptyNativeControl(FileNameComboId);
        return new(
            dialog.ToInt64(),
            Win32.GetWindow(dialog, Win32.GvOwner).ToInt64(),
            (int)Win32.ProcessIdOf(dialog),
            Win32.ClassNameOf(dialog),
            Clip(Win32.TitleOf(dialog)),
            Win32.IsVisible(dialog),
            Win32.IsWindowEnabled(dialog),
            filterCombo,
            fileNameCombo,
            filter,
            controlsComplete,
            controlsComplete ? string.Empty : $"Native child enumeration exceeded {MaximumNativeDialogChildren} controls.",
            controls);
    }

    /// <summary>Types a path into the verified native file-name edit after checking its actual keyboard focus.</summary>
    internal bool TrySetFileNameInOwnedDialog(IntPtr dialog, IntPtr expectedOwner, string path, out string notes)
    {
        string invalid = ValidateOpenDialog(dialog, expectedOwner, requireOwner: true);
        if (invalid.Length > 0 || Win32.GetForegroundWindow() != dialog)
        {
            notes = invalid.Length > 0 ? invalid : "The verified Open dialog no longer owns the foreground; no path was typed.";
            return false;
        }

        IReadOnlyList<IntPtr> edits = FindNativeFileNameEdits(dialog, out bool exceeded);
        if (exceeded || edits.Count != 1)
        {
            notes = exceeded
                ? $"Native Edit 1148 discovery exceeded {MaximumNativeDialogChildren} descendants; no path was typed."
                : $"Expected one visible, enabled native Edit 1148 nested under ComboBox 1148 and ComboBoxEx32; found {edits.Count}; no path was typed.";
            return false;
        }

        IntPtr edit = edits[0];
        if (!Win32.GetWindowRect(edit, out Win32.NativeRect editRect) ||
            editRect.Right <= editRect.Left || editRect.Bottom <= editRect.Top ||
            ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            !EnsureForeground(dialog) || Win32.GetForegroundWindow() != dialog)
        {
            notes = $"Native file-name edit 0x{edit.ToInt64():X} could not be safely activated; no path was typed.";
            return false;
        }

        AppServicesSupport.Click(editRect.Left + ((editRect.Right - editRect.Left) / 2),
            editRect.Top + ((editRect.Bottom - editRect.Top) / 2));
        if (!WaitForNativeFocus(dialog, expectedOwner, edit, TimeSpan.FromSeconds(2), out string focusNotes))
        {
            notes = $"Native file-name edit 0x{edit.ToInt64():X} was clicked, but it did not receive verified keyboard focus; no path was typed. {focusNotes}";
            return false;
        }

        invalid = ValidateOpenDialog(dialog, expectedOwner, requireOwner: true);
        bool focusStillOnEdit = HasNativeKeyboardFocus(dialog, edit, out string currentFocus);
        if (invalid.Length > 0 || Win32.GetForegroundWindow() != dialog || !focusStillOnEdit)
        {
            notes = invalid.Length > 0
                ? $"Open dialog validation changed before typing: {invalid}"
                : $"Foreground or native edit focus changed before typing; no path was typed. {currentFocus}";
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(path);
        bool matches = WaitForNativeText(dialog, expectedOwner, edit, path, TimeSpan.FromSeconds(2), out string readBack, out string readNotes);
        notes = $"Native Edit 1148 HWND=0x{edit.ToInt64():X}; focus={focusNotes}; typed={path.Length} characters; " +
            $"exact path readback={matches}; observed length={readBack.Length}; {readNotes}";
        return matches;
    }

    /// <summary>Clicks only direct native Button 1 after confirming the exact typed filename is still present.</summary>
    internal bool TryAcceptOwnedDialog(IntPtr dialog, IntPtr expectedOwner, string acceptText, string expectedPath, out string notes)
    {
        string invalid = ValidateOpenDialog(dialog, expectedOwner, requireOwner: true);
        if (invalid.Length > 0 || Win32.GetForegroundWindow() != dialog)
        {
            notes = invalid.Length > 0 ? invalid : "The verified Open dialog no longer owns the foreground; Open was not invoked.";
            return false;
        }

        IReadOnlyList<IntPtr> edits = FindNativeFileNameEdits(dialog, out bool editEnumerationExceeded);
        string currentPath = string.Empty;
        string readDiagnostic = edits.Count == 1
            ? string.Empty
            : "Expected exactly one filename edit before reading its value.";
        bool readPath = edits.Count == 1 && TryReadNativeWindowText(edits[0], out currentPath, out readDiagnostic);
        if (editEnumerationExceeded || edits.Count != 1 || !readPath ||
            !string.Equals(currentPath, expectedPath, StringComparison.Ordinal))
        {
            notes = $"The exact typed path was not present in the verified native filename edit immediately before Open. " +
                $"Edit count={edits.Count}; expected length={expectedPath.Length}; observed length={currentPath.Length}; read={readDiagnostic}.";
            return false;
        }

        IntPtr button = GetDlgItem(dialog, 1);
        string buttonText = Win32.TitleOf(button);
        if (!IsNativeDialogChild(button, dialog, "Button") ||
            !string.Equals(Normalize(buttonText), Normalize(acceptText), StringComparison.OrdinalIgnoreCase))
        {
            notes = $"Native Button 1 was not the visible, enabled '{acceptText}' button (class='{Win32.ClassNameOf(button)}', text='{buttonText}').";
            return false;
        }

        if (!Win32.GetWindowRect(button, out Win32.NativeRect buttonRect) ||
            buttonRect.Right <= buttonRect.Left || buttonRect.Bottom <= buttonRect.Top ||
            ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            Win32.GetForegroundWindow() != dialog)
        {
            notes = $"Verified native Button 1 '{buttonText}' could not be safely activated; Open was not invoked.";
            return false;
        }

        AppServicesSupport.Click(buttonRect.Left + ((buttonRect.Right - buttonRect.Left) / 2),
            buttonRect.Top + ((buttonRect.Bottom - buttonRect.Top) / 2));
        notes = $"Verified native Button 1 HWND=0x{button.ToInt64():X}, text='{buttonText}', exact path readback length={currentPath.Length}; clicked by real mouse input.";
        return true;
    }

    /// <summary>Cancels only the same verified foreground Open dialog through the real Escape key.</summary>
    internal bool TryCancelOwnedDialog(IntPtr dialog, IntPtr expectedOwner, TimeSpan timeout)
    {
        string invalid = ValidateOpenDialog(dialog, expectedOwner, requireOwner: true);
        if (invalid.Length > 0 || Win32.GetForegroundWindow() != dialog)
        {
            return false;
        }

        if (ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            Win32.GetForegroundWindow() != dialog)
        {
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        return WaitGone(dialog, timeout);
    }

    /// <summary>Cancels a recognized same-process native dialog by exact owner, without requiring its child layout.</summary>
    internal bool TryCancelOwnedCommonDialog(IntPtr dialog, IntPtr expectedOwner, TimeSpan timeout)
    {
        if (ValidateCommonDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            !EnsureForeground(dialog))
        {
            return false;
        }

        if (ValidateCommonDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            Win32.GetForegroundWindow() != dialog)
        {
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        return WaitGone(dialog, timeout);
    }

    internal bool IsOwnedVisibleCommonDialog(IntPtr dialog, IntPtr expectedOwner) =>
        ValidateCommonDialog(dialog, expectedOwner, requireOwner: true).Length == 0;

    /// <summary>
    /// Finds an element with this automation id in any top level window of the application process.
    /// Menu commands live in a flyout window, not under the main window's automation root.
    /// </summary>
    internal AutomationElement? FindProcessElement(string automationId)
    {
        try
        {
            AutomationElement[] windows = ProcessWindows.Of(_automation, _session.ProcessId, out int skipped);
            foreach (AutomationElement window in windows)
            {
                try
                {
                    AutomationElement? found = window.FindFirstDescendant(
                        cf => cf.ByAutomationId(automationId));
                    if (found is not null)
                    {
                        return found;
                    }
                }
                catch (Exception)
                {
                    // A window that disappeared during enumeration is skipped.
                }
            }

            // The desktop tree is asked only when no window of the process was listed or one could not be read.
            if (windows.Length == 0 || skipped > 0)
            {
                AutomationElement desktop = _automation.GetDesktop();
                AutomationElement? global = desktop.FindFirstDescendant(
                    cf => cf.ByAutomationId(automationId));
                if (global is not null && global.Properties.ProcessId.Value == _session.ProcessId)
                {
                    return global;
                }
            }
        }
        catch (Exception)
        {
            // UIA can throw while a flyout is opening or closing.
        }

        return null;
    }

    internal bool WaitGone(
        IntPtr dialog,
        TimeSpan timeout,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0) =>
        ControlTestSupport.WaitUntil(() => !Win32.IsWindow(dialog), timeout, callerFile: callerFile, callerLine: callerLine);

    internal bool TrySetFileName(
        IntPtr dialog,
        string path,
        out string notes,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0)
    {
        // The search box can exist before the file name box. The lowest edit is only a fallback for a dialog whose
        // file name box cannot be identified.
        AutomationElement? edit = null;
        _ = ControlTestSupport.WaitUntil(
            () => (edit = FindFileNameEdit(dialog, identifiedOnly: true)) is not null,
            UiTimeout,
            callerFile: callerFile,
            callerLine: callerLine);
        edit ??= FindFileNameEdit(dialog);

        if (edit is null)
        {
            notes = "fileNameEdit not found.";
            return false;
        }

        bool focused = false;
        for (var attempt = 0; attempt < 3 && !focused; attempt++)
        {
            edit = attempt == 0 ? edit : FindFileNameEdit(dialog) ?? edit;
            if (!ClickElement(dialog, edit) || !EnsureForeground(dialog))
            {
                notes = "fileNameEdit could not be clicked or the dialog could not be focused.";
                return false;
            }

            AutomationElement target = edit;
            focused = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.HasKeyboardFocus(target),
                TimeSpan.FromSeconds(1),
                callerFile: callerFile,
                callerLine: callerLine);
        }

        if (!focused)
        {
            notes = $"fileNameEdit '{SafeId(edit)}' was clicked three times and did not take the keyboard focus. Nothing was typed.";
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(path);
        Thread.Sleep(200);

        AutomationElement? after = FindFileNameEdit(dialog);
        string readBack = after is null ? "(no file name box)" : ReadValue(after);
        bool matches = string.Equals(readBack, path, StringComparison.Ordinal);
        notes = matches
            ? $"fileNameEdit clicked, path typed and read back from '{SafeId(edit)}'."
            : $"typed the path, but the file name box reads '{readBack}'.";
        return matches;
    }

    internal bool TryAccept(IntPtr dialog, string acceptText, out string notes)
    {
        AutomationElement? window = WindowElement(dialog);
        if (window is null)
        {
            notes = $"acceptButton '{acceptText}' not found.";
            return false;
        }

        // Typing a path can open the file name list. It is closed first with the ExpandCollapse pattern. Escape is
        // never sent, because Escape with no list open cancels the whole dialog.
        bool listCollapsed = CollapseFileNameList(dialog, window, out string collapseNotes);
        string skippedNotes = string.Empty;
        string clickedNotes = string.Empty;
        bool closed = false;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            AutomationElement? button = null;
            var skipped = new List<string>();
            _ = ControlTestSupport.WaitUntil(
                () => (button = FindAcceptButton(window, acceptText, allowNameMatch: false, skipped)) is not null,
                TimeSpan.FromMilliseconds(1500));
            if (button is null)
            {
                skipped.Clear();
                button = FindAcceptButton(window, acceptText, allowNameMatch: true, skipped);
            }

            skippedNotes = skipped.Count == 0 ? string.Empty : $" skipped=[{string.Join("; ", skipped.Distinct())}].";
            if (button is null)
            {
                notes = $"acceptButton '{acceptText}' not found. listCollapsed={listCollapsed} ({collapseNotes}).{skippedNotes}";
                return false;
            }

            string buttonNotes = $"id='{SafeId(button)}' name='{SafeName(button)}' type={SafeControlType(button)}";
            if (!ClickElement(dialog, button))
            {
                notes = $"acceptButton {buttonNotes} could not be clicked. listCollapsed={listCollapsed} ({collapseNotes}).{skippedNotes}";
                return false;
            }

            clickedNotes = attempt == 0 ? buttonNotes : $"{clickedNotes}; again {buttonNotes}";
            closed = WaitGone(dialog, TimeSpan.FromSeconds(2));
            if (closed || !Win32.IsWindow(dialog))
            {
                closed = true;
                break;
            }

            // A click that only dismissed the list leaves the dialog open. Collapse it again and press accept once more.
            if (attempt == 0 && CollapseFileNameList(dialog, window, out string againNotes))
            {
                listCollapsed = true;
                collapseNotes = $"{collapseNotes}; again: {againNotes}";
                continue;
            }

            break;
        }

        notes = $"acceptButton {clickedNotes} clicked. listCollapsed={listCollapsed} ({collapseNotes}).{skippedNotes} closed={closed}.";
        return true;
    }

    /// <summary>
    /// Collapses the file name list when it is open, through the ExpandCollapse pattern of the combo. Returns true
    /// only when a list was open and is now collapsed. Never sends a key.
    /// </summary>
    private bool CollapseFileNameList(IntPtr dialog, AutomationElement window, out string notes)
    {
        AutomationElement? combo = FindFileNameCombo(dialog, window);
        if (combo is null)
        {
            notes = "no file name combo";
            return false;
        }

        try
        {
            if (!combo.Patterns.ExpandCollapse.IsSupported)
            {
                notes = "combo has no ExpandCollapse pattern";
                return false;
            }

            var pattern = combo.Patterns.ExpandCollapse.Pattern;
            if (!IsListOpen(pattern.ExpandCollapseState.ValueOrDefault))
            {
                notes = $"list already {pattern.ExpandCollapseState.ValueOrDefault}";
                return false;
            }

            pattern.Collapse();
            bool collapsed = ControlTestSupport.WaitUntil(
                () => !IsListOpen(pattern.ExpandCollapseState.ValueOrDefault),
                TimeSpan.FromSeconds(2));
            notes = collapsed ? "list was open and is collapsed" : "list was open and did not collapse";
            return collapsed;
        }
        catch (Exception ex)
        {
            notes = $"collapse failed: {ex.GetType().Name}";
            return false;
        }
    }

    private static bool IsListOpen(ExpandCollapseState state) =>
        state is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded;

    private AutomationElement? FindFileNameCombo(IntPtr dialog, AutomationElement window)
    {
        try
        {
            AutomationElement? parent = FindFileNameEdit(dialog)?.Parent;
            for (var depth = 0; parent is not null && depth < 5; depth++)
            {
                if (parent.ControlType == ControlType.ComboBox)
                {
                    return parent;
                }

                parent = parent.Parent;
            }

            foreach (AutomationElement combo in window.FindAllDescendants(cf => cf.ByControlType(ControlType.ComboBox)))
            {
                if (SafeId(combo) == "1148" ||
                    SafeName(combo).Contains("file name", StringComparison.OrdinalIgnoreCase))
                {
                    return combo;
                }
            }
        }
        catch (Exception)
        {
            // UIA can throw while the list opens or closes; the caller treats a missing combo as nothing to collapse.
        }

        return null;
    }

    internal bool TryCancel(IntPtr dialog)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!EnsureForeground(dialog))
            {
                return false;
            }

            Thread.Sleep(250);
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            if (WaitGone(dialog, TimeSpan.FromSeconds(3)))
            {
                return true;
            }
        }

        return !Win32.IsWindow(dialog);
    }

    /// <summary>Finds a named element below the dialog. Ampersands from Win32 mnemonics are ignored.</summary>
    internal AutomationElement? FindNamed(IntPtr dialog, string name, ControlType? controlType = null)
    {
        AutomationElement? window = WindowElement(dialog);
        if (window is null)
        {
            return null;
        }

        try
        {
            AutomationElement[] elements = controlType is { } type
                ? window.FindAllDescendants(cf => cf.ByControlType(type))
                : window.FindAllDescendants();
            return elements.FirstOrDefault(element =>
                string.Equals(Normalize(SafeName(element)), Normalize(name), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal AutomationElement? FindRadio(IntPtr dialog, string name) =>
        FindNamed(dialog, name, ControlType.RadioButton);

    internal RadioState ReadRadio(AutomationElement? radio)
    {
        if (radio is null)
        {
            return new RadioState(false, false, false);
        }

        bool enabled = false;
        bool selected = false;
        try
        {
            enabled = radio.IsEnabled;
            if (radio.Patterns.SelectionItem.IsSupported)
            {
                selected = radio.Patterns.SelectionItem.Pattern.IsSelected.Value;
            }
            else if (radio.Patterns.Toggle.IsSupported)
            {
                selected = radio.Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;
            }
        }
        catch (Exception)
        {
            // A stale radio is reported as unselected.
        }

        return new RadioState(true, enabled, selected);
    }

    internal bool ClickRadio(IntPtr dialog, AutomationElement? radio)
    {
        if (radio is null)
        {
            return false;
        }

        return ClickElement(dialog, radio);
    }

    /// <summary>
    /// The Export range branch path edit (classic control 1282). It is the edit under the dialog that is not the
    /// file name box. Null when the shell hosts no such edit.
    /// </summary>
    internal AutomationElement? FindBranchEdit(IntPtr dialog)
    {
        AutomationElement? window = WindowElement(dialog);
        if (window is null)
        {
            return null;
        }

        try
        {
            // The branch edit sits under the Selected branch radio. The address bar and the file name box are above it.
            AutomationElement? radio = FindRadio(dialog, "Selected branch");
            if (radio is null)
            {
                return null;
            }

            double radioTop = TopOf(radio);
            AutomationElement[] edits = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
            return edits
                .Where(edit => !LooksLikeFileNameEdit(edit) && IsUsableEditOrDisabled(edit) && TopOf(edit) >= radioTop)
                .OrderBy(TopOf)
                .FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces the text of an edit with real input: click, select all, type. Returns the value read back, which
    /// the caller compares. A disabled edit does not take the text.
    /// </summary>
    internal bool TrySetEditText(IntPtr dialog, AutomationElement edit, string text, out string readBack)
    {
        if (!ClickElement(dialog, edit) || !EnsureForeground(dialog))
        {
            readBack = "(edit could not be clicked)";
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(text);
        Thread.Sleep(200);
        readBack = ReadValue(edit);
        return string.Equals(readBack, text, StringComparison.Ordinal);
    }

    /// <summary>Reads the enabled state of an element, false when it cannot be read.</summary>
    internal static bool IsEnabledElement(AutomationElement? element)
    {
        try
        {
            return element is not null && element.IsEnabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Finds the file type combo by its label text ("Save as type:" or "File type:").</summary>
    internal AutomationElement? FindFileTypeCombo(IntPtr dialog)
    {
        AutomationElement? window = WindowElement(dialog);
        if (window is null)
        {
            return null;
        }

        try
        {
            AutomationElement[] combos = window.FindAllDescendants(cf => cf.ByControlType(ControlType.ComboBox));
            return combos.FirstOrDefault(combo =>
                SafeName(combo).Contains("type", StringComparison.OrdinalIgnoreCase) ||
                SafeId(combo).Contains("FileType", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Waits for the shell to finish creating the file type combo.</summary>
    internal AutomationElement? WaitForFileTypeCombo(
        IntPtr dialog,
        TimeSpan timeout,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0)
    {
        AutomationElement? combo = null;
        _ = ControlTestSupport.WaitUntil(
            () => (combo = FindFileTypeCombo(dialog)) is not null,
            timeout,
            callerFile: callerFile,
            callerLine: callerLine);
        return combo;
    }

    internal string ReadFileType(IntPtr dialog)
    {
        AutomationElement? combo = WaitForFileTypeCombo(dialog, TimeSpan.FromSeconds(3));
        if (combo is null)
        {
            return string.Empty;
        }

        try
        {
            if (combo.Patterns.Selection.IsSupported)
            {
                AutomationElement[] selected = combo.Patterns.Selection.Pattern.Selection.Value;
                if (selected.Length > 0)
                {
                    return SafeName(selected[0]);
                }
            }
        }
        catch (Exception)
        {
            // The combo may expose only the value pattern.
        }

        return ReadValue(combo);
    }

    /// <summary>
    /// Selects the filter at the one-based <paramref name="index"/> (1 is the first filter, as the
    /// shell reports it through GetFileTypeIndex) with the keyboard: click the combo, Home to the
    /// first filter, Down for each step after the first, Enter to commit. The selected name is read back.
    /// </summary>
    internal bool SelectFileType(IntPtr dialog, int index, string expectedNameContains, out string notes)
    {
        if (index < 1)
        {
            notes = $"file type index {index} is invalid; indexes are one-based.";
            return false;
        }

        AutomationElement? combo = WaitForFileTypeCombo(dialog, TimeSpan.FromSeconds(8));
        if (combo is null)
        {
            notes = "file type combo not found.";
            return false;
        }

        if (!ClickElement(dialog, combo) || !EnsureForeground(dialog))
        {
            notes = "file type combo could not be clicked or the dialog could not be focused.";
            return false;
        }

        Thread.Sleep(200);
        Keyboard.Type(VirtualKeyShort.HOME);
        for (var step = 1; step < index; step++)
        {
            Keyboard.Type(VirtualKeyShort.DOWN);
            Thread.Sleep(50);
        }

        Keyboard.Type(VirtualKeyShort.RETURN);
        Thread.Sleep(200);

        string selected = ReadFileType(dialog);
        bool matches = selected.Contains(expectedNameContains, StringComparison.OrdinalIgnoreCase);
        notes = $"file type index {index} selected '{selected}', expected to contain '{expectedNameContains}'.";
        return matches;
    }

    internal string SaveScreenshot(IntPtr dialog, string path) => WindowCapture.SaveArtifact("dialog.artifact." + Path.GetFileNameWithoutExtension(path), dialog, path);

    public void Dispose() => _automation.Dispose();

    private static string Normalize(string text) =>
        text.Replace("&", string.Empty, StringComparison.Ordinal).Trim();

    private static bool ClickElement(IntPtr dialog, AutomationElement element)
    {
        try
        {
            if (!EnsureForeground(dialog))
            {
                return false;
            }

            var rect = element.BoundingRectangle;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return false;
            }

            AppServicesSupport.Click(
                (int)(rect.Left + (rect.Width / 2)),
                (int)(rect.Top + (rect.Height / 2)));
            Thread.Sleep(100);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool ClickOwnedElement(IntPtr dialog, IntPtr expectedOwner, AutomationElement element)
    {
        if (ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
            Win32.GetForegroundWindow() != dialog)
        {
            return false;
        }

        try
        {
            var rect = element.BoundingRectangle;
            if (rect.Width <= 0 || rect.Height <= 0 || !SafeEnabled(element) || SafeOffscreen(element))
            {
                return false;
            }

            if (ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
                Win32.GetForegroundWindow() != dialog)
            {
                return false;
            }

            AppServicesSupport.Click(
                (int)(rect.Left + (rect.Width / 2)),
                (int)(rect.Top + (rect.Height / 2)));
            Thread.Sleep(100);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool EnsureForeground(IntPtr hwnd) => ForegroundGuard.Ensure(hwnd, "dialog.file.foreground", TimeSpan.FromSeconds(2));

    private IntPtr FindOwnedOpenDialog(IntPtr expectedOwner)
    {
        if (expectedOwner == IntPtr.Zero || !Win32.IsWindow(expectedOwner) ||
            Win32.ProcessIdOf(expectedOwner) != unchecked((uint)_session.ProcessId))
        {
            return IntPtr.Zero;
        }

        IntPtr[] candidates = EnumerateVisibleCommonDialogs()
            .Where(hwnd => ValidateOpenDialog(hwnd, expectedOwner, requireOwner: true).Length == 0)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : IntPtr.Zero;
    }

    private IReadOnlyList<IntPtr> EnumerateVisibleCommonDialogs()
    {
        var candidates = new List<IntPtr>();
        bool exceeded = false;
        _ = EnumWindows(
            (hwnd, _) =>
            {
                if (Win32.ClassNameOf(hwnd) == CommonDialogClass &&
                    Win32.ProcessIdOf(hwnd) == unchecked((uint)_session.ProcessId) &&
                    Win32.IsVisible(hwnd))
                {
                    if (candidates.Count >= MaximumVisibleCommonDialogs)
                    {
                        exceeded = true;
                        return false;
                    }

                    candidates.Add(hwnd);
                }

                return true;
            },
            IntPtr.Zero);
        return exceeded ? [] : candidates;
    }

    private string ValidateOpenDialog(IntPtr dialog, IntPtr expectedOwner, bool requireOwner)
    {
        string commonDialogError = ValidateCommonDialog(dialog, expectedOwner, requireOwner);
        if (commonDialogError.Length > 0)
        {
            return commonDialogError;
        }

        IReadOnlyList<IntPtr> fileNameCombos = FindNativeFileNameCombos(dialog, out bool exceeded);
        if (exceeded)
        {
            return $"Native file-name control enumeration exceeded {MaximumNativeDialogChildren} descendants.";
        }

        if (fileNameCombos.Count != 1)
        {
            return $"Expected one visible, enabled file-name ComboBox 1148 below ComboBoxEx32, found {fileNameCombos.Count}.";
        }

        IReadOnlyList<IntPtr> fileNameEdits = FindNativeFileNameEdits(dialog, out bool editEnumerationExceeded);
        if (editEnumerationExceeded)
        {
            return $"Native file-name Edit enumeration exceeded {MaximumNativeDialogChildren} descendants.";
        }

        if (fileNameEdits.Count != 1)
        {
            return $"Expected one visible, enabled Edit 1148 nested under ComboBox 1148 and ComboBoxEx32, found {fileNameEdits.Count}.";
        }

        return string.Empty;
    }

    private string ValidateCommonDialog(IntPtr dialog, IntPtr expectedOwner, bool requireOwner)
    {
        if (dialog == IntPtr.Zero || !Win32.IsWindow(dialog))
        {
            return "The native dialog HWND is not live.";
        }

        if (Win32.ClassNameOf(dialog) != CommonDialogClass ||
            Win32.ProcessIdOf(dialog) != unchecked((uint)_session.ProcessId))
        {
            return "The HWND is not the launched process's native #32770 dialog.";
        }

        if (!Win32.IsVisible(dialog) || !Win32.IsWindowEnabled(dialog))
        {
            return "The native dialog is not visible and enabled.";
        }

        if (requireOwner && (expectedOwner == IntPtr.Zero || Win32.GetWindow(dialog, Win32.GvOwner) != expectedOwner))
        {
            return "The native dialog is not directly owned by the expected recovery-agent wizard HWND.";
        }

        return string.Empty;
    }

    private IReadOnlyList<IntPtr> FindNativeFileNameEdits(IntPtr dialog, out bool exceeded)
    {
        var matches = new List<IntPtr>();
        int visited = 0;
        bool exceededLimit = false;
        _ = EnumChildWindows(
            dialog,
            (child, _) =>
            {
                visited++;
                if (visited > MaximumNativeDialogChildren)
                {
                    exceededLimit = true;
                    return false;
                }

                if (GetDlgCtrlID(child) != FileNameComboId ||
                    !string.Equals(Win32.ClassNameOf(child), "Edit", StringComparison.Ordinal) ||
                    !Win32.IsVisible(child) || !Win32.IsWindowEnabled(child) ||
                    Win32.ProcessIdOf(child) != unchecked((uint)_session.ProcessId) ||
                    Win32.RootWindowOf(child) != dialog)
                {
                    return true;
                }

                IntPtr combo = GetParent(child);
                IntPtr comboHost = GetParent(combo);
                if (combo != IntPtr.Zero && GetDlgCtrlID(combo) == FileNameComboId &&
                    string.Equals(Win32.ClassNameOf(combo), "ComboBox", StringComparison.Ordinal) &&
                    comboHost != IntPtr.Zero &&
                    string.Equals(Win32.ClassNameOf(comboHost), "ComboBoxEx32", StringComparison.Ordinal) &&
                    GetParent(comboHost) == dialog)
                {
                    matches.Add(child);
                }

                return true;
            },
            IntPtr.Zero);
        exceeded = exceededLimit;
        return exceeded ? [] : matches;
    }

    private bool WaitForNativeFocus(IntPtr dialog, IntPtr expectedOwner, IntPtr target, TimeSpan timeout, out string notes)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        string lastObservation = "Native focus has not been read.";
        while (DateTime.UtcNow <= deadline)
        {
            if (ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
                Win32.GetForegroundWindow() != dialog)
            {
                notes = "Open dialog ownership/foreground changed while waiting for edit focus.";
                return false;
            }

            if (TryGetNativeFocus(dialog, out IntPtr focus, out lastObservation) && focus == target)
            {
                notes = lastObservation;
                return true;
            }

            Thread.Sleep(25);
        }

        notes = $"Timed out waiting for Edit 1148 focus. Last observation: {lastObservation}";
        return false;
    }

    private bool HasNativeKeyboardFocus(IntPtr dialog, IntPtr target, out string notes) =>
        TryGetNativeFocus(dialog, out IntPtr focus, out notes) && focus == target;

    private bool TryGetNativeFocus(IntPtr dialog, out IntPtr focus, out string notes)
    {
        focus = IntPtr.Zero;
        uint threadId = GetWindowThreadProcessId(dialog, out uint processId);
        if (threadId == 0 || processId != unchecked((uint)_session.ProcessId))
        {
            notes = "The Open dialog's GUI thread did not belong to the launched process.";
            return false;
        }

        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(threadId, ref info))
        {
            notes = $"GetGUIThreadInfo failed for dialog thread {threadId}.";
            return false;
        }

        focus = info.Focus;
        notes = $"foreground=0x{Win32.GetForegroundWindow().ToInt64():X}; native focus=0x{focus.ToInt64():X} " +
            $"class='{Win32.ClassNameOf(focus)}', id={GetDlgCtrlID(focus)}, pid={Win32.ProcessIdOf(focus)}, " +
            $"dialogRoot={Win32.RootWindowOf(focus) == dialog}.";
        return focus != IntPtr.Zero && Win32.ProcessIdOf(focus) == unchecked((uint)_session.ProcessId) &&
            Win32.RootWindowOf(focus) == dialog;
    }

    private bool WaitForNativeText(
        IntPtr dialog,
        IntPtr expectedOwner,
        IntPtr edit,
        string expectedText,
        TimeSpan timeout,
        out string observedText,
        out string notes)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        observedText = string.Empty;
        string readDiagnostic = string.Empty;
        while (DateTime.UtcNow <= deadline)
        {
            bool focused = HasNativeKeyboardFocus(dialog, edit, out string focusNotes);
            if (ValidateOpenDialog(dialog, expectedOwner, requireOwner: true).Length > 0 ||
                Win32.GetForegroundWindow() != dialog || !focused)
            {
                notes = $"Dialog ownership/foreground or Edit 1148 focus changed while verifying typed text. {focusNotes}";
                return false;
            }

            if (TryReadNativeWindowText(edit, out observedText, out readDiagnostic) &&
                string.Equals(observedText, expectedText, StringComparison.Ordinal))
            {
                notes = "Native WM_GETTEXT returned the exact typed path while Edit 1148 retained keyboard focus.";
                return true;
            }

            Thread.Sleep(25);
        }

        notes = readDiagnostic.Length > 0
            ? $"Timed out reading the typed path: {readDiagnostic}"
            : $"Native edit text did not match the expected path; observed='{Clip(observedText)}'.";
        return false;
    }

    private static bool TryReadNativeWindowText(IntPtr hwnd, out string text, out string diagnostic)
    {
        text = string.Empty;
        diagnostic = string.Empty;
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd))
        {
            diagnostic = "The native text-control HWND is not live.";
            return false;
        }

        if (!SendWindowMessage(hwnd, WmGetTextLength, IntPtr.Zero, IntPtr.Zero, out IntPtr lengthResult))
        {
            diagnostic = "WM_GETTEXTLENGTH timed out or failed.";
            return false;
        }

        long length = lengthResult.ToInt64();
        if (length < 0 || length > MaximumFileNameTextLength)
        {
            diagnostic = $"WM_GETTEXTLENGTH returned out-of-range length {length}.";
            return false;
        }

        IntPtr buffer = Marshal.AllocHGlobal(checked(((int)length + 1) * sizeof(char)));
        try
        {
            Marshal.WriteInt16(buffer, 0);
            if (!SendWindowMessage(hwnd, WmGetText, new IntPtr(length + 1), buffer, out IntPtr copiedResult))
            {
                diagnostic = "WM_GETTEXT timed out or failed.";
                return false;
            }

            long copied = copiedResult.ToInt64();
            if (copied < 0 || copied > length || copied > MaximumFileNameTextLength)
            {
                diagnostic = $"WM_GETTEXT returned out-of-range length {copied}.";
                return false;
            }

            text = Marshal.PtrToStringUni(buffer, (int)copied) ?? string.Empty;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private IReadOnlyList<IntPtr> FindNativeFileNameCombos(IntPtr dialog, out bool exceeded)
    {
        var matches = new List<IntPtr>();
        int visited = 0;
        bool exceededLimit = false;
        _ = EnumChildWindows(
            dialog,
            (child, _) =>
            {
                visited++;
                if (visited > MaximumNativeDialogChildren)
                {
                    exceededLimit = true;
                    return false;
                }

                if (GetDlgCtrlID(child) == FileNameComboId &&
                    string.Equals(Win32.ClassNameOf(child), "ComboBox", StringComparison.Ordinal) &&
                    Win32.IsVisible(child) && Win32.IsWindowEnabled(child) &&
                    Win32.ProcessIdOf(child) == unchecked((uint)_session.ProcessId) &&
                    Win32.RootWindowOf(child) == dialog &&
                    HasNativeAncestorClass(child, dialog, "ComboBoxEx32"))
                {
                    matches.Add(child);
                }

                return true;
            },
            IntPtr.Zero);
        exceeded = exceededLimit;
        return exceeded ? [] : matches;
    }

    private static bool HasNativeAncestorClass(IntPtr child, IntPtr root, string expectedClass)
    {
        var visited = new HashSet<IntPtr>();
        IntPtr parent = GetParent(child);
        for (int depth = 0; parent != IntPtr.Zero && parent != root && depth < 16 && visited.Add(parent); depth++)
        {
            if (string.Equals(Win32.ClassNameOf(parent), expectedClass, StringComparison.Ordinal))
            {
                return true;
            }

            parent = GetParent(parent);
        }

        return false;
    }

    private static bool IsNativeDialogChild(IntPtr child, IntPtr dialog, string expectedClass) =>
        child != IntPtr.Zero && Win32.IsWindow(child) && GetParent(child) == dialog &&
        Win32.RootWindowOf(child) == dialog && Win32.IsVisible(child) && Win32.IsWindowEnabled(child) &&
        Win32.ProcessIdOf(child) == Win32.ProcessIdOf(dialog) &&
        string.Equals(Win32.ClassNameOf(child), expectedClass, StringComparison.Ordinal);

    private NativeControlObservation NativeControlObservation(IntPtr dialog, IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return EmptyNativeControl(-1);
        }

        int controlId = GetDlgCtrlID(hwnd);
        string className = Win32.ClassNameOf(hwnd);
        NativeComboState comboState = className == "ComboBox" && controlId is FileTypeComboId or FileNameComboId
            ? ReadNativeComboState(hwnd)
            : new(null, null, string.Empty, string.Empty);
        IntPtr parent = GetParent(hwnd);
        return new(
            hwnd.ToInt64(),
            controlId,
            className,
            Win32.ClassNameOf(parent),
            parent.ToInt64(),
            Win32.ProcessIdOf(hwnd),
            Win32.IsVisible(hwnd),
            Win32.IsWindowEnabled(hwnd),
            Win32.RootWindowOf(hwnd) == dialog,
            Clip(Win32.TitleOf(hwnd)),
            comboState.ItemCount,
            comboState.SelectedIndex,
            Clip(comboState.SelectedText),
            comboState.Diagnostic);
    }

    private static NativeControlObservation EmptyNativeControl(int controlId) => new(
        0, controlId, string.Empty, string.Empty, 0, 0, false, false, false, string.Empty, null, null, string.Empty,
        "Control was not discovered by bounded native enumeration.");

    private static NativeComboState ReadNativeComboState(IntPtr combo)
    {
        if (!SendWindowMessage(combo, CbGetCount, IntPtr.Zero, IntPtr.Zero, out IntPtr countResult))
        {
            return new(null, null, string.Empty, "CB_GETCOUNT timed out or failed.");
        }

        long count = countResult.ToInt64();
        if (count < 0 || count > MaximumFileTypeItems)
        {
            return new(null, null, string.Empty, $"CB_GETCOUNT returned out-of-range count {count}.");
        }

        if (!SendWindowMessage(combo, CbGetCurSel, IntPtr.Zero, IntPtr.Zero, out IntPtr selectedResult))
        {
            return new((int)count, null, string.Empty, "CB_GETCURSEL timed out or failed.");
        }

        long selected = selectedResult.ToInt64();
        if (selected < 0)
        {
            return new((int)count, (int)selected, Clip(Win32.TitleOf(combo)), string.Empty);
        }

        string text = ReadNativeComboItem(combo, selected, out string error);
        return new((int)count, (int)selected, text, error);
    }

    private static string ReadNativeComboItem(IntPtr combo, long selected, out string error)
    {
        error = string.Empty;
        if (!SendWindowMessage(combo, CbGetTextLength, new IntPtr(selected), IntPtr.Zero, out IntPtr lengthResult))
        {
            error = "CB_GETLBTEXTLEN timed out or failed.";
            return string.Empty;
        }

        long length = lengthResult.ToInt64();
        if (length < 0 || length > MaximumFileTypeTextLength)
        {
            error = $"CB_GETLBTEXTLEN returned out-of-range length {length}.";
            return string.Empty;
        }

        IntPtr buffer = Marshal.AllocHGlobal(checked(((int)length + 1) * sizeof(char)));
        try
        {
            Marshal.WriteInt16(buffer, 0);
            if (!SendWindowMessage(combo, CbGetText, new IntPtr(selected), buffer, out IntPtr copiedResult))
            {
                error = "CB_GETLBTEXT timed out or failed.";
                return string.Empty;
            }

            long copied = copiedResult.ToInt64();
            if (copied < 0 || copied > length || copied > MaximumFileTypeTextLength)
            {
                error = $"CB_GETLBTEXT returned out-of-range length {copied}.";
                return string.Empty;
            }

            return Clip(Marshal.PtrToStringUni(buffer, (int)copied) ?? string.Empty);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private IReadOnlyList<IntPtr> EnumerateNativeDialogChildren(IntPtr dialog, out bool exceeded)
    {
        var children = new List<IntPtr>();
        bool exceededLimit = false;
        _ = EnumChildWindows(
            dialog,
            (child, _) =>
            {
                if (children.Count >= MaximumNativeDialogChildren)
                {
                    exceededLimit = true;
                    return false;
                }

                if (Win32.ProcessIdOf(child) == unchecked((uint)_session.ProcessId) && Win32.RootWindowOf(child) == dialog)
                {
                    children.Add(child);
                }

                return true;
            },
            IntPtr.Zero);
        exceeded = exceededLimit;
        return exceeded ? [] : children;
    }

    private static bool SendWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, out IntPtr result) =>
        SendMessageTimeoutW(hwnd, message, wParam, lParam, SmtoAbortIfHung, ComboMessageTimeoutMs, out result);

    private static string[] ReadSelectedEntries(AutomationElement element)
    {
        try
        {
            if (element.Patterns.Selection.IsSupported)
            {
                return element.Patterns.Selection.Pattern.Selection.Value
                    .Take(16)
                    .Select(SafeName)
                    .Where(name => name.Length > 0)
                    .ToArray();
            }

            if (element.ControlType == ControlType.ComboBox && element.AsComboBox().SelectedItem is { } selected)
            {
                string name = SafeName(selected);
                return name.Length == 0 ? [] : [name];
            }
        }
        catch (Exception)
        {
            // A stale or unsupported selection pattern is captured as an empty selection.
        }

        return [];
    }

    private static bool SafeEnabled(AutomationElement element)
    {
        try
        {
            return element.IsEnabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SafeOffscreen(AutomationElement element)
    {
        try
        {
            return element.Properties.IsOffscreen.ValueOrDefault;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static string Clip(string text) => text.Length > MaximumSnapshotTextLength
        ? text[..MaximumSnapshotTextLength]
        : text;

    private IntPtr FindDialog()
    {
        IntPtr found = IntPtr.Zero;
        _ = EnumWindows(
            (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint processId);
                if (processId != (uint)_session.ProcessId)
                {
                    return true;
                }

                var className = new StringBuilder(64);
                _ = GetClassName(hwnd, className, className.Capacity);
                if (!string.Equals(className.ToString(), CommonDialogClass, StringComparison.Ordinal))
                {
                    return true;
                }

                found = hwnd;
                return false;
            },
            IntPtr.Zero);

        return found;
    }

    private AutomationElement? WindowElement(IntPtr dialog)
    {
        try
        {
            return _automation.FromHandle(dialog);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private AutomationElement? FindFileNameEdit(IntPtr dialog, bool identifiedOnly = false)
    {
        AutomationElement? window = WindowElement(dialog);
        if (window is null)
        {
            return null;
        }

        try
        {
            AutomationElement[] edits = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
            return ChooseFileNameEdit(edits, identifiedOnly);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static AutomationElement? ChooseFileNameEdit(AutomationElement[] edits, bool identifiedOnly)
    {
        AutomationElement? bottomMost = null;
        double bottomMostTop = double.MinValue;

        foreach (AutomationElement edit in edits)
        {
            if (!IsUsableEdit(edit))
            {
                continue;
            }

            if (LooksLikeFileNameEdit(edit))
            {
                return edit;
            }

            double top = TopOf(edit);
            if (top > bottomMostTop)
            {
                bottomMost = edit;
                bottomMostTop = top;
            }
        }

        return identifiedOnly ? null : bottomMost;
    }

    private static bool IsUsableEdit(AutomationElement edit)
    {
        try
        {
            return edit.IsEnabled
                && !edit.Properties.IsOffscreen.ValueOrDefault
                && edit.Patterns.Value.IsSupported;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsUsableEditOrDisabled(AutomationElement edit)
    {
        try
        {
            return !edit.Properties.IsOffscreen.ValueOrDefault && edit.Patterns.Value.IsSupported;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool LooksLikeFileNameEdit(AutomationElement edit)
    {
        string id = SafeId(edit);
        if (id is "1001" or "1148" or "1152" or "FileNameControl" or "FileNameControlHost")
        {
            return true;
        }

        if (SafeName(edit).Contains("file name", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            AutomationElement? parent = edit.Parent;
            for (var depth = 0; parent is not null && depth < 3; depth++)
            {
                if (parent.ControlType == ControlType.ComboBox &&
                    SafeName(parent).Contains("file name", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                parent = parent.Parent;
            }
        }
        catch (Exception)
        {
            // Ancestor navigation is best effort; the bottom-most fallback still applies.
        }

        return false;
    }

    private static double TopOf(AutomationElement element)
    {
        try
        {
            return element.BoundingRectangle.Top;
        }
        catch (Exception)
        {
            return double.MinValue;
        }
    }

    /// <summary>
    /// Finds the accept button. A ComboBox dropdown button (AutomationId DropDown, or any button below a ComboBox) is
    /// never the answer, because it is named Open or Close and only toggles a list. The id 1 button is preferred, and
    /// the name match runs only when allowed. Skipped candidates are added to the list for the notes.
    /// </summary>
    private static AutomationElement? FindAcceptButton(
        AutomationElement window,
        string acceptText,
        bool allowNameMatch,
        List<string> skipped)
    {
        AutomationElement[] buttons;
        try
        {
            // The Open and Save buttons of the common dialog can be exposed as split buttons, so both types count.
            buttons = window.FindAllDescendants(cf =>
                cf.ByControlType(ControlType.Button).Or(cf.ByControlType(ControlType.SplitButton)));
        }
        catch (Exception)
        {
            return null;
        }

        foreach (AutomationElement button in buttons)
        {
            if (SafeId(button) != "1" || IsComboBoxButton(button, skipped))
            {
                continue;
            }

            if (IsUsableButton(button))
            {
                return button;
            }

            skipped.Add($"id='1' name='{SafeName(button)}' not usable ({DescribeButtonState(button)})");
        }

        if (!allowNameMatch)
        {
            return null;
        }

        foreach (AutomationElement button in buttons)
        {
            string name = Normalize(SafeName(button));
            if (!string.Equals(name, acceptText, StringComparison.OrdinalIgnoreCase) ||
                IsComboBoxButton(button, skipped))
            {
                continue;
            }

            if (IsUsableButton(button))
            {
                return button;
            }

            skipped.Add($"id='{SafeId(button)}' name='{SafeName(button)}' not usable ({DescribeButtonState(button)})");
        }

        return null;
    }

    private static bool IsComboBoxButton(AutomationElement button, List<string> skipped)
    {
        string id = SafeId(button);
        string reason = string.Equals(id, "DropDown", StringComparison.OrdinalIgnoreCase) ? "DropDown id" : string.Empty;
        if (reason.Length == 0)
        {
            try
            {
                AutomationElement? parent = button.Parent;
                for (var depth = 0; parent is not null && depth < 8; depth++)
                {
                    if (parent.ControlType == ControlType.ComboBox)
                    {
                        reason = "inside a ComboBox";
                        break;
                    }

                    if (parent.ControlType == ControlType.Window)
                    {
                        break;
                    }

                    parent = parent.Parent;
                }
            }
            catch (Exception)
            {
                // Ancestor navigation is best effort; the id check above already ran.
            }
        }

        if (reason.Length == 0)
        {
            return false;
        }

        skipped.Add($"id='{id}' name='{SafeName(button)}' {reason}");
        return true;
    }

    private static string DescribeButtonState(AutomationElement button)
    {
        try
        {
            return $"enabled={button.IsEnabled}, offscreen={button.Properties.IsOffscreen.ValueOrDefault}";
        }
        catch (Exception)
        {
            return "state unreadable";
        }
    }

    private static string SafeControlType(AutomationElement element)
    {
        try
        {
            return element.ControlType.ToString();
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private static bool IsUsableButton(AutomationElement button)
    {
        try
        {
            return button.IsEnabled && !button.Properties.IsOffscreen.ValueOrDefault;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ReadValue(AutomationElement element)
    {
        try
        {
            return element.Patterns.Value.IsSupported
                ? element.Patterns.Value.Pattern.Value.Value ?? string.Empty
                : SafeName(element);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string SafeId(AutomationElement element)
    {
        try
        {
            return element.AutomationId ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

#pragma warning disable SYSLIB1054 // The small test-only P/Invoke surface does not need LibraryImport plumbing.
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool EnumChildWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size;
        internal uint Flags;
        internal IntPtr Active;
        internal IntPtr Focus;
        internal IntPtr Capture;
        internal IntPtr MenuOwner;
        internal IntPtr MoveSize;
        internal IntPtr Caret;
        internal Win32.NativeRect CaretRect;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildWindowsProc callback, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr dialog, int controlId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SendMessageTimeoutW(
        IntPtr hwnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out IntPtr result);
#pragma warning restore SYSLIB1054
}

/// <summary>What UIA reports for one radio button: present, enabled, selected.</summary>
internal readonly record struct RadioState(bool Present, bool Enabled, bool Selected);

internal sealed record CertificateFilterObservation(
    bool DialogValidated,
    bool FilterComboFound,
    int? ItemCount,
    int? SelectedIndex,
    string SelectedText,
    string Diagnostic)
{
    internal bool IsExactSingleCerFilter => DialogValidated && FilterComboFound && ItemCount == 1 &&
        SelectedIndex == 0 && string.Equals(SelectedText, "Certificate Files (*.cer)", StringComparison.Ordinal);
}

internal sealed record NativeControlObservation(
    long Hwnd,
    int ControlId,
    string ClassName,
    string ParentClassName,
    long ParentHwnd,
    uint ProcessId,
    bool Visible,
    bool Enabled,
    bool RootMatches,
    string Text,
    int? ItemCount,
    int? SelectedIndex,
    string SelectedText,
    string Diagnostic);

internal sealed record NativeComboState(int? ItemCount, int? SelectedIndex, string SelectedText, string Diagnostic);

internal sealed record FileDialogInspection(
    long Hwnd,
    long OwnerHwnd,
    int ProcessId,
    string ClassName,
    string Title,
    bool Visible,
    bool Enabled,
    NativeControlObservation FileTypeControl,
    NativeControlObservation FileNameControl,
    CertificateFilterObservation CertificateFilter,
    bool ControlsComplete,
    string ControlsDiagnostic,
    IReadOnlyList<NativeControlObservation> Controls);
