using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// The text of a combo box that takes typed text. The property Text of WinUI follows only after Enter or a change of the
/// focus, so this reads the text box inside. That one exists after the first layout, which a hidden page has late.
/// </summary>
internal sealed class ComboText
{
    private readonly ComboBox _box;
    private TextBox? _inner;
    private string _text = string.Empty;

    internal ComboText(ComboBox box)
    {
        _box = box;
        _box.IsEditable = true;
        _box.SizeChanged += (_, _) => Attach();
        _box.Loaded += (_, _) => Attach();
        _box.TextSubmitted += (_, args) => SetPending(args.Text);
        _box.SelectionChanged += (_, _) =>
        {
            if (_box.SelectedItem is string text)
            {
                SetPending(text);
            }
        };

        // Tab and Enter commit before the focus leaves. All other ways out commit when it has left.
        _box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is VirtualKey.Tab or VirtualKey.Enter)
            {
                MatchChoiceToText();
            }
        };
        _box.LosingFocus += (_, _) => MatchChoiceToText();

        // A focus on the box itself, by an access key or by automation, goes to its text.
        _box.GotFocus += (sender, args) =>
        {
            if (_inner is not null && ReferenceEquals(args.OriginalSource, _box))
            {
                _ = _inner.Focus(FocusState.Programmatic);
            }
        };
    }

    /// <summary>Raised when the text changes, by the user or by code.</summary>
    internal event EventHandler? Changed;

    internal Control FocusTarget => _inner is null ? _box : _inner;

    internal string Text
    {
        get => _inner?.Text ?? _text;
        set
        {
            _text = value;
            _box.SelectedItem = (_box.ItemsSource as IEnumerable<string>)?.FirstOrDefault(item => string.Equals(item, value, StringComparison.Ordinal));
            _box.Text = value;
            if (_inner is not null)
            {
                _inner.Text = value;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SetPending(string? text)
    {
        _text = text ?? string.Empty;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// WinUI does not count a text that another program sets, for example a voice control, as an edit. When it commits, it
    /// shows its choice from the list again. So the choice must be the one of the text by then (failure mode A3c).
    /// </summary>
    private void MatchChoiceToText()
    {
        if (_inner is not null && _box.SelectedItem is string choice && !string.Equals(choice, _inner.Text, StringComparison.Ordinal))
        {
            Text = _inner.Text;
        }
    }

    private void Attach()
    {
        if (_inner is null && FindTextBox(_box) is { } inner)
        {
            _inner = inner;
            _inner.Text = _text;
            _inner.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static TextBox? FindTextBox(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if ((child as TextBox ?? FindTextBox(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
