using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>One box of a rule sheet, with the stored value it was filled from, so a save sends only edits.</summary>
internal abstract class SecpolRuleField
{
    /// <summary>Raised after the user or the program changed the box. WinUI can raise it late.</summary>
    public event Action? Changed;

    public abstract Control Box { get; }

    /// <summary>What the box holds now.</summary>
    public abstract string Shown { get; }

    /// <summary>True when the box does not hold the stored value.</summary>
    public abstract bool IsChanged { get; }

    protected void RaiseChanged() => Changed?.Invoke();
}

internal sealed class SecpolRuleText : SecpolRuleField
{
    private readonly TextBox _box;
    private readonly ClassicEditText _text;

    public SecpolRuleText(TextBox box)
    {
        _box = box;
        _text = new ClassicEditText(box);
        box.TextChanged += (_, _) => RaiseChanged();
    }

    public override Control Box => _box;

    // The box turns a line end into another one some time after the program filled it, and that is not a change.
    public override string Shown => ClassicEditText.WithCrLf(_box.Text);

    public override bool IsChanged => _text.IsChanged;

    /// <summary>The stored text while the user changed nothing, else the text of the box.</summary>
    public string Text => _text.Text;

    /// <summary>Takes a stored text. An edit of the user stays in the box when <paramref name="keepEdit"/> is true.</summary>
    public void Load(string? stored, bool keepEdit = false)
    {
        string? edit = keepEdit && IsChanged ? Shown : null;
        _text.Load(stored);
        if (edit is not null)
        {
            Edit(edit);
        }
    }

    /// <summary>Enters a text as the user would.</summary>
    public void Edit(string text) => _box.Text = text;
}

internal sealed class SecpolRuleChoice : SecpolRuleField
{
    private readonly ComboBox _box;
    private string _stored = string.Empty;

    public SecpolRuleChoice(ComboBox box, params (string Id, string Caption)[] choices)
    {
        _box = box;
        foreach ((string id, string caption) in choices)
        {
            Add(id, caption);
        }

        box.SelectionChanged += (_, _) => RaiseChanged();
    }

    public override Control Box => _box;

    public override string Shown => (_box.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    public override bool IsChanged => !string.Equals(Shown, _stored, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Takes a stored choice, or an empty text for none. One that the box does not offer is added with its caption, because
    /// a box that shows another choice for it would hide what the rule says. A choice of the user stays when
    /// <paramref name="keepEdit"/> is true.
    /// </summary>
    public void Load(string stored, string? caption = null, bool keepEdit = false)
    {
        string? edit = keepEdit && IsChanged ? Shown : null;
        _stored = stored;
        if (stored.Length > 0 && Find(stored) is null)
        {
            Add(stored, caption ?? stored);
        }

        Edit(edit ?? stored);
    }

    /// <summary>Selects a choice as the user would.</summary>
    public void Edit(string id) => _box.SelectedItem = Find(id);

    private ComboBoxItem? Find(string id) =>
        _box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string, id, StringComparison.OrdinalIgnoreCase));

    private void Add(string id, string caption) => _box.Items.Add(new ComboBoxItem { Content = caption, Tag = id });
}
