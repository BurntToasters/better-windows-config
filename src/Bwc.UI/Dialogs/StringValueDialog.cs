using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Edit String and Edit Expandable String. Classic regedit edits REG_EXPAND_SZ with the same Edit String
/// dialog as REG_SZ, so both use the Edit String template. The caller encodes the value. The value name is
/// read-only. A value with a line break gets the same dialog with room for more lines.
/// </summary>
public sealed class StringValueDialog : ClassicDialog
{
    private readonly TextBox _input;
    private readonly ClassicEditText _text;

    public StringValueDialog(string title, string initialText = "", string valueName = "")
        : base(ClassicDialogTemplates.EditString(title, ClassicEditText.HasLineBreak(initialText)))
    {
        _input = RequireControl<TextBox>("ValueEditorInput");
        _text = new ClassicEditText(_input);
        _text.Load(initialText);
        RequireControl<TextBox>("ValueNameInput").Text = valueName ?? string.Empty;
    }

    /// <summary>
    /// The text after a successful primary action. It is the initial text, character for character, when
    /// <see cref="Changed"/> is false.
    /// </summary>
    public string Value { get; private set; } = string.Empty;

    /// <summary>True when the user changed the text. A caller writes nothing when it is false.</summary>
    public bool Changed { get; private set; }

    protected override bool TryAccept()
    {
        Value = _text.Text;
        Changed = _text.IsChanged;
        return true;
    }

    /// <summary>Selects the whole value and focuses it, as the classic dialog does when it opens.</summary>
    protected override void OnDialogLoaded()
    {
        _ = _input.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        _input.SelectAll();
    }
}
