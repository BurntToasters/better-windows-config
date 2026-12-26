using Bwc.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Edit Multi-String (RT_DIALOG 114). One string per line. OK with empty lines shows the classic
/// warning (string 116 for one empty string, 117 for more), and the empty strings are removed
/// when the warning is answered. The warning has only OK, so Escape answers it the same way.
/// </summary>
public sealed class MultiStringValueDialog : ClassicDialog
{
    /// <summary>Oracle string 116: one empty string.</summary>
    private static string OneEmptyStringWarning => BwcStrings.Get("MultiStringEmptyOne");

    /// <summary>Oracle string 117: more than one empty string.</summary>
    private static string ManyEmptyStringsWarning => BwcStrings.Get("MultiStringEmptyMany");

    private readonly TextBox _input;
    private readonly ClassicEditText _text;
    private bool _emptyStringsRemoved;

    /// <param name="title">The caption, from the caller's resource map.</param>
    /// <param name="initialText">The lines of the value, one string per line.</param>
    /// <param name="valueName">The value name shown read-only. Empty when the caller does not supply it.</param>
    public MultiStringValueDialog(string title, string initialText = "", string valueName = "")
        : base(ClassicDialogTemplates.EditMultiString(title))
    {
        _input = RequireControl<TextBox>("ValueEditorInput");
        _text = new ClassicEditText(_input);
        _text.Load(initialText);
        RequireControl<TextBox>("ValueNameInput").Text = valueName ?? string.Empty;
    }

    /// <summary>The strings after a successful primary action. Empty strings are removed after the warning.</summary>
    public IReadOnlyList<string> Value { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// True when the user changed the text, or when the warning removed empty strings. A caller writes nothing when it is
    /// false: a stored string with a line break is two lines here, so <see cref="Value"/> can differ without an edit.
    /// </summary>
    public bool Changed { get; private set; }

    protected override bool TryAccept()
    {
        string[] lines = ValueTextParser.SplitLines(_input.Text);
        int empty = lines.Count(line => line.Length == 0);
        if (empty > 0 && !_emptyStringsRemoved)
        {
            ConfirmEmptyStringsAsync(empty).Forget("multi string empty warning");
            return false;
        }

        Value = _emptyStringsRemoved ? lines.Where(line => line.Length > 0).ToArray() : lines;
        Changed = _text.IsChanged || _emptyStringsRemoved;
        return true;
    }

    /// <summary>Focuses the value, as the classic dialog does when it opens.</summary>
    protected override void OnDialogLoaded()
    {
        _ = _input.Focus(FocusState.Programmatic);
    }

    private async Task ConfirmEmptyStringsAsync(int empty)
    {
        string text = empty == 1 ? OneEmptyStringWarning : ManyEmptyStringsWarning;
        var warning = new ClassicMessageBox(
            BwcStrings.Get("RegistryEditorTitle"),
            text,
            ClassicMessageIcon.Warning,
            ClassicMessageButtons.Ok);

        // The warning is owned by this dialog, so this dialog stays disabled until the box closes.
        _ = await warning.ShowAsync(WindowNative.GetWindowHandle(this));
        _emptyStringsRemoved = true;
        Accept();
    }
}
