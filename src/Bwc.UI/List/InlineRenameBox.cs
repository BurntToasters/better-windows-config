#if BWC_E2E
using System.Globalization;
#endif
using Bwc.UI.Menu;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
#if BWC_E2E
using Microsoft.UI.Xaml.Automation;
#endif
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace Bwc.UI.List;

/// <summary>
/// The inline rename of the tree and the value list. It owns the behavior of the text box: Enter and the loss of the focus
/// commit the name, Escape cancels, and the box closes in the same way for a changed and an unchanged name. The control
/// says where the box is and gets the new name. Failure modes: docs/failure-modes/tree.md, "Rename box: what counts as a
/// change".
/// </summary>
/// <typeparam name="TItem">
/// The item that is renamed. It is held as an object, so a move of its row cannot rename another.
/// </typeparam>
internal sealed class InlineRenameBox<TItem>
    where TItem : class
{
    private const double MinimumWidth = 40;

    // The border of the box is outside the label: 1 DIP on each side.
    private const double Chrome = 2;

    private readonly TextBox _box;
    private readonly Control _owner;
    private readonly Action<TItem> _place;
    private readonly Action<TItem, string> _renamed;
    private string _filled = string.Empty;

    /// <param name="box">The text box in the scrolled content of the control.</param>
    /// <param name="owner">The control. It gets the focus back after Enter and Escape.</param>
    /// <param name="place">Calls <see cref="Place"/> for the row of the item, on open and on <see cref="Refresh"/>.</param>
    /// <param name="renamed">Gets the item and the text of the box when the user changed the text.</param>
    public InlineRenameBox(TextBox box, Control owner, Action<TItem> place, Action<TItem, string> renamed)
    {
        _box = box;
        _owner = owner;
        _place = place;
        _renamed = renamed;
        _box.KeyDown += OnKeyDown;
        TextEditMenu.Attach(_box, OnFocusLeft);
    }

    /// <summary>The item that is renamed now, or null when the box is closed.</summary>
    public TItem? Item { get; private set; }

    public bool IsOpen => Item is not null;

    /// <summary>Shows the box with the name of the item, selects the name and gives the box the focus.</summary>
    public void Open(TItem item, string name)
    {
        Item = item;
        _box.Text = name;

        // The box can hold less than the name, for example only the part before a line break. A commit compares with what
        // the user saw.
        _filled = _box.Text;
        _box.Visibility = Visibility.Visible;
        _place(item);
        _ = _box.Focus(FocusState.Programmatic);

        // Select the whole name with the caret at the start, so a long name shows its beginning.
        _box.SelectionStart = 0;
        _box.SelectionLength = _box.Text.Length;
    }

    /// <summary>Puts an open box on its row again, after the rows moved or the metrics changed.</summary>
    public void Refresh()
    {
        if (Item is { } item)
        {
            _place(item);
        }
    }

    /// <summary>
    /// Puts the box over the label of a row, in content DIPs. It is as wide as the label and at most as wide as the part
    /// of the row in view.
    /// </summary>
    public void Place(string name, double left, double top, double rowHeight, double visibleWidth)
    {
        double labelWidth = MeasureLabel(name);
        double width = Math.Min(
            Math.Max(MinimumWidth, labelWidth + Chrome),
            Math.Max(MinimumWidth, visibleWidth));
        Canvas.SetLeft(_box, left);
        Canvas.SetTop(_box, top);
        _box.Width = width;
        _box.Height = rowHeight + Chrome;
        _box.FontSize = DenseMetrics.FontSize;
        _box.FontFamily = DenseMetrics.FontFamily;
#if BWC_E2E
        // E2E-only geometry trace: the rename box and the label it replaces, all in content DIPs.
        AutomationProperties.SetHelpText(
            _box,
            string.Create(
                CultureInfo.InvariantCulture,
                $"LabelLeft={left:0.##};LabelWidth={labelWidth:0.##};VisibleWidth={visibleWidth:0.##};BoxLeft={left:0.##};BoxWidth={width:0.##};BoxHeight={_box.Height:0.##}"));
#endif
    }

    /// <summary>
    /// Closes the box and reports the text when the user changed it. A commit from focus loss does not take the focus
    /// back, so the control the user moved to keeps it.
    /// </summary>
    public void Commit(bool restoreFocus = true)
    {
        if (Item is not { } item)
        {
            return;
        }

        string text = _box.Text;
        Close(restoreFocus);
        if (!string.Equals(text, _filled, StringComparison.Ordinal))
        {
            _renamed(item, text);
        }
    }

    /// <summary>
    /// Closes the box without a rename. The item is cleared first, so the focus loss of the hidden box does nothing.
    /// </summary>
    public void Close(bool restoreFocus = true)
    {
        if (Item is null)
        {
            return;
        }

        Item = null;
        _box.Visibility = Visibility.Collapsed;
        if (restoreFocus)
        {
            _ = _owner.Focus(FocusState.Keyboard);
        }
    }

    /// <summary>The width of a label at the current font, in DIPs.</summary>
    private static double MeasureLabel(string text)
    {
        var probe = new TextBlock
        {
            Text = text,
            FontFamily = DenseMetrics.FontFamily,
            FontSize = DenseMetrics.FontSize,
            TextWrapping = TextWrapping.NoWrap,
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            Commit();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Classic behavior: a click elsewhere applies the name. The edit menu of the box takes the focus too, but there the
    /// edit goes on (<see cref="TextEditMenu.Attach"/>).
    /// </summary>
    private void OnFocusLeft(object sender, RoutedEventArgs e) => Commit(restoreFocus: false);
}
