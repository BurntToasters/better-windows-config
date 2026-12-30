using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// A button that shows the chosen items and opens a list of check boxes, in the place of the classic combo box with check
/// boxes. The name of the button has the chosen items, so a screen reader says them.
/// </summary>
internal sealed class CheckListField
{
    private const double MaxListHeight = 260;
    private readonly Button _button;
    private readonly TextBlock _summary = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly string _name;
    private readonly string[] _items;
    private readonly string? _allText;
    private readonly HashSet<int> _checked = [];
    private Flyout? _flyout;

    /// <summary>Uses a button of the template. With a text for all items the list starts with a box for all.</summary>
    internal CheckListField(Button button, IEnumerable<string> items, string? allText = null)
    {
        _button = button;
        _name = AutomationProperties.GetName(button);
        _items = [.. items];
        _allText = allText;
        _button.Content = _summary;
        _button.HorizontalContentAlignment = HorizontalAlignment.Left;
        _button.Padding = new Thickness(6, 0, 6, 0);
        _button.Click += (_, _) => Open();
        ShowSummary();
    }

    /// <summary>Raised after the user changed the choice.</summary>
    internal event EventHandler? Changed;

    internal Button FocusTarget => _button;

    /// <summary>The indexes of the chosen items in order.</summary>
    internal IReadOnlyList<int> Checked => [.. _checked.Order()];

    internal void Load(IEnumerable<int> items)
    {
        _checked.Clear();
        _checked.UnionWith(items);
        ShowSummary();
    }

    private void Open()
    {
        string id = AutomationProperties.GetAutomationId(_button);
        var list = new StackPanel { Spacing = 2 };
        CheckBox[] boxes = [.. _items.Select((item, index) => CreateBox(item, $"{id}_{index}", _checked.Contains(index)))];
        CheckBox? all = _allText is null ? null : CreateBox(_allText, id + "_All", _checked.Count == _items.Length);
        if (all is not null)
        {
            all.Click += (_, _) =>
            {
                foreach (CheckBox box in boxes)
                {
                    box.IsChecked = all.IsChecked == true;
                }

                Read(boxes);
            };
            list.Children.Add(all);
        }

        foreach (CheckBox box in boxes)
        {
            box.Click += (_, _) =>
            {
                Read(boxes);
                if (all is not null)
                {
                    all.IsChecked = _checked.Count == _items.Length;
                }
            };
            list.Children.Add(box);
        }

        _flyout = new Flyout
        {
            Content = new ScrollViewer { Content = list, MaxHeight = MaxListHeight, MinWidth = Math.Max(120, _button.ActualWidth - 34) },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
        };
        _flyout.Closed += (_, _) => _ = _button.Focus(FocusState.Programmatic);
        _flyout.ShowAt(_button);
    }

    private static CheckBox CreateBox(string text, string id, bool isChecked)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked, MinHeight = 24, Padding = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private void Read(CheckBox[] boxes)
    {
        _checked.Clear();
        _checked.UnionWith(Enumerable.Range(0, boxes.Length).Where(index => boxes[index].IsChecked == true));
        ShowSummary();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ShowSummary()
    {
        string text = _checked.Count == 0 ? TaskschdStrings.Editor("ChooseItems") : string.Join(", ", Checked.Select(index => _items[index]));
        _summary.Text = text;
        AutomationProperties.SetName(_button, $"{_name}: {text}");
    }
}
