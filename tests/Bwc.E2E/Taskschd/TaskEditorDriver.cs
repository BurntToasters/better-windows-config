using System.Globalization;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Bwc.E2E.Taskschd;

/// <summary>Sets the controls of the task editor by their id. A control that cannot be set is named in Problems.</summary>
internal sealed class TaskEditorDriver(EditingDriver driver)
{
    private static readonly TimeSpan DialogTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortTime = TimeSpan.FromSeconds(3);
    private readonly List<string> _problems = [];

    internal string Problems => string.Join(", ", _problems);

    internal static string DateText(DateTime time) => time.ToString("d", CultureInfo.CurrentCulture);

    internal static string TimeText(DateTime time) => time.ToString("T", CultureInfo.CurrentCulture);

    internal bool WaitFor(string id) => Note(id, driver.WaitForElement(id, DialogTime) is not null);

    internal bool WaitForClosed(string id) =>
        Note("close " + id, ControlTestSupport.WaitUntil(() => driver.WaitForElement(id, TimeSpan.FromMilliseconds(100)) is null, DialogTime));

    /// <summary>Selects a tab of the window with this control. The preview behind it has tabs with the same ids.</summary>
    internal bool Page(int index)
    {
        AutomationElement? tab = null;
        _ = ControlTestSupport.WaitUntil(
            () => (tab = WindowOf("EditorCancel")?.FindFirstDescendant(cf => cf.ByAutomationId("ClassicDialogTab_" + index))) is not null, ShortTime);
        ControlTestSupport.Select(tab);
        return Note("page " + index, ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(tab), ShortTime));
    }

    /// <summary>
    /// Presses a key in the window with this control. A key goes to the window in front, which can be another program, so
    /// nothing is sent when this window cannot come to the front.
    /// </summary>
    internal bool Key(string id, VirtualKeyShort key)
    {
        bool isInFront = IsInFront(id);
        if (isInFront)
        {
            Keyboard.Type(key);
        }

        return Note($"{key} in {id}", isInFront);
    }

    internal bool IsInFront(string id) =>
        WindowOf(id)?.Properties.NativeWindowHandle.ValueOrDefault is { } handle && handle != IntPtr.Zero && ForegroundGuard.Ensure(handle, "taskschd.editor.foreground");

    internal void Press(string id) => Note(id, driver.Invoke(id));

    internal void Check(string id, bool isOn = true)
    {
        ToggleState wanted = isOn ? ToggleState.On : ToggleState.Off;
        AutomationElement? box = driver.WaitForElement(id, ShortTime);
        if (box?.Patterns.Toggle.PatternOrDefault is { } toggle && toggle.ToggleState.ValueOrDefault != wanted)
        {
            toggle.Toggle();
        }

        Note(id, ControlTestSupport.WaitUntil(() => box?.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == wanted, ShortTime));
    }

    internal void Choose(string id)
    {
        AutomationElement? radio = driver.WaitForElement(id, ShortTime);
        ControlTestSupport.Select(radio);
        Note(id, ControlTestSupport.WaitUntil(() => ControlTestSupport.IsSelected(radio), ShortTime));
    }

    internal void Pick(string id, string item)
    {
        bool isPicked = false;
        try
        {
            ComboBox? box = driver.WaitForElement(id, ShortTime)?.AsComboBox();
            box?.Patterns.ExpandCollapse.PatternOrDefault?.Expand();
            _ = box?.Select(item);
            box?.Patterns.ExpandCollapse.PatternOrDefault?.Collapse();
            isPicked = ControlTestSupport.WaitUntil(() => box?.SelectedItem?.Name == item, ShortTime);
        }
        catch (Exception)
        {
            // The note below names the control.
        }

        Note($"{id}={item}", isPicked);
    }

    /// <summary>Types into a text box, or into the text of a combo box.</summary>
    internal void Type(string id, string text)
    {
        AutomationElement? box = TextBoxOf(id);
        bool isTyped = false;
        if (box is not null)
        {
            try
            {
                box.AsTextBox().Text = text;
                isTyped = ControlTestSupport.WaitUntil(() => box.AsTextBox().Text == text, ShortTime);
            }
            catch (Exception)
            {
                // The note below names the control.
            }
        }

        Note($"{id}={text}", isTyped);
    }

    /// <summary>Types into a password box, which does not give its text back.</summary>
    internal void TypeSecret(string id, string text)
    {
        AutomationElement? box = driver.WaitForElement(id, ShortTime);
        if (Note(id, box is not null))
        {
            box!.AsTextBox().Text = text;
        }
    }

    internal string TextOf(string id)
    {
        AutomationElement? box = TextBoxOf(id);
        return box?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? box?.Name ?? string.Empty;
    }

    /// <summary>Opens a list of check boxes and sets its items by their index.</summary>
    internal void CheckItems(string id, params int[] items)
    {
        Press(id);
        foreach (int item in items)
        {
            Check($"{id}_{item}");
        }

        _ = Key(id, VirtualKeyShort.ESCAPE);
        Note("close " + id, ControlTestSupport.WaitUntil(() => driver.WaitForElement($"{id}_{items[0]}", TimeSpan.FromMilliseconds(100)) is null, ShortTime));
    }

    internal void Moment(string id, DateTime time)
    {
        Type(id + "Date", DateText(time));
        Type(id + "Time", TimeText(time));
    }

    /// <summary>The text box with this id, or the one in a combo box, which a new page has a moment later.</summary>
    private AutomationElement? TextBoxOf(string id)
    {
        AutomationElement? box = null;
        _ = ControlTestSupport.WaitUntil(
            () =>
            {
                AutomationElement? element = driver.WaitForElement(id, TimeSpan.FromMilliseconds(100));
                box = element?.Properties.ControlType.ValueOrDefault == ControlType.ComboBox
                    ? element.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit))
                    : element;
                return box is not null;
            },
            ShortTime);
        return box;
    }

    private AutomationElement? WindowOf(string id)
    {
        AutomationElement? window = driver.WaitForElement(id, ShortTime);
        while (window is not null && window.Properties.ControlType.ValueOrDefault != ControlType.Window)
        {
            window = window.Parent;
        }

        return window;
    }

    private bool Note(string what, bool isDone)
    {
        if (!isDone)
        {
            _problems.Add(what);
        }

        return isDone;
    }
}
